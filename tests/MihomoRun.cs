using Stopwatch=System.Diagnostics.Stopwatch;
using System.IO;
using System.Text;
using System.Text.Json;
using OneClash.Engine;
using static OneClash.Tests.MihomoEvidence;

namespace OneClash.Tests;

internal sealed class MihomoRun
{
    readonly string directory;
    readonly List<Observation> rows=[];
    readonly Dictionary<string,Requirement> cases;
    int flushed;
    internal readonly Plan Plan;
    internal readonly string Bound;
    internal MihomoRun(string output,Plan plan)
    {
        directory=Path.GetFullPath(output);
        if(Directory.Exists(directory)&&Directory.EnumerateFileSystemEntries(directory).Any())throw new IOException("Use a new evidence directory");
        Plan=plan;Bound=Identity(plan);cases=Expected(plan.Build.Scope);
        Save(Path.Combine(directory,"plan.json"),Serialize(plan));
        Save(Path.Combine(directory,"cases.json"),Serialize(cases.Values));
        Console.WriteLine($"Evidence {plan.Build.Run} plan SHA-256 {Bound}");
    }
    internal void Add(string key,long elapsed,string state,string proof,string reason,Requests requests,Dictionary<string,bool> checks,params Event[] packets)
        =>Record(key,elapsed,state,proof,reason,requests,checks,null,packets);
    internal void Record(string key,long elapsed,string state,string proof,string reason,Requests requests,
        Dictionary<string,bool> checks,TransportLog? wire,Event[] packets,LoadSample? load=null)
    {
        var item=cases[key];
        rows.Add(new(key,Bound,Plan.Fixtures[item.Sample],state,proof,reason,elapsed,requests,checks,packets){Transport=wire,Load=load});
        // Preserve a failed case immediately, without suppressing later cases.
        if(state!="passed"||rows.Count%50==0)
        {
            var trace=Snapshot(false,null);
            Save(Path.Combine(directory,$"progress-{rows.Count:D5}.json"),Serialize(trace.Rows.Skip(flushed)));
            flushed=rows.Count;
            if(state!="passed")Console.WriteLine($"{key} {state} {reason}");
        }
    }
    Trace Snapshot(bool done,bool? clean)=>new(Plan.Build.Run,Bound,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),done,clean,[..rows]);
    internal int Complete(bool? clean,bool done=true)
    {
        var trace=Snapshot(done,clean);
        string path=Path.Combine(directory,"trace.json");
        Save(path,Serialize(trace));
        return Report(directory,Read<Plan>(Path.Combine(directory,"plan.json")),Bound,Read<Trace>(path));
    }
}

