using OneClash.Engine;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task EngineMatrix(Vault vault,string folder)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(12));
        var ct=deadline.Token;
        using var a=new LocalServer();using var b=new LocalServer();using var direct=new LocalServer();
        using var reject=new LocalServer();
        var p=Single($$"""
            proxies:
             - {name: A, type: http, server: 127.0.0.1, port: {{a.Port}}}
             - {name: 'B / 蓝', type: http, server: 127.0.0.1, port: {{b.Port}}}
            proxy-groups:
             - {name: Main, type: select, proxies: [A,'B / 蓝']}
            rules: ['DST-PORT,{{reject.Port}},REJECT','MATCH,Main']
            """) with {Selection=new(){{"Main","B / 蓝"}}};
        var prefs=new Preferences{Transport=Transport.Local,Port=WindowsIntegration.FreePort(),FixedPort=true,IdentifyProcesses=false};
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        var store=new EngineStore(vault);
        var user=new FakeInternet();
        var versions=new Dictionary<string,List<EnginePackage>>();
        foreach(var kit in EngineStore.Pinned())
        {
            var source=Path.Combine(folder,kit.Id+"-"+kit.Tag,kit.Asset);
            var imported=await store.Import(kit,source,ct);
            Expect(imported.Release==kit,"verified "+kit.Id+" "+kit.Tag);
            if(!versions.TryGetValue(kit.Id,out var list))versions.Add(kit.Id,list=[]);
            list.Add(imported);
        }
        Expect(versions.Count==4&&versions.Values.All(v=>v.Count>=2),"two official releases per engine");
        int sequence=0;
        async Task Send(Client app,EnginePackage expected,bool first=true)
        {
            var id=(++sequence).ToString("D4");
            if(app.Runtime is not ManagedSession live||live.Package!=expected)throw new Exception("Wrong engine");
            Expect(WindowsIntegration.OwnsPort(live.PrivatePort,live.ProcessId)&&live.Alive,"owner "+expected.Release.Id+" "+expected.Release.Tag);
            var arrived=await RouteRequest(prefs.Port,direct,id,"",Console.WriteLine);
            Expect(arrived&&b.Seen.TryDequeue(out var got)&&got==id&&a.Seen.IsEmpty&&direct.Seen.IsEmpty,"B received "+id);
            if(first)
            {
                Expect(!await RouteRequest(prefs.Port,reject,id+"x")&&reject.Seen.IsEmpty&&a.Seen.IsEmpty&&b.Seen.IsEmpty,"explicit rejection "+id);
                await app.Choose("Main","A",ct);
                Expect(await RouteRequest(prefs.Port,direct,id+"a")&&a.Seen.TryDequeue(out var other)&&other==id+"a"&&direct.Seen.IsEmpty,"choose A "+id);
                await app.Choose("Main","B / 蓝",ct);
            }
            Console.WriteLine(JsonSerializer.Serialize(new {id,engine=expected.Release.Id,version=expected.Release.Tag,pid=live.ProcessId,sha256=expected.Digest,config=live.ConfigDigest,wrong=a.Seen.Count+direct.Seen.Count}));
        }
        await using(var app=new Client(vault,user))
        {
            await app.Initialize();
            var opts=versions.Values.Select(x=>x[0]).ToList();
            await app.UseEngine(opts[0],false,ct);await app.Connect(ct);
            await Send(app,opts[0]);
            // An Euler tour covers all 12 directed edges, including the requested four-engine loop.
            int[] tour=[0,1,2,3,0,2,1,3,2,0,3,1,0];
            Expect(tour.Zip(tour.Skip(1)).Distinct().Count()==12,"12 distinct switches");
            foreach(var index in tour.Skip(1))
            {
                await app.UseEngine(opts[index],true,ct);
                await Send(app,opts[index]);
            }
            foreach(var pair in versions.Values)
            {
                await app.UseEngine(pair[1],true,ct);await Send(app,pair[1],false);
                await app.UseEngine(pair[0],true,ct);await Send(app,pair[0],false);
                await app.Restart(ct);await Send(app,pair[0],false);
                await app.UseEngine(pair[1],true,ct);await Send(app,pair[1],false);
            }
            Expect(app.Active!.Body==p.Body,"source unchanged after switches");
            await app.Disconnect();
        }
        Expect(WindowsIntegration.PortAvailable(prefs.Port),"entry released");
        await using(var again=new Client(vault,user))
        {
            await again.Initialize();await again.Connect(ct);
            await Send(again,versions.Values.Last()[1],false);
            await again.Disconnect();
        }
        Console.WriteLine($"PASS {passed} engine checks, {sequence} numbered requests through B, wrong=0");
    }
}
