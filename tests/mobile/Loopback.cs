using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Collections.Concurrent;
using System.Threading.Tasks;

namespace OneClash.Tests;

// The emulator exposes the host loopback as 10.0.2.2. Never listen on the LAN.
public sealed class AndroidLoopback : IDisposable
{
    readonly TcpListener server=new TcpListener(IPAddress.Loopback,0);
    public int Port=>((IPEndPoint)server.LocalEndpoint).Port;
    public ConcurrentQueue<string> Ids {get;}=new ConcurrentQueue<string>();
    public AndroidLoopback(){server.Start();_=Run();}
    async Task Run()
    {
        while(true)
        try
        {
            using var c=await server.AcceptTcpClientAsync();
            using var stream=c.GetStream();
            using var reader=new StreamReader(stream);
            var line=await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3));
            if(line==null||!line.StartsWith("GET /vpn/",StringComparison.Ordinal))continue;
            while(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3)) is { Length:>0 }){}
            Ids.Enqueue(line.Split(' ')[1]);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Length: 6\r\n\r\nDIRECT"));
        }
        catch(ObjectDisposedException){return;}
        catch(SocketException){return;}
        catch(IOException){}
        catch(TimeoutException){}
    }
    public void Dispose(){server.Stop();}
}
