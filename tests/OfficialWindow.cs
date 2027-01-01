using OneClash.Engine;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task<object> OfficialFeeds(Vault vault,EnginePackage package,CancellationToken ct)
    {
        using var a=new LocalServer();using var b=new LocalServer();using var target=new LocalServer();
        using var feed=new LocalServer{Body=RouteFeed(a,b,"AB")};
        var prefs=OfficialPreferences(target);
        var p=Single($$"""
            proxy-providers:
              One: {type: http, proxy: DIRECT, url: '{{feed.Url}}/subscription', interval: 0}
              Two:
                type: http
                url: '{{feed.Url}}/subscription'
                interval: 0
                proxy: DIRECT
                override:
                  proxy-name: [{pattern: "^B$", target: "Renamed"}]
                  additional-suffix: '-出口'
            proxy-groups: [{name: Main, type: select, use: [One, Two]}]
            rules: ['MATCH,Main']
            """) with{Selection=new(){{"GLOBAL","Main"},{"Main",Node.SourceKey("Two","Renamed-出口")}}};
        OfficialSeed(vault,prefs,p,package);
        await using var client=new Client(vault,new FakeInternet());
        await client.Initialize();await client.CacheRules(client.Active!,ct);
        Expect(feed.SubscriptionRequests==1,"one verified HTTP body per duplicate feed URL");
        await client.UseEngine(package,false,ct);
        await client.LoadLiveNodes(ct);
        string key=Node.SourceKey("Two","Renamed-出口");
        Expect(client.Catalog.Nodes.ContainsKey(key)&&!client.Connected,"native rename visible during offline preview");
        await client.Connect(ct);
        Expect(await RouteRequest(prefs.Port,target,"renamed")&&b.Seen.Contains("renamed"),"upstream renamed source B");
        int owner=client.Runtime!.ProcessId;
        feed.FeedPause=600;
        using(var stop=CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var refresh=client.RefreshProvider("Two",false,stop.Token);
            for(int i=0;i<100&&feed.SubscriptionRequests==1;i++)await Task.Delay(10,ct);
            await Reject(()=>client.RefreshProvider("Two",false,ct),"second overlapping refresh is rejected");
            stop.Cancel();
            try{await refresh;throw new Exception("FAILED cancelled refresh persisted");}
            catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        }
        Expect(!client.ProviderLoading&&owner==client.Runtime.ProcessId&&await RouteRequest(prefs.Port,target,"after-cancel")
            &&b.Seen.Contains("after-cancel"),"cancelled staged update keeps prior worker and source");
        feed.FeedPause=0;
        var old=client.Catalog.Proof(key);
        feed.Body=RouteFeed(a,b,"AB").Replace("name: B,","name: B, username: test, password: first-lab-token,");
        await client.RefreshProvider("Two",false,ct);
        Expect(client.Catalog.Proof(key)!=old&&client.Catalog.NeedsChoice(client.Active!)&&
            !await RouteRequest(prefs.Port,target,"replaced"),"changed credentials invalidate endpoint proof");
        await client.Choose("Main",key,ct);
        Expect(await RouteRequest(prefs.Port,target,"confirmed")&&b.Seen.Contains("confirmed"),"manual reconfirmation accepts new credentials");
        var changed=client.Catalog.Proof(key);
        feed.Body=feed.Body.Replace("first-lab-token","second-lab-token");
        await client.RefreshProvider("Two",false,ct);
        await client.Restart(ct);
        Expect(client.Catalog.Proof(key)!=changed&&client.Catalog.NeedsChoice(client.Active!)&&
            !await RouteRequest(prefs.Port,target,"replaced-again")&&a.Seen.IsEmpty&&target.Seen.IsEmpty&&b.Seen.Count==3,
            "same address, different credentials remain blocked after restart");
        await client.Disconnect();
        return new{feeds=feed.SubscriptionRequests,accepted=b.Seen.ToArray(),changed=2,unexpected=a.Seen.Count+target.Seen.Count};
    }

    static async Task<object> OfficialAuto(Vault vault,EnginePackage package,CancellationToken ct)
    {
        var results=new List<object>();
        foreach(string type in new[]{"fallback","url-test"})
        {
            using var a=new LocalServer();using var b=new LocalServer{FailHealth=true};using var target=new LocalServer();
            using var feed=new LocalServer{Body=RouteFeed(a,b,"AB")};
            var prefs=OfficialPreferences(target);
            string selected=Node.SourceKey("Lab","B");
            var p=Single($$"""
                proxy-providers:
                  Lab:
                    type: http
                    url: '{{feed.Url}}/subscription'
                    proxy: DIRECT
                    interval: 1
                    health-check: {enable: true, url: '{{target.Url}}/delay', lazy: false, interval: 1}
                proxy-groups:
                  - {name: Top, type: select, proxies: [Policy]}
                  - {name: Policy, type: {{type}}, proxies: [DIRECT], use: [Lab], filter: '^(A|B)$', url: '{{target.Url}}/delay', interval: 1}
                rules: ['MATCH,Top']
                """) with {Selection=new(){{"GLOBAL","Top"},{"Top","Policy"},{"Policy",selected}}};
            OfficialSeed(vault,prefs,p,package);
            await using var client=new Client(vault,new FakeInternet());
            await client.Initialize();await client.CacheRules(client.Active!,ct);
            await client.UseEngine(package,false,ct);await client.Connect(ct);
            for(int i=0;i<100&&b.HeadRequests<1;i++)await Task.Delay(30,ct);
            Expect(b.HeadRequests>0&&await RouteRequest(prefs.Port,target,"health")&&b.Seen.Contains("health")
                &&a.Seen.IsEmpty&&target.Seen.IsEmpty,"failed health check cannot change fixed "+type);
            await client.Choose("Policy","",ct);
            using(var wait=CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                wait.CancelAfter(TimeSpan.FromSeconds(8));
                while((await client.Runtime!.Observe(wait.Token)).Nodes["Policy"].Now!=Node.SourceKey("Lab","A"))
                    await Task.Delay(45,wait.Token);
            }
            Expect(!client.Active!.Selection.ContainsKey("Policy")&&await RouteRequest(prefs.Port,target,"automatic")&&
                a.Seen.TryDequeue(out var actual)&&actual=="automatic"&&target.Seen.IsEmpty,
                "clearing pin restores safe automatic candidate "+type);
            await client.Choose("Policy",selected,ct);
            feed.Body=RouteFeed(a,b,"A");
            int previous=feed.SubscriptionRequests;
            using(var wait=CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                wait.CancelAfter(TimeSpan.FromSeconds(12));
                while(!client.Catalog.NeedsChoice(client.Active!)||client.ProviderLoading)
                {
                    await client.Poll(false);
                    await Task.Delay(45,wait.Token);
                }
            }
            Expect(feed.SubscriptionRequests==previous+1&&!await RouteRequest(prefs.Port,target,"timer-removed")&&
                a.Seen.IsEmpty&&target.Seen.IsEmpty&&b.Seen.Count==1,"authorized timer blocks missing pinned "+type);
            await client.Disconnect();
            results.Add(new{type,manual=b.Seen.Count,automatic=1,refreshes=feed.SubscriptionRequests-previous,unexpected=target.Seen.Count});
        }
        return results;
    }

    static async Task<object> OfficialModes(Vault vault,EnginePackage package,string cache,CancellationToken ct)
    {
        using var a=new LocalServer();using var b=new LocalServer();using var target=new LocalServer();
        using var permitted=new LocalServer();using var feed=new LocalServer{Body=RouteFeed(a,b,"AB")};
        using var rule=new LocalServer{Body="payload:\n  - '127.0.0.0/8'\n"};
        var prefs=OfficialPreferences(target) with{Mode=Routing.Rule,Reconnect=true};
        var p=Single($$"""
            proxy-providers:
              GLOBAL: {type: http, proxy: DIRECT, url: '{{feed.Url}}/subscription', interval: 86400}
            rule-providers:
              Local: {type: http, behavior: ipcidr, proxy: DIRECT, url: '{{rule.Url}}/subscription', interval: 86400}
              Domains: {type: inline, behavior: domain, payload: ['+.example.invalid']}
            dns:
              enable: true
              nameserver: [127.0.0.1:9]
              nameserver-policy:
                'rule-set:Domains': [127.0.0.1:9]
            proxy-groups:
              - {name: Top, type: select, proxies: [Leaf]}
              - {name: Leaf, type: select, use: [GLOBAL], filter: '^(A|B)$'}
            rules: ['RULE-SET,Local,Top,no-resolve','MATCH,REJECT']
            """) with{Selection=new(){{"GLOBAL","Top"},{"Top","Leaf"},{"Leaf",Node.SourceKey("GLOBAL","B")}},
                Overrides=[new("DST-PORT",permitted.Port.ToString(),"DIRECT")]};
        OfficialSeed(vault,prefs,p,package);
        await using var client=new Client(vault,new FakeInternet());
        await client.Initialize();await client.CacheRules(client.Active!,ct);
        feed.Unavailable=rule.Unavailable=true;
        await client.UseEngine(package,false,ct);await client.Connect(ct);
        async Task Verify(string id)
        {
            Expect(await RouteRequest(prefs.Port,target,id)&&b.Seen.TryDequeue(out var hit)&&hit==id&&
                a.Seen.IsEmpty&&target.Seen.IsEmpty,id+" first request on nested B");
        }
        await Verify("rule");
        Expect(await RouteRequest(prefs.Port,permitted,"personal")&&permitted.Seen.Count==1,"personal rule explicit DIRECT");
        await client.Customize(prefs with{Mode=Routing.Global},ct);
        await Verify("global");
        await client.Customize(prefs,ct);
        await Verify("rule-again");
        var other=ReplayReleases().First(r=>r.Id=="mihomo"&&r.Tag!=package.Release.Tag);
        var store=new EngineStore(vault);
        var alternate=await Replay(store,other,Path.Combine(cache,other.Id+"-"+other.Tag,other.Asset),ct);
        await client.UseEngine(alternate,true,ct);
        await Verify("other-version");
        await client.UseEngine(package,true,ct);
        await Verify("original-version");
        var live=(CoreSession)client.Runtime!;
        var pid=live.ProcessId;
        using(var child=Process.GetProcessById(pid))
        {
            // Only terminate our own verified throw-away worker. Never use
            // a process name or a machine-wide query as a kill criterion.
            var file=child.MainModule?.FileName??throw new InvalidDataException();
            if(!live.Alive||live.Package!=package||!WindowsIntegration.OwnsPort(live.ListenerPort,pid)||
                !Path.GetFileName(file).Equals("mihomo.exe",StringComparison.OrdinalIgnoreCase)||
                !Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).Equals(package.Digest,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("isolated worker identity");
            child.Kill();
            await child.WaitForExitAsync(ct);
        }
        for(int i=0;i<300&&(!client.Connected||client.Runtime==live||client.Recovering);i++)await Task.Delay(50,ct);
        Expect(client.Connected&&client.Runtime!=live,"reconnected exact desktop version");
        await Verify("recovered");
        Expect(client.Runtime is CoreSession replacement&&replacement.Package==package&&
            rule.SubscriptionRequests==1&&feed.SubscriptionRequests==1&&permitted.Seen.Count==1&&
            client.Active!.Body==p.Body&&b.Seen.IsEmpty,"no remote reacquisition or wrong exit across modes and versions");
        await client.Disconnect();
        return new{versions=new[]{package.Release.Tag,other.Tag},receiptB=6,permitted=permitted.Seen.Count,
            forbidden=target.Seen.Count,wrongA=a.Seen.Count,feed=feed.SubscriptionRequests,rules=rule.SubscriptionRequests};
    }
}
