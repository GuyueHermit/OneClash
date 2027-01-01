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

// Only echoes ten numbered datagrams for each controlled experiment.
// Exclusive binding makes a competing local service an explicit test error.
public sealed class AndroidUdpEcho : IDisposable
{
    readonly UdpClient[] workers=new UdpClient[2];
    public string Ticket {get;}=Guid.NewGuid().ToString("N").Substring(0,12);
    public ConcurrentQueue<string> Packets {get;}=new ConcurrentQueue<string>();
    public AndroidUdpEcho():this(false){}
    public AndroidUdpEcho(bool standardOnly)
    {
        try
        {
            for(int i=standardOnly?1:0;i<2;i++)
            {
                int port=i==0?443:3478;
                var socket=workers[i]=new UdpClient(AddressFamily.InterNetwork);
                socket.ExclusiveAddressUse=true;
                socket.Client.Bind(new IPEndPoint(IPAddress.Loopback,port));
                _=Echo(socket,port);
            }
        }
        catch{Dispose();throw;}
    }
    async Task Echo(UdpClient socket,int port)
    {
        try
        {
            while(true)
            {
                var received=await socket.ReceiveAsync();
                if(!IPAddress.IsLoopback(received.RemoteEndPoint.Address)||received.Buffer.Length is not (14 or 16))continue;
                string id=Encoding.ASCII.GetString(received.Buffer);
                if(!id.StartsWith(Ticket,StringComparison.Ordinal))continue;
                if(id.Length==14){
                    if(!"abcdef".Contains(id[12])||!char.IsAsciiDigit(id[13]))continue;
                }else if(port!=3478||id[12]!='r'||!char.IsAsciiDigit(id[13])||!char.IsAsciiDigit(id[14])||
                    !char.IsAsciiDigit(id[15])||(id[13]-'0')*10+id[14]-'0'>22)continue;
                Packets.Enqueue(id.Substring(12)+"@"+port+"/"+received.RemoteEndPoint.Port);
                await socket.SendAsync(received.Buffer,received.RemoteEndPoint);
            }
        }
        catch(ObjectDisposedException){}
        catch(SocketException){}
    }
    public void Dispose(){foreach(var client in workers)client?.Dispose();}
}
