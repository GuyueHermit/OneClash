using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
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
        await app.ConnectAutomatically(ct);
        int working=app.Prefs.Port;
        Expect(app.Connected&&working!=busy&&app.Prefs==vault.Load().Settings&&
            WindowsIntegration.OwnsMixedPort(working,app.Runtime!.ProcessId)&&fake.Read().Server=="127.0.0.1:"+working&&
            notices.Count(n=>n.Contains(busy.ToString())&&n.Contains(working.ToString()))==1,
            "auto connect applies, announces and saves the listening TCP and UDP port once");
        var session=app.Runtime;
        await app.Customize(app.Prefs with{FixedPort=true},ct);
        await Reject(()=>app.Customize(app.Prefs with{Port=udpPort},ct),"busy UDP fixed port rejected before restart");
        Expect(app.Runtime==session&&app.Connected&&app.Proxy.OwnsCurrent()&&app.Prefs.Port==working,
            "changing policy alone or rejecting an explicit conflict leaves the live listener intact");
        await app.Customize(app.Prefs with{FixedPort=false,Port=udpPort},ct);
        int moved=app.Prefs.Port;
        Expect(moved!=udpPort&&app.Connected&&app.Proxy.OwnsCurrent()&&fake.Read().Server=="127.0.0.1:"+moved&&
            WindowsIntegration.OwnsMixedPort(moved,app.Runtime!.ProcessId)&&vault.Load().Settings.Port==moved&&app.PortChanges==2,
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
