using System.IO;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task ProviderCredentials(Vault vault)
    {
        using var feed=new LocalServer();
        using var rule=new LocalServer();
        feed.AuthBody=auth=>auth switch{
            "Bearer alpha"=>"proxies: [{name: Red, type: http, server: 127.0.0.1, port: 10101}]",
            "Bearer beta"=>"proxies: [{name: Blue, type: http, server: 127.0.0.1, port: 10102}]",
            _=>"unauthorized"};
        rule.AuthBody=auth=>auth switch{
            "Bearer alpha"=>"payload: ['alpha.test']","Bearer beta"=>"payload: ['beta.test']",_=>"unauthorized"};
        var p=Single($$$"""
            proxies:
              - {name: Base, type: http, server: 127.0.0.1, port: 10100}
            proxy-providers:
              First: {type: http, url: '{{{feed.Url}}}/subscription', interval: 30, header: {User-Agent: [QA/1], Authorization: [Bearer alpha]}}
              Other: {type: http, url: '{{{feed.Url}}}/subscription', interval: 60, header: {Authorization: [Bearer beta], User-Agent: [QA/1]}}
              Mirrored: {type: http, url: '{{{feed.Url}}}/subscription', interval: 3600, header: {authorization: [Bearer alpha], User-Agent: [QA/1]}}
            proxy-groups:
              - {name: Pick, type: select, proxies: [Base], use: [First,Other]}
            rule-providers:
              L: {type: http, behavior: domain, url: '{{{rule.Url}}}/subscription', header: {Authorization: [Bearer alpha]}}
              M: {type: http, behavior: domain, url: '{{{rule.Url}}}/subscription', header: {Authorization: [Bearer beta]}}
              N: {type: http, behavior: domain, url: '{{{rule.Url}}}/subscription', header: {Authorization: [Bearer alpha]}}
            rules: ['RULE-SET,L,REJECT','MATCH,Pick']
            """);
        var local=new Preferences{Transport=Transport.Local};
        var first=await ExternalInputs.First(p,Ct,new(new EngineStore(vault),MihomoLock.Factory,local));
        var sets=first.ProxySnapshot!.Feeds;
        var rules=first.RuleSnapshot!.Values;
        Expect(feed.SubscriptionRequests==2&&feed.LastAgent=="QA/1"&&rule.SubscriptionRequests==2,
            "two credentials sent separately and identical requests coalesced");
        Expect(sets["First"].Text.Contains("Red")&&sets["Other"].Text.Contains("Blue")&&sets["First"].Text==sets["Mirrored"].Text&&
            sets["Mirrored"].Interval==3600&&sets["First"].Interval==30&&rules["L"].Single()=="alpha.test"&&
            rules["M"].Single()=="beta.test"&&rules["N"].Single()=="alpha.test","per-source content, headers and schedules");
        var rebound=ProviderSnapshot.Rebind(first,first with{Body=first.Body.Replace("Bearer beta","Bearer next")});
        Expect(rebound.ProxySnapshot==null,"a changed credential invalidates the old material");
        await using(var worker=await EngineWorker.Prepare(new(vault),MihomoLock.Factory,first,local,Ct))
        {
            Expect(!worker.Plan.Text.Contains("Bearer")&&!worker.Plan.Text.Contains("header:")&&
                !worker.Plan.Text.Contains("/subscription"),"no mirror credentials or endpoints in the runtime");
            await worker.Start(Ct);
        }
        Expect(feed.Requests==2&&rule.Requests==2,"warmed native start is offline");
        var small=p with{Body=p.Body.Replace("interval: 3600","interval: 3600, size-limit: 1")};
        await Reject(()=>ProviderSnapshot.Capture(small,null,Ct),"deduplication preserves the smaller limit");
        var capped=p with{Body=p.Body.Replace("N: {type: http","N: {type: http, size-limit: 1")};
        await Reject(()=>EngineRules.Capture(capped,Ct),"rule mirror limit applies to a cached response");
        var redirect=p with{Body=p.Body.Replace("/subscription","/subscription/redirect-page")};
        int before=feed.Requests;
        await Reject(()=>ProviderSnapshot.Capture(redirect,null,Ct),"never forward a credential across a redirect");
        Expect(feed.Requests==before+1,"no redirect request");
        var chosen=first with{Selection=new(){{"Pick",Node.SourceKey("Other","Blue")}}};
        await using(var old=await EngineWorker.Prepare(new(vault),MihomoLock.Factory,chosen,local,Ct))
            chosen=old.Plan.Catalog.BindSources(chosen);
        var changed=ProviderSnapshot.Rebind(chosen,chosen with{
            Body=chosen.Body.Replace("Bearer beta], User-Agent","Bearer next], User-Agent"),RuleSnapshot=null});
        var respond=feed.AuthBody;
        feed.AuthBody=auth=>respond(auth=="Bearer next"?"Bearer beta":auth);
        changed=await ExternalInputs.First(changed,Ct);
        await using(var updated=await EngineWorker.Prepare(new(vault),MihomoLock.Factory,changed,local,Ct))
            Expect(updated.Plan.Catalog.NeedsChoice(changed)&&updated.Plan.FixedRoutes!["Pick"]=="REJECT",
                "same address and member under new feed credentials still needs a fresh selection");
        feed.Unavailable=true;
        await Reject(()=>ProviderSnapshot.Capture(first,"Other",Ct),"failed refresh leaves the previous generation intact");
        Expect(ReferenceEquals(first,await ExternalInputs.First(first,Ct))&&sets["Other"].Text.Contains("Blue"),"old snapshot reusable");
    }

    static async Task ProviderTimers(Vault vault)
    {
        using var feed=new LocalServer{Body="proxies: [{name: Via, type: http, server: 127.0.0.1, port: 10000}]"};
        using var list=new LocalServer{Body="payload: [local.test]"};
        var draft=Single($$"""
            proxies:
              - {name: Static, type: http, server: 127.0.0.1, port: 10200}
            proxy-providers:
              First: {type: http, url: '{{feed.Url}}/subscription', interval: 60}
              Second: {type: http, url: '{{feed.Url}}/subscription', interval: 60}
              Later: {type: http, url: '{{feed.Url}}/subscription', interval: 86400}
            proxy-groups:
              - {name: Pick, type: select, proxies: [Static], use: [First]}
            rule-providers:
              L: {type: http, behavior: domain, url: '{{list.Url}}/subscription', interval: 60}
              M: {type: http, behavior: domain, url: '{{list.Url}}/subscription', interval: 60}
              N: {type: http, behavior: domain, url: '{{list.Url}}/subscription', interval: 86400}
            rules: ['RULE-SET,L,REJECT','MATCH,Pick']
            """);
        var p=await ExternalInputs.First(draft,Ct);
        var old=DateTimeOffset.UtcNow.AddMinutes(-5);
        var feeds=p.ProxySnapshot!.Feeds;
        var stamps=p.RuleSnapshot!.Stamps!;
        foreach(var name in feeds.Keys.ToArray())feeds[name]=feeds[name] with{At=old};
        foreach(var name in stamps.Keys.ToArray())stamps[name]=stamps[name] with{At=old};
        var local=new Vault(Path.Combine(vault.Root,"providers-timing"));
        local.Save(new ClientState{Settings=new Preferences{Transport=Transport.Local,Port=WindowsIntegration.FreePort(after:14500)}}.Put(p,true));
        await using var client=new Client(local,new FakeInternet());
        await client.Initialize();await client.Connect();
        var pid=client.Runtime!.ProcessId;
        for(int i=0;i<160;i++)
        {
            await client.Poll(false);
            if(!client.ProviderLoading&&feed.Requests>=2&&list.Requests>=2)break;
            await Task.Delay(50);
        }
        var now=client.Active!;
        feeds=now.ProxySnapshot!.Feeds;stamps=now.RuleSnapshot!.Stamps!;
        Expect(feeds["First"].At>old&&feeds["Second"].At>old&&feeds["Later"].At==old&&
            stamps["L"].At>old&&stamps["M"].At>old&&stamps["N"].At==old&&feed.Requests==2&&list.Requests==2,
            "exactly one GET per due request, no borrowed refresh times");
        await client.RefreshProvider("First",false);
        Expect(client.Active!.ProxySnapshot!.Feeds["Second"].At==feeds["Second"].At&&feed.Requests==3&&
            client.Runtime!.ProcessId==pid,"manual refresh is independent and unchanged payload preserves the live PID");
        await client.Disconnect();
    }

    static async Task DownloadPath(Vault vault)
    {
        using var target=new LocalServer();
        using var via=new LocalServer();
        target.Body="proxies: [{name: DirectCopy, type: http, server: 127.0.0.1, port: 10201}]";
        via.AuthBody=v=>v=="Bearer route"?"proxies: [{name: BoundCopy, type: http, server: 127.0.0.1, port: 10202}]":"unauthorized";
        var p=Single($$$"""
            proxies:
              - {name: Sender, type: http, server: 127.0.0.1, port: {{{via.Port}}}}
            proxy-groups:
              - {name: Out, type: select, proxies: [Sender]}
              - {name: Group, type: select, use: [A,B]}
            proxy-providers:
              A: {type: http, proxy: Out, url: '{{{target.Url}}}/subscription', header: {Authorization: [Bearer route]}}
              B: {type: http, proxy: DIRECT, url: '{{{target.Url}}}/subscription', header: {Authorization: [Bearer route]}}
            rules: ['MATCH,Group']
            """);
        var context=new SourceFetch(new(vault),MihomoLock.Factory,new Preferences{Transport=Transport.Local});
        var warm=await ExternalInputs.First(p,Ct,context);
        Expect(via.ProxyRequests==1&&via.SubscriptionRequests==1&&target.SubscriptionRequests==1&&
            warm.ProxySnapshot!.Feeds["A"].Text.Contains("BoundCopy")&&warm.ProxySnapshot.Feeds["B"].Text.Contains("DirectCopy"),
            "cold bootstrap uses an isolated native proxy, routing stays part of the cache key");
        foreach(var wrong in new[]{"Group","Missing","REJECT"})
            await Reject(()=>ProviderSnapshot.Capture(p with{Body=p.Body.Replace("proxy: Out","proxy: "+wrong)},null,Ct,context),
                "unknown or circular route cannot fall through to direct");
        via.Binary=Convert.FromBase64String(RuleMirrors["onevpn-geosite-cn"]);
        var rp=p with{Body=p.Body+$$"""

            rule-providers:
              Lab:
                type: http
                behavior: domain
                format: mrs
                proxy: Sender
                url: '{{target.Url}}/subscription'
            """};
        var captured=await EngineRules.Capture(rp,null,Ct,context:context);
        Expect(captured.Files!["Lab"].Bytes.SequenceEqual(via.Binary)&&via.ProxyRequests==2&&target.SubscriptionRequests==1,
            "proxy-bound MRS stays byte exact and never reaches the direct listener");
        via.Unavailable=true;
        await Reject(()=>ProviderSnapshot.Capture(warm,"A",Ct,context),"no direct retry on bound mirror failure");
        Expect(target.SubscriptionRequests==1,"failed route did not contact direct origin");
    }
}
