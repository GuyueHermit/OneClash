using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OneClash.Engine;
using static OneClash.Tests.MihomoEvidence;
using Stopwatch=System.Diagnostics.Stopwatch;

namespace OneClash.Tests;

internal static partial class Program
{
    static Fixture BoundProfile(Profile p,string sample)
    {
        var rules=p.RuleSnapshot??throw new InvalidDataException("No rule snapshots");
        return new(p.Id,ProfileOracle.Hashes[sample],ProfileOracle.Hash(p.Body),Hash(Serialize(rules)));
    }
    static async Task<int> RecordProfiles(Vault root,string cache,string output,string archive)
    {
        var kits=OrderedKits();
        if(kits.Length!=2||!File.Exists(archive)||kits.Any(k=>!File.Exists(Path.Combine(cache,"mihomo-"+k.Release.Tag,k.Release.Asset))))return 2;
        using var timer=new CancellationTokenSource(TimeSpan.FromMinutes(30));
        var ct=timer.Token;
        MihomoRun? result=null;
        bool clean=true;
        string stage="server";
        try
        {
            await using var lab=new ProfileLab();
            var vault=new Vault(root.Root){SessionAuthority=lab.Authority.Root};
            var store=new EngineStore(vault);
            await lab.Start(store,archive,ct);
            stage="official-images";
            foreach(var kit in kits)await Replay(store,kit.Release,Path.Combine(cache,"mihomo-"+kit.Release.Tag,kit.Release.Asset),ct);
            stage="warmup";
            var profiles=new Dictionary<string,Profile>();
            var variants=new Dictionary<string,Dictionary<string,Profile>>();
            foreach(string name in ProfileOracle.Hashes.Keys)
            {
                profiles.Add(name,await lab.Import(name,ct));
                variants[name]=new();
                foreach(string policy in new[]{"all","off","anytls,hy2,https"})
                    variants[name].Add(policy,await lab.Import(name,ct,policy,policy!="anytls,hy2,https"));
                Console.WriteLine("Warmed "+name+" through the test CA. Four original MRS files.");
            }
            var inputs=profiles.ToDictionary(x=>x.Key,x=>BoundProfile(x.Value,x.Key));
            var baseline=lab.Counts();
            var extra=variants.SelectMany(pair=>pair.Value.Select(row=>(key:pair.Key+"/"+row.Key,
                item:BoundProfile(row.Value,pair.Key)))).ToDictionary(x=>x.key,x=>x.item);
            result=new MihomoRun(output,new(Current("profiles"),Images(kits),inputs){Variants=extra});
            foreach(var (name,original) in profiles)
            {
                var p=original with{Selection=new(){{"OneVPN",ProfileOracle.Label("anytls")},{"GLOBAL","OneVPN"}},
                    Stars=[ProfileOracle.Label("anytls")],Overrides=[new("DOMAIN","user-rule.invalid","REJECT")]};
                var prefs=OfficialPreferences(lab.Direct) with{Mode=Routing.Rule};
                OfficialSeed(vault,prefs,p,kits[0]);
                stage="sample-"+name;
                foreach(string role in new[]{"A","B"})
                {
                    var kit=kits[role=="A"?0:1];
                    string id=name+"/"+role;
                    await using var client=new Client(vault,new FakeInternet());
                    var beforeDns=lab.Dns.Select(d=>d.Questions.Count).ToArray();
                    var initialProbes=lab.Probes.ToDictionary(pair=>pair.Key,pair=>pair.Value.Requests);
                    var start=Stopwatch.StartNew();
                    string operation="initialize";
                    try
                    {
                        await client.Initialize();
                        operation="pin-engine";await client.UseEngine(kit,false,ct);
                        operation="connect";await client.Connect(ct);
                        operation="inventory";
                        if(client.Runtime is not CoreSession live||live.Package!=kit||BoundProfile(client.Active!,name)!=inputs[name]||
                            !ProfileOracle.Keys(name).All(k=>client.Catalog.Nodes.ContainsKey(ProfileOracle.Label(k))))
                            throw new InvalidDataException("Incomplete full profile");
                        Console.WriteLine($"{id} pid={live.ProcessId} nodes={client.Catalog.Nodes.Count} accepted");
                    }
                    catch(Exception error) when(error is not OutOfMemoryException)
                    {
                        result.Add("full/"+id,start.ElapsedMilliseconds,"failed","observed",operation+"-"+error.GetType().Name,lab.Delta(baseline),new());
                        Console.WriteLine($"{id} {operation} "+ProfileProblem(error));
                        continue;
                    }
                    var unit=new ProfileUnit(result,lab,store,client,prefs,kit,name,role,baseline,ct){Initial=initialProbes,BeforeDns=beforeDns};
                    await unit.Full();
                    await unit.Dns();
                    await unit.ProcessRules();
                    await unit.RejectRules();
                    foreach(string key in ProfileOracle.Keys(name))
                    {
                        string caseId="leaf/"+id+"/"+key;
                        var watch=Stopwatch.StartNew();
                        if(!lab.Available.Contains(key))
                        {
                            result.Add(caseId,1,"incomplete","unrun","no-peer",lab.Delta(baseline),new());
                            continue;
                        }
                        try
                        {
                            operation="restriction";
                            if(client.Catalog.Nodes[ProfileOracle.Label(key)].Restriction!=null)
                            {
                                await unit.Rejected(key);
                                continue;
                            }
                            operation="choose";
                            await client.Choose("OneVPN",ProfileOracle.Label(key),ct);
                            if(client.Prefs.Mode!=Routing.Global)await client.Customize(prefs with{Mode=Routing.Global},ct);
                            operation="first-packet";
                            var current=(CoreSession)client.Runtime!;
                            var number=Ticket();
                            if(client.Catalog.Nodes["OneVPN"].Now!=ProfileOracle.Label(key)||client.Prefs.Mode!=Routing.Global)
                                throw new InvalidDataException("Unverified target");
                            bool response=await RouteRequest(prefs.Port,lab.Direct,number,"/chunk/4096",
                                host:key switch{"ovpn"=>"10.73.0.1","wg"=>"10.72.0.1",_=>"127.0.0.1"},timeout:8000);
                            bool exact=await lab.Received(key,number+"/chunk/4096",ct);
                            int wrong=lab.Receivers.Values.Sum(server=>server.Seen.Count),direct=lab.Direct.Seen.Count;
                            var checks=new Dictionary<string,bool>{
                                ["identity"]=current.Package==kit,["native"]=current.Alive,
                                ["whole-profile"]=BoundProfile(client.Active!,name)==inputs[name],
                                ["selected"]=client.Catalog.Nodes["OneVPN"].Now==ProfileOracle.Label(key),
                                ["isolated"]=wrong==0&&direct==0,["target"]=exact&&response
                            };
                            bool ok=checks.Values.All(v=>v);
                            Event point=new(role,kit.Digest.ToLowerInvariant(),current.ProcessId,current.ConfigDigest,
                                number,"proxy",exact?number:"",wrong,direct,WindowsIntegration.OwnsMixedPort(prefs.Port,current.ProcessId));
                            result.Add(caseId,watch.ElapsedMilliseconds,ok?"passed":"failed","observed",
                                ok?"numbered-packet":"forwarding",lab.Delta(baseline),checks,point);
                            Console.WriteLine($"{caseId} response={response} received={exact} wrong={wrong} direct={direct} selected={checks["selected"]}");
                            foreach(var receiver in lab.Receivers.Values.Append(lab.Direct))receiver.Seen.Clear();
                        }
                        catch(Exception error) when(error is not OutOfMemoryException)
                        {
                            result.Add(caseId,watch.ElapsedMilliseconds,"failed","observed",operation+"-"+error.GetType().Name,lab.Delta(baseline),new());
                            Console.WriteLine($"{caseId} {operation} "+ProfileProblem(error));
                        }
                    }
                    await client.Choose("OneVPN",ProfileOracle.Label("anytls"),ct);
                    await client.Customize(prefs,ct);
                    await unit.Health(variants[name]);
                    await client.Disconnect();
                    clean&=WindowsIntegration.PortAvailable(prefs.Port);
                }
                await ReplaySwitch(result,lab,store,vault,p,prefs,kits,name,baseline,ct);
                clean&=WindowsIntegration.PortAvailable(prefs.Port);
            }
            clean&=lab.Delta(baseline)==Requests.None;
        }
        catch(Exception error) when(error is not OutOfMemoryException)
        {
            Console.WriteLine($"Profile run failed at {stage} · "+ProfileProblem(error));
            return result?.Complete(false,false)??1;
        }
        return result.Complete(clean);
    }
    static string ProfileProblem(Exception e)
    {
        if(e is UserError)return Journal.Clean(e.Message);
        if(e is InvalidDataException&&e.Message.StartsWith("Server ",StringComparison.Ordinal))return e.Message;
        return e.GetType().Name;
    }
}
