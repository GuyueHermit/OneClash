using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    // Pause a real local core after replacing the encrypted setting.
    static async Task<bool> LatePortFailure(string cause,Vault root,Profile p,Preferences prefs,CancellationToken ct)
    {
        int busy=prefs.Port;
        var vault=new Vault(Path.Combine(root.Root,"port-"+cause));
        var earlier=new PortChange(7897,7898);
        vault.Save(new ClientState{Settings=prefs,LastPortChange=earlier,NodeCards=true}.Put(p,true));
        var fake=new FakeInternet{Current=new(1,"","","")};
        var original=fake.Read();
        await using var app=new Client(vault,fake);
        await app.Initialize();
        var notices=new List<string>();
        app.Alert+=(msg,problem)=>{if(!problem)notices.Add(msg);};
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        int candidate=0;
        FileStream? denyReplace=null;
        string error="";
        app.AfterPortSave=async session=>
        {
            var staged=vault.Load();
            candidate=staged.Settings.Port;
            Expect(staged.LastEngine==null&&app.State.LastEngine==null,"W04 provisional port is not a visit "+cause);
            Expect(app.Prefs.Port==busy&&app.State.LastPortChange==earlier,"W04 candidate stays private until the final check");
            Expect(candidate!=busy&&fake.Read().Server=="127.0.0.1:"+candidate&&
                WindowsIntegration.OwnsMixedPort(candidate,session.ProcessId),"W04 saved candidate before "+cause);
            if(cause=="locked")denyReplace=File.Open(vault.Data,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(cause!="exit")stop.Cancel();
            else await session.DisposeAsync();
        };
        bool failed=false;
        try { await app.Connect(stop.Token); }
        catch(OperationCanceledException) when(cause!="exit") {failed=true;}
        catch(UserError e) when(cause!="cancel") {failed=true;error=e.Message;}
        finally {denyReplace?.Dispose();app.AfterPortSave=null;}
        var disk=vault.Load();
        int saved=disk.Settings.Port;
        Expect(disk.LastEngine==null&&app.State.LastEngine==null&&disk.NodeCards&&disk.ActiveId==p.Id&&disk.LastPortChange==app.State.LastPortChange&&
            (cause=="locked"||disk.LastPortChange==earlier),"W04 retain prior settings and history on rollback "+cause);
        int expected=cause=="locked"?candidate:busy;
        bool restored=failed&&candidate!=0&&app.Runtime==null&&fake.Read()==original&&app.PortChanges==0&&
            app.Prefs.Port==expected&&saved==expected&&!File.Exists(vault.CrashRecord)&&notices.Count==0&&
            (cause!="locked"?Vault.Read<ClientState>(vault.Data+".bak").Settings.Port==busy:error.Contains(candidate.ToString()));
        Console.WriteLine($"W04 {cause} requested={busy} candidate={candidate} saved={saved} memory={app.Prefs.Port} proxy={fake.Read()==original} notices={notices.Count}");
        return restored;
    }

    // A core can exit between controller verification and the end of the
    // DPAPI write even when the mixed port is unchanged.
    static async Task CheckConnectionVisit(Vault root,Profile p,CancellationToken ct)
    {
        var vault=new Vault(Path.Combine(root.Root,"visit-fixed"));
        var prefs=new Preferences{Transport=Transport.Local,Port=WindowsIntegration.FreePort(),FixedPort=true};
        var earlier=EngineVisit.Seen(Transport.SystemProxy,false,MihomoLock.Factory);
        vault.Save(new ClientState{Settings=prefs,LastEngine=earlier}.Put(p,true));
        var data=File.ReadAllBytes(vault.Data);
        try
        {
            vault.SaveConnection(vault.Load() with{LastEngine=null},false,()=>throw new OperationCanceledException());
            throw new Exception("Cancelled write completed");
        }
        catch(OperationCanceledException)
        {
            Expect(data.SequenceEqual(File.ReadAllBytes(vault.Data))&&!File.Exists(vault.Data+".bak")&&
                !Directory.EnumerateFiles(vault.Root,"*.tmp").Any(),
                "W01 cancellation after flush preserves the encrypted original and leaves no candidate");
        }
        await using(var app=new Client(vault,new FakeInternet()))
        {
            await app.Initialize();
            bool reached=false;
            app.BeforeConnectionCommit=async (session,_)=>
            {
                reached=true;
                await session.DisposeAsync();
            };
            await Reject(()=>app.Connect(ct),"W01 fixed-port worker exits before connection commit");
            Expect(reached&&app.Runtime==null&&WindowsIntegration.PortAvailable(prefs.Port)&&
                app.State.LastEngine==earlier&&vault.Load().LastEngine==earlier,
                "W01 failed fixed-port visit does not replace the last successful role");
        }
        await using var reopened=new Client(vault,new FakeInternet());
        await reopened.Initialize();
        Expect(reopened.State.LastEngine==earlier,"W01 prior visit survives reopen");
        await reopened.Connect(ct);
        await reopened.Disconnect();
        var expected=EngineVisit.Seen(Transport.Local,false,MihomoLock.Factory);
        Expect(reopened.State.LastEngine==expected&&vault.Load().LastEngine==expected,
            "W01 successful fixed-port visit advances the role exactly once");
    }

    static async Task CheckPorts(Vault root,Profile p,CancellationToken ct)
    {
        var vault=new Vault(Path.Combine(root.Root,"port-conflict"));
        using var tcp=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
        tcp.Start();
        int busy=((IPEndPoint)tcp.LocalEndpoint).Port;
        int udpPort=WindowsIntegration.FreePort();
        using var udp=new UdpClient(new IPEndPoint(IPAddress.Loopback,udpPort));
        var prefs=new Preferences{Port=busy};
        Expect(!JsonSerializer.Deserialize<Preferences>("{}")!.FixedPort&&
            !WindowsIntegration.PortAvailable(busy)&&!WindowsIntegration.PortAvailable(udpPort)&&
            !WindowsIntegration.PortAvailable(busy,true)&&!WindowsIntegration.PortAvailable(udpPort,true),
            "mixed-port default and both TCP/UDP conflicts on loopback and shared listeners");
        var boundary=WindowsIntegration.FreePort(after:65535);
        Expect(boundary is >=1024 and <65535&&WindowsIntegration.PortAvailable(boundary),
            "mixed-port fallback respects upper boundary");
        vault.Save(new ClientState{Settings=prefs}.Put(p,true));
        var fake=new FakeInternet{Current=new(1,"","","")};
        var original=fake.Read();
        await using var app=new Client(vault,fake);
        await app.Initialize();
        var notices=new List<string>();
        app.Alert+=(msg,problem)=>{if(!problem)notices.Add(msg);};
        await app.Customize(prefs with{FixedPort=true},ct);
        await Reject(()=>app.Connect(ct),"fixed setting preserves a conflicting requested port");
        Expect(app.Runtime==null&&fake.Read()==original&&vault.Load().Settings.FixedPort&&app.Prefs.Port==busy,
            "fixed port conflict does not start a lease or mutate preferences");
        await app.Customize(prefs,ct);
        fake.RejectWrites=true;
        await Reject(()=>app.Connect(ct),"proxy rejection aborts an automatic port change");
        fake.RejectWrites=false;
        Expect(app.Runtime==null&&app.PortChanges==0&&app.Prefs.Port==busy&&vault.Load().Settings.Port==busy&&
            !File.Exists(vault.CrashRecord),"failed start publishes no port or stale restoration record");
        await CheckConnectionVisit(root,p,ct);
        bool cancel=await LatePortFailure("cancel",root,p,prefs,ct);
        bool exit=await LatePortFailure("exit",root,p,prefs,ct);
        bool locked=await LatePortFailure("locked",root,p,prefs,ct);
        Expect(cancel&&exit&&locked,"W04 late cancellation, core exit and recovery failure reflect persisted port");
        await app.ConnectAutomatically(ct);
        int working=app.Prefs.Port;
        Expect(app.Connected&&working!=busy&&app.Prefs==vault.Load().Settings&&vault.Load().LastPortChange==new PortChange(busy,working)&&
            WindowsIntegration.OwnsMixedPort(working,app.Runtime!.ProcessId)&&fake.Read().Server=="127.0.0.1:"+working&&
            notices.Count(n=>n.Contains(busy.ToString())&&n.Contains(working.ToString()))==1,
            "auto connect applies, announces and saves the listening TCP and UDP port once");
        var old=Vault.Read<ClientState>(vault.Data+".bak");
        Expect(old.Settings.Port==busy&&old.LastEngine==null&&app.State.LastEngine==vault.Load().LastEngine&&
            app.State.LastEngine==EngineVisit.Seen(Transport.SystemProxy,false,MihomoLock.Factory),
            "W04 successful port and visit retain the prior backup");
        var session=app.Runtime;
        await app.Customize(app.Prefs with{FixedPort=true},ct);
        await Reject(()=>app.Customize(app.Prefs with{Port=udpPort},ct),"busy UDP fixed port rejected before restart");
        Expect(app.Runtime==session&&app.Connected&&app.Proxy.OwnsCurrent()&&app.Prefs.Port==working,
            "changing policy alone or rejecting an explicit conflict leaves the live listener intact");
        await app.Customize(app.Prefs with{FixedPort=false,Port=udpPort},ct);
        int moved=app.Prefs.Port;
        Expect(moved!=udpPort&&app.Connected&&app.Proxy.OwnsCurrent()&&fake.Read().Server=="127.0.0.1:"+moved&&
            WindowsIntegration.OwnsMixedPort(moved,app.Runtime!.ProcessId)&&vault.Load().Settings.Port==moved&&app.PortChanges==2&&
            vault.Load().LastPortChange==new PortChange(udpPort,moved),
            "live setting change handles UDP-only conflict and commits the negotiated port");
        await app.Disconnect();
        Expect(fake.Read()==original&&!File.Exists(vault.CrashRecord)&&WindowsIntegration.PortAvailable(moved),
            "disconnect restores original settings and frees the new mixed port");
        await app.Customize(app.Prefs with{Transport=Transport.Local},ct);
        using var held=new UdpClient(new IPEndPoint(IPAddress.Loopback,moved));
        await app.Connect(ct);
        int local=app.Prefs.Port;
        Expect(app.Connected&&local!=moved&&fake.Read()==original&&WindowsIntegration.OwnsMixedPort(local,app.Runtime!.ProcessId),
            "local-only mode resolves an intervening UDP conflict without changing proxy settings");
        await app.Restart(ct);
        Expect(app.Connected&&app.Prefs.Port==local&&app.PortChanges==3,"restart reuses the last working port");
        await app.Disconnect();
        using var peer=new TcpClient();
        await peer.ConnectAsync(IPAddress.Loopback,busy,ct);
        using var accepted=await tcp.AcceptTcpClientAsync(ct);
        using var sender=new UdpClient();
        await sender.SendAsync(new byte[]{42},new IPEndPoint(IPAddress.Loopback,udpPort),ct);
        Expect(accepted.Connected&&(await udp.ReceiveAsync(ct)).Buffer.SequenceEqual(new byte[]{42}),
            "original TCP and UDP owners keep their listeners and data");
    }
}
