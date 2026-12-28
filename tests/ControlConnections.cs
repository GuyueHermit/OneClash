using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task CheckControlConnections()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var ct=deadline.Token;
        static Task<IPAddress[]> Both(AddressFamily family,CancellationToken _)=>
            Task.FromResult<IPAddress[]>([family==AddressFamily.InterNetwork?IPAddress.Loopback:IPAddress.IPv6Loopback]);
        static Task<Stream> Ok(IPAddress[] ips,CancellationToken _)=>
            Task.FromResult<Stream>(new MemoryStream([(byte)(ips[0].AddressFamily==AddressFamily.InterNetwork?4:6)]));
        static Task<Stream> Refuse()=>Task.FromException<Stream>(new SocketException((int)SocketError.ConnectionRefused));

        var missing=new TaskCompletionSource<IPAddress[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<IPAddress[]> Delayed(AddressFamily family,CancellationToken token)
        {
            if(family==AddressFamily.InterNetwork)return [IPAddress.Loopback];
            try{return await missing.Task.WaitAsync(token);}
            finally{stopped.TrySetResult();}
        }
        using(var connection=await ControlConnection.Race(Delayed,Ok,ct))
        {
            await stopped.Task.WaitAsync(ct);
            Expect(connection.ReadByte()==4&&!missing.Task.IsCompleted,"a stalled AAAA lookup never blocks a usable IPv4 route");
        }
        using(var connection=await ControlConnection.Race((family,token)=>family==AddressFamily.InterNetwork
            ? Task.FromResult(Array.Empty<IPAddress>()):Both(family,token),Ok,ct))
            Expect(connection.ReadByte()==6,"an IPv6-only endpoint remains usable");
        using(var connection=await ControlConnection.Race(Both,
            (ips,token)=>ips[0].AddressFamily==AddressFamily.InterNetworkV6?Refuse():Ok(ips,token),ct))
            Expect(connection.ReadByte()==4,"an IPv6 connection refusal allows IPv4 without an HTTP retry");
        using(var connection=await ControlConnection.Race((family,token)=>
            family==AddressFamily.InterNetworkV6?throw new SocketException((int)SocketError.HostNotFound):Both(family,token),Ok,ct))
            Expect(connection.ReadByte()==4,"a failed address family does not mask a successful one");

        var slow=new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
        using(var connection=await ControlConnection.Race(Both,(ips,token)=>
            ips[0].AddressFamily==AddressFamily.InterNetworkV6?slow.Task:Ok(ips,token),ct))
        {
            using var late=new MemoryStream();
            slow.SetResult(late);
            while(late.CanRead)await Task.Delay(5,ct);
            Expect(connection.ReadByte()==4,"a late socket is closed and cannot replace the chosen stream");
        }
        try
        {
            using var stream=await ControlConnection.Race(Both,(_,_)=>Refuse(),ct);
            throw new Exception("all refused");
        }
        catch(SocketException){Expect(true,"two failed families report a transport error");}

        using(var cancel=CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var pending=ControlConnection.Race((_,token)=>missing.Task.WaitAsync(token),Ok,cancel.Token);
            cancel.Cancel();
            try{using var unused=await pending;throw new Exception("cancelled request connected");}
            catch(OperationCanceledException){Expect(true,"cancel stops waiting for both address families");}
            try
            {
                using var unused=await ControlConnection.Race((_,_)=>throw new Exception("queried after cancel"),Ok,cancel.Token);
                throw new Exception("ignored cancellation");
            }
            catch(OperationCanceledException){Expect(true,"pre-cancelled requests send no DNS query");}
        }

        var late1=new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
        var late2=new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
        using(var cancel=CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            int attempts=0;
            var pending=ControlConnection.Race(Both,(ips,token)=>
            {
                Interlocked.Increment(ref attempts);
                return ips[0].AddressFamily==AddressFamily.InterNetworkV6?late1.Task:late2.Task;
            },cancel.Token);
            while(Volatile.Read(ref attempts)<2)await Task.Delay(5,ct);
            cancel.Cancel();
            try{using var unused=await pending;throw new Exception("returned a cancelled stream");}
            catch(OperationCanceledException){}
            using var six=new MemoryStream();using var four=new MemoryStream();
            late1.SetResult(six);late2.SetResult(four);
            while(six.CanRead||four.CanRead)await Task.Delay(5,ct);
            Expect(true,"both late sockets close if the operation is cancelled during a race");
        }

        using var origin=new LocalServer();
        using var direct=new HttpClient(new SocketsHttpHandler{ConnectCallback=ControlConnection.Open,UseProxy=false});
        var response=await direct.GetStringAsync($"http://localhost:{origin.Port}/test",ct);
        Expect(response=="verified via OneClash","system resolver works with an IPv4-only listener on localhost");
        using var forwarder=new LocalServer();
        using var via=new HttpClient(new SocketsHttpHandler{ConnectCallback=ControlConnection.Open,UseProxy=true,
            Proxy=new WebProxy(forwarder.Url)});
        var forwarded=await via.GetStringAsync("http://only-at-proxy.invalid/example",ct);
        Expect(forwarded==response&&forwarder.ProxyRequests==1&&forwarder.LastRequest!.Contains("only-at-proxy.invalid"),
            "the configured proxy receives exactly one original HTTP request without local destination lookup");

        if(Socket.OSSupportsIPv6)
        {
            using var listener=new TcpListener(IPAddress.IPv6Loopback,0);
            listener.Start();
            var port=((IPEndPoint)listener.LocalEndpoint).Port;
            var request=direct.GetStringAsync($"http://[::1]:{port}/",ct);
            var accept=listener.AcceptTcpClientAsync(ct).AsTask();
            if(await Task.WhenAny(accept,request)==request&&request.IsFaulted)
            {
                // A strict IPv4 VPN can deny ::1 even when Winsock reports
                // IPv6 support. Check against a plain socket to the same port.
                bool denied=false;
                using var control=new TcpClient(AddressFamily.InterNetworkV6);
                try{await control.ConnectAsync(IPAddress.IPv6Loopback,port,ct);}
                catch(SocketException e) when(e.SocketErrorCode==SocketError.AccessDenied){denied=true;}
                try{await request;throw new Exception("failed request unexpectedly succeeded");}
                catch(HttpRequestException e) when(denied&&e.GetBaseException() is SocketException{SocketErrorCode:SocketError.AccessDenied})
                {
                    Expect(!accept.IsCompleted,"IPv6-only literal reports the same OS access denial without trying an unrelated IPv4 address");
                }
                listener.Stop();
                try{using var unexpected=await accept;throw new Exception("unexpected IPv6 connection");}
                catch(SocketException) when(denied){}
                catch(ObjectDisposedException) when(denied){}
            }
            else
            {
                using var client=await accept;
                using var input=new StreamReader(client.GetStream());
                while(await input.ReadLineAsync(ct) is {Length:>0}){}
                await client.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Length: 2\r\n\r\nv6"u8.ToArray(),ct);
                Expect(await request=="v6","IPv6 literals connect to the selected endpoint");
            }
        }

        // HTTPS must still use CONNECT to the configured proxy. Its refusal
        // must not expose a request path or result in a direct HTTP retry.
        using var proxy=new TcpListener(IPAddress.Loopback,0);
        proxy.Start();
        int proxyPort=((IPEndPoint)proxy.LocalEndpoint).Port;
        using var secure=new HttpClient(new SocketsHttpHandler{ConnectCallback=ControlConnection.Open,
            Proxy=new WebProxy($"http://127.0.0.1:{proxyPort}")});
        var requestViaProxy=secure.GetAsync("https://private-at-proxy.invalid/subscription",ct);
        using var peer=await proxy.AcceptTcpClientAsync(ct);
        using var headers=new StreamReader(peer.GetStream());
        string? start=await headers.ReadLineAsync(ct);
        while(await headers.ReadLineAsync(ct) is {Length:>0}){}
        await peer.GetStream().WriteAsync("HTTP/1.1 403 Forbidden\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"u8.ToArray(),ct);
        try
        {
            using var responseMessage=await requestViaProxy;
            throw new Exception("proxy refusal ignored");
        }
        catch(HttpRequestException error) when(error.HttpRequestError==HttpRequestError.ProxyTunnelError)
        {
            Expect(start=="CONNECT private-at-proxy.invalid:443 HTTP/1.1"&&!proxy.Pending(),
                "HTTPS uses the configured tunnel without a plaintext retry or a disclosed path");
        }
    }
}
