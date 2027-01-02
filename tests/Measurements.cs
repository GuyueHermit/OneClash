using System.IO;
using System.Net;
using System.Net.Http;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    // The application under test gets its own vault, mock WinINet and local servers.
    // One connection stays open on B while latency and download tests target A.
    static async Task CheckMeasurements(Vault vault)
    {
        var example=Single(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"OneVPN.example.yaml"))) with
            {Selection=new(){{"OneVPN","Trojan TLS"}}};
        var package=new CorePackage(vault);
        var simple=new Preferences{Transport=Transport.Local};
        var checkedProfile=await CoreSession.Validate(package,vault,example,simple,Ct);
        Expect(checkedProfile.Count==5&&checkedProfile.Nodes.ContainsKey("Naive QUIC")&&checkedProfile.RuleSets.Count==6,
            "Mihomo validates OneVPN's recommended set including Naive and DNS policies");
        Expect(checkedProfile.Nodes["稳定优先"].Members.Take(2).SequenceEqual(["Naive HTTPS","Naive QUIC"]),
            "OneVPN fallback ranks Naive HTTPS first and Naive QUIC second");
        await using(var isolated=await CoreSession.Start(package,vault,new Journal(),example,simple,true,Ct,measurement:true))
        {
            var index=await isolated.Nodes(Ct);
            Expect(index.Nodes.ContainsKey("Naive HTTPS")&&index.Nodes["OneVPN"].Members.Contains("稳定优先"),
                "a OneVPN measurement core starts with DNS-dependent providers");
        }
        using var nodeA=new LocalServer();
        using var nodeB=new LocalServer();
        nodeB.HoldTimeout=TimeSpan.FromSeconds(200);
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(180));
        var ct=limit.Token;
        var prefs=new Preferences{Transport=Transport.SystemProxy,Port=WindowsIntegration.FreePort(),
            TestUrl=nodeA.Url+"/delay",UnifiedDelay=false};
        var profile=Single($$"""
            proxies:
              - {name: A, type: http, server: 127.0.0.1, port: {{nodeA.Port}}}
              - {name: B, type: http, server: 127.0.0.1, port: {{nodeB.Port}}}
            proxy-groups:
              - {name: 手动, type: select, proxies: [A,B]}
            dns:
              enable: true
              nameserver: [1.1.1.1]
              nameserver-policy:
                "rule-set:onevpn-domestic": [1.1.1.1]
            rule-providers:
              onevpn-domestic:
                type: inline
                behavior: domain
                payload: [domestic.invalid]
            rules:
              - RULE-SET,onevpn-domestic,DIRECT
              - MATCH,手动
            """) with{Selection=new(){{"手动","B"}}};
        vault.Save(new ClientState{Settings=prefs}.Put(profile,true));
        var fake=new FakeInternet();
        var initial=fake.Read();
        await using var client=new Client(vault,fake);
        await client.Initialize();
        await client.Connect(ct);
        var pid=client.Runtime!.ProcessId;
        using var http=new HttpClient(new SocketsHttpHandler{Proxy=new WebProxy("http://127.0.0.1:"+prefs.Port),UseProxy=true});
        var ongoing=http.GetStringAsync("http://keep-open.invalid/hold",ct);
        while(nodeB.LastRequest?.Contains("/hold")!=true)await Task.Delay(15,ct);
        Expect(client.Connected&&client.Catalog.CurrentNode(Routing.Rule)=="B","running core accepts the subscription's DNS rule-set");
        try
        {
            await client.TestNodes(["A"],ct);
            Expect(client.Latencies.GetValueOrDefault("A")>0&&nodeA.ProxyRequests>0,"onevpn-domestic is available to a single-node latency test");
            await client.TestNodes(["A","B"],ct);
            Expect(client.Tested==2&&client.Latencies.Values.All(v=>v>0),"batch measurement succeeds with a rule-set referenced by DNS");
            var result=await DownloadTest.Run(client.Package,prefs,profile,client.Catalog.Nodes["A"],"http://measurement.invalid/payload",ct);
            Expect(result.Bytes==1048576&&nodeA.LastRequest?.Contains("/payload")==true,"download is sent to A only");
            Expect(result.Responses==null,"ordinary download does not probe an additional endpoint");
            using var relay=new LocalServer();
            var chain=Single($$"""
                proxies:
                  - {name: First, type: http, server: 127.0.0.1, port: {{nodeA.Port}}}
                  - {name: Second, type: http, server: 127.0.0.1, port: {{relay.Port}}}
                  - {name: Exit, type: http, server: 127.0.0.1, port: 1, dialer-proxy: Relay}
                proxy-groups:
                  - {name: Relay, type: select, proxies: [First, Second]}
                rules:
                  - MATCH,REJECT
                """) with {Selection=new(){{"Relay","Second"}}};
            var exit=Configuration.Build(chain,prefs).Catalog.Nodes["Exit"];
            var viaRelay=await DownloadTest.Run(client.Package,prefs,chain,exit,"http://measurement.invalid/payload",ct);
            Expect(viaRelay.Bytes==1048576&&relay.ProxyRequests>=2&&relay.LastRequest?.Contains("/payload")==true &&
                chain.Selection.Count==1&&chain.Selection["Relay"]=="Second",
                "isolated download resolves dialer-proxy through the pinned relay without using subscription rules");
            var pool=Single($$"""
                proxy-providers:
                  Lab:
                    type: inline
                    payload:
                      - {name: Remote, type: http, server: 127.0.0.1, port: {{relay.Port}}}
                """);
            var providerTest=await DownloadTest.Run(client.Package,prefs,pool,exit with{Name="Remote",Provider="Lab"},
                "http://measurement.invalid/payload?provider",ct);
            Expect(providerTest.Bytes==1048576&&relay.LastRequest?.Contains("/payload?provider")==true,
                "a provider-only download still pins the requested member");
            var compared=await DownloadTest.Run(client.Package,prefs with{TestUrl="http://measurement.invalid/delay"},
                profile,client.Catalog.Nodes["A"],"http://measurement.invalid/paced-payload",ct,true);
            Expect(compared.Bytes==1048576&&compared.Responses is {Before:>0,During:>0,Samples:3,Attempts:3},
                "loaded HTTP response measurement keeps the full payload and counts three in-flight samples");
            var skipped=await DownloadTest.Run(client.Package,prefs with{TestUrl="http://measurement.invalid/redirect-page"},
                profile,client.Catalog.Nodes["A"],"http://measurement.invalid/payload",ct,true);
            Expect(skipped.Bytes==1048576&&skipped.Responses is {Before:null,During:null,Samples:0,Attempts:0},
                "redirected response probe is not followed and does not fail the independent speed test");
            var live=await client.Runtime.Nodes(ct);
            Expect(client.Connected&&client.Runtime.ProcessId==pid&&client.Proxy.OwnsCurrent()&&!ongoing.IsCompleted,
                "no restart, loss of the system proxy, or interruption of B during testing");
            Expect(live.CurrentNode(Routing.Rule)=="B"&&client.Active!.Selection["手动"]=="B","testing does not replace the manually selected node");
        }
        finally {nodeB.Hold.TrySetResult(true);}
        Expect(await ongoing=="verified via OneClash","the existing connection on B still delivers its response");
        await client.Disconnect();
        Expect(fake.Read()==initial,"connected measurement test restores the isolated proxy");
        var scope=client.Samples;
        var none=new ResponseSamples(null,null,0,0,0,0,0);
        var row=new BenchmarkRow("A",none,none,null,1048576,1048576,1000,8.388608,1,"ok");
        Expect(client.RecordDownload(scope,row)&&client.Rate("A")?.Bytes==1048576,"A06 completed rate belongs to captured subject");
        await client.Edit(profile.Id,p=>p with { Title="Updated" });
        Expect(client.Rate("A")!=null&&scope.Matches(client,"A"),"A06 harmless metadata refresh retains a result");
        await client.Edit(profile.Id,p=>p with { Body=p.Body.Replace("port: "+nodeA.Port,"port: "+nodeB.Port) });
        Expect(client.Rate("A")==null&&client.Delay("A")==null&&!client.RecordDownload(scope,row),
            "A06 same subscription and node name with a changed endpoint rejects late results");
        scope=client.Samples;
        await client.Customize(client.Prefs with {TestUrl=nodeB.Url+"/delay"});
        Expect(!client.RecordDownload(scope,row),"A06 test endpoint change rejects old results");
        scope=client.Samples;
        await client.Import(Single(profile.Body) with {Title="Another"},true);
        Expect(!client.RecordDownload(scope,row)&&client.Rate("A")==null,"A06 switching to a subscription with the same names rejects old results");
    }
}
