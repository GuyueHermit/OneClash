using System.IO;
using System.Security.Principal;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    // Local fixture or the actual release directory. No changes to the user's
    // proxy, service registration, DNS, adapters, subscription or data store.
    static async Task CheckCoreChannel(Vault vault,string directory)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct=timeout.Token;
        using var first=new LocalServer();
        using var selected=new LocalServer();
        var internet=new FakeInternet();
        var original=internet.Read();
        var prefs=new Preferences {Transport=Transport.SystemProxy,Port=WindowsIntegration.FreePort(),
            TestUrl=selected.Url+"/delay"};
        vault.Save(new ClientState{Settings=prefs});
        var profile=Single($$"""
            proxies:
              - {name: A, type: http, server: 127.0.0.1, port: {{first.Port}}}
              - {name: B, type: http, server: 127.0.0.1, port: {{selected.Port}}}
            proxy-groups:
              - {name: Main, type: select, proxies: [A,B]}
            rules: ['MATCH,Main']
            """);
        var ticket=await File.ReadAllTextAsync(Path.Combine(directory,"mihomo.json"),ct);
        var release=CoreChannel.Read(ticket);
        var path=Path.Combine(directory,release.Name);
        await Reject(()=>Task.FromResult(CoreChannel.Read(ticket.Replace("payload","wrong"))),"reject malformed core manifest");
        await Reject(()=>Task.FromResult(ClientUpdate.Parse(System.Text.Encoding.UTF8.GetBytes(ticket))),"core signature is not a client release");
        await Reject(()=>Task.Run(()=>release.CheckNewer(release with{Revision=release.Revision+1})),"older core manifest rejected");
        await Reject(()=>Task.Run(()=>release.CheckNewer(release with{Digest=new string('0',64)})),"same revision cannot replace a verified digest");
        async Task Relay(Client client,string expected)
        {
            await client.Connect(ct);
            var child=(CoreSession)client.Runtime!;
            int seen=selected.ProxyRequests;
            await VerifySocks(client.Prefs.Port);
            Expect(await child.ReportedVersion(ct)==expected&&selected.ProxyRequests>seen&&first.ProxyRequests==0&&
                client.Catalog.CurrentNode(Routing.Rule)=="B","live "+expected+" keeps the selected route");
            Expect(internet.Read()!=original,"proxy lease applied to isolated backend");
            await Reject(()=>client.SwitchCore(null,ct),"cannot switch a live connection");
            await client.Disconnect();
            Expect(internet.Read()==original,"original proxy lease restored");
        }
        await using(var app=new Client(vault,internet))
        {
            await app.Initialize();
            await app.Import(profile,true,ct);
            await app.Choose("Main","B",ct);
            await Relay(app,ProductInfo.CoreVersion);
            string bad=Path.Combine(vault.Root,"modified.zip");
            File.Copy(path,bad);
            using(var output=File.OpenWrite(bad))output.WriteByte(0);
            await Reject(()=>app.Package.Stage(release.Asset,bad,ct),"reject corrupted archive before executing candidate");
            var installed=await app.Package.Stage(release.Asset,path,ct);
            await Reject(()=>app.SwitchCore(installed with{Digest=new string('0',64)},ct),"reject mismatched receipt");
            await app.SwitchCore(installed,ct);
            Expect(app.State.CoreTrial&&app.Package.Channel==release&&app.Package.SupportsRoute4,"independent Route4 selected only after validation");
        }
        await using(var app=new Client(vault,internet))
        {
            await app.Initialize();
            Expect(app.Package.Channel==release&&app.Active!.Selection["Main"]=="B","offline restart preserves signed selection and node");
            await Relay(app,release.Tag);
            Expect(!app.State.CoreTrial&&!app.State.CoreStarting,"first successful session commits selection");
            await app.TestNodes(["B"]);
            Expect(app.Tested==1&&app.Latencies.Values.Any(x=>x>0),"latency measurement with independent core");
            await CheckServiceTransfer(app.Package,new Vault(Path.Combine(vault.Root,"protected")),app.Active!,prefs,ct);
            await app.SwitchCore(null,ct);
            await Relay(app,ProductInfo.CoreVersion);
            await app.SwitchCore(release.Installed,ct);
            app.BeforeConnectionCommit=(_,_)=>throw new UserError("isolated pre-commit failure");
            await Reject(()=>app.Connect(ct),"failed first connection reported");
            Expect(app.Package.Factory&&app.State.Upgrade==null&&internet.Read()==original&&!app.Connected,
                "failed trial restores previous engine and proxy without silent reconnection");
            await app.SwitchCore(release.Installed,ct);
            vault.Save(app.State with{CoreStarting=true});
        }
        await using(var app=new Client(vault,internet))
        {
            await app.Initialize();
            Expect(app.Package.Factory&&!app.State.CoreStarting,"interrupted trial rolls back on next launch");
            await app.SwitchCore(release.Installed,ct);
            using var edit=File.OpenWrite(app.Package.PathToExe);
            edit.WriteByte(0);
        }
        await using(var app=new Client(vault,internet))
        {
            await app.Initialize();
            Expect(app.Package.Factory&&app.Active!.Selection["Main"]=="B","tampered executable falls back without losing profile");
        }
    }

    static async Task CheckServiceTransfer(CorePackage source,Vault isolated,Profile profile,Preferences prefs,CancellationToken ct)
    {
        using var identity=WindowsIdentity.GetCurrent();
        var sid=identity.User!;
        for(int i=0;i<2;i++)
        {
            var worker=new CorePackage(isolated);
            string name="OneClash.CoreTest."+Guid.NewGuid().ToString("N");
            using var pipe=TunBroker.Listen(name,sid);
            using var desktop=TunService.NewPipe(name);
            var wait=pipe.WaitForConnectionAsync(ct);
            await desktop.ConnectAsync(3000,ct);await wait;
            // Run the same authenticated transfer and service start logic.
            // Leave the physical Windows network and NRPT unchanged.
            var serve=TunBroker.Serve(pipe,sid,(log,p,s,token)=>CoreSession.Start(worker,isolated,log,p,
                s with{Transport=Transport.Local},false,token),ct,serviceCore:worker);
            await source.SendToService(desktop,ct);
            await using(var session=await TunSession.Start(desktop,new Journal(),profile,prefs with{Transport=Transport.Tun},ct))
            {
                Expect(worker.Channel==source.Channel&&worker.PathToExe!=source.PathToExe&&session.Alive,
                    i==0?"service independently verifies and stages exact binary":"service verifies cached binary on a new pipe");
                await VerifySocks(prefs.Port);
            }
            await serve.WaitAsync(ct);
        }
    }
}
