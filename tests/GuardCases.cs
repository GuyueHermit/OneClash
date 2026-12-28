using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task StartupWindows(Vault root)
    {
        using var a=new LocalServer();
        using var b=new LocalServer();
        using var direct=new LocalServer();
        using var feed=new LocalServer{Body=RouteFeed(a,b,"AB")};
        using var missing=new LocalServer{Unavailable=true};
        var vault=new Vault(Path.Combine(root.Root,"first-fetch"));
        var prefs=new Preferences{Transport=Transport.Local,Mode=Routing.Global,Port=WindowsIntegration.FreePort()};
        var p=Single($$"""
            proxy-providers:
              Feed: {type: http, url: '{{feed.Url}}/subscription/hold'}
              Offline: {type: http, proxy: DIRECT, url: '{{missing.Url}}/subscription'}
            proxy-groups:
              - {name: GLOBAL, type: fallback, proxies: [DIRECT], use: [Feed, Offline], filter: '^(A|B)$', url: '{{direct.Url}}/delay', interval: 3600}
            rules: ['MATCH,DIRECT']
            """) with {Selection=new(){{"GLOBAL","⟦Feed⟧ B"}}};
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        await using var app=new Client(vault,new FakeInternet());
        await app.Initialize();
        var clock=Stopwatch.StartNew();
        var startup=app.Connect();
        await feed.Arrived.Task.WaitAsync(TimeSpan.FromSeconds(8));
        bool listening=false;
        try
        {
            for(int i=0;i<12;i++)
            {
                if(!WindowsIntegration.PortAvailable(prefs.Port))listening=true;
                await RouteRequest(prefs.Port,direct,"opening-"+i);
                await Task.Delay(35);
            }
        }
        finally {feed.Hold.TrySetResult(true);}
        await startup;
        await RouteRequest(prefs.Port,direct,"ready");
        Console.WriteLine($"startup listening={listening} elapsed={clock.ElapsedMilliseconds}ms failed={missing.SubscriptionRequests} A={a.Seen.Count} B={string.Join(',',b.Seen)} direct={string.Join(',',direct.Seen)}");
        Expect(missing.SubscriptionRequests>0&&b.Seen.Contains("ready")&&direct.Seen.IsEmpty&&a.Seen.IsEmpty,
            "slow first feed and partial failure do not open custom automatic GLOBAL on default DIRECT");
        await app.Disconnect();
        foreach(bool service in new[]{true,false})
        {
            bool rejected=false;
            try{Configuration.CheckLegacy(p,prefs,service);}catch(UserError){rejected=true;}
            Expect(rejected,"old "+(service?"TUN host":"engine")+" refuses unprotected dynamic groups");
        }
    }

    static async Task PipeWindows(Vault root)
    {
        // Only this random per-test pipe. No SCM, no real TUN interface or routes.
        using var identity=WindowsIdentity.GetCurrent();
        var sid=identity.User!;
        using var a=new LocalServer();
        using var b=new LocalServer();
        using var direct=new LocalServer();
        using var source=new LocalServer{Body=RouteFeed(a,b,"AB")};
        var vault=new Vault(Path.Combine(root.Root,"pipe-window"));
        var pkg=new CorePackage(vault);
        var prefs=new Preferences{Transport=Transport.Tun,Mode=Routing.Global,Port=WindowsIntegration.FreePort()};
        var p=Single($$"""
            proxy-providers:
              Feed: {type: http, proxy: DIRECT, url: '{{source.Url}}/subscription'}
            proxy-groups:
              - {name: Main, type: select, proxies: [DIRECT], use: [Feed], filter: '^(A|B)$'}
            rules: ['MATCH,Main']
            """) with {Selection=new(){{"GLOBAL","Main"},{"Main","⟦Feed⟧ B"}}};
        Task<CoreSession> Local(Journal log,Profile profile,Preferences config,CancellationToken token)
        {
            if(config.Transport!=Transport.Tun)throw new InvalidOperationException();
            return CoreSession.Start(pkg,vault,log,profile,config with{Transport=Transport.Local,AllowLan=false},false,token);
        }
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct=timeout.Token;
        for(int turn=0;turn<2;turn++)
        {
            string id="OneClash.PipeTest."+Guid.NewGuid().ToString("N");
            using var listener=TunBroker.Listen(id,sid);
            using var pipe=TunService.NewPipe(id);
            var pending=listener.WaitForConnectionAsync(ct);
            await pipe.ConnectAsync(3000,ct);
            await pending;
            var serving=TunBroker.Serve(listener,sid,Local,ct);
            await using(var engine=await TunSession.Start(pipe,new Journal(),p,prefs,ct))
            {
                if(turn==0)
                {
                    await RouteRequest(prefs.Port,direct,"pipe-before");
                    source.Body=RouteFeed(a,b,"A");
                    await engine.RefreshProvider("Feed",false,ct);
                }
                await RouteRequest(prefs.Port,direct,"lost-"+turn);
                Expect((await engine.Observe(ct)).NeedsChoice(p),"pipe reports missing pin on "+(turn==0?"update":"new service session"));
                if(turn==1)
                {
                    source.Body=RouteFeed(a,b,"AB");
                    await engine.RefreshProvider("Feed",false,ct);
                    await RouteRequest(prefs.Port,direct,"returned");
                }
            }
            await serving.WaitAsync(ct);
        }
        Console.WriteLine($"TUN pipe A={a.Seen.Count} B={string.Join(',',b.Seen)} direct={string.Join(',',direct.Seen)}");
        Expect(a.Seen.IsEmpty&&b.Seen.SequenceEqual(["pipe-before","returned"])&&direct.Seen.IsEmpty,
            "TUN service protocol across loss, disconnect and reconnection (local transport stub)");
    }
}
