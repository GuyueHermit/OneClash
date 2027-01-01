using System.Diagnostics;
using System.IO;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task CheckBenchmarks(Vault root)
    {
        await CheckMeasurementHistory(root);
        using var a=new LocalServer();
        using var b=new LocalServer();
        using var c=new LocalServer();
        await using var resolver=new LoopbackDns();
        var vault=new Vault(Path.Combine(root.Root,"benchmarks"));
        var prefs=new Preferences{Port=WindowsIntegration.FreePort(),Transport=Transport.Local,TestUrl=c.Url+"/delay"};
        var p=Single($$"""
            proxies:
              - {name: HK, type: http, server: 127.0.0.1, port: {{c.Port}}}
              - {name: ByDNS, type: http, server: probe-resolver.invalid, port: {{a.Port}}}
              - {name: First, type: http, server: 127.0.0.1, port: {{a.Port}}}
              - {name: Second, type: http, server: 127.0.0.1, port: {{b.Port}}}
              - {name: Exit, type: http, server: 127.0.0.1, port: 1, dialer-proxy: Relay}
            proxy-providers:
              One: {type: inline, payload: [{name: HK, type: http, server: 127.0.0.1, port: {{a.Port}}}]}
              Two: {type: inline, payload: [{name: HK, type: http, server: 127.0.0.1, port: {{b.Port}}}]}
            proxy-groups:
              - {name: Main, type: select, proxies: [HK], use: [One, Two]}
              - {name: Relay, type: select, proxies: [First, Second]}
            dns:
              enable: true
              nameserver: ['127.0.0.1:1']
              proxy-server-nameserver: ['127.0.0.1:1']
              proxy-server-nameserver-policy:
                "rule-set:onevpn-domestic": ['{{resolver.Address}}']
              nameserver-policy:
                "rule-set:onevpn-domestic": ['{{resolver.Address}}']
            rule-providers:
              onevpn-domestic:
                type: inline
                behavior: domain
                payload: [domestic.invalid, probe-resolver.invalid]
            rules: ['MATCH,Main']
            """);
        string one=Node.SourceKey("One","HK"),two=Node.SourceKey("Two","HK");
        p=p with{Selection=new(){{"Main",two},{"Relay","Second"}}};
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        await using var client=new Client(vault,new FakeInternet());
        await client.Initialize();
        await client.Connect();
        var live=(CoreSession)client.Runtime!;
        await RouteRequest(prefs.Port,c,"before");
        const int mb=1024*1024;
        var plan=new BenchmarkPlan([one,two,"HK"],c.Url+"/paced-payload",c.Url+"/delay",mb,mb*3/2,1000);
        await Reject(()=>live.Measure(plan,null,Ct),"the live controller is never a benchmark runner");
        foreach(var invalid in new[]{plan with{Budget=1},plan with{Cap=33L*mb},
            plan with{Names=[one,one]},plan with{Target=c.Url+"/delay#invalid"},plan with{Names=["Main"]}})
            await Reject(()=>client.Benchmark(p.Id,invalid,null),"invalid budget, selection or URL rejected before allocation");
        Expect(!client.Testing&&client.Runtime==live,"failed preflight leaves the real session and retry available");
        var updates=new List<BenchmarkProgress>();
        var report=await client.Benchmark(p.Id,plan,updates.Add);
        foreach(var row in report.Rows)
            Console.WriteLine($"{row.Name} · {row.Status} bytes={row.Bytes} time={row.Elapsed:0.0} ms Mbps={row.Mbps:0.00} idle={row.Idle} loaded={row.Loaded}");
        Expect(report.Rows.Count==2&&report.Skipped==1&&report.Used==mb*3/2&&updates.Count==3&&updates[^1].End&&
            updates.All(u=>u.Used+u.Reserved<=plan.Budget),"two lanes share a strict payload budget, no third allocation");
        Expect(client.LastAttempt is {Completed:2,Failed:0,NotRun:0} complete&&complete.RetryNames().SequenceEqual(["HK"]),
            "W03 the sole skipped live exit is retryable");
        Expect(report.Rows.All(row=>row is {Status:"ok",Idle:{Valid:3,Jitter:not null},Loaded:{Valid:3,Jitter:not null},
            Attempts:6,Timeouts:0,Mbps:>0,MiBs:>0}&&row.Delta==row.Loaded.Median-row.Idle.Median&&
            Math.Abs(row.Mbps.Value/row.MiBs.Value-8.388608)<1e-6&&Math.Abs(row.Mbps.Value-row.Bytes*8/(row.Elapsed*1000))<1e-6),
            "monotonic throughput, units, valid sample counts, jitter and matched medians");
        Expect(a.HeadRequests==6&&b.HeadRequests==6&&c.HeadRequests==0&&a.LastRange=="bytes=0-1048575"&&
            b.LastRange=="bytes=0-524287","all idle and loaded requests hit the intended provider, with bounded Range requests");
        var shortRun=await client.Benchmark(p.Id,plan with{Address=c.Url+"/chunk/4096",Target=c.Url+"/redirect-page",Budget=mb},null);
        Expect(shortRun.Rows.Count==3&&shortRun.Used==3*4096&&shortRun.Rows.All(row=>
            row is {Status:"short",Mbps:null,Delta:null,Idle:{Failed:3,Timeouts:0}}),
            "refund unused reservations, flag short bodies and reject response redirects without inventing packet loss");
        Expect(client.LastAttempt is {Completed:3,Failed:0,NotRun:0} shorts&&!shorts.RetryNames().Any(),
            "W03 short downloads count as completed without estimating a rate");
        var single=plan with{Names=[one],Target=c.Url+"/slow",Timeout=230};
        var fail=await client.Benchmark(p.Id,single with{Address=c.Url+"/redirect-page"},null);
        Expect(fail.Rows.Single() is {Status:"HTTP 302",Bytes:0,Timeouts:3,Idle:{Valid:0,Jitter:null}},
            "HTTP timeout is distinct from a redirected file and from no sample");
        int first=a.ProxyRequests,second=b.ProxyRequests;
        var via=await client.Benchmark(p.Id,plan with{Names=["Exit"],DownloadOnly=true},null);
        Expect(via.Used==mb&&a.ProxyRequests==first&&b.ProxyRequests>=second+2&&via.Rows.Single().Attempts==0,
            "independent probe preserves relay group pin, nested dialer and DNS rule-set");
        int lookups=resolver.Count;
        var fromDns=await client.Benchmark(p.Id,plan with{Names=["ByDNS"],Address=c.Url+"/chunk/65536",DownloadOnly=true},null);
        Console.WriteLine($"probe DNS queries={resolver.Count-lookups}, bytes={fromDns.Used} status={fromDns.Rows.Single().Status}");
        Expect(fromDns.Used==65536&&resolver.Count>lookups&&a.LastRequest!.Contains("/chunk/65536"),
            "the probe resolves its actual proxy through the DNS rule-set on loopback");
        var started=Stopwatch.StartNew();
        var pending=client.Benchmark(p.Id,single with{Address=c.Url+"/hold",DownloadOnly=true},null);
        while(a.LastRequest?.Contains("/hold")!=true&&!pending.IsCompleted&&started.Elapsed.TotalSeconds<12)await Task.Delay(20);
        Expect(a.LastRequest?.Contains("/hold")==true,"long response is in progress before cancellation");
        started.Restart();
        client.CancelTests();
        try { await pending;throw new Exception("cancel ignored"); }catch(OperationCanceledException){}
        Expect(started.ElapsedMilliseconds<2500&&!client.Testing,"cancel closes the isolated child and clears test state");
        Expect(client.LastAttempt is {Cancelled:true,Completed:0,Failed:0,NotRun:1} cancelled&&
            cancelled.RetryNames().SequenceEqual([one]),"W03 interrupted transfer is unreported and retryable");
        var again=await client.Benchmark(p.Id,plan with{Names=["HK"],Address=c.Url+"/chunk/2048",DownloadOnly=true},null);
        Expect(again.Used==2048&&c.LastRequest!.Contains("/chunk/2048"),"immediate retry uses the static homonym");
        await RouteRequest(prefs.Port,c,"after");
        var catalog=await live.Nodes(Ct);
        Expect(client.Runtime==live&&b.Seen.SequenceEqual(["before","after"])&&catalog.Nodes["Main"].Now==two&&
            catalog.Nodes[one].Delay==null&&client.Active!.Selection["Main"]==two,"live exit, pins and health history are untouched");
    }
}
