using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace OneClash.Engine;

internal sealed partial class EngineWorker
{
    // A desktop check cannot attest to a service copy. Each process checks
    // its own verified package. Never accept a capability flag from the pipe.
    static readonly ConcurrentDictionary<EnginePackage,byte> FakeIpChecks=new();
    internal static bool VerifiedFakeIp(EnginePackage package)=>FakeIpChecks.ContainsKey(package);

    internal static async Task RequireFakeIp(EngineStore store,EnginePackage package,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(VerifiedFakeIp(package))return;
        if(TunSafety.CanTestFakeIp(package))
        {
            try
            {
                if(await CheckUdpReplies(store,package,ct))
                {
                    ct.ThrowIfCancellationRequested();
                    FakeIpChecks.TryAdd(package,0);
                    return;
                }
            }
            catch(Exception e) when(e is not OutOfMemoryException)
            {
                ct.ThrowIfCancellationRequested();
                throw new UserError("未能完成本机 UDP 回包检查，未启用 Fake-IP。",e);
            }
        }
        throw new UserError(TunSafety.UdpRisk){Incompatible=true};
    }

    // The stock SOCKS and TUN inbounds share Mihomo's UDP sender. Exercise
    // its reverse mapping without taking over a NIC or loading a user profile.
    // Two synthetic names resolve to one loopback echo socket. A single
    // client socket must receive both replies with the original Fake-IPs.
    internal static async Task<bool> CheckUdpReplies(EngineStore store,EnginePackage package,CancellationToken stop)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(stop);
        budget.CancelAfter(TimeSpan.FromSeconds(12));
        var ct=budget.Token;
        static UdpClient Local()
        {
            var udp=new UdpClient(AddressFamily.InterNetwork);
            try
            {
                udp.ExclusiveAddressUse=true;
                udp.Client.Bind(new IPEndPoint(IPAddress.Loopback,0));
                return udp;
            }
            catch{udp.Dispose();throw;}
        }
        using var echo=Local();
        using var sink=Local();
        int port=((IPEndPoint)echo.Client.LocalEndPoint!).Port;
        int resolver=((IPEndPoint)sink.Client.LocalEndPoint!).Port;
        int mixed=WindowsIntegration.FreePort(),api=WindowsIntegration.FreePort(after:mixed);
        int dns=WindowsIntegration.FreePort(after:api);
        if(dns==mixed)throw new IOException();
        string a="a"+Nonce()[..16],b="b"+Nonce()[..16],secret=Nonce();
        string body=$$"""
            mode: rule
            allow-lan: false
            bind-address: 127.0.0.1
            mixed-port: {{mixed}}
            external-controller: 127.0.0.1:{{api}}
            secret: '{{secret}}'
            ipv6: false
            geo-auto-update: false
            find-process-mode: off
            hosts:
              {{a}}.invalid: 127.0.0.1
              {{b}}.invalid: 127.0.0.1
            dns:
              enable: true
              listen: 127.0.0.1:{{dns}}
              enhanced-mode: fake-ip
              fake-ip-range: 198.18.0.1/16
              use-hosts: false
              use-system-hosts: false
              default-nameserver: [127.0.0.1]
              nameserver: ['127.0.0.1:{{resolver}}']
            rules:
              - AND,((NETWORK,UDP),(DST-PORT,{{port}}),(DOMAIN,{{a}}.invalid)),DIRECT
              - AND,((NETWORK,UDP),(DST-PORT,{{port}}),(DOMAIN,{{b}}.invalid)),DIRECT
              - MATCH,REJECT
            """;
        var plan=new EnginePlan(Catalog.Empty,body,mixed,api,secret){Probe=true};
        await using var worker=await PreparePlan(store,package,plan,ct);
        await worker.Start(ct);
        bool Owned()=>worker.Owns()&&WindowsIntegration.OwnsMixedPort(mixed,worker.Pid)&&
            WindowsIntegration.OwnsMixedPort(dns,worker.Pid);
        if(!Owned())throw new IOException();
        async Task<IPAddress> Lookup(string name)
        {
            using var udp=Local();
            udp.Connect(IPAddress.Loopback,dns);
            byte[] question=[..RandomNumberGenerator.GetBytes(2),1,0,0,1,0,0,0,0,0,0,
                (byte)name.Length,..Encoding.ASCII.GetBytes(name),7,.."invalid"u8,0,0,1,0,1];
            await udp.SendAsync(question,ct);
            byte[] reply=(await udp.ReceiveAsync(ct)).Buffer;
            if(DnsProbe.Parse(reply,question,1)!=(0,1)||reply[9]!=0||reply[11]!=0)
                throw new InvalidDataException();
            var ip=new IPAddress(reply.AsSpan(reply.Length-4));
            if(!IPNetwork.Parse("198.18.0.0/16").Contains(ip))throw new InvalidDataException();
            return ip;
        }
        var left=await Lookup(a);
        var right=await Lookup(b);
        if(left.Equals(right))throw new InvalidDataException();
        using var tcp=new TcpClient(AddressFamily.InterNetwork);
        await tcp.ConnectAsync(IPAddress.Loopback,mixed,ct);
        var stream=tcp.GetStream();
        await stream.WriteAsync(new byte[]{5,1,0},ct);
        var auth=new byte[2];await stream.ReadExactlyAsync(auth,ct);
        if(auth is not [5,0])throw new InvalidDataException();
        await stream.WriteAsync(new byte[]{5,3,0,1,0,0,0,0,0,0},ct);
        var ready=new byte[10];await stream.ReadExactlyAsync(ready,ct);
        if(ready is not [5,0,0,1,..]||((ready[8]<<8)|ready[9])!=mixed)throw new InvalidDataException();
        using var source=Local();
        source.Connect(IPAddress.Loopback,mixed);
        bool first=true;
        foreach(var ip in new[]{left,right,left,right})
        {
            byte[] nonce=RandomNumberGenerator.GetBytes(16);
            byte[] frame=[0,0,0,1,..ip.GetAddressBytes(),(byte)(port>>8),(byte)port,..nonce];
            // Mihomo binds the listeners before it starts forwarding.
            // Only the initial send may retry if the echo saw no traffic.
            UdpReceiveResult received;
            for(int attempt=0;;attempt++)
            {
                if(!Owned())throw new IOException();
                await source.SendAsync(frame,ct);
                using var wait=CancellationTokenSource.CreateLinkedTokenSource(ct);
                if(first&&attempt<2)wait.CancelAfter(350);
                try{received=await echo.ReceiveAsync(wait.Token);break;}
                catch(OperationCanceledException) when(first&&attempt<2&&!ct.IsCancellationRequested){}
            }
            first=false;
            if(!received.RemoteEndPoint.Address.Equals(IPAddress.Loopback)||!received.Buffer.SequenceEqual(nonce))
                throw new InvalidDataException();
            await echo.SendAsync(nonce,received.RemoteEndPoint,ct);
            byte[] reply=(await source.ReceiveAsync(ct)).Buffer;
            if(!Owned()||reply.Length!=frame.Length||!reply.AsSpan(0,4).SequenceEqual(frame.AsSpan(0,4))||
               !reply.AsSpan(8).SequenceEqual(frame.AsSpan(8)))throw new InvalidDataException();
            if(!reply.AsSpan(4,4).SequenceEqual(frame.AsSpan(4,4)))return false;
        }
        return true;
    }
}
