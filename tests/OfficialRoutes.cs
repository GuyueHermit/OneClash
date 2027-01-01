using OneClash.Engine;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace OneClash.Tests;

internal static partial class Program
{
    // The receiver of each unique ID, never a controller display value, is
    // authoritative. No desktop proxy writes, user profile, or real TUN.
    static async Task<int> OfficialRoutes(Vault root,string cache,string output,bool edges=false)
    {
        Directory.CreateDirectory(output);
        var path=Path.Combine(output,edges?"route-edges.json":"routes.json");
        string run=Guid.NewGuid().ToString("N");
        var cases=new List<object>();
        var builds=new List<object>();
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(45));
        var ct=deadline.Token;
        int failure=0,missing=0;
        var host=Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(typeof(Client).Assembly.Location)));
        var tests=Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(typeof(Program).Assembly.Location)));
        var started=DateTimeOffset.UtcNow;
        async Task Record(int code)
        {
            var json=JsonSerializer.Serialize(new {run,platform="Windows",architecture=ProductInfo.Platform,
                scope=edges?"mihomo-official-loopback-identity":"mihomo-official-loopback",
                started,recorded=DateTimeOffset.UtcNow,host,tests,builds,cases,failure,missing,code},
                new JsonSerializerOptions{WriteIndented=true,NewLine="\n"});
            await File.WriteAllTextAsync(path+"."+run,json);
            File.Move(path+"."+run,path,true);
        }
        await Record(2);
        var versions=ReplayReleases().Where(x=>x.Id=="mihomo").ToArray();
        if(versions.Length<2)missing++;
        foreach(var release in versions)
        {
            var source=Path.Combine(cache,release.Id+"-"+release.Tag,release.Asset);
            if(!File.Exists(source))
            {
                missing++;
                cases.Add(new{release.Tag,status="incomplete",reason="missing locked archive"});
                continue;
            }
            var vault=new Vault(Path.Combine(root.Root,"official-"+release.Tag));
            var store=new EngineStore(vault);
            var package=await Replay(store,release,source,ct);
            builds.Add(new{release.Tag,release.Commit,archive=release.Sha256,executable=package.Digest});
            async Task Check(string key,Func<Task<object>> test)
            {
                var timer=Stopwatch.StartNew();
                try
                {
                    var evidence=await test();
                    // Only R2.modes explicitly installs the other release, which
                    // can itself be the factory package.
                    if(key!="R2.modes"&&package!=MihomoLock.Factory&&File.Exists(new CorePackage(vault).PathToExe)&&!edges)
                        throw new Exception("FAILED bundled core materialized in official-only fixture");
                    cases.Add(new{release.Tag,key,status="passed",elapsed=timer.ElapsedMilliseconds,evidence});
                    Console.WriteLine($"{release.Tag} {key} passed in {timer.ElapsedMilliseconds} ms");
                }
                catch(Exception error)
                {
                    failure++;
                    // Do not copy raw configuration, endpoint addresses or exception paths to a report.
                    string reason=error is UserError?Journal.Clean(error.Message):
                        error.Message.StartsWith("FAILED ",StringComparison.Ordinal)?error.Message:error.GetType().Name;
                    cases.Add(new{release.Tag,key,status="failed",elapsed=timer.ElapsedMilliseconds,reason});
                    Console.WriteLine($"{release.Tag} {key} failed · {reason}");
                }
                await Record(failure>0?1:2);
            }
            if(edges)
            {
                await Check("R2.alias",()=>OfficialAlias(vault,package,ct));
                await Check("R2.empty",()=>OfficialFilter(vault,package,ct));
                await Check("R3.transition",()=>OfficialTransition(vault,package,ct));
                await Check("R1.rebind",()=>OfficialRebind(vault,package,ct));
                await Check("M1.identity",()=>OfficialSampleRace(vault,package,ct));
                await Check("M1.tun-setting",()=>OfficialDesktopTun(vault,package,cache,ct));
                await Check("M2.midnight",()=>OfficialMidnight(vault,package,ct));
                continue;
            }
            await Check("R3.inline",()=>OfficialNames(vault,package,ct));
            await Check("M1.budget",()=>OfficialBudget(vault,package,ct));
            await Check("M1.pool",()=>OfficialPool(vault,package,ct));
            await Check("M2.usage",()=>OfficialUsage(vault,package,ct));
            await Check("M2.join",()=>OfficialJoin(vault,package,ct));
            await Check("R1.source",()=>OfficialRefresh(vault,package,ct));
            await Check("R1.capture",()=>OfficialFeeds(vault,package,ct));
            await Check("R2.automatic",()=>OfficialAuto(vault,package,ct));
            await Check("R2.first",()=>OfficialFirst(vault,package,ct));
            if(versions.Any(other=>other.Tag!=release.Tag&&File.Exists(Path.Combine(cache,other.Id+"-"+other.Tag,other.Asset))))
                await Check("R2.modes",()=>OfficialModes(vault,package,cache,ct));
            else {missing++;cases.Add(new{release.Tag,key="R2.modes",status="incomplete",reason="missing alternate locked archive"});}
        }
        int code=failure!=0?1:missing!=0?2:0;
        await Record(code);
        return code;
    }
    static Preferences OfficialPreferences(LocalServer target)=>new()
    {
        Transport=Transport.Local,Mode=Routing.Global,Port=WindowsIntegration.FreePort(after:Random.Shared.Next(12000,16000)),FixedPort=true,
        IdentifyProcesses=false,TestUrl=target.Url+"/delay",Timeout=5000
    };

    // Capture itself must use the selected official release. A preload
    // through the bundled validator would hide a private dependency.
    static void OfficialSeed(Vault vault,Preferences prefs,Profile p,EnginePackage package)=>
        vault.Save(new ClientState{Settings=prefs,Engines=new DesktopEngines
            {Installed=[package],Default=new(Selected:package,Pending:true)}}.Put(p));

    static Profile OfficialStatic(LocalServer a,LocalServer b)=>Single($$"""
        proxies:
          - {name: A, type: http, server: 127.0.0.1, port: {{a.Port}}}
          - {name: B, type: http, server: 127.0.0.1, port: {{b.Port}}}
        proxy-groups:
          - {name: Main, type: select, proxies: [A, B, DIRECT]}
        rules: ['MATCH,Main']
        """) with {Selection=new(){{"GLOBAL","Main"},{"Main","B"}}};

    static async Task<object> OfficialNames(Vault vault,EnginePackage package,CancellationToken ct)
    {
        using var a=new LocalServer();using var b=new LocalServer();
        using var target=new LocalServer();using var other=new LocalServer();
        var name="共同 / 蓝";
        string one=Node.SourceKey("One",name),two=Node.SourceKey("Two",name);
        var p=Single($$"""
            proxies:
              - {name: '{{name}}', type: http, server: 127.0.0.1, port: {{other.Port}}}
            proxy-providers:
              One:
                type: inline
                payload:
                  - {name: '{{name}}', type: http, server: 127.0.0.1, port: {{a.Port}}}
              Two:
                type: inline
                filter: '^蓝$'
                override: {additional-prefix: '共同 / '}
                payload:
                  - {name: 蓝, type: http, server: 127.0.0.1, port: {{b.Port}}}
                  - {name: 不可用, type: http, server: 127.0.0.1, port: {{other.Port}}}
            proxy-groups:
              - {name: Main, type: select, proxies: ['{{name}}', DIRECT], use: [One, Two], filter: '^共同 / 蓝$'}
            rules: ['MATCH,Main']
            """) with {Selection=new(){{"GLOBAL","Main"},{"Main",two}}};
        var prefs=OfficialPreferences(target);
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        await using var client=new Client(vault,new FakeInternet());
        await client.Initialize();await client.UseEngine(package,false,ct);await client.Connect(ct);
        Expect(client.Catalog.Nodes["Main"].Members.Contains(one)&&client.Catalog.Nodes["Main"].Members.Contains(two)
            &&client.Catalog.Count==3&&client.Catalog.Proof(two)!=null,"same-name source directory and proof");
        Expect(await RouteRequest(prefs.Port,target,"namedB")&&b.Seen.TryDequeue(out var hit)&&hit=="namedB",
            "qualified second source first packet");
        int owner=client.Runtime!.ProcessId;
        var measured=await client.TestNodes([one],ct);
        Expect(measured.Responses==1&&a.HeadRequests>0&&b.HeadRequests==0&&other.HeadRequests==0&&target.HeadRequests==0,
            "qualified isolated latency");
        var sample=await client.Benchmark(p.Id,new([one],target.Url+"/paced-payload",prefs.TestUrl,262144,262144,5000),null,ct);
        Expect(sample.Used==262144&&a.PayloadRequests==1&&b.PayloadRequests+other.PayloadRequests+target.PayloadRequests==0&&
            owner==client.Runtime.ProcessId&&client.Catalog.Nodes["Main"].Now==two,"qualified isolated transfer");
        int earlier=a.HeadRequests;
        var batch=await client.TestNodes([one,two,name],ct);
        Expect(batch.Responses==3&&a.HeadRequests>earlier&&b.HeadRequests>0&&other.HeadRequests>0&&target.HeadRequests==0&&
            owner==client.Runtime.ProcessId,"three same-name latency paths in one independent official batch");
        await client.Star(one);await client.Choose("Main",one,ct);
        Expect(await RouteRequest(prefs.Port,target,"namedA")&&a.Seen.TryDequeue(out var hit2)&&hit2=="namedA",
            "qualified first source selection");
        await client.Choose("Main",name,ct);
        Expect(await RouteRequest(prefs.Port,target,"namedStatic")&&other.Seen.TryDequeue(out var hit3)&&hit3=="namedStatic",
            "same-name static selection");
        await client.Choose("Main",two,ct);await client.Restart(ct);
        Expect(await RouteRequest(prefs.Port,target,"againB")&&b.Seen.TryDequeue(out var hit4)&&hit4=="againB"&&
            a.Seen.IsEmpty&&other.Seen.IsEmpty&&target.Seen.IsEmpty&&client.Active!.Stars.Contains(one)&&client.Active.Body==p.Body,
            "restored source identity, star and source text");
        await client.Disconnect();
        return new{owner,ids=new[]{"namedB","namedA","namedStatic","againB"},measured.Responses,batch=batch.Responses,
            sample.Used,unexpected=target.Seen.Count};
    }

    static async Task<object> OfficialBudget(Vault vault,EnginePackage package,CancellationToken ct)
    {
        using var a=new LocalServer();using var b=new LocalServer();using var target=new LocalServer();
        var prefs=OfficialPreferences(target);
        var p=OfficialStatic(a,b);
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        await using var client=new Client(vault,new FakeInternet());
        await client.Initialize();await client.UseEngine(package,false,ct);await client.Connect(ct);
        int owner=client.Runtime!.ProcessId;
        var atStart=await client.Runtime.Stats(false,ct);
        long limit=512*1024;
        var plan=new BenchmarkPlan(["A"],target.Url+"/paced-payload",prefs.TestUrl,limit,limit,5000);
        long last=0;
        var report=await client.Benchmark(p.Id,plan,x=>
        {
            if(x.Used<last||x.Used+x.Reserved>limit||x.Reserved<0)throw new Exception("FAILED budget ordering");
            last=x.Used;
        },ct);
        var row=report.Rows.Single();
        Expect(row.Status=="ok"&&row.Idle.Valid==3&&row.Loaded.Valid==3&&row.Idle.Attempts==3&&row.Loaded.Attempts==3&&
            row.Delta.HasValue&&row.Bytes==limit&&report.Used==limit&&last==limit&&a.LastRange=="bytes=0-524287",
            "three idle and loaded samples, body-only budget");
        var prior=a.PayloadRequests;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending=client.Benchmark(p.Id,plan,null,stop.Token);
        for(int i=0;i<200&&a.PayloadRequests==prior;i++)await Task.Delay(20,ct);
        stop.Cancel();
        try{await pending;throw new Exception("FAILED measurement survived cancellation");}
        catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        Expect(!client.Testing&&client.Runtime.ProcessId==owner&&a.PayloadRequests==prior+1&&b.PayloadRequests+target.PayloadRequests==0,
            "no surviving test or wrong destination");
        var after=await client.Runtime.Stats(false,ct);
        Expect(atStart.Down==after.Down&&atStart.Up==after.Up,"probe bytes excluded");
        Expect(await RouteRequest(prefs.Port,target,"after-probe")&&b.Seen.TryDequeue(out var hit)&&hit=="after-probe"&&
            a.Seen.IsEmpty&&target.Seen.IsEmpty,"live path B after independent probe A");
        await client.Disconnect();
        return new{owner,row.Bytes,row.Elapsed,idle=row.Idle.Attempts,loaded=row.Loaded.Attempts,wrong=b.PayloadRequests+target.PayloadRequests};
    }

    static async Task<object> OfficialUsage(Vault vault,EnginePackage package,CancellationToken ct)
    {
        using var a=new LocalServer();using var b=new LocalServer();using var target=new LocalServer();
        var prefs=OfficialPreferences(target);
        var p=OfficialStatic(a,b);
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        await using var client=new Client(vault,new FakeInternet());
        await client.Initialize();await client.UseEngine(package,false,ct);await client.Connect(ct);
        await client.ConfigureUsage(0,true,ct);
        var pending=RouteRequest(prefs.Port,target,"flow","/hold");
        try
        {
            for(int i=0;i<100&&!b.Seen.Contains("flow/hold");i++)await Task.Delay(20,ct);
            var observed=await client.Runtime!.Stats(true,ct);
            Expect(observed.Flows.Any(x=>x.Chain.Contains('B'))&&observed.Usage?.Values.Any(v=>v.Node=="B"&&v.Up>0)==true,
                "live native chain and incremental attribution");
            await client.Poll(true);
            await client.ConfigureUsage(0,true,ct);
        }
        finally{b.Hold.TrySetResult(true);}
        Expect(await pending,"long flow delivered");
        for(int i=0;i<4;i++)
            Expect(await RouteRequest(prefs.Port,target,"short"+i,"/chunk/8192"),"short flow "+i);
        await client.Poll(true);
        var counts=client.Usage.Read(DateTimeOffset.Now,false);
        await client.Poll(false);
        var again=client.Usage.Read(DateTimeOffset.Now,false);
        Expect(counts.Total==again.Total&&counts.Total.Down>=4*8192&&counts.Total.Sum==counts.Nodes.Values.Sum(v=>v.Sum)&&
            counts.Total.Sum==counts.Apps.Values.Sum(v=>v.Sum)&&counts.Nodes.ContainsKey(UsageLedger.Unknown),
            "short-flow residual, no duplicate watermarks, both dimensions reconcile");
        await client.Disconnect();
        return new{flows=b.Seen.Count,observed=counts.Total.Sum,unknown=counts.Nodes[UsageLedger.Unknown].Sum};
    }

    static Profile OfficialRemote(LocalServer feed,int interval=86400)=>Single($$"""
        proxy-providers:
          Lab: {type: http, proxy: DIRECT, url: '{{feed.Url}}/subscription', interval: {{interval}}}
        proxy-groups:
          - {name: Main, type: select, proxies: [DIRECT], use: [Lab], filter: '^(A|B)$'}
        rules: ['MATCH,Main']
        """) with {Selection=new(){{"GLOBAL","Main"},{"Main",Node.SourceKey("Lab","B")}}};

    static async Task<object> OfficialRefresh(Vault vault,EnginePackage package,CancellationToken ct)
    {
        using var a=new LocalServer();using var b=new LocalServer();using var target=new LocalServer();
        using var feed=new LocalServer{Body=RouteFeed(a,b,"AB")};
        var prefs=OfficialPreferences(target);
        var p=OfficialRemote(feed);
        OfficialSeed(vault,prefs,p,package);
        await using var client=new Client(vault,new FakeInternet());
        await client.Initialize();
        await client.CacheRules(client.Active!,ct);
        Expect(feed.SubscriptionRequests==1,"one authorized capture");
        feed.Unavailable=true;
        await client.UseEngine(package,false,ct);await client.Connect(ct);
        Expect(await RouteRequest(prefs.Port,target,"first")&&b.Seen.Contains("first"),"frozen HTTP selection");
        await client.Restart(ct);
        var measured=await client.TestNodes([Node.SourceKey("Lab","A")],ct);
        Expect(feed.SubscriptionRequests==1&&measured.Responses==1,"no provider request across switch, restart or measurement");
        int original=client.Runtime!.ProcessId;
        await Reject(()=>client.RefreshProvider("Lab",false,ct),"failed fetch preserves working snapshot");
        Expect(original==client.Runtime.ProcessId&&await RouteRequest(prefs.Port,target,"retained")&&b.Seen.Contains("retained"),
            "failed feed refresh preserves PID and path");
        feed.Unavailable=false;feed.FeedPause=200;
        feed.Body=RouteFeed(a,b,"A");
        var update=client.RefreshProvider("Lab",false,ct);
        int during=0;
        while(!update.IsCompleted)
        {
            await RouteRequest(prefs.Port,target,"during"+during++);
            await Task.Delay(10,ct);
        }
        await update;
        Expect(client.Catalog.NeedsChoice(client.Active!)&&!await RouteRequest(prefs.Port,target,"gone")&&
            target.Seen.IsEmpty&&a.Seen.IsEmpty,"missing B blocks traffic, never DIRECT/A");
        feed.FeedPause=0;feed.Body=RouteFeed(a,b,"AB");
        await client.RefreshProvider("Lab",false,ct);
        Expect(await RouteRequest(prefs.Port,target,"back")&&b.Seen.Contains("back"),"matching member recovered");
        feed.Body=RouteFeed(a,a,"AB");
        await client.RefreshProvider("Lab",false,ct);
        Expect(client.Catalog.NeedsChoice(client.Active!)&&!await RouteRequest(prefs.Port,target,"changed")&&
            target.Seen.IsEmpty&&a.Seen.IsEmpty,"same name after endpoint change requires reselect");
        await client.Choose("Main",Node.SourceKey("Lab","B"),ct);
        Expect(await RouteRequest(prefs.Port,target,"grant")&&a.Seen.TryDequeue(out var hit)&&hit=="grant",
            "explicitly confirmed replacement becomes active");
        await client.Choose("Main","DIRECT",ct);
        Expect(await RouteRequest(prefs.Port,target,"allowed")&&target.Seen.TryDequeue(out var direct)&&direct=="allowed"&&
            target.Seen.IsEmpty&&a.Seen.IsEmpty,"explicit DIRECT retained");
        await client.Disconnect();
        return new{during,receivedB=b.Seen.ToArray(),explicitDirect=1,wrong=target.Seen.Count+a.Seen.Count,requests=feed.SubscriptionRequests};
    }

    static async Task<object> OfficialFirst(Vault vault,EnginePackage package,CancellationToken ct)
    {
        using var a=new LocalServer();using var b=new LocalServer();using var target=new LocalServer();
        using var feed=new LocalServer{Body=RouteFeed(a,b,"AB")};
        var prefs=OfficialPreferences(target);
        var p=OfficialRemote(feed);
        OfficialSeed(vault,prefs,p,package);
        await using var client=new Client(vault,new FakeInternet());
        await client.Initialize();await client.CacheRules(client.Active!,ct);
        feed.Unavailable=true;
        await client.UseEngine(package,false,ct);
        var times=new List<long>();var ids=new List<string>();var pids=new List<int>();
        int releasedLater=0;
        long maxReleaseMs=0;
        var watch=Stopwatch.StartNew();
        for(int i=0;i<500;i++)
        {
            var started=watch.ElapsedMilliseconds;
            await client.Connect(ct);
            times.Add(watch.ElapsedMilliseconds-started);
            string id=(i*30+25).ToString("D6");
            if(client.Runtime is not CoreSession live||!WindowsIntegration.OwnsPort(live.ListenerPort,live.ProcessId)||
                live.Package!=package||!await RouteRequest(prefs.Port,target,id,"/chunk/4096")||
                !b.Seen.TryDequeue(out var hit)||hit!=id+"/chunk/4096"||!a.Seen.IsEmpty||!target.Seen.IsEmpty)
                throw new Exception("FAILED unexpected first packet "+id);
            ids.Add(hit);pids.Add(live.ProcessId);
            int api=live.ControllerPort;
            using var process=Process.GetProcessById(live.ProcessId);
            if(!WindowsIntegration.OwnsPort(api,live.ProcessId))throw new Exception("FAILED controller identity "+id);
            await client.Disconnect();
            if(WindowsIntegration.OwnsMixedPort(prefs.Port,process.Id))throw new Exception("FAILED lingering worker listener "+id);
            if(!process.HasExited)throw new Exception("FAILED worker survived disconnect "+id);
            if(Directory.EnumerateDirectories(new EngineStore(vault).Root,"session-*").Any())
                throw new Exception("FAILED worker directory survived disconnect "+id);
            // Windows may finish the asynchronous release of a terminated
            // child's sockets just after signalling process exit. Measure both
            // TCP and UDP on the public and the private controller ports.
            var release=Stopwatch.StartNew();
            for(int retry=0;!WindowsIntegration.PortAvailable(prefs.Port)||!WindowsIntegration.PortAvailable(api);retry++)
            {
                if(retry==0)releasedLater++;
                if(release.ElapsedMilliseconds>=1000)throw new Exception("FAILED socket release "+id);
                await Task.Delay(15,ct);
            }
            maxReleaseMs=Math.Max(maxReleaseMs,release.ElapsedMilliseconds);
            if(i%50==49)Console.WriteLine($"{package.Release.Tag} {i+1}/500 first packets on B");
        }
        Expect(ids.Distinct().Count()==500&&feed.SubscriptionRequests==1&&b.Seen.IsEmpty&&a.Seen.IsEmpty&&target.Seen.IsEmpty,
            "all five hundred numbered cold starts on original B");
        times.Sort();
        return new{first=ids.Count,pids,ids,wrongA=a.Seen.Count,unexpected=target.Seen.Count,leaked=0,
            subscriptions=feed.SubscriptionRequests,releasedLater,maxReleaseMs,median=times[249],p95=times[474],wall=watch.ElapsedMilliseconds};
    }
}
