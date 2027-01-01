using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using OneClash.Engine;
using static OneClash.Engine.YamlTools;
using static OneClash.Tests.MihomoEvidence;
using Map=YamlDotNet.RepresentationModel.YamlMappingNode;

namespace OneClash.Tests;

internal static partial class Program
{
    // Keep every assertion on the original profile. Additional probes are
    // isolated and can never substitute for forwarding by the tested listener.
    sealed partial class ProfileUnit(MihomoRun result,ProfileLab lab,EngineStore store,Client client,Preferences prefs,
        EnginePackage kit,string name,string role,Requests baseline,CancellationToken ct)
    {
        internal required Dictionary<string,int> Initial {get;init;}
        CoreSession Live=>client.Runtime as CoreSession??throw new InvalidDataException("No active session");
        internal required int[] BeforeDns {get;init;}
        string Id=>name+"/"+role;
        Profile Profile=>client.Active??throw new InvalidDataException("No active profile");
        async Task Run(string key,Func<Dictionary<string,bool>,List<Event>,Task> test,string proof="observed")
        {
            var clock=Stopwatch.StartNew();
            var flags=new Dictionary<string,bool>();var packets=new List<Event>();
            string state="passed",reason=proof=="isolated"?"parser-rejected-no-contact":"numbered-packets";
            try
            {
                await test(flags,packets);
                if(flags.Any(x=>!x.Value)){state="failed";reason="assertion";}
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                Console.WriteLine(key+" "+ProfileProblem(error));
                state="failed";reason=error.GetType().Name;
            }
            result.Add(key,clock.ElapsedMilliseconds,state,proof,reason,lab.Delta(baseline),flags,[..packets]);
            Console.WriteLine($"{key} {state} {proof} "+string.Join(' ',flags.Where(f=>!f.Value).Select(f=>f.Key)));
        }
        async Task<long> Hits(string payload,string policy)
        {
            var root=await Live.Get("rules",ct);
            var rows=root.Get("rules").Items().Where(r=>r.Str("payload").Equals(payload,StringComparison.OrdinalIgnoreCase)&&
                r.Str("proxy")==policy).ToArray();
            if(rows.Length==1&&rows[0].Get("extra").Get("hitCount").ValueKind==JsonValueKind.Number)
                return rows[0].Get("extra").Num("hitCount");
            Console.WriteLine($"rules {payload} {policy} rows={rows.Length} present="+
                string.Join(',',root.Get("rules").Items().Where(r=>r.Str("payload")==payload).Select(r=>r.Str("proxy"))));
            throw new InvalidDataException("Missing native rule count");
        }
        internal async Task<Event> Packet(string path,string host,string receiver="anytls",string? rule=null,
            Func<string,Task<bool>>? sender=null)
        {
            var current=Live;
            bool proxied=path=="proxy",denied=path=="deny";
            string policy=proxied?"OneVPN":denied?"REJECT":"DIRECT";
            long before=rule==null?0:await Hits(rule,policy);
            string number=Ticket();
            bool response=sender==null?await RouteRequest(prefs.Port,lab.Direct,number,"/chunk/4096",host:host,timeout:7000):await sender(number);
            string expected=number+"/chunk/4096";
            bool received=!denied&&(proxied?await lab.Received(receiver,expected,ct):
                lab.Direct.Seen.TryDequeue(out var line)&&line==expected);
            int wrong=lab.Receivers.Values.Sum(p=>p.Seen.Count),direct=lab.Direct.Seen.Count;
            long after=rule==null?0:await Hits(rule,policy);
            bool hit=rule==null||after>before;
            bool ok=current==Live&&Live.Package==kit&&Live.Alive&&hit&&response!=denied&&received!=denied&&wrong==0&&direct==0;
            if(!ok)Console.WriteLine($"packet {path} {host} ok={response} received={received} wrong={wrong} direct={direct} hits={before}/{after}");
            foreach(var endpoint in lab.Receivers.Values.Append(lab.Direct))endpoint.Seen.Clear();
            return new(role,kit.Digest.ToLowerInvariant(),current.ProcessId,current.ConfigDigest,number,path,received?number:"",
                wrong,direct,ok&&WindowsIntegration.OwnsMixedPort(prefs.Port,current.ProcessId));
        }
        internal Task Full()=>Run("full/"+Id,async (flags,events)=>{
            var root=Read(Profile.Body);
            ProfileOracle.Verify(root,name);
            var native=(await Live.Get("proxies",ct)).Get("proxies");
            var providers=(await Live.Get("providers/rules",ct)).Get("providers");
            var rules=(await Live.Get("rules",ct)).Get("rules").Items().ToArray();
            flags["accepted"]=Live.Package==kit&&BoundProfile(Profile,name)==result.Plan.Fixtures[name];
            flags["started"]=Live.Alive&&Live.ProcessId>0&&Live.ListenerPort==prefs.Port;
            flags["layout"]=ProfileOracle.Keys(name).All(k=>{
                string label=ProfileOracle.Label(k);
                return client.Catalog.Nodes.TryGetValue(label,out var node)&&
                    (node.Restriction==null)==(native.Get(label).ValueKind==JsonValueKind.Object);
            });
            flags["rules"]=root.Map("rule-providers")!.Children.Keys.All(k=>providers.Get(k.Str()).Num("ruleCount")>0)
                &&rules.Length>=root.Seq("rules")!.Children.Count;
            flags["mrs"]=Program.RuleMirrors.All(kv=>Profile.RuleSnapshot!.Files![kv.Key].Bytes.SequenceEqual(Convert.FromBase64String(kv.Value)));
            flags["pin"]=native.Get("OneVPN").Str("now")==ProfileOracle.Label("anytls");
            flags["snapshot"]=BoundProfile(Live.SealedProfile,name)==result.Plan.Fixtures[name];
            flags["process"]=rules.Any(r=>r.Str("payload")=="steam.exe"&&r.Str("proxy")=="OneVPN");
            var dns=await Live.Get("dns/query?type=A&name=initial-"+Ticket()+".inside.test",ct);
            flags["dns"]=CoreSession.Addresses(dns,false).Contains("127.0.0.1");
            events.Add(await Packet("proxy","allowed.ads.invalid",rule:"allowed.ads.invalid"));
            events.Add(await Packet("direct","127.0.0.1",rule:"127.0.0.0/8"));
            events.Add(await Packet("deny","blocked.ads.invalid",rule:"onevpn-ads"));
            flags["rules"]&=events.All(e=>e.Owner);
        });
        internal Task Rejected(string key)=>Run("leaf/"+Id+"/"+key,async (flags,events)=>{
            string label=ProfileOracle.Label(key);
            // Prepare repeats the exact -t failure on an independent credential-free
            // node before marking a protocol unavailable. A timeout cannot set it.
            var before=Live;
            var pinned=client.Catalog.Nodes["OneVPN"].Now;
            await using var checkedPlan=await EngineWorker.Prepare(store,kit,Profile,prefs,ct);
            var directory=checkedPlan.Plan.Catalog;
            flags["identity"]=before.Package==kit&&BoundProfile(Profile,name)==result.Plan.Fixtures[name];
            flags["target-rejected"]=directory.Nodes[label].Restriction?.Contains(kit.Release.Tag,StringComparison.Ordinal)==true&&
                (await before.Get("proxies",ct)).Get("proxies").Get(label).ValueKind==JsonValueKind.Undefined&&
                !Read(checkedPlan.Plan.Text).Seq("proxies")!.Children.Cast<Map>().Any(n=>n.Text("name")==label);
            bool refused=false;
            try{await client.Choose("OneVPN",label,ct);}catch(UserError){refused=true;}
            flags["not-selectable"]=refused&&Live==before&&client.Catalog.Nodes["OneVPN"].Now==pinned;
            var probe=new EngineProbe(store,kit,Profile,prefs,directory);
            flags["no-probes"]=await probe.Delay(label,ct)==null&&lab.Probes[key].Requests==Initial[key]&&lab.Receivers[key].Seen.IsEmpty;
            await client.Choose("OneVPN",ProfileOracle.Label("anytls"),ct);
            if(client.Prefs.Mode!=Routing.Global)await client.Customize(prefs with{Mode=Routing.Global},ct);
            events.Add(await Packet("proxy","127.0.0.1"));
            flags["control-forwarded"]=events[0].Owner&&lab.Probes[key].Requests==Initial[key]&&lab.Receivers[key].Seen.IsEmpty;
        },"isolated");
    }
}
