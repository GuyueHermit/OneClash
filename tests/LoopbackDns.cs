using System.Net;
using System.Net.Sockets;
using System.Text;

namespace OneClash.Tests;

// One deterministic .invalid name, no upstream resolver and no machine settings.
internal sealed class LoopbackDns : IAsyncDisposable
{
    readonly UdpClient udp=new(new IPEndPoint(IPAddress.Loopback,0));
    readonly CancellationTokenSource lifetime=new();
    readonly Task read;
    int answered;
    public int Count=>Volatile.Read(ref answered);
    public string Address=>udp.Client.LocalEndPoint!.ToString()!;
    public LoopbackDns()=>read=Loop();

    async Task Loop()
    {
        byte[] expected=Encoding.ASCII.GetBytes("\x0eprobe-resolver\x07invalid\0");
        try
        {
            while(!lifetime.IsCancellationRequested)
            {
                var query=await udp.ReceiveAsync(lifetime.Token);
                byte[] packet=query.Buffer;
                int qend=12+expected.Length+4;
                if(packet.Length<qend||!IPAddress.IsLoopback(query.RemoteEndPoint.Address)||
                    packet[4]!=0||packet[5]!=1||!packet.AsSpan(12,expected.Length).SequenceEqual(expected))continue;
                bool ipv4=packet[qend-4]==0&&packet[qend-3]==1;
                byte[] reply=packet.AsSpan(0,qend).ToArray();
                reply[2]=0x81;reply[3]=0x80;
                Array.Clear(reply,6,6);
                if(ipv4)
                {
                    reply[7]=1;
                    reply=[..reply,0xc0,0x0c,0,1,0,1,0,0,0,1,0,4,127,0,0,1];
                    Interlocked.Increment(ref answered);
                }
                await udp.SendAsync(reply,query.RemoteEndPoint,lifetime.Token);
            }
        }
        catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
    }
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        try{await read;}
        finally{udp.Dispose();lifetime.Dispose();}
    }
}
