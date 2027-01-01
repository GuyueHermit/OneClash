using OneClash.Engine;
using System.IO;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task<object> OfficialPool(Vault vault,EnginePackage package,CancellationToken ct)
    {
        using var a=new LocalServer();using var b=new LocalServer();
        using var target=new LocalServer();using var main=new LocalServer();
        var p=Single($$"""
            proxies:
              - {name: One, type: http, server: 127.0.0.1, port: {{a.Port}}}
              - {name: Two, type: http, server: 127.0.0.1, port: {{b.Port}}}
              - {name: Three, type: http, server: 127.0.0.1, port: {{main.Port}}}
            proxy-groups: [{name: Main, type: select, proxies: [One, Two, Three]}]
            rules: ['MATCH,Main']
            """) with{Selection=new(){{"GLOBAL","Main"},{"Main","Three"}}};
        var prefs=OfficialPreferences(target);
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        await using var client=new Client(vault,new FakeInternet());
        await client.Initialize();await client.UseEngine(package,false,ct);await client.Connect(ct);
        var owner=client.Runtime!.ProcessId;
        var both=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int arrivals=0;
        async Task Concurrent(string line)
        {
            if(!line.Contains("/paced-payload"))return;
            if(Interlocked.Increment(ref arrivals)==2)both.TrySetResult();
            await both.Task.WaitAsync(TimeSpan.FromSeconds(6),ct);
        }
        a.BeforeReply=b.BeforeReply=Concurrent;
        var plan=new BenchmarkPlan(["One","Two","Three"],target.Url+"/paced-payload",prefs.TestUrl,262144,393216,5000,true);
        long previous=0;
        var pooled=await client.Benchmark(p.Id,plan,x=>
        {
            if(x.Used<previous||x.Used+x.Reserved>plan.Budget||x.Reserved<0)throw new Exception("FAILED concurrent allowance");
            previous=x.Used;
        },ct);
        Expect(arrivals==2&&pooled.Rows.Count==2&&pooled.Skipped==1&&pooled.Used==393216&&
            pooled.Rows[0].Bytes==262144&&pooled.Rows[1].Bytes==131072&&pooled.Rows.All(r=>r.Attempts==0)&&
            a.LastRange=="bytes=0-262143"&&b.LastRange=="bytes=0-131071"&&main.Requests==0&&target.Requests==0,
            "two concurrent ignored ranges spend reservations only once");
        a.BeforeReply=b.BeforeReply=null;
        var shortPlan=plan with{Names=["One","Two"],Address=target.Url+"/chunk/4096",Budget=135168,Cap=131072};
        var refund=await client.Benchmark(p.Id,shortPlan,null,ct);
        Expect(refund.Rows.Count==2&&refund.Skipped==0&&refund.Used==8192&&
            refund.Rows.All(r=>r.Status=="short"&&r.Mbps==null&&r.MiBs==null),"unused budget refunded, no short-sample speed");
        var timeout=await client.Benchmark(p.Id,plan with{Names=["One"],Target=target.Url+"/slow",
            Timeout=200,DownloadOnly=false},null,ct);
        var timed=timeout.Rows.Single();
        Expect(timed.Idle.Timeouts==3&&timed.Loaded.Timeouts>0&&timed.Delta==null&&timed.Status=="ok",
            "independent response timeout and body limit");
        var jitter=EngineProbe.Summarize([8,11,-1,30,35,-2,2,0,6,106]);
        Expect(jitter.Valid==7&&jitter.Median==11&&jitter.Jitter==5&&jitter.Timeouts==1&&
            jitter.Interrupted==1&&jitter.Failed==1,"jitter breaks at each interrupted, failed and timed-out HEAD");
        foreach(var (path,expected) in new[]{("/redirect-page","HTTP 302"),("/partial","range"),("/generic","html")})
        {
            var res=await client.Benchmark(p.Id,plan with{Names=["One"],Address=target.Url+path},null,ct);
            Expect(res.Rows.Single().Status==expected&&res.Used==0,"invalid endpoint "+expected);
        }
        Expect(main.Requests==0&&target.Requests==0&&client.Runtime.ProcessId==owner,"independent rows left business proxy idle");
        await client.Disconnect();
        return new{arrivals,pooled.Used,pooled.Skipped,refund=refund.Used,timed.Timeouts,jitter.Jitter};
    }

    static async Task<object> OfficialJoin(Vault vault,EnginePackage package,CancellationToken ct)
    {
        using var a=new LocalServer();using var b=new LocalServer();using var target=new LocalServer();
        var prefs=OfficialPreferences(target) with{IdentifyProcesses=true};
        var p=Single($$"""
            proxy-providers:
              First: {type: inline, payload: [{name: HK, type: http, server: 127.0.0.1, port: {{a.Port}}}]}
              Second: {type: inline, payload: [{name: HK, type: http, server: 127.0.0.1, port: {{b.Port}}}]}
            proxy-groups: [{name: Main, type: select, use: [First, Second]}]
            rules: ['MATCH,Main']
            """) with{Selection=new(){{"GLOBAL","Main"},{"Main",Node.SourceKey("First","HK")}}};
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        await using var client=new Client(vault,new FakeInternet());
        await client.Initialize();await client.UseEngine(package,false,ct);await client.Connect(ct);
        await client.ConfigureUsage(0,true,ct);
        string? earlier=null;
        int apps=0;
        foreach(var (label,endpoint) in new[]{("First",a),("Second",b)})
        {
            if(earlier!=null)
            {
                await client.Choose("Main",Node.SourceKey(label,"HK"),ct);
                await Reject(()=>client.Runtime!.Drop(earlier,ct),"stale connection identity rejected after worker replacement");
            }
            var pending=RouteRequest(prefs.Port,target,label,"/hold");
            try
            {
                for(int i=0;i<100&&!endpoint.Seen.Contains(label+"/hold");i++)await Task.Delay(20,ct);
                var sample=await client.Runtime!.Stats(true,ct);
                var flow=sample.Flows.Single();
                var caller=Path.GetFileName(Environment.ProcessPath!);
                Expect(flow.Chain.Contains(Node.SourceKey(label,"HK"))&&sample.Usage?.Values
                    .Any(v=>v.Provider==label&&v.Node=="HK"&&v.Up>0)==true,
                    "providerChains identifies the exact source "+label);
                Expect(flow.Application.Length==0||flow.Application.Equals(caller,StringComparison.OrdinalIgnoreCase),
                    "application is the true caller or unknown");
                if(flow.Application.Length!=0)apps++;
                earlier=flow.Id;
                await client.Poll(true);
            }
            finally{endpoint.Hold.TrySetResult(true);}
            Expect(await pending,"identified flow finished "+label);
        }
        await client.Poll(false);
        var totals=client.Usage.Read(DateTimeOffset.Now,false);
        Expect(totals.Total.Down==client.Traffic.Down&&totals.Total.Up==client.Traffic.Up&&
            totals.Nodes.Keys.Any(n=>n.Contains("First"))&&totals.Nodes.Keys.Any(n=>n.Contains("Second"))&&
            target.Seen.IsEmpty,"counter sums include two process epochs and distinct origins");
        await client.Disconnect();
        var meter=new NativeMeter();
        MeterFrame Frame(long bytes,long first,long second)=>new(bytes,bytes,0,
            [new("x",10,"HK","First","app.exe",first,first),new("y",20,"HK","Second","",second,second)],[]);
        var start=meter.Sample(1,10,Frame(90,20,50));
        var next=meter.Sample(1,11,Frame(110,28,58));
        var unordered=meter.Sample(1,9,Frame(1000,999,999));
        var reset=meter.Sample(1,12,Frame(0,0,0));
        var resumed=meter.Sample(1,13,Frame(120,30,64));
        var epoch=meter.Sample(2,1,Frame(15,2,3));
        Expect(start.Down==90&&next.Down==110&&unordered.Down==110&&reset.Down==110&&resumed.Down==120&&epoch.Down==135&&
            epoch.Usage!.Values.Sum(v=>v.Down)==135&&epoch.Usage.Values.Sum(v=>v.Up)==135&&
            epoch.Usage.Values.Where(v=>v.Node=="").Sum(v=>v.Down)==36,
            "out of order, rollback and restart watermarks reconcile per direction");
        return new{callers=apps,total=totals.Total.Sum,synthetic=epoch.Down,unknown=36};
    }

    static async Task<object> OfficialMidnight(Vault vault,EnginePackage package,CancellationToken ct)
    {
        using var a=new LocalServer();using var b=new LocalServer();using var target=new LocalServer();
        var prefs=OfficialPreferences(target);
        var p=OfficialStatic(a,b);
        OfficialSeed(vault,prefs,p,package);
        await using var client=new Client(vault,new FakeInternet());
        await client.Initialize();await client.Connect(ct);
        await client.ConfigureUsage(0,true,ct);
        var ledgerVault=new Vault(Path.Combine(vault.Root,"clock"));
        var ledger=new UsageLedger(ledgerVault.Root);
        var july=new DateTimeOffset(2026,7,31,23,59,58,TimeSpan.Zero);
        var august=july.AddSeconds(3);
        var live=client.Runtime!;
        var pending=RouteRequest(prefs.Port,target,"long","/hold");
        Traffic early,late;
        const int count=64,payload=16384;
        try
        {
            for(int i=0;i<100&&!b.Seen.Contains("long/hold");i++)await Task.Delay(20,ct);
            var first=await live.Stats(true,ct);
            Expect(first.Count==1&&first.Flows.Single().Chain.Contains("B"),"one observed live stream");
            ledger.Observe(live,p.Id,first,july);
            async Task Send(int from)
            {
                for(int offset=from;offset<from+count/2;offset+=8)
                {
                    var rows=await Task.WhenAll(Enumerable.Range(offset,8).Select(i=>
                        RouteRequest(prefs.Port,target,"short-"+i,"/chunk/"+payload)));
                    if(rows.Any(x=>!x))throw new Exception("FAILED mixed response body");
                }
            }
            await Send(0);
            early=await live.Stats(true,ct);
            ledger.Observe(live,p.Id,early,july);
            await client.ConfigureUsage(0,true,ct);
            await client.Poll(false);
            Expect(client.Usage.Read(DateTimeOffset.Now,false).Total.Sum==0,"live clear retained traffic watermarks");
            await Send(count/2);
            late=await live.Stats(true,ct);
            ledger.Observe(live,p.Id,late,august);
            ledger.Observe(live,p.Id,early,august);
            ledger.Observe(live,p.Id,late,august);
            var left=ledger.Read(july,true);var right=ledger.Read(august,false);
            Expect(left.Total==new UsageBytes(early.Down,early.Up)&&right.Total==new UsageBytes(late.Down-early.Down,late.Up-early.Up)&&
                left.Total.Sum==left.Nodes.Values.Sum(x=>x.Sum)&&right.Total.Sum==right.Apps.Values.Sum(x=>x.Sum),
                "month boundary and repeated earlier sample reconcile");
            await client.Poll(false);
            var current=client.Usage.Read(DateTimeOffset.Now,false);
            Expect(current.Total==right.Total&&current.Nodes[UsageLedger.Unknown].Down>=count/2*payload&&
                current.Nodes[UsageLedger.Unknown].Down<count/2*(payload+1024),
                "only second-half completed flows are unknown after clearing");
            await live.Drop(late.Flows.Single().Id,ct);
            Expect(!await pending.WaitAsync(TimeSpan.FromSeconds(3),ct),"active flow closed by current native ID");
        }
        finally{b.Hold.TrySetResult(true);}
        await client.Disconnect();
        await ledger.Flush(true);
        var reloaded=new UsageLedger(ledgerVault.Root);
        Expect(reloaded.Read(july,true).Total.Down+reloaded.Read(august,true).Total.Down==late.Down&&
            late.Down>=count*payload&&late.Down<count*(payload+1024)&&b.Seen.Count==count+1&&a.Seen.IsEmpty&&target.Seen.IsEmpty,
            "persisted receiver totals respect the observed byte bounds");
        return new{held=1,shortFlows=count,body=count*payload,observed=late.Down,cleared=early.Down,
            afterClear=late.Down-early.Down,wrong=a.Seen.Count+target.Seen.Count};
    }
}
