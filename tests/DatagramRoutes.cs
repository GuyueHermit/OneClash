using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;

namespace OneClash.Tests;

internal static partial class Program
{
    // Neither recorder forwards traffic. Each acknowledges only a run-specific
    // loopback test datagram and marks the response with its own identity.
    internal sealed record UdpArrival(int Number,int Source,int Address,int Receiver);
    internal sealed record UdpRoute(int[] Sources,UdpArrival[] Arrivals,UdpArrival[] Replies)
    {
        internal static readonly byte[][] Pairs=[[3,3],[4,4],[3,4,3,4],[4,3,4,3]];
        public bool Confirm(bool mixed)
        {
            if(Sources.Length!=4||Sources.Any(p=>p is <1 or >65535)||Sources.Distinct().Count()!=4)return false;
            int first=mixed?4:0,last=mixed?12:4;
            var expected=Pairs.SelectMany((group,i)=>group.Select(id=>(id,port:Sources[i]))).ToArray();
            bool Valid(UdpArrival[] frames,bool echoed)
            {
                var part=frames.Where(f=>f.Number>=first&&f.Number<last).ToArray();
                return frames.All(f=>f.Number is >=0 and <12)&&part.Select(f=>f.Number).SequenceEqual(Enumerable.Range(first,last-first))&&
                    part.All(f=>f.Address==expected[f.Number].id&&f.Receiver==f.Address&&f.Source is >0 and <=65535&&
                        (!echoed||f.Source==expected[f.Number].port));
            }
            return Valid(Arrivals,false)&&Valid(Replies,true);
        }
    }

    sealed class DatagramReceiver : IAsyncDisposable
    {
        readonly TcpListener listener=new(IPAddress.Loopback,0);
        readonly UdpClient socket=LocalUdp(IPAddress.Loopback,0);
        readonly CancellationTokenSource lifetime=new();
        readonly Task worker;
        internal int Port=>((IPEndPoint)listener.LocalEndpoint).Port;
        internal DatagramReceiver(byte id,byte[] nonce,ConcurrentQueue<UdpArrival> arrivals)
        {
            listener.ExclusiveAddressUse=true;
            listener.Start();
            worker=Task.WhenAll(Serve(lifetime.Token),Receive(id,nonce,arrivals,lifetime.Token));
        }
        async Task Serve(CancellationToken ct)
        {
            int port=((IPEndPoint)socket.Client.LocalEndPoint!).Port;
            var controls=new List<TcpClient>();
            try
            {
                while(!ct.IsCancellationRequested)
                {
                    var peer=await listener.AcceptTcpClientAsync(ct);
                    controls.Add(peer);
                    if(controls.Count>40)throw new InvalidDataException();
                    var stream=peer.GetStream();
                    byte[] greeting=new byte[3],request=new byte[10];
                    await stream.ReadExactlyAsync(greeting,ct);
                    if(greeting is not [5,1,0])throw new InvalidDataException();
                    await stream.WriteAsync(new byte[]{5,0},ct);
                    await stream.ReadExactlyAsync(request,ct);
                    if(request is not [5,3,0,1,..])throw new InvalidDataException();
                    await stream.WriteAsync(new byte[]{5,0,0,1,127,0,0,1,(byte)(port>>8),(byte)port},ct);
                }
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested){}
            finally{foreach(var peer in controls)peer.Dispose();}
        }
        async Task Receive(byte id,byte[] nonce,ConcurrentQueue<UdpArrival> arrivals,CancellationToken ct)
        {
            try
            {
                while(!ct.IsCancellationRequested)
                {
                    var packet=await socket.ReceiveAsync(ct);
                    var data=packet.Buffer;
                    if(!IPAddress.IsLoopback(packet.RemoteEndPoint.Address)||data is not [0,0,0,1,127,0,0,_,1,187,..]||
                        data.Length!=28||!data.AsSpan(10,16).SequenceEqual(nonce))continue;
                    arrivals.Enqueue(new(data[26],packet.RemoteEndPoint.Port,data[7],id));
                    data[27]=id;
                    await socket.SendAsync(data,packet.RemoteEndPoint,ct);
                }
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        }
        public async ValueTask DisposeAsync()
        {
            lifetime.Cancel();
            try{await worker;}
            finally{socket.Dispose();listener.Dispose();lifetime.Dispose();}
        }
    }

    static async Task<UdpRoute> CheckUdpRules(int mixed,byte[] nonce,ConcurrentQueue<UdpArrival> arrivals,CancellationToken ct)
    {
        var sources=new List<UdpClient>();var ports=new List<int>();var replies=new List<UdpArrival>();
        byte number=0;
        try
        {
            // Keep all four senders bound so that the OS cannot recycle one.
            foreach(var pair in UdpRoute.Pairs)
            {
                using var association=new TcpClient(AddressFamily.InterNetwork);
                await association.ConnectAsync(IPAddress.Loopback,mixed,ct);
                if(await SocksRequest(association.GetStream(),0,true,ct)!=mixed)throw new InvalidDataException();
                var sender=LocalUdp(IPAddress.Loopback,0);sources.Add(sender);
                sender.Connect(IPAddress.Loopback,mixed);
                int port=((IPEndPoint)sender.Client.LocalEndPoint!).Port;ports.Add(port);
                foreach(byte target in pair)
                {
                    byte[] message=[0,0,0,1,127,0,0,target,1,187,..nonce,number++,0];
                    await sender.SendAsync(message,ct);
                    using var reply=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    reply.CancelAfter(1500);
                    try
                    {
                        var data=(await sender.ReceiveAsync(reply.Token)).Buffer;
                        if(data is not [0,0,0,1,127,0,0,_,1,187,..]||data.Length!=28||
                            !data.AsSpan(10,16).SequenceEqual(nonce))throw new InvalidDataException();
                        replies.Add(new(data[26],port,data[7],data[27]));
                    }
                    catch(OperationCanceledException) when(!ct.IsCancellationRequested){}
                }
            }
            return new([..ports],arrivals.ToArray(),[..replies]);
        }
        finally{foreach(var source in sources)source.Dispose();}
    }
}
