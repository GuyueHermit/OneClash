using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task LatestEngines(Vault vault)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(12));
        var ct=timeout.Token;
        var store=new EngineStore(vault);
        using var answer=new LocalServer();using var direct=new LocalServer();
        var profile=Single($$"""
            proxies:
              - {name: Check, type: http, server: 127.0.0.1, port: {{answer.Port}}}
            rules: ['MATCH,Check']
            """);
        var prefs=new Preferences{Transport=Transport.Local,Port=WindowsIntegration.FreePort(),FixedPort=true};
        List<string> failures=[];
        foreach(var id in EngineRelease.Sources.Keys)
        {
            try
            {
                var candidate=await EngineStore.Latest(id,ct);
                var package=await store.Download(candidate,null,ct);
                await using var session=await ManagedSession.Start(store,package,profile,prefs,ct);
                Expect(await RouteRequest(prefs.Port,direct,id)&&answer.Seen.TryDequeue(out var received)&&
                    received==id&&direct.Seen.IsEmpty&&await session.Healthy(prefs.Port,ct),
                    $"{id} {candidate.Tag} {candidate.Sha256} {package.Digest}");
            }
            catch(Exception e)when(!ct.IsCancellationRequested)
            {failures.Add(id+" "+e.GetType().Name);Console.WriteLine("FAIL "+failures[^1]);}
        }
        if(failures.Count>0)throw new Exception("Could not verify "+string.Join(", ",failures));
    }
    static async Task Upstream(Vault vault)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var release=await EngineStore.Latest("mihomo",timeout.Token);
        Console.WriteLine($"{release.Tag} / {release.Size} / {release.Sha256}");
        Expect(release.Size>0&&release.Sha256.Length==64,"stable upstream has independently verifiable metadata");
        var store=new EngineStore(vault);
        var pkg=await store.Download(release,null,timeout.Token);
        var yaml="""
            proxies:
              - {name: Local, type: http, server: 127.0.0.1, port: 1080}
            proxy-groups:
              - {name: Selector, type: select, proxies: [Local,DIRECT]}
            rules:
              - GEOSITE,cn,DIRECT
              - GEOIP,CN,DIRECT,no-resolve
              - MATCH,Selector
            """;
        await using var worker=await EngineWorker.Prepare(store,pkg,Single(yaml),new Preferences{Transport=Transport.Local},timeout.Token);
        await worker.Start(timeout.Token);
        Expect(worker.Plan.Catalog.Rules.Count==3&&worker.Owns(),"actual upstream binary loads offline GeoSite and GeoIP and owns its listener");
    }
}
