using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task<int> TunNativeChecks(Vault vault,string nativeCache,string outputFolder)
    {
        if(WindowsIntegration.IsAdministrator)return 2;
        Directory.CreateDirectory(outputFolder);
        using var sink=new StreamWriter(File.Open(Path.Combine(outputFolder,"tun-native.jsonl"),
            FileMode.CreateNew,FileAccess.Write,FileShare.Read)){AutoFlush=true};
        var kits=ReplayReleases();
        if(kits.Length!=2)return 2;
        var prepared=new List<EnginePackage>();
        var store=new EngineStore(vault);
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var ct=deadline.Token;
        bool failed=false,missing=false;
        foreach(var release in kits)
        {
            var file=Path.Combine(nativeCache,"mihomo-"+release.Tag,release.Asset);
            if(!File.Exists(file)){missing=true;continue;}
            try
            {
                var pkg=await Replay(store,release,file,ct);
                await TunSafety.VerifyInstallation(store,pkg,ct);
                foreach(var stack in new[]{"mixed","system","gvisor"})
                {
                    var profile=Single("proxies: [{ name: B, type: socks5, server: 127.0.0.1, port: 9, udp: true }]");
                    var prefs=new Preferences{Transport=Transport.Tun,TunStack=stack};
                    await using var check=await EngineWorker.Prepare(store,pkg,profile,prefs,ct);
                    var data=YamlTools.Read(check.Plan.Text);
                    if(data.Map("tun")?.Text("enable")!="false"||data.Text("mixed-port")!="0")throw new InvalidDataException();
                }
                prepared.Add(pkg);
                sink.WriteLine(JsonSerializer.Serialize(new{release.Tag,pkg.Digest,release.Sha256,scope="offline-preflight"}));
            }
            catch(Exception error){Console.WriteLine(error is UserError?error.Message:error.GetType().Name);failed=true;}
        }
        if(failed)return 1;
        if(missing||prepared.Count!=2)return 2;
        return await TunLifecycle(vault,store,prepared,sink);
    }
    static async Task ThroughSelectedProxy(TcpListener selected,int mixed,int target,bool udp,CancellationToken token)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(6000);
        var ct=deadline.Token;
        byte[] request=Guid.NewGuid().ToByteArray(),response=[..request,..Guid.NewGuid().ToByteArray()];
        byte[] remote=[1,127,0,0,1,(byte)(target>>8),(byte)target];
        async Task Serve()
        {
            using var connection=await selected.AcceptTcpClientAsync(ct);
            var stream=connection.GetStream();
            byte[] header=new byte[2];await stream.ReadExactlyAsync(header,ct);
            if(header[0]!=5||header[1]==0)throw new InvalidDataException();
            byte[] methods=new byte[header[1]];await stream.ReadExactlyAsync(methods,ct);
            if(!methods.Contains((byte)0))throw new InvalidDataException();
            await stream.WriteAsync(new byte[]{5,0},ct);
            byte[] command=new byte[4];await stream.ReadExactlyAsync(command,ct);
            if(command[0]!=5||command[1]!=(udp?3:1)||command[2]!=0||command[3] is not (1 or 4))
                throw new InvalidDataException();
            byte[] address=new byte[command[3]==1?6:18];await stream.ReadExactlyAsync(address,ct);
            if(!udp)
            {
                if(!address.AsSpan().SequenceEqual(remote.AsSpan(1)))throw new InvalidDataException();
                await stream.WriteAsync(new byte[]{5,0,0,1,127,0,0,1,0,1},ct);
                byte[] frame=new byte[request.Length];await stream.ReadExactlyAsync(frame,ct);
                if(!frame.SequenceEqual(request))throw new InvalidDataException();
                await stream.WriteAsync(response,ct);
                return;
            }
            using var exit=LocalUdp(IPAddress.Loopback,0);
            int port=((IPEndPoint)exit.Client.LocalEndPoint!).Port;
            await stream.WriteAsync(new byte[]{5,0,0,1,127,0,0,1,(byte)(port>>8),(byte)port},ct);
            var wire=await exit.ReceiveAsync(ct);
            byte[] expected=[0,0,0,..remote,..request];
            if(!wire.Buffer.SequenceEqual(expected)||!IPAddress.IsLoopback(wire.RemoteEndPoint.Address))throw new InvalidDataException();
            byte[] answer=[0,0,0,..remote,..response];
            await exit.SendAsync(answer,wire.RemoteEndPoint,ct);
            // Keep the association alive until the reply clears the relay.
            await Task.Delay(120,ct);
        }
        async Task ClientSide()
        {
            using var tcp=new TcpClient(AddressFamily.InterNetwork);
            await tcp.ConnectAsync(IPAddress.Loopback,mixed,ct);
            var stream=tcp.GetStream();
            int relay=await SocksRequest(stream,target,udp,ct);
            if(udp)
            {
                using var source=LocalUdp(IPAddress.Loopback,0);
                source.Connect(IPAddress.Loopback,relay);
                byte[] frame=[0,0,0,..remote,..request];
                await source.SendAsync(frame,ct);
                var reply=await source.ReceiveAsync(ct);
                byte[] expected=[0,0,0,..remote,..response];
                if(!reply.Buffer.SequenceEqual(expected))throw new InvalidDataException();
            }
            else
            {
                await stream.WriteAsync(request,ct);
                byte[] actual=new byte[response.Length];await stream.ReadExactlyAsync(actual,ct);
                if(!actual.SequenceEqual(response))throw new InvalidDataException();
            }
        }
        await Task.WhenAll(Serve(),ClientSide());
    }
}
