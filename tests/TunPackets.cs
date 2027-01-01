using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static readonly IPAddress AlternateLoopback=IPAddress.Parse("127.0.0.2");
    static UdpClient LocalUdp(IPAddress ip,int port)
    {
        var socket=new UdpClient(AddressFamily.InterNetwork);
        try
        {
            socket.ExclusiveAddressUse=true;
            socket.Client.Bind(new IPEndPoint(ip,port));
            return socket;
        }
        catch{socket.Dispose();throw;}
    }
    sealed class ControlledResolver : IAsyncDisposable
    {
        readonly UdpClient udp=LocalUdp(IPAddress.Loopback,0);
        readonly CancellationTokenSource lifetime=new();
        readonly Task worker;
        public readonly TaskCompletionSource Requested=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Address=>udp.Client.LocalEndPoint!.ToString()!;
        public ControlledResolver()=>worker=Receive();

        async Task Receive()
        {
            var ct=lifetime.Token;
            var delayed=new List<Task>();
            try
            {
                while(!ct.IsCancellationRequested)
                {
                    var packet=await udp.ReceiveAsync(ct);
                    byte[] bytes=packet.Buffer;
                    if(!IPAddress.IsLoopback(packet.RemoteEndPoint.Address)||bytes.Length<17||
                       bytes[4]!=0||bytes[5]!=1)continue;
                    var labels=new List<string>();int offset=12;
                    while(offset<bytes.Length&&bytes[offset] is >0 and <64&&offset+bytes[offset]<bytes.Length)
                    {
                        int n=bytes[offset++];labels.Add(Encoding.ASCII.GetString(bytes,offset,n));offset+=n;
                    }
                    if(offset+5>bytes.Length||bytes[offset]!=0)continue;
                    string host=string.Join('.',labels).ToLowerInvariant();
                    bool a=bytes[offset+1]==0&&bytes[offset+2]==1&&bytes[offset+3]==0&&bytes[offset+4]==1;
                    byte[] response=bytes[..(offset+5)];
                    response[2]=0x81;response[3]=0x80;Array.Clear(response,6,6);
                    if(a&&host is "fast.oneclash.invalid" or "slow.oneclash.invalid" or "left.oneclash.invalid" or "right.oneclash.invalid" or "also.oneclash.invalid")
                    {
                        response[7]=1;
                        response=[..response,0xc0,12,0,1,0,1,0,0,0,60,0,4,127,0,0,(byte)(host.StartsWith("right.")?2:1)];
                    }
                    if(a&&host=="slow.oneclash.invalid")
                    {
                        Requested.TrySetResult();
                        if(delayed.Count<20)delayed.Add(Hold(response,packet.RemoteEndPoint,ct));
                    }
                    else await udp.SendAsync(response,packet.RemoteEndPoint,ct);
                }
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested){}
            finally
            {
                Release.TrySetResult();
                try{await Task.WhenAll(delayed);}catch(OperationCanceledException) when(ct.IsCancellationRequested){}
            }
        }
        async Task Hold(byte[] response,IPEndPoint remote,CancellationToken ct)
        {
            await Release.Task.WaitAsync(ct);
            await udp.SendAsync(response,remote,ct);
        }
        public async ValueTask DisposeAsync()
        {
            lifetime.Cancel();
            try{await worker;}
            finally{udp.Dispose();lifetime.Dispose();}
        }
    }
    static async Task<IPAddress> LookupFake(int dns,string label,CancellationToken ct)
    {
        using var udp=LocalUdp(IPAddress.Loopback,0);
        udp.Connect(IPAddress.Loopback,dns);
        byte[] q=[(byte)Random.Shared.Next(256),(byte)Random.Shared.Next(256),1,0,0,1,0,0,0,0,0,0,
            (byte)label.Length,..Encoding.ASCII.GetBytes(label),8,.."oneclash"u8,7,.."invalid"u8,0,0,1,0,1];
        await udp.SendAsync(q,ct);
        byte[] response=(await udp.ReceiveAsync(ct)).Buffer;
        if(DnsProbe.Parse(response,q,1)!=(0,1)||response[7]!=1||response[9]!=0||response[11]!=0)
            throw new InvalidDataException();
        var ip=new IPAddress(response.AsSpan(response.Length-4));
        if(!IPNetwork.Parse("198.18.0.0/16").Contains(ip))throw new InvalidDataException();
        return ip;
    }
    // DNS over TCP permits multiple length-prefixed queries on one stream.
    // Recycle after 50 replies to bound the number of local TIME_WAIT sockets.
    sealed class DnsBatch(int port) : IDisposable
    {
        TcpClient? connection;
        int queries;
        public async Task<byte[]> Exchange(byte[] q,CancellationToken ct)
        {
            if(q.Length>255)throw new InvalidDataException();
            if(connection==null||queries==50)
            {
                connection?.Dispose();
                connection=new TcpClient(AddressFamily.InterNetwork);
                await connection.ConnectAsync(IPAddress.Loopback,port,ct);
                queries=0;
            }
            var stream=connection.GetStream();
            byte[] framed=[0,(byte)q.Length,..q];
            await stream.WriteAsync(framed,ct);
            byte[] length=new byte[2];await stream.ReadExactlyAsync(length,ct);
            var response=new byte[BinaryPrimitives.ReadUInt16BigEndian(length)];
            await stream.ReadExactlyAsync(response,ct);
            queries++;return response;
        }
        public async Task<(int Code,int Count)> Ask(ushort type,CancellationToken ct)
        {
            var name=Encoding.ASCII.GetBytes("oc-"+Guid.NewGuid().ToString("N"));
            byte[] q=[(byte)Random.Shared.Next(256),(byte)Random.Shared.Next(256),1,0,0,1,0,0,0,0,0,0,
                (byte)name.Length,..name,7,.."invalid"u8,0,0,(byte)type,0,1];
            return DnsProbe.Parse(await Exchange(q,ct),q,type);
        }
        public void Dispose()=>connection?.Dispose();
    }
    static async Task<int> SocksRequest(NetworkStream stream,int port,bool udp,CancellationToken ct)
    {
        await stream.WriteAsync(new byte[]{5,1,0},ct);
        byte[] choice=new byte[2];await stream.ReadExactlyAsync(choice,ct);
        if(choice is not [5,0])throw new InvalidDataException();
        byte[] request=udp?[5,3,0,1,0,0,0,0,0,0]:[5,1,0,1,127,0,0,1,(byte)(port>>8),(byte)port];
        await stream.WriteAsync(request,ct);
        byte[] reply=new byte[10];await stream.ReadExactlyAsync(reply,ct);
        if(reply is not [5,0,0,1,..])throw new InvalidDataException();
        if(udp&&!(reply is [..,0,0,0,0,_,_] or [..,127,0,0,1,_,_]))throw new InvalidDataException();
        return BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(8));
    }
    internal sealed record EchoPacket(int Number,int Source,int Destination);
    internal sealed record DatagramReply(int Number,string Address,int Port);
    internal sealed record UdpEvidence(int LocalPort,string First,string Second,int Port,bool SlowObserved,
        EchoPacket[] AtDestination,int[] WhileHeld,int[] Returned,int[] WrongSource,int[] Missing,int Invalid,
        double HoldMs,bool Passed,DatagramReply[] Replies);
    static async Task<UdpEvidence> CheckDatagrams(ControlledResolver resolver,int dns,int mixed,string scenario,CancellationToken token)
    {
        bool held=scenario=="shared-443",literal=scenario=="literal-443",split=scenario=="shared-mixed";
        bool shared=held||scenario is "shared-fast" or "shared-3478";
        int remote=scenario.EndsWith("-3478",StringComparison.Ordinal)?3478:443;
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(15000);var ct=budget.Token;
        var first=literal?IPAddress.Loopback:await LookupFake(dns,held?"fast":"left",ct);
        var second=literal?AlternateLoopback:await LookupFake(dns,held?"slow":shared||split?"also":"right",ct);
        if(first.Equals(second))throw new InvalidDataException();
        using var primary=LocalUdp(IPAddress.Loopback,remote);
        using var secondary=shared?null:split?LocalUdp(IPAddress.Loopback,3478):LocalUdp(AlternateLoopback,remote);
        using var control=new TcpClient(AddressFamily.InterNetwork);
        await control.ConnectAsync(IPAddress.Loopback,mixed,ct);
        int relay=await SocksRequest(control.GetStream(),0,true,ct);
        if(relay!=mixed)throw new InvalidDataException();
        using var source=LocalUdp(IPAddress.Loopback,0);
        source.Connect(IPAddress.Loopback,relay);
        int localPort=((IPEndPoint)source.Client.LocalEndPoint!).Port;
        byte[] nonce=Guid.NewGuid().ToByteArray();
        var receipts=new ConcurrentQueue<EchoPacket>();
        async Task Echo(UdpClient udp,int target)
        {
            try
            {
                while(!ct.IsCancellationRequested)
                {
                    var packet=await udp.ReceiveAsync(ct);
                    if(!IPAddress.IsLoopback(packet.RemoteEndPoint.Address)||packet.Buffer.Length!=17||
                        !packet.Buffer.AsSpan(0,16).SequenceEqual(nonce))continue;
                    receipts.Enqueue(new(packet.Buffer[16],packet.RemoteEndPoint.Port,target));
                    await udp.SendAsync(packet.Buffer,packet.RemoteEndPoint,ct);
                }
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        }
        var echoes=Task.WhenAll(Echo(primary,1),secondary==null?Task.CompletedTask:Echo(secondary,2));
        IPAddress Target(int number)=>number is 1 or 8 or 9?second:first;
        int TargetPort(int number)=>split&&Target(number).Equals(second)?3478:remote;
        var replies=new List<DatagramReply>();
        async Task Send(byte n)
        {
            byte[] packet=[0,0,0,1,..Target(n).GetAddressBytes(),(byte)(TargetPort(n)>>8),(byte)TargetPort(n),..nonce,n];
            await source.SendAsync(packet,ct);
        }
        int invalid=0;
        var numbers=new List<int>();var wrong=new List<int>();
        async Task Collect(int count,int limit)
        {
            using var wait=CancellationTokenSource.CreateLinkedTokenSource(ct);
            wait.CancelAfter(limit);
            while(numbers.Count<count)
            {
                byte[] packet;
                try{packet=(await source.ReceiveAsync(wait.Token)).Buffer;}
                catch(OperationCanceledException) when(!ct.IsCancellationRequested){return;}
                if(packet.Length!=27||packet is not [0,0,0,1,..]||!packet.AsSpan(10,16).SequenceEqual(nonce))
                {invalid++;continue;}
                int n=packet[26];numbers.Add(n);
                var address=new IPAddress(packet.AsSpan(4,4));
                int actual=BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(8));
                replies.Add(new(n,address.ToString(),actual));
                if(!address.Equals(Target(n))||actual!=TargetPort(n))wrong.Add(n);
            }
        }
        try
        {
            await Send(0);await Collect(1,2000);
            await Send(1);
            bool observed=false;
            if(held)
            {
                try{await resolver.Requested.Task.WaitAsync(TimeSpan.FromMilliseconds(1200),ct);observed=true;}
                catch(TimeoutException){}
            }
            var watch=Stopwatch.StartNew();
            for(byte n=2;n<=6;n++)await Send(n);
            await Collect(held?6:7,1000);
            int[] during=[..numbers];
            double hold=Math.Round(watch.Elapsed.TotalMilliseconds,3);
            resolver.Release.TrySetResult();
            await Collect(7,3000);
            for(byte n=7;n<=9;n++)await Send(n);
            await Collect(10,2000);
            var packets=receipts.ToArray();
            int[] all=[..Enumerable.Range(0,10)];
            bool Ordered(IEnumerable<int> sequence)=>sequence.Where(n=>Target(n).Equals(first)).SequenceEqual([0,2,3,4,5,6,7])&&
                sequence.Where(n=>Target(n).Equals(second)).SequenceEqual([1,8,9]);
            bool ok=invalid==0&&wrong.Count==0&&numbers.Count==10&&packets.Length==10&&Ordered(numbers)&&
                Ordered(packets.Select(p=>p.Number))&&packets.All(p=>p.Destination==(shared||Target(p.Number).Equals(first)?1:2))&&
                (!held||observed&&during.SequenceEqual([0,2,3,4,5,6]));
            return new(localPort,first.ToString(),second.ToString(),remote,observed,packets,during,[..numbers],[..wrong],
                [..all.Except(numbers)],invalid,hold,ok,[..replies]);
        }
        finally{resolver.Release.TrySetResult();budget.Cancel();await echoes;}
    }

    internal sealed record TcpEvidence(int Attempts,int Successes,int Timeouts,int Errors,int Misdelivered,int OsRejected,
        int SameSource,int TimeWait,int[] Delivered,double? RecoveryMs,bool Retried,double MaxMs);
    static async Task<TcpEvidence> CheckConnections(int mixed,string close,CancellationToken token)
    {
        bool reuse=close!="fresh",passive=close=="passive-reuse";
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        lifetime.CancelAfter(TimeSpan.FromMinutes(5));
        using var server=new TcpListener(IPAddress.Loopback,0);
        server.ExclusiveAddressUse=true;server.Start();
        int target=((IPEndPoint)server.LocalEndpoint).Port;
        byte[] nonce=Guid.NewGuid().ToByteArray();
        var delivered=new ConcurrentQueue<int>();
        async Task Echo()
        {
            while(!lifetime.IsCancellationRequested)
            {
                try
                {
                    using var tcp=await server.AcceptTcpClientAsync(lifetime.Token);
                    var stream=tcp.GetStream();byte[] frame=new byte[17];
                    using var request=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    request.CancelAfter(1500);
                    await stream.ReadExactlyAsync(frame,request.Token);
                    if(!frame.AsSpan(0,16).SequenceEqual(nonce))continue;
                    delivered.Enqueue(frame[16]);
                    await stream.WriteAsync(frame,request.Token);
                    if(passive)tcp.Client.Shutdown(SocketShutdown.Send);
                    if(await stream.ReadAsync(frame,request.Token)!=0)throw new IOException();
                }
                catch(Exception e) when(e is IOException or OperationCanceledException or SocketException){}
            }
        }
        var echo=Echo();
        int port=0,ok=0,timeout=0,errors=0,wrong=0,denied=0,repeated=0,wait=0;
        double max=0;Stopwatch? recovering=null;double? recovery=null;
        bool retried=false;
        bool InTimeWait()=>IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections().Any(c=>
            c.State==TcpState.TimeWait&&c.LocalEndPoint.Port==port&&c.RemoteEndPoint.Port==mixed&&
            c.LocalEndPoint.Address.Equals(IPAddress.Loopback)&&c.RemoteEndPoint.Address.Equals(IPAddress.Loopback));
        const int attempts=20;
        try
        {
            for(byte n=0;n<attempts;n++)
            {
                var watch=Stopwatch.StartNew();
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                deadline.CancelAfter(1500);
                var ct=deadline.Token;
                try
                {
                    using var tcp=new TcpClient(AddressFamily.InterNetwork);
                    if(reuse)tcp.Client.SetSocketOption(SocketOptionLevel.Socket,SocketOptionName.ReuseAddress,true);
                    tcp.Client.Bind(new IPEndPoint(IPAddress.Loopback,reuse?port:0));
                    int now=((IPEndPoint)tcp.Client.LocalEndPoint!).Port;
                    await tcp.ConnectAsync(IPAddress.Loopback,mixed,ct);
                    if(now==port)repeated++;
                    port=now;
                    var stream=tcp.GetStream();await SocksRequest(stream,target,false,ct);
                    byte[] frame=[..nonce,n],reply=new byte[17];
                    await stream.WriteAsync(frame,ct);
                    if(!passive)tcp.Client.Shutdown(SocketShutdown.Send);
                    await stream.ReadExactlyAsync(reply,ct);
                    if(!reply.SequenceEqual(frame)||!delivered.Contains(n)||await stream.ReadAsync(reply,ct)!=0)wrong++;
                    else ok++;
                    if(recovering!=null){recovery=recovering.Elapsed.TotalMilliseconds;recovering=null;}
                }
                catch(SocketException e) when(e.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AddressNotAvailable or SocketError.AccessDenied)
                {denied++;recovering??=Stopwatch.StartNew();}
                catch(OperationCanceledException) when(!lifetime.IsCancellationRequested){timeout++;recovering??=Stopwatch.StartNew();}
                catch(Exception e) when(e is IOException or SocketException or InvalidDataException){errors++;recovering??=Stopwatch.StartNew();}
                max=Math.Max(max,watch.Elapsed.TotalMilliseconds);
                if(reuse&&port>0&&InTimeWait())wait++;
            }
            if(close=="active-timewait"&&port>0&&recovering!=null&&wait!=0)
            {
                while(InTimeWait()&&recovering.Elapsed.TotalSeconds<265)await Task.Delay(500,lifetime.Token);
                if(!InTimeWait())
                {
                    // An independent numbered echo must succeed after the OS
                    // releases the tuple. Table disappearance is not recovery.
                    using var tcp=new TcpClient(AddressFamily.InterNetwork){ExclusiveAddressUse=true};
                    using var limit=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    limit.CancelAfter(2000);var ct=limit.Token;
                    tcp.Client.Bind(new IPEndPoint(IPAddress.Loopback,port));
                    await tcp.ConnectAsync(IPAddress.Loopback,mixed,ct);
                    var stream=tcp.GetStream();
                    await SocksRequest(stream,target,false,ct);
                    byte[] frame=[..nonce,255],reply=new byte[17];
                    await stream.WriteAsync(frame,ct);
                    tcp.Client.Shutdown(SocketShutdown.Send);
                    await stream.ReadExactlyAsync(reply,ct);
                    if(!frame.SequenceEqual(reply)||!delivered.Contains(255)||await stream.ReadAsync(reply,ct)!=0)wrong++;
                    else{recovery=Math.Round(recovering.Elapsed.TotalMilliseconds,3);retried=true;}
                }
            }
        }
        finally{lifetime.Cancel();await echo;}
        return new(attempts,ok,timeout,errors,wrong,denied,repeated,wait,delivered.ToArray(),recovery,retried,Math.Round(max,3));
    }
}
