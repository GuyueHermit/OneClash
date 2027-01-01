using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    // One socket per ID. No OS proxy inheritance, connection pool or HTTP retry.
    static async Task<bool> RouteRequest(int port,LocalServer direct,string id,string suffix="",Action<string>? trace=null,string host="127.0.0.1",int timeout=3500)
    {
        using var limit=new CancellationTokenSource(suffix=="/hold"?12000:timeout);
        try
        {
            using var socket=new TcpClient();
            await socket.ConnectAsync(IPAddress.Loopback,port,limit.Token);
            using var stream=socket.GetStream();
            string request=$"GET http://{host}:{direct.Port}/route/{id}{suffix} HTTP/1.1\r\nHost: {host}:{direct.Port}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(request),limit.Token);
            using var reader=new StreamReader(stream);
            string? status=await reader.ReadLineAsync(limit.Token);
            trace?.Invoke(status??"EOF");
            if(status?.Contains(" 200 ")!=true)return false;
            if(suffix.StartsWith("/chunk/",StringComparison.Ordinal))
            {
                while(await reader.ReadLineAsync(limit.Token) is {Length:>0}){}
                var data=await reader.ReadToEndAsync(limit.Token);
                if(data.Length!=int.Parse(suffix[7..])||data.AsSpan().ContainsAnyExcept('a'))
                {
                    trace?.Invoke($"bad payload, received {data.Length}");
                    return false;
                }
            }
            else await reader.ReadToEndAsync(limit.Token);
            return true;
        }
        catch(Exception ex) when(ex is SocketException or IOException or OperationCanceledException)
        {
            trace?.Invoke(ex.GetType().Name+" "+ex.GetBaseException().Message);
            return false;
        }
    }

    static string RouteFeed(LocalServer a,LocalServer b,string members)
    {
        // A filtered-out sentinel keeps an empty update valid even on cores
        // that reject an empty proxy list and keep the old feed.
        string feed="proxies:\n  - {name: sentinel, type: http, server: 127.0.0.1, port: 1}\n";
        foreach(char c in members)
            feed+=$"  - {{name: {c}, type: http, server: 127.0.0.1, port: {(c=='A'?a:b).Port}}}\n";
        return feed;
    }

    static async Task CheckRouteWindow(Vault root)
    {
        var errors=new List<string>();
        foreach(string variant in new[]{"nested","global","timer","fallback","url-test","feed-global","only-use","system"})
        {
            using var a=new LocalServer();
            using var b=new LocalServer();
            using var direct=new LocalServer();
            using var feed=new LocalServer{Body=RouteFeed(a,b,"AB")};
            var vault=new Vault(Path.Combine(root.Root,"guard-"+variant));
            var prefs=new Preferences {Transport=variant=="system"?Transport.SystemProxy:Transport.Local,
                Mode=Routing.Global,Port=WindowsIntegration.FreePort(after:Random.Shared.Next(12000,16000)),FixedPort=true};
            string source=variant=="feed-global"?"GLOBAL":"Feed";
            string group=variant is "global" or "fallback" or "url-test" or "only-use"?"GLOBAL":"Main";
            string type=variant is "fallback" or "url-test"?variant:"select";
            string members=variant=="only-use"?"":"proxies: [DIRECT], ";
            var profile=Single($$"""
                proxy-providers:
                  {{source}}: {type: http, proxy: DIRECT, url: '{{feed.Url}}/subscription', interval: {{(variant=="timer"?1:3600)}}}
                proxy-groups:
                  - {name: {{group}}, type: {{type}}, {{members}}use: [{{source}}], filter: '^(A|B)$', url: '{{direct.Url}}/delay', interval: 3600}
                rules: ['MATCH,DIRECT']
                """);
            vault.Save(new ClientState{Settings=prefs}.Put(profile,true));
            await using var client=new Client(vault,new FakeInternet());
            await client.Initialize();
            await client.Connect();
            string Key(string raw)=>client.Catalog.Nodes.Values.Single(n=>n.Provider==source&&n.RawName==raw).Name;
            if(group=="Main")await client.Choose("GLOBAL","Main");
            await client.Choose(group,Key("B"));
            async Task Send(string id)
            {
                string status="";
                bool sent=await RouteRequest(prefs.Port,direct,id,trace:line=>status=line);
                if(!sent&&id is "restart" or "reload" or "return" or "reselected" or "before" or "global-again")
                {
                    var live=client.Runtime;
                    Console.WriteLine($"missed {variant}/{id} portMatch={client.Prefs.Port==prefs.Port} "+
                        $"pid={live?.ProcessId} ready={live!=null&&await live.Healthy(prefs.Port,Ct)} outcome={status.Split(' ')[0]}");
                    errors.Add(variant+"/"+id);
                }
            }
            await Send("before");
            var prior=RouteRequest(prefs.Port,direct,"old","/hold");
            for(int i=0;i<100&&!b.Seen.Contains("old/hold");i++)await Task.Delay(10);
            int requests=feed.SubscriptionRequests;
            if(variant=="timer")feed.FeedPause=325;
            feed.Body=RouteFeed(a,b,"A");
            async Task Update()
            {
                if(variant!="timer"){await client.RefreshProvider(source,false);return;}
                // A request arriving at the fixture says nothing about when
                // the core has replaced its adapter list. Observe only the
                // membership transition. Verify the UI and actual dials below.
                using var deadline=new CancellationTokenSource(12000);
                while(!deadline.IsCancellationRequested)
                {
                    await client.Poll(false);
                    if(!client.ProviderLoading&&Volatile.Read(ref feed.SubscriptionRequests)>requests)
                    {
                        var live=await client.Runtime!.Observe(deadline.Token);
                        var fromFeed=live.Nodes.Values.Where(n=>n.Provider==source).Select(n=>n.RawName).ToArray();
                        if(fromFeed.Contains("A")&&!fromFeed.Contains("B"))return;
                    }
                    await Task.Delay(35);
                }
                throw new Exception("timer never applied the replacement provider");
            }
            var update=Update();
            for(int i=0;i<12;i++){await Send("during"+i);await Task.Delay(10);}
            for(int i=0;!update.IsCompleted;i++){await Send("waiting"+i);await Task.Delay(20);}
            await update;
            if(variant=="timer"){feed.FeedPause=0;await client.Poll(false);}
            if(!client.Catalog.NeedsChoice(client.Active!))errors.Add(variant+" missing indication");
            for(int i=0;i<5;i++)await Send("removed"+i);
            b.Hold.TrySetResult(true);
            bool old=await prior;
            feed.Body=RouteFeed(a,b,"");
            await client.RefreshProvider(source,false);
            for(int i=0;i<5;i++)await Send("empty"+i);
            feed.Body=RouteFeed(a,b,"AB");
            await client.RefreshProvider(source,false);
            await Send("return");
            await client.Choose(group,Key("A"));
            await Send("reselected");
            await client.Customize(prefs with {Mode=Routing.Rule});
            await Send("rule");
            await client.Customize(prefs);
            await Send("global-again");
            await client.Edit(profile.Id,p=>p with {Body=p.Body+"\n# reload"});
            await Send("reload");
            await client.Restart();
            await Send("restart");
            if(members.Length>0)
            {
                await client.Choose(group,"DIRECT");
                await Send("explicit");
            }
            string List(LocalServer s)=>$"{s.Seen.Count}[{string.Join(',',s.Seen)}]";
            Console.WriteLine($"route {variant} A={List(a)} B={List(b)} direct={List(direct)} held={old}");
            if(!b.Seen.Contains("return")||!b.Seen.Contains("before")||!b.Seen.Contains("old/hold")||!old||
                !a.Seen.Contains("reselected")||!a.Seen.Contains("reload")||!a.Seen.Contains("restart")||
                !a.Seen.Contains("global-again")||!direct.Seen.Contains("rule")||
                (members.Length!=0&&!direct.Seen.Contains("explicit"))||
                direct.Seen.Any(id=>id is not ("rule" or "explicit"))||
                a.Seen.Concat(b.Seen).Any(id=>id.StartsWith("removed")||id.StartsWith("empty")))errors.Add(variant);
        }
        await RuleWindow(root);
        await RemovedStatic(root);
        await ReusedName(root);
        await LostAutomatic(root);
        await UnknownGlobalFeed(root);
        await LateRules(root);
        await RuleToGlobal(root);
        await ReplacedType(root);
        await StartupWindows(root);
        await PipeWindows(root);
        Expect(errors.Count==0,"new flows never inherit DIRECT after provider replacement · "+string.Join(", ",errors));
    }
}