internal static partial class Program
{
    static EnginePackage[] OrderedKits()=>ReplayKits().OrderBy(p=>Version.Parse(p.Release.Tag[1..])).ToArray();
    static Dictionary<string,Image> Images(EnginePackage[] kits)
    {
        if(kits.Length!=2)throw new InvalidDataException("A prior and a current image are required");
        return new[]{"A","B"}.Select((role,i)=>(role,p:kits[i])).ToDictionary(x=>x.role,
            x=>new Image(x.p.Release.Tag,x.p.Release.Sha256.ToLowerInvariant(),x.p.Digest.ToLowerInvariant()));
    }
    internal static bool ImagesMatch(Dictionary<string,Image> images)
    {
        var expected=Images(OrderedKits());
        return expected.Count==images.Count&&expected.All(item=>images.GetValueOrDefault(item.Key)==item.Value);
    }
    static Fixture RouteInput(Profile p,LocalServer source)
    {
        var sealedInput=p.ProxySnapshot??throw new InvalidDataException("Missing provider snapshot");
        return new(p.Id,ProfileOracle.Hash(source.Body),ProfileOracle.Hash(p.Body),
            Hash(Serialize(sealedInput)));
    }
    static Requests AfterWarmup(LocalServer server,int baseline=1)=>new(server.HeadRequests,server.Requests-baseline-server.HeadRequests,
        server.Conditional,0,0,server.SubscriptionRequests-baseline,0);
    static async Task<bool> Released(EngineStore store,int pid,int port,int api)
    {
        if(Directory.EnumerateDirectories(store.Root,"session-*").Any()||WindowsIntegration.OwnsMixedPort(port,pid))return false;
        try
        {
            using var process=System.Diagnostics.Process.GetProcessById(pid);
            if(!process.HasExited)return false;
        }
        catch(ArgumentException){}
        var watch=Stopwatch.StartNew();
        while(!WindowsIntegration.PortAvailable(port)||!WindowsIntegration.PortAvailable(api))
        {
            if(watch.ElapsedMilliseconds>=1000)return false;
            await Task.Delay(15);
        }
        return true;
    }
    static async Task<int> RecordFirst(Vault vault,string cache,string output)
    {
        var kits=OrderedKits();
        if(kits.Length!=2||kits.Any(k=>!File.Exists(Path.Combine(cache,"mihomo-"+k.Release.Tag,k.Release.Asset))))return 2;
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(40));
        var ct=limit.Token;
        var store=new EngineStore(vault);
        using var left=new LocalServer();using var right=new LocalServer();using var target=new LocalServer();
        using var feed=new LocalServer{Body=RouteFeed(left,right,"AB")};
        var prefs=OfficialPreferences(target);
        foreach(var kit in kits)
            await Replay(store,kit.Release,Path.Combine(cache,"mihomo-"+kit.Release.Tag,kit.Release.Asset),ct);
        OfficialSeed(vault,prefs,OfficialRemote(feed),kits[0]);
        MihomoRun? run=null;
        bool clean=true;
        try
        {
            await using var client=new Client(vault,new FakeInternet());
            await client.Initialize();await client.CacheRules(client.Active!,ct);
            var fixture=RouteInput(client.Active!,feed);
            var plan=new Plan(Current("first"),Images(kits),new(){{"route",fixture}});
            run=new MihomoRun(output,plan);
            feed.Unavailable=true;
            foreach(string role in new[]{"A","B"})
            {
                var kit=kits[role=="A"?0:1];
                await client.UseEngine(kit,false,ct);
                for(int n=0;n<500;n++)
                {
                    if(ct.IsCancellationRequested)return run.Complete(null,false);
                    var key=$"first/{role}/{n:D3}";
                    var sw=Stopwatch.StartNew();
                    Event[] events=[];
                    bool cold=client.Runtime==null,arrived=false,released=false;
                    string reason="verified";
                    int pid=0,api=0;
                    try
                    {
                        if(!cold||RouteInput(client.Active!,feed)!=fixture)throw new InvalidDataException();
                        await client.Connect(ct);
                        if(client.Runtime is not CoreSession live||live.Package!=kit)throw new InvalidDataException();
                        pid=live.ProcessId;api=live.ControllerPort;
                        string ticket=Ticket();
                        bool owned=WindowsIntegration.OwnsMixedPort(prefs.Port,pid)&&WindowsIntegration.OwnsPort(api,pid);
                        bool success=await RouteRequest(prefs.Port,target,ticket,"/chunk/4096");
                        arrived=success&&right.Seen.TryDequeue(out var hit)&&hit==ticket+"/chunk/4096"&&
                            right.Seen.IsEmpty&&left.Seen.IsEmpty&&target.Seen.IsEmpty;
                        events=[new(role,kit.Digest.ToLowerInvariant(),pid,live.ConfigDigest,ticket,"proxy",arrived?ticket:"",
                            left.Seen.Count+right.Seen.Count,target.Seen.Count,owned)];
                    }
                    catch(Exception ex) when(ex is not OutOfMemoryException){reason=ex.GetType().Name;}
                    finally
                    {
                        await client.Disconnect();
                        if(pid>0)released=await Released(store,pid,prefs.Port,api);
                    }
                    var checks=new Dictionary<string,bool>{{"cold",cold},{"early-receiver",arrived},{"released",released}};
                    bool passed=reason=="verified"&&checks.Values.All(v=>v);
                    run.Add(key,sw.ElapsedMilliseconds,passed?"passed":"failed","observed",passed?reason:
                        reason=="verified"?"receiver-or-cleanup":reason,AfterWarmup(feed),checks,events);
                    if(!released){clean=false;break;}
                }
            }
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine("First packet run failed ("+ex.GetType().Name+")");
            return run?.Complete(false,false)??1;
        }
        clean&=AfterWarmup(feed)==Requests.None&&right.Seen.IsEmpty&&target.Seen.IsEmpty&&left.Seen.IsEmpty;
        return run.Complete(clean);
    }
}
