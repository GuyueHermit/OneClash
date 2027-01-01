using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task LateRules(Vault root)
    {
        using var a=new LocalServer();
        using var b=new LocalServer();
        using var direct=new LocalServer();
        using var feed=new LocalServer{Body=RouteFeed(a,b,"AB")};
        using var delayed=new LocalServer{Body="payload:\n  - 'late.invalid'\n",FeedPause=1600};
        var vault=new Vault(Path.Combine(root.Root,"late-rule-provider"));
        var prefs=new Preferences{Transport=Transport.Local,Mode=Routing.Global,Port=WindowsIntegration.FreePort(),IdentifyProcesses=false};
        var p=Single($$"""
            proxy-providers:
              Lab: {type: http, proxy: DIRECT, url: '{{feed.Url}}/subscription', interval: 86400}
            proxy-groups:
              - {name: Main, type: select, proxies: [DIRECT], use: [Lab], filter: '^(A|B)$'}
            rule-providers:
              Late: {type: http, behavior: domain, proxy: DIRECT, url: '{{delayed.Url}}/subscription', interval: 86400}
            rules: ['RULE-SET,Late,DIRECT','MATCH,Main']
            """) with {Selection=new(){{"GLOBAL","Main"},{"Main","B"}}};
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        await using var app=new Client(vault,new FakeInternet());
        await app.Initialize();
        var run=Stopwatch.StartNew();
        await app.Connect();
        long ready=run.ElapsedMilliseconds;
        string status="";
        bool ok=await RouteRequest(prefs.Port,direct,"first","/chunk/4096",s=>status=s);
        bool online=app.Connected;
        await Task.Delay(1700);
        bool next=await RouteRequest(prefs.Port,direct,"after","/chunk/4096");
        Console.WriteLine($"late rules ready={ready}ms online={online} responses={status} next={next} rule calls={delayed.SubscriptionRequests} A={string.Join(',',a.Seen)} B={string.Join(',',b.Seen)} direct={string.Join(',',direct.Seen)}");
        Expect(delayed.SubscriptionRequests==1&&online&&ok&&next&&b.Seen.SequenceEqual(["first/chunk/4096","after/chunk/4096"])&&a.Seen.IsEmpty&&direct.Seen.IsEmpty,
            "connected means the rule provider is loaded and the first request can use B");
    }

    static async Task LostAutomatic(Vault root)
    {
        foreach (var mode in new[]{Routing.Global,Routing.Rule})
        {
            using var a=new LocalServer();
            using var b=new LocalServer();
            using var direct=new LocalServer();
            var prefs=new Preferences{Transport=Transport.Local,Mode=mode,Port=WindowsIntegration.FreePort(),
                TestUrl=direct.Url+"/delay",Timeout=1000};
            var p=Single($$"""
                proxies:
                  - {name: A, type: http, server: 127.0.0.1, port: {{a.Port}}}
                  - {name: B, type: http, server: 127.0.0.1, port: {{b.Port}}}
                proxy-groups:
                  - {name: Auto, type: fallback, proxies: [A, DIRECT], url: '{{prefs.TestUrl}}', interval: 1, lazy: false, timeout: 1000}
                  - {name: GLOBAL, type: select, proxies: [B, Auto, A, DIRECT]}
                rules: ['MATCH,GLOBAL']
                """) with {Selection=new(){{"GLOBAL","B"}}};
            if(mode==Routing.Rule)
                p=p with{Body=p.Body.Replace("  - {name: GLOBAL","  - {name: Outer, type: select, proxies: [Auto, DIRECT]}\n  - {name: GLOBAL")
                    .Replace("B, Auto, A, DIRECT","B, Outer, A, DIRECT")};
            var vault=new Vault(Path.Combine(root.Root,"lost-auto-"+mode));
            vault.Save(new ClientState{Settings=prefs}.Put(p));
            await using var app=new Client(vault,new FakeInternet());
            await app.Initialize();await app.Connect();
            await RouteRequest(prefs.Port,direct,"before");
            string revised=p.Body.Replace("name: B,", "name: C,").Replace("[B, Auto, A, DIRECT]","[Auto, A, DIRECT]")
                .Replace("[B, Outer, A, DIRECT]","[Outer, A, DIRECT]");
            int accepted=0;
            foreach(bool service in new[]{false,true})
            {
                try{Configuration.CheckLegacy(p with{Body=revised},prefs,service);accepted++;}
                catch(UserError){}
            }
            await app.Edit(p.Id,x=>x with{Body=revised});
            await Task.Delay(300);
            await RouteRequest(prefs.Port,direct,"lost");
            a.FailHealth=true;
            var core=(CoreSession)app.Runtime!;
            int delay=await core.Test(app.Catalog.Nodes["A"],prefs,Ct);
            // Independent probes must not alter the working instance's
            // health. Wait for its own scheduled health check to fail.
            async Task<Catalog> Winner(string expected)
            {
                using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while(true)
                {
                    var observed=await app.Runtime!.Observe(limit.Token);
                    if(observed.Nodes["Auto"].Now==expected)return observed;
                    await Task.Delay(100,limit.Token);
                }
            }
            var catalog=await Winner("DIRECT");
            await RouteRequest(prefs.Port,direct,"auto-failed");
            a.FailHealth=false;
            int restored=await core.Test(app.Catalog.Nodes["A"],prefs,Ct);
            await Winner("A");
            await RouteRequest(prefs.Port,direct,"healthy");
            await app.Edit(p.Id,x=>x with{Body=p.Body});
            await RouteRequest(prefs.Port,direct,"back");
            Console.WriteLine($"stale to auto {mode} health={delay}/{restored} root={catalog.Nodes["GLOBAL"].Now} auto={catalog.Nodes["Auto"].Now} "+
              $"A={string.Join(',',a.Seen)} B={string.Join(',',b.Seen)} direct={string.Join(',',direct.Seen)}");
            Console.WriteLine($"old engines accepting stale {mode}={accepted}");
            Expect(delay==0&&restored>0&&catalog.Nodes["Auto"].Now=="DIRECT"&&catalog.Nodes["GLOBAL"].Now=="A"&&
                a.Seen.SequenceEqual(["lost","auto-failed","healthy"])&&b.Seen.SequenceEqual(["before","back"])&&direct.Seen.IsEmpty,
                "recovery of a missing "+mode+" exit cannot delegate to an automatic group that can switch to DIRECT");
            Expect(accepted==0,"legacy "+mode+" handoff cannot start with a stale global exit");
            await app.Choose("GLOBAL",mode==Routing.Global?"Auto":"Outer");
            await Task.Delay(300);
            a.FailHealth=true;
            await ((CoreSession)app.Runtime!).Test(app.Catalog.Nodes["A"],prefs,Ct);
            await Winner("DIRECT");
            await RouteRequest(prefs.Port,direct,"explicit-auto");
            Expect(direct.Seen.SequenceEqual(["explicit-auto"]),"an explicit fallback remains automatic in "+mode);
        }
    }

    static async Task UnknownGlobalFeed(Vault root)
    {
        using var a=new LocalServer();
        using var b=new LocalServer();
        using var direct=new LocalServer();
        using var feed=new LocalServer{Body=RouteFeed(a,b,"AB")};
        var prefs=new Preferences{Transport=Transport.Local,Mode=Routing.Rule,Port=WindowsIntegration.FreePort()};
        var p=Single($$"""
            proxy-providers:
              Feed: {type: http, proxy: DIRECT, url: '{{feed.Url}}/subscription', interval: 86400}
            proxy-groups:
              - {name: Main, type: select, use: [Feed], filter: '^B$'}
              - {name: GLOBAL, type: select, proxies: [Main, DIRECT]}
            rules: ['MATCH,GLOBAL']
            """) with {Selection=new(){{"GLOBAL","Gone"}}};
        var vault=new Vault(Path.Combine(root.Root,"unknown-global-feed"));
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        await using var app=new Client(vault,new FakeInternet());
        await app.Initialize();await app.Connect();
        await RouteRequest(prefs.Port,direct,"unknown");
        bool held=app.Catalog.NeedsChoice(app.Active!);
        feed.Body=RouteFeed(a,b,"A")+"  - {name: B, type: direct}\n";
        await app.RefreshProvider("Feed",false);
        await RouteRequest(prefs.Port,direct,"unknown-changed");
        feed.Body=RouteFeed(a,b,"AB");
        await app.RefreshProvider("Feed",false);
        await app.Choose("Main",Node.SourceKey("Feed","B"));
        await app.Choose("GLOBAL","Main");
        await RouteRequest(prefs.Port,direct,"chosen");
        Console.WriteLine($"lost feed held={held} A={string.Join(',',a.Seen)} B={string.Join(',',b.Seen)} direct={string.Join(',',direct.Seen)}");
        Expect(held&&a.Seen.IsEmpty&&b.Seen.SequenceEqual(["chosen"])&&direct.Seen.IsEmpty,
            "a missing legacy GLOBAL must not adopt the current member of a changing feed");
    }

    static async Task ReusedName(Vault root)
    {
        using var a=new LocalServer();
        using var b=new LocalServer();
        using var direct=new LocalServer();
        var vault=new Vault(Path.Combine(root.Root,"reused-name"));
        var prefs=new Preferences{Transport=Transport.Local,Mode=Routing.Rule,Port=WindowsIntegration.FreePort()};
        var p=Single($$"""
            proxies:
              - {name: A, type: http, server: 127.0.0.1, port: {{a.Port}}}
              - {name: B, type: http, server: 127.0.0.1, port: {{b.Port}}}
            proxy-groups:
              - {name: Main, type: select, proxies: [DIRECT, A, B]}
            rules: ['MATCH,Main']
            """);
        string group=$$"""
            proxies:
              - {name: A, type: http, server: 127.0.0.1, port: {{a.Port}}}
            proxy-groups:
              - {name: B, type: select, proxies: [DIRECT, A]}
              - {name: Main, type: select, proxies: [DIRECT, A, B]}
            rules: ['MATCH,Main']
            """;
        string feed=$$"""
            proxies:
              - {name: A, type: http, server: 127.0.0.1, port: {{a.Port}}}
            proxy-providers:
              Other: {type: inline, payload: [{name: B, type: http, server: 127.0.0.1, port: {{a.Port}}}]}
            proxy-groups:
              - {name: Main, type: select, proxies: [DIRECT, A], use: [Other]}
            rules: ['MATCH,Main']
            """;
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        await using var app=new Client(vault,new FakeInternet());
        await app.Initialize();await app.Connect();
        await app.Choose("Main","B");await app.Star("B");await app.Choose("GLOBAL","Main");
        await RouteRequest(prefs.Port,direct,"before");
        await app.Edit(p.Id,x=>x with {Body=group});
        await RouteRequest(prefs.Port,direct,"group");
        bool groupHeld=app.Catalog.NeedsChoice(app.Active!);
        await app.Disconnect();await app.Connect();
        await RouteRequest(prefs.Port,direct,"group-restart");
        await app.Edit(p.Id,x=>x with {Body=p.Body});
        await RouteRequest(prefs.Port,direct,"back");
        await app.Disconnect();
        await app.Edit(p.Id,x=>x with {Body=feed});
        await app.Connect();
        await RouteRequest(prefs.Port,direct,"other-source");
        bool feedHeld=app.Catalog.NeedsChoice(app.Active!);
        bool shared=app.Active!.Stars.Contains(Node.SourceKey("Other","B"));
        await app.Edit(p.Id,x=>x with {Body=p.Body});
        await RouteRequest(prefs.Port,direct,"again");
        bool refused=false;
        var frozen=app.Active!;
        try{await app.Edit(p.Id,x=>x with {Body="proxies: [{name: Main, type: direct}]\nrules: ['MATCH,Main']\n"});}
        catch(UserError){refused=true;}
        await RouteRequest(prefs.Port,direct,"selector");
        bool restored=app.Active!.Stars.Contains(app.Catalog.StoreKey("B"));
        Console.WriteLine($"static reuse A={string.Join(',',a.Seen)} B={string.Join(',',b.Seen)} direct={string.Join(',',direct.Seen)} held={groupHeld}/{feedHeld} shared={shared} restored={restored} refused={refused}");
        Expect(groupHeld&&feedHeld&&!shared&&restored&&a.Seen.IsEmpty&&b.Seen.Take(3).SequenceEqual(["before","back","again"])&&direct.Seen.IsEmpty,
            "a new group or feed cannot inherit a static proxy selection or favorite");
        Expect(refused&&app.Active!.Body==frozen.Body&&b.Seen.Last()=="selector",
            "replacing a pinned selector with a direct alias must leave the previous configuration online");
        await app.Choose("GLOBAL","B");
        await app.Customize(prefs with {Mode=Routing.Global});
        await app.Edit(p.Id,x=>x with {Body=group});
        await RouteRequest(prefs.Port,direct,"root-reuse");
        bool rootHeld=app.Catalog.NeedsChoice(app.Active!)&&app.Catalog.CurrentNode(Routing.Global)=="REJECT";
        await app.Edit(p.Id,x=>x with {Body=p.Body});
        await RouteRequest(prefs.Port,direct,"root-back");
        Expect(rootHeld&&b.Seen.Last()=="root-back"&&direct.Seen.IsEmpty&&a.Seen.IsEmpty,
            "GLOBAL cannot mistake a same-name nested selector for its previous static exit");
        await app.Choose("Main","DIRECT");await app.Choose("GLOBAL","Main");
        await app.Edit(p.Id,x=>x with {Body=feed});
        await RouteRequest(prefs.Port,direct,"authorized");
        await app.Choose("Main",Node.SourceKey("Other","B"));
        await RouteRequest(prefs.Port,direct,"selected-other");
        Expect(direct.Seen.SequenceEqual(["authorized"])&&a.Seen.SequenceEqual(["selected-other"]),
            "authorized DIRECT survives adding a provider and the replacement proxy is explicitly selectable");
    }

    static async Task RemovedStatic(Vault root)
    {
        using var a=new LocalServer();
        using var b=new LocalServer();
        using var direct=new LocalServer();
        var vault=new Vault(Path.Combine(root.Root,"static-window"));
        var prefs=new Preferences{Transport=Transport.Local,Mode=Routing.Rule,Port=WindowsIntegration.FreePort()};
        var p=Single($$"""
            proxies:
              - {name: A, type: http, server: 127.0.0.1, port: {{a.Port}}}
              - {name: B, type: http, server: 127.0.0.1, port: {{b.Port}}}
            proxy-groups:
              - {name: Main, type: select, proxies: [DIRECT, A, B]}
            rules: ['MATCH,Main']
            """) with {Selection=new(){{"Main","B"},{"GLOBAL","Main"}}};
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        await using var app=new Client(vault,new FakeInternet());
        await app.Initialize();await app.Connect();
        await RouteRequest(prefs.Port,direct,"before");
        await app.Edit(p.Id,x=>x with {Body=x.Body.Replace("[DIRECT, A, B]","[DIRECT, A]")});
        await RouteRequest(prefs.Port,direct,"rule");
        bool held=app.Catalog.NeedsChoice(app.Active!);
        await app.Customize(prefs with {Mode=Routing.Global});
        await RouteRequest(prefs.Port,direct,"global");
        await app.Edit(p.Id,x=>x with {Body=p.Body});
        await RouteRequest(prefs.Port,direct,"back");
        Console.WriteLine($"missing static A={string.Join(',',a.Seen)} B={string.Join(',',b.Seen)} direct={string.Join(',',direct.Seen)} held={held}");
        Expect(held&&a.Seen.IsEmpty&&b.Seen.SequenceEqual(["before","back"])&&direct.Seen.IsEmpty,
            "a static member removed from a manual group cannot fall through to DIRECT or an unrelated node");
        await app.Disconnect();
        foreach(bool service in new[]{true,false})
        {
            bool rejected=false;
            try{Configuration.CheckLegacy(p,prefs,service);}catch(UserError){rejected=true;}
            Expect(rejected,"old "+(service?"TUN host":"engine")+" refuses a startup that must restore a nondefault pin");
            Configuration.CheckLegacy(p with{Selection=new()},prefs,service);
        }
    }

    static async Task RuleToGlobal(Vault root)
    {
        using var b=new LocalServer();
        using var direct=new LocalServer();
        var vault=new Vault(Path.Combine(root.Root,"rule-to-global"));
        var prefs=new Preferences{Transport=Transport.Local,Mode=Routing.Rule,Port=WindowsIntegration.FreePort()};
        var p=Single($$"""
            proxies:
              - {name: B, type: http, server: 127.0.0.1, port: {{b.Port}}}
            proxy-groups:
              - {name: GLOBAL, type: select, proxies: [DIRECT, B]}
            rules: ['MATCH,GLOBAL']
            """) with {Selection=new(){{"GLOBAL","B"}}};
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        await using var app=new Client(vault,new FakeInternet());
        await app.Initialize();await app.Connect();
        await RouteRequest(prefs.Port,direct,"before");
        await app.Edit(p.Id,x=>x with {Body=x.Body.Replace("[DIRECT, B]","[DIRECT]")});
        await RouteRequest(prefs.Port,direct,"gone");
        bool held=app.Catalog.NeedsChoice(app.Active!);
        await app.Edit(p.Id,x=>x with {Body=p.Body});
        await RouteRequest(prefs.Port,direct,"back");
        await app.Choose("GLOBAL","DIRECT");
        await RouteRequest(prefs.Port,direct,"explicit");
        Console.WriteLine($"rule to GLOBAL B={string.Join(',',b.Seen)} direct={string.Join(',',direct.Seen)} held={held}");
        Expect(held&&b.Seen.SequenceEqual(["before","back"])&&direct.Seen.SequenceEqual(["explicit"]),
            "rule targeting custom GLOBAL blocks an absent pin when DIRECT is the only remaining member");
        await app.Disconnect();
    }

    static async Task RuleWindow(Vault root)
    {
        using var a=new LocalServer();
        using var b=new LocalServer();
        using var direct=new LocalServer();
        using var first=new LocalServer{Body=RouteFeed(a,b,"AB")};
        using var gate=new LocalServer();
        var vault=new Vault(Path.Combine(root.Root,"rule-window"));
        var prefs=new Preferences{Transport=Transport.Local,Mode=Routing.Rule,Port=WindowsIntegration.FreePort()};
        var p=Single($$"""
            proxy-providers:
              Feed: {type: http, proxy: DIRECT, url: '{{first.Url}}/subscription/hold'}
            proxy-groups:
              - {name: Main, type: select, proxies: [DIRECT], use: [Feed], filter: '^(A|B)$'}
            rules: ['MATCH,Main']
            """) with {Selection=new(){{"Main","⟦Feed⟧ B"}}};
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        await using var app=new Client(vault,new FakeInternet());
        await app.Initialize();
        async Task Window(LocalServer server,Task operation,string label)
        {
            try
            {
                await server.Arrived.Task.WaitAsync(TimeSpan.FromSeconds(10));
                for(int i=0;i<12;i++)
                {
                    await RouteRequest(prefs.Port,direct,label+i);
                    await Task.Delay(30);
                }
            }
            finally {server.Hold.TrySetResult(true);}
            for(int i=0;!operation.IsCompleted&&i<40;i++)
            {
                await RouteRequest(prefs.Port,direct,label+"-post"+i);
                await Task.Delay(12);
            }
            await operation;
        }
        await Window(first,app.Connect(),"opening");
        await RouteRequest(prefs.Port,direct,"ready");
        first.Body=RouteFeed(a,b,"A");
        first.BeforeReply=async line=>
        {
            if(!line.Contains("/subscription"))return;
            gate.Arrived.TrySetResult(true);
            await gate.Hold.Task.WaitAsync(TimeSpan.FromSeconds(20));
        };
        await Window(gate,app.RefreshProvider("Feed",false),"reload");
        await RouteRequest(prefs.Port,direct,"missing");
        bool held=app.Catalog.NeedsChoice(app.Active!);
        first.Body=RouteFeed(a,b,"AB");
        await app.RefreshProvider("Feed",false);
        await RouteRequest(prefs.Port,direct,"back");
        await app.Choose("Main","DIRECT");
        await RouteRequest(prefs.Port,direct,"explicit");
        Console.WriteLine($"rule start + reload A={string.Join(',',a.Seen)} B={string.Join(',',b.Seen)} direct={string.Join(',',direct.Seen)} held={held}");
        Expect(held&&a.Seen.IsEmpty&&b.Seen.Contains("ready")&&b.Seen.Contains("back")&&!b.Seen.Contains("missing")&&
            direct.Seen.SequenceEqual(["explicit"]),"rule mode waits for the right choice through a slow first fetch and reload");
        await app.Disconnect();
    }

    static async Task ReplacedType(Vault root)
    {
        using var a=new LocalServer();
        using var b=new LocalServer();
        using var direct=new LocalServer();
        using var feed=new LocalServer{Body=RouteFeed(a,b,"AB")};
        var vault=new Vault(Path.Combine(root.Root,"type-switch"));
        var prefs=new Preferences{Transport=Transport.Local,Mode=Routing.Global,Port=WindowsIntegration.FreePort()};
        var p=Single($$"""
            proxy-providers:
              Feed: {type: http, proxy: DIRECT, url: '{{feed.Url}}/subscription'}
            proxy-groups:
              - {name: Main, type: select, proxies: [DIRECT], use: [Feed], filter: '^(A|B)$'}
            rules: ['MATCH,DIRECT']
            """) with {Selection=new(){{"GLOBAL","Main"},{"Main","⟦Feed⟧ B"}}};
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        await using var app=new Client(vault,new FakeInternet());
        await app.Initialize();
        await app.Connect();
        await RouteRequest(prefs.Port,direct,"B");
        feed.Body=RouteFeed(a,b,"A")+"  - {name: B, type: direct}\n";
        await app.RefreshProvider("Feed",false);
        await RouteRequest(prefs.Port,direct,"hot");
        bool held=app.Catalog.NeedsChoice(app.Active!);
        await app.Restart();
        await RouteRequest(prefs.Port,direct,"restarted");
        bool after=app.Catalog.NeedsChoice(app.Active!);
        Console.WriteLine($"type change A={a.Seen.Count} B={string.Join(',',b.Seen)} direct={string.Join(',',direct.Seen)} held={held}/{after}");
        feed.Body=RouteFeed(a,b,"AB");
        await app.RefreshProvider("Feed",false);
        await RouteRequest(prefs.Port,direct,"back");
        await app.Choose("Main","DIRECT");
        await app.Restart();
        await RouteRequest(prefs.Port,direct,"direct");
        Expect(held&&after&&direct.Seen.SequenceEqual(["direct"])&&b.Seen.SequenceEqual(["B","back"])&&a.Seen.IsEmpty,
            "a proxy alias changing to type direct cannot reuse the previous grant after restart");
        feed.Body=RouteFeed(a,b,"A")+"  - {name: B, type: direct}\n";
        await app.RefreshProvider("Feed",false);
        await Reject(()=>app.Choose("Main","⟦Feed⟧ B"),"a named direct adapter needs separate consent");
        await app.Choose("Main","⟦Feed⟧ B",confirmAlias:true);
        await app.Restart();
        await RouteRequest(prefs.Port,direct,"confirmed");
        Expect(!app.Catalog.NeedsChoice(app.Active!)&&direct.Seen.SequenceEqual(["direct","confirmed"]),
            "explicit user consent for a direct alias survives restart");
        await app.Disconnect();
    }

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
        await Reject(()=>startup,"an incomplete initial snapshot cannot be committed");
        Expect(!listening&&!app.Connected&&WindowsIntegration.PortAvailable(prefs.Port)&&
            app.Active!.ProxySnapshot==null&&a.Seen.IsEmpty&&b.Seen.IsEmpty&&direct.Seen.IsEmpty,
            "an unavailable required source leaves the public gate closed");
        missing.Body=RouteFeed(a,b,"");
        missing.Unavailable=false;
        await app.Connect();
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
        var ledger=TunLedger.Isolated(root);
        var store=new EngineStore(vault);
        using var rules=new LocalServer{Binary=Convert.FromBase64String(RuleMirrors["onevpn-geosite-cn"])};
        var prefs=new Preferences{Transport=Transport.Tun,Mode=Routing.Global,Port=WindowsIntegration.FreePort()};
        var p=Single($$"""
            proxy-providers:
              Feed: {type: http, proxy: DIRECT, url: '{{source.Url}}/subscription'}
            proxy-groups:
              - {name: Main, type: select, proxies: [DIRECT], use: [Feed], filter: '^(A|B)$'}
            rule-providers:
              Domain: {type: http, format: mrs, behavior: domain, url: '{{rules.Url}}/subscription', proxy: DIRECT, interval: 86400}
            rules: ['RULE-SET,Domain,Main','MATCH,Main']
            """) with {Url=source.Url+"/never-send-subscription-token",Selection=new(){{"GLOBAL","Main"},{"Main","⟦Feed⟧ B"}}};
        p=await ExternalInputs.First(p,Ct);
        rules.Unavailable=true;
        var wire=TunnelInput.From(p,prefs,true).Bind(p);
        await Reject(()=>Task.Run(()=>(wire with{Body=p.Body+"\n# altered"}).AsProfile()),"W2 stale dependency version rejected");
        Task<CoreSession> Local(Journal log,Profile profile,Preferences config,CancellationToken token)
        {
            if(config.Transport!=Transport.Tun)throw new InvalidOperationException();
            if(profile.Url!=""||profile.SourceOrigin!=p.SourceOrigin||profile.Id!=p.Id||profile.RuleSnapshot==null||
                profile.ProxySnapshot==null)throw new InvalidDataException("snapshot or caller identity");
            return CoreSession.Start(store,MihomoLock.Factory,profile,config with{Transport=Transport.Local,AllowLan=false},token,log);
        }
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct=timeout.Token;
        // The stub confines the transport to local mode. A real TUN reload
        // cannot be applied to it. Use a fresh lease for every changed input,
        // and exercise a genuine PID transition via the in-session mode verb.
        for(int turn=0;turn<4;turn++)
        {
            if(turn is 1 or 3)
            {
                source.Body=RouteFeed(a,b,turn==1?"A":"AB");
                p=p with{ProxySnapshot=await ProviderSnapshot.Capture(p,"Feed",ct)};
            }
            string id="OneClash.PipeTest."+Guid.NewGuid().ToString("N");
            using var listener=TunBroker.Listen(id,sid);
            using var pipe=TunService.NewPipe(id);
            var pending=listener.WaitForConnectionAsync(ct);
            await pipe.ConnectAsync(3000,ct);
            await pending;
            var lease=new TunLease(ledger,(_,_,_,_,_)=>throw new InvalidOperationException(),
                (_,_,_,_)=>throw new InvalidOperationException());
            var serving=TunBroker.Serve(listener,sid,Local,ct,lease:lease);
            await using(var engine=await TunSession.Start(pipe,new Journal(),p,prefs,ct,readsAddressPolicy:true,v2:true))
            {
                if(turn==0)
                {
                    await RouteRequest(prefs.Port,direct,"pipe-before");
                    var previous=engine.Identity!;
                    await engine.ChangeMode(Routing.Rule,ct);
                    Expect(engine.VerifiedPackage==MihomoLock.Factory&&engine.Identity!.Generation==previous.Generation+1&&engine.ProcessId!=previous.Pid&&
                        engine.Catalog.Frozen,"W2 factory generation and owning PID advance after mode change");
                    await RouteRequest(prefs.Port,direct,"rule-mode");
                    p=engine.Catalog.BindSources(p);
                }
                else if(turn==3)await RouteRequest(prefs.Port,direct,"returned");
                else
                {
                    await RouteRequest(prefs.Port,direct,"lost-"+turn);
                    Expect((await engine.Observe(ct)).NeedsChoice(p),"pipe reports missing pin after "+(turn==1?"refresh":"reconnection"));
                }
            }
            await serving.WaitAsync(ct);
        }
        Expect(rules.Requests==1&&source.Requests==3,"W2 validated binary reaches both sessions without a privileged fetch");
        Console.WriteLine($"TUN pipe A={a.Seen.Count} B={string.Join(',',b.Seen)} direct={string.Join(',',direct.Seen)}");
        Expect(a.Seen.IsEmpty&&b.Seen.SequenceEqual(["pipe-before","rule-mode","returned"])&&direct.Seen.IsEmpty,
            "TUN service protocol across loss, disconnect and reconnection (local transport stub)");
    }
}
