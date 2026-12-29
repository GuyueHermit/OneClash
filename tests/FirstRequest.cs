using System.Diagnostics;
using System.IO;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    // Use the step-25 IDs and payload of --soak, without the intervening 29
    // seconds. Send each request as soon as Connect reports success.
    static async Task FirstAfterStart(Vault root)
    {
        using var a=new LocalServer();
        using var b=new LocalServer();
        using var direct=new LocalServer();
        using var feed=new LocalServer{Body=RouteFeed(a,b,"AB")};
        var vault=new Vault(Path.Combine(root.Root,"connect-boundary"));
        var prefs=new Preferences{Transport=Transport.Local,Mode=Routing.Global,Port=WindowsIntegration.FreePort(),IdentifyProcesses=false};
        var p=Single($$"""
            proxy-providers:
              Lab: {type: http, proxy: DIRECT, url: '{{feed.Url}}/subscription', interval: 86400}
            proxy-groups:
              - {name: Main, type: select, proxies: [DIRECT], use: [Lab], filter: '^(A|B)$'}
            rules: ['MATCH,Main']
            """) with {Selection=new(){{"GLOBAL","Main"},{"Main","B"}}};
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        await using var app=new Client(vault,new FakeInternet());
        await app.Initialize();
        int errors=0,verify=0,delivered=0,stuck=0;
        var run=Stopwatch.StartNew();
        for(int i=0;i<500;i++)
        {
            app.Log.Clear();
            await app.Connect();
            string id=(i*30+25).ToString("D6");
            string status="";
            bool ok=await RouteRequest(prefs.Port,direct,id,"/chunk/4096",s=>status=s);
            bool hit=b.Seen.TryDequeue(out var seen)&&seen==id+"/chunk/4096";
            if(!ok||!hit)
            {
                errors++;
                Console.WriteLine($"miss {DateTimeOffset.UtcNow:O} id={id} got={hit} {status} root={app.Catalog.Nodes["GLOBAL"].Now} main={app.Catalog.Nodes["Main"].Now}");
                if(await RouteRequest(prefs.Port,direct,id+"-verify","/chunk/4096")&&b.Seen.TryDequeue(out var v)&&v==id+"-verify/chunk/4096")verify++;
                await Task.Delay(150);
                foreach(var r in app.Log.Read().TakeLast(16))Console.WriteLine($"{r.Time:HH:mm:ss.fff} {r.Level} {r.Message}");
            }
            else delivered++;
            if(!a.Seen.IsEmpty||!direct.Seen.IsEmpty)throw new Exception("Unexpected route at "+id);
            await app.Poll(true);
            await app.Disconnect();
            if(!WindowsIntegration.PortAvailable(prefs.Port))stuck++;
            if(i%25==24)Console.WriteLine($"cycles={i+1} seconds={run.Elapsed.TotalSeconds:F2} B={delivered} miss={errors} verified={verify} A={a.Seen.Count} direct={direct.Seen.Count} stuck={stuck}");
            await Task.Delay(75);
        }
        Expect(delivered==500&&errors==0&&stuck==0&&b.Seen.IsEmpty&&a.Seen.IsEmpty&&direct.Seen.IsEmpty,"all first requests went through B");
    }
}
