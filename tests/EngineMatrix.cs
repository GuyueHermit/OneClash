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
        var prefs=new Preferences{Transport=Transport.Local,Port=WindowsIntegration.FreePort(),FixedPort=true,IdentifyProcesses=false,TestUrl=direct.Url+"/delay"};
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
        int other=WindowsIntegration.FreePort();
        while(other==prefs.Port)other=WindowsIntegration.FreePort();
        await using(var external=await ManagedSession.Start(store,versions["mihomo"][0],p,prefs with{Port=other,Mode=Routing.Direct},ct))
        await using(var host=new Client(vault,user))
        {
            await host.Initialize();
            foreach(bool socks in new[]{true,false})
            {
                await host.Link(new(other,socks),ct);
                Expect(host.Engines.Endpoint==new LinkedEndpoint(other,socks),"X03 verified external endpoint");
                await host.Link(null,ct);
                Expect(external.Alive&&host.Engines.Endpoint==null,"X03 detach leaves external owner running");
            }
        }
        try{await new LinkedEndpoint(other,true).Test(ct);throw new Exception("accepted closed port");}
        catch(UserError){Expect(true,"closed endpoint refuses association");}
        await MixedCompatibility(vault,versions,p,prefs,ct);
        int sequence=0;
        async Task Send(Client app,EnginePackage expected,bool first=true)
        {
            var id=(++sequence).ToString("D4");
            if(app.Runtime is not ManagedSession live||live.Package!=expected)throw new Exception("Wrong engine");
            Expect(WindowsIntegration.OwnsPort(live.PrivatePort,live.ProcessId)&&live.Alive,"owner "+expected.Release.Id+" "+expected.Release.Tag);
            var pid=live.ProcessId;
            var config=live.ConfigDigest;
            var arrived=await RouteRequest(prefs.Port,direct,id,"",Console.WriteLine);
            Expect(arrived&&b.Seen.TryDequeue(out var got)&&got==id&&a.Seen.IsEmpty&&direct.Seen.IsEmpty,"B received "+id);
            if(first)
            {
                Expect(!await RouteRequest(prefs.Port,reject,id+"x")&&reject.Seen.IsEmpty&&a.Seen.IsEmpty&&b.Seen.IsEmpty,"explicit rejection "+id);
                await app.Choose("Main","A",ct);
                Expect(await RouteRequest(prefs.Port,direct,id+"a")&&a.Seen.TryDequeue(out var other)&&other==id+"a"&&direct.Seen.IsEmpty,"choose A "+id);
                await app.Choose("Main","B / 蓝",ct);
            }
            Console.WriteLine(JsonSerializer.Serialize(new {id,engine=expected.Release.Id,version=expected.Release.Tag,pid,sha256=expected.Digest,archive=expected.Release.Sha256,config,wrong=a.Seen.Count+direct.Seen.Count}));
        }
        await using(var app=new Client(vault,user))
        {
            await app.Initialize();
            var opts=versions.Values.Select(x=>x[0]).ToList();
            Expect(app.Engines.Installed.Count==0,"D01 no optional registrations");
            await app.UseEngine(opts[0],false,ct);await app.Connect(ct);
            await Send(app,opts[0]);
            // An Euler tour covers all 12 directed edges, including the requested four-engine loop.
            int[] tour=[0,1,2,3,0,2,1,3,2,0,3,1,0];
            Expect(tour.Zip(tour.Skip(1)).Distinct().Count()==12,"12 distinct switches");
            var challenged=new HashSet<string>();
            foreach(var index in tour.Skip(1))
            {
                if(challenged.Add(opts[index].Release.Id))
                {
                    var live=(ManagedSession)app.Runtime!;
                    var prior=live.Package;int pid=live.ProcessId;
                    using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    live.BeforeCommit=_=>{stop.Cancel();return ValueTask.CompletedTask;};
                    try{await app.UseEngine(opts[index],true,stop.Token);throw new Exception("Cancelled candidate committed");}
                    catch(OperationCanceledException)when(stop.IsCancellationRequested){}
                    finally{live.BeforeCommit=null;}
                    Expect(live.ProcessId==pid&&app.EngineFor(p)==prior,"cancelled switch kept prior owner");
                    await Send(app,prior,false);
                    int occupied=0;
                    live.BeforeStart=port=>
                    {
                        var conflict=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,port){ExclusiveAddressUse=true};
                        conflict.Start();occupied=port;
                        return conflict;
                    };
                    try{await app.UseEngine(opts[index],true,ct);throw new Exception("Port conflict accepted");}
                    catch(UserError e)when(e.Message.Contains("临时端口")){}
                    finally{live.BeforeStart=null;}
                    Expect(occupied!=0&&WindowsIntegration.PortAvailable(occupied)&&live.ProcessId==pid&&app.EngineFor(p)==prior,
                        "X05 port conflict recovered");
                    await Send(app,prior,false);
                    int candidate=0,temporaryPort=0;
                    live.BeforeCommit=worker=>
                    {
                        candidate=worker.Pid;temporaryPort=worker.Plan.Port;
                        return worker.DisposeAsync();
                    };
                    try{await app.UseEngine(opts[index],true,ct);throw new Exception("Dead worker accepted");}
                    catch(UserError e)when(e.Message.Contains("候选内核已退出")){}
                    finally{live.BeforeCommit=null;}
                    Expect(candidate!=0&&candidate!=pid&&!WindowsIntegration.OwnsPort(temporaryPort,candidate)&&
                        live.ProcessId==pid&&app.EngineFor(p)==prior&&live.Alive,"X11 losing candidate kept original PID");
                    await Send(app,prior,false);
                    Console.WriteLine(JsonSerializer.Serialize(new{target=opts[index].Release.Id,prior=prior.Release.Id,
                        cancel="restored",conflict="restored",candidateExit="restored",owner=pid,wrong=0}));
                }
                var from=((ManagedSession)app.Runtime!).Package.Release.Id;
                var watch=System.Diagnostics.Stopwatch.StartNew();
                await app.UseEngine(opts[index],true,ct);
                var elapsed=watch.ElapsedMilliseconds;
                using var process=System.Diagnostics.Process.GetProcessById(app.Runtime!.ProcessId);
                Console.WriteLine(JsonSerializer.Serialize(new{from,to=opts[index].Release.Id,elapsed,rss=process.WorkingSet64,request=sequence+1}));
                await Send(app,opts[index]);
            }
            foreach(var pkg in opts)
            {
                await app.UseEngine(pkg,true,ct);
                var owner=((ManagedSession)app.Runtime!).ProcessId;
                var heads=a.HeadRequests;var hits=b.ProxyRequests;
                var latency=await app.TestNodes(["A"],ct);
                Expect(a.HeadRequests>heads&&latency.Responses==1&&b.ProxyRequests==hits&&direct.HeadRequests==0,"independent latency through A");
                var sample=await app.Benchmark(p.Id,new(["A"],direct.Url+"/paced-payload",prefs.TestUrl,262144,262144,5000),null,ct);
                Expect(sample.Used==262144&&sample.Rows.Single().Completed&&sample.Rows.Single().Idle.Valid>0&&direct.PayloadRequests==0&&
                    a.LastRange=="bytes=0-262143"&&b.ProxyRequests==hits,"independent capped transfer through A");
                Expect(((ManagedSession)app.Runtime!).ProcessId==owner,"no live process replacement during probes");
                await Send(app,pkg,false);
            }
            foreach(var pair in versions.Values)
            {
                await app.UseEngine(pair[1],true,ct);await Send(app,pair[1],false);
                await app.UseEngine(pair[0],true,ct);await Send(app,pair[0],false);
                await app.Restart(ct);await Send(app,pair[0],false);
                await app.UseEngine(pair[1],true,ct);await Send(app,pair[1],false);
            }
            try{await app.RemoveEngine(versions.Values.Last()[1],ct);throw new Exception("removed active engine");}
            catch(UserError){Expect(true,"D04 active removal rejected");}
            foreach(var version in versions.Values.Select(x=>x[0]))
            {
                int owning=app.Runtime!.ProcessId;
                await app.RemoveEngine(version,ct);
                Expect(owning==app.Runtime.ProcessId&&!Directory.Exists(Path.Combine(store.Root,version.Release.Key)),
                    "D04 idle removal preserves active instance "+version.Release.Name);
                await Send(app,versions.Values.Last()[1],false);
                var path=Path.Combine(folder,version.Release.Id+"-"+version.Release.Tag,version.Release.Asset);
                var restored=await store.Import(version.Release,path,ct);
                await app.AddEngine(restored,ct);
                Expect(restored==version&&app.Runtime.ProcessId==owning,"D05 independently reinstalled "+version.Release.Id);
            }
            Expect(app.Active!.Body==p.Body,"source unchanged after switches");
            await app.Disconnect();
        }
        Expect(WindowsIntegration.PortAvailable(prefs.Port),"entry released");
        foreach(var pair in versions.Values)
        {
            var older=pair[0];var path=Path.Combine(store.Root,older.Release.Key,EngineStore.Required(older.Release.Id)[^1]);
            var original=await File.ReadAllBytesAsync(path,ct);
            try
            {
                await File.WriteAllBytesAsync(path,[0x77],ct);
                try{using var wrong=await store.Lock(older,ct);throw new Exception("Tampered package accepted");}
                catch(UserError){Expect(true,"modified file refused "+older.Release.Id);}
            }
            finally{await File.WriteAllBytesAsync(path,original,ct);}
        }
        await using(var again=new Client(vault,user))
        {
            await again.Initialize();await again.Connect(ct);
            await Send(again,versions.Values.Last()[1],false);
            await again.Disconnect();
        }
        Console.WriteLine($"PASS {passed} engine checks, {sequence} numbered requests through B, wrong=0");
    }

    static async Task MixedCompatibility(Vault vault,Dictionary<string,List<EnginePackage>> versions,
        Profile original,Preferences prefs,CancellationToken ct)
    {
        using var yes1=new LocalServer();using var yes2=new LocalServer();using var blocked=new LocalServer();
        using var source=new LocalServer();using var direct=new LocalServer();
        var nodes=string.Join("\n",Enumerable.Range(1,3).Select(i=>
            $" - {{name: Z{i}, type: http, server: 127.0.0.1, port: {blocked.Port}, tls: true, sni: localhost, skip-cert-verify: false}}"));
        var body=$$"""
            proxies:
             - {name: A, type: http, server: 127.0.0.1, port: {{yes1.Port}}}
             - {name: B, type: http, server: 127.0.0.1, port: {{yes2.Port}}}
            {{nodes}}
            proxy-groups:
             - {name: Main, type: select, proxies: [A,Z1,B,Z2,Z3,DIRECT]}
            rules: ['MATCH,Main']
            """;
        source.Body=body;
        using var local=new System.Net.Http.HttpClient(new System.Net.Http.SocketsHttpHandler{UseProxy=false});
        var p=Single(await local.GetStringAsync(source.Url+"/subscription",ct)) with{Url=source.Url+"/subscription",
            UpdateMinutes=0,Selection=new(){{"Main","B"}},Stars=["Z1"]};
        source.Unavailable=true;source.SubscriptionRequests=0;
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        await using(var client=new Client(vault,new FakeInternet()))
        {
            await client.Initialize();
            var full=versions["mihomo"][0];var subset=versions["xray"][0];
            await client.UseEngine(full,false,ct);await client.Connect(ct);
            Expect(client.Catalog.Usable==5,"S01 original has five");
            await client.UseEngine(subset,true,ct);
            Expect(client.Catalog.Count==5&&client.Catalog.Usable==2&&client.Catalog.Nodes["Z1"].Restriction!=null,"S01/S02 partial 2 of 5");
            Expect(await RouteRequest(prefs.Port,direct,"mixB")&&yes2.Seen.TryDequeue(out var b)&&b=="mixB","S01 B works");
            try{await client.Choose("Main","Z1",ct);throw new Exception("selected disabled");}catch(UserError){}
            await client.Choose("Main","A",ct);
            Expect(await RouteRequest(prefs.Port,direct,"mixA")&&yes1.Seen.TryDequeue(out var a)&&a=="mixA","S01 A works");
            var invalid=p with{Body=body.Replace("type: http,","type: http, tls: true,",StringComparison.Ordinal)
                .Replace("tls: true, sni:", "sni:",StringComparison.Ordinal)};
            int prior=client.Runtime!.ProcessId;
            try{await client.Runtime.Reload(invalid,prefs,ct);throw new Exception("accepted 0/5");}catch(UserError){}
            Expect(client.Runtime.ProcessId==prior&&await RouteRequest(prefs.Port,direct,"mix0")&&yes1.Seen.TryDequeue(out var kept)&&kept=="mix0",
                "S04 0 of 5 preserved prior connection");
            await client.UseEngine(full,true,ct);
            Expect(client.Catalog.Usable==5&&client.Active!.Stars.Contains("Z1")&&client.Active.Body==p.Body&&client.Catalog.Nodes["Main"].Now=="B",
                "S01 full catalog and original choice restored");
            Expect(source.SubscriptionRequests==0&&blocked.LastRequest==null&&direct.Seen.IsEmpty,"S05 no refresh, blocked traffic or unexpected direct");
            await client.Disconnect();
        }
        vault.Save(new ClientState{Settings=prefs}.Put(original));
    }
}
