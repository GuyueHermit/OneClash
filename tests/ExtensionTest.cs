using System.IO;
using System.Security.Cryptography;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task ExtensionTest(Vault vault,string folder)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct=timeout.Token;
        var store=new EngineStore(vault);
        using var a=new LocalServer();using var b=new LocalServer();using var direct=new LocalServer();
        var p=Single($$"""
            proxies:
             - {name: A, type: http, server: 127.0.0.1, port: {{a.Port}}}
             - {name: B, type: http, server: 127.0.0.1, port: {{b.Port}}}
            proxy-groups:
             - {name: Main, type: select, proxies: [A,B]}
            rules: ['MATCH,Main']
            """) with{Selection=new(){{"Main","B"}}};
        var prefs=new Preferences{Port=WindowsIntegration.FreePort(),Transport=Transport.Local,FixedPort=true};
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        var fake=new FakeInternet();
        var versions=new List<EnginePackage>();
        async Task Send(Client client,string number,EnginePackage expected)
        {
            Expect(client.Runtime is ManagedSession live&&live.Package==expected&&live.Alive&&
                WindowsIntegration.OwnsPort(live.PrivatePort,live.ProcessId)&&await RouteRequest(prefs.Port,direct,number)&&
                b.Seen.TryDequeue(out var got)&&got==number&&a.Seen.IsEmpty&&direct.Seen.IsEmpty,"X02 "+number+" reaches B");
        }
        await using(var client=new Client(vault,fake))
        {
            await client.Initialize();
            for(int i=0;i<3;i++)
            {
                var path=Path.Combine(folder,"v1.0."+i+".zip");
                var r=await EngineStore.InspectExtension(path,ct);
                Expect(!EngineRelease.Sources.ContainsKey(r.Id)&&r.Extension!=null&&r.Tag=="v1.0."+i&&
                    (i==0||versions[0].Release.Id==r.Id),"X02 static metadata "+r.Id+" "+r.Tag+" "+r.Sha256);
                if(i==0)await Reject(async ()=>{await store.Import(r,Path.Combine(folder,"v1.0.1.zip"),ct);},"changed archive refused");
                var pkg=await store.Import(r,path,ct);
                await client.AddEngine(pkg,ct);versions.Add(pkg);
            }
            Expect(!client.Connected&&client.EngineFor(p)==null,"no automatic activation");
            await client.ToggleExtension(versions[0],ct);
            await Reject(()=>client.UseEngine(versions[0],false,ct),"disabled extension refused");
            await client.ToggleExtension(versions[0],ct);
            await client.UseEngine(versions[0],false,ct);
            await client.Connect(ct);await Send(client,"first",versions[0]);
            var owner=client.Runtime!.ProcessId;
            await Reject(()=>client.UseEngine(versions[2],true,ct),"incorrect RPC reply ID rejected");
            Expect(client.Runtime.ProcessId==owner,"X02 no owner loss after bad extension");
            await Send(client,"retained",versions[0]);
            await client.UseEngine(versions[1],true,ct);await Send(client,"upgrade",versions[1]);
            await client.UseEngine(versions[0],true,ct);await Send(client,"rollback",versions[0]);
            await client.Disconnect();
        }
        await using(var restarted=new Client(vault,fake))
        {
            await restarted.Initialize();await restarted.Connect(ct);await Send(restarted,"restart",versions[0]);
            await restarted.Disconnect();
            await restarted.UseEngine(null,false,ct);
            foreach(var v in versions)await restarted.RemoveEngine(v,ct);
            Expect(restarted.Engines.Installed.Count==0&&restarted.EngineFor(p)==null&&
                restarted.Active?.Body==p.Body&&versions.All(x=>!Directory.Exists(Path.Combine(store.Root,x.Release.Key))),
                "X02 removed all binaries after restoring factory");
        }
        Expect(WindowsIntegration.PortAvailable(prefs.Port),"X02 entry released");
        Console.WriteLine($"PASS {passed} extension checks");
    }
}
