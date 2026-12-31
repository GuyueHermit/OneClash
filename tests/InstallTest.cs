using System.IO;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task InstallTest(Vault root,string folder)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var ct=timeout.Token;
        var pins=EngineStore.Pinned().DistinctBy(x=>x.Id).Where(r=>r.Id!="mihomo").ToArray();
        Expect(pins.Length==3,"D02 expected three optional engines");
        using var a=new LocalServer();using var b=new LocalServer();using var direct=new LocalServer();
        using var source=new LocalServer();
        source.Body=$$"""
            proxies:
             - {name: A, type: http, server: 127.0.0.1, port: {{a.Port}}}
             - {name: B, type: http, server: 127.0.0.1, port: {{b.Port}}}
            proxy-groups:
             - {name: Main, type: select, proxies: [A,B]}
            rules: ['MATCH,Main']
            """;
        var p=await SubscriptionSource.Download(new Profile{Title="Isolated",UpdateMinutes=0,Url=source.Url+"/subscription"},false,true,ct);
        p=p with{Selection=new(){{"Main","B"}},Stars=["B"]};
        Expect(source.SubscriptionRequests==1,"single import");
        source.Unavailable=true;source.SubscriptionRequests=0;
        string Archive(EngineRelease r)=>Path.Combine(folder,r.Id+"-"+r.Tag,r.Asset);
        int seq=0;
        var prefs=new Preferences{Port=WindowsIntegration.FreePort(),Transport=Transport.Local,FixedPort=true};
        async Task Send(Client client,EnginePackage? pkg)
        {
            var number="install"+(++seq);
            Expect(client.EngineFor(p)==pkg&&client.Runtime?.Alive==true&&
                (pkg==null?client.Runtime is CoreSession:client.Runtime is ManagedSession managed&&managed.Package==pkg)&&
                await RouteRequest(client.Prefs.Port,direct,number)&&b.Seen.TryDequeue(out var got)&&got==number&&
                a.Seen.IsEmpty&&direct.Seen.IsEmpty,"D02/D05 B "+number);
        }
        foreach(var pin in pins)
        {
            var vault=new Vault(Path.Combine(root.Root,"solo-"+pin.Id));
            vault.Save(new ClientState{Settings=prefs}.Put(p));
            var store=new EngineStore(vault);
            var fake=new FakeInternet();
            EnginePackage installed;
            long bytes=0;
            await using(var client=new Client(vault,fake))
            {
                await client.Initialize();
                Expect(!Directory.Exists(store.Root)&&client.Engines.Installed.Count==0,"D01 clean "+pin.Id);
                await client.Connect(ct);await Send(client,null);await client.Disconnect();
                using var cancelled=new CancellationTokenSource();cancelled.Cancel();
                try{await store.Import(pin,Archive(pin),cancelled.Token);throw new Exception("cancelled install continued");}
                catch(OperationCanceledException){}
                Expect(!Directory.Exists(store.Root)||!Directory.EnumerateFileSystemEntries(store.Root).Any(),"D06 no partial install");
                installed=await store.Import(pin,Archive(pin),ct);
                await client.AddEngine(installed,ct);
                Expect(client.EngineFor(p)==null&&!client.Connected&&Directory.GetDirectories(store.Root).Length==1,"D02 no implicit switch");
                await client.UseEngine(installed,false,ct);await client.Connect(ct);await Send(client,installed);
                await client.Disconnect();
                await client.UseEngine(null,false,ct);
                var dir=Path.Combine(store.Root,pin.Key);
                bytes=Directory.GetFiles(dir).Sum(file=>new FileInfo(file).Length);
                using(var locked=await store.Lock(installed,ct))
                {
                    try{await client.RemoveEngine(installed,ct);throw new Exception("removed locked package");}
                    catch(UserError e)when(e.Message.Contains("被占用")){}
                }
                Expect(Directory.GetFiles(dir).Sum(file=>new FileInfo(file).Length)==bytes,"D06 in-use resources intact");
                await client.RemoveEngine(installed,ct);
                Expect(!Directory.Exists(dir)&&client.Engines.Installed.Count==0,"D05 entire package gone");
            }
            await using(var restart=new Client(vault,fake))
            {
                await restart.Initialize();
                Expect(restart.EngineFor(p)==null&&restart.Active?.Body==p.Body&&restart.Active.Stars.Contains("B"),"D05 original profile survives restart");
                var reinstalled=await store.Import(pin,Archive(pin),ct);
                await restart.AddEngine(reinstalled,ct);await restart.UseEngine(reinstalled,false,ct);await restart.Connect(ct);
                Expect(installed==reinstalled&&restart.Catalog.Nodes["Main"].Now=="B","D05 exact package and pin restored");
                await Send(restart,installed);await restart.Disconnect();
                await restart.UseEngine(null,false,ct);await restart.RemoveEngine(installed,ct);
                await restart.Connect(ct);await Send(restart,null);await restart.Disconnect();
                Expect(!Directory.EnumerateFileSystemEntries(store.Root).Any(),"D05 only factory left");
            }
            Expect(source.SubscriptionRequests==0&&source.HeadRequests==0&&WindowsIntegration.PortAvailable(prefs.Port),
                "D05 no refresh or leftover owner");
            Console.WriteLine(JsonSerializer.Serialize(new{engine=pin.Id,version=pin.Tag,archive=pin.Sha256,binary=installed.Digest,
                addedFileBytes=bytes,removedFileBytes=bytes,subscriptionRequests=source.SubscriptionRequests,wrong=0}));
        }
        Console.WriteLine($"PASS {passed} independent installation checks");
    }
}
