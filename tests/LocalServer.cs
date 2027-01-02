using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace OneClash.Tests;

internal sealed class LocalServer : IDisposable
{
    readonly TcpListener listener=new(IPAddress.Loopback,0);
    public int Port=>((IPEndPoint)listener.LocalEndpoint).Port;
    public string Url=>$"http://127.0.0.1:{Port}";
    public volatile string Body="";
    public byte[]? Binary;
    public int Requests,Conditional,ProxyAuthHeaders;
    public Func<string,string>? AuthBody;
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Seen=new();
    public int ProxyRequests,SubscriptionRequests,HeadRequests,PayloadRequests;
    public Func<string,Task>? BeforeReply;
    public Func<int,Task>? RequestOwner;
    public string? LastRange;
    public long RoutedWireBytes;
    public volatile int FeedPause;
    public TimeSpan HoldTimeout=TimeSpan.FromSeconds(20);
    public readonly TaskCompletionSource<bool> Arrived=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public volatile bool Unavailable,FailHealth;
    public string? LastRequest,LastAgent,LastAccept;
    public readonly TaskCompletionSource<bool> Hold=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public LocalServer()
    {
        listener.Start();
        _=Run();
    }
    async Task Run()
    {
        try { while(true) _=Reply(await listener.AcceptTcpClientAsync()); }
        catch(ObjectDisposedException) {}
        catch(SocketException) {}
    }
    async Task Reply(TcpClient client)
    {
        using(client)
        try
        {
            using var stream=client.GetStream();
            using var reader=new StreamReader(stream,Encoding.UTF8,false,4096,true);
            string? line=await reader.ReadLineAsync();
            if(line==null) return;
            Interlocked.Increment(ref Requests);
            LastRequest=line;
            if(RequestOwner is {} observe&&client.Client.RemoteEndPoint is IPEndPoint from&&IPAddress.IsLoopback(from.Address))
                await observe(from.Port);
            string credential="";
            async Task SkipHeaders(StreamReader src)
            {
                int size=0;
                while(await src.ReadLineAsync() is {Length:>0} header)
                    if(header.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase))int.TryParse(header[15..].Trim(),out size);
                    else if(header.StartsWith("Proxy-Authorization:",StringComparison.OrdinalIgnoreCase))Interlocked.Increment(ref ProxyAuthHeaders);
                    else if(header.StartsWith("Authorization:",StringComparison.OrdinalIgnoreCase))credential=header[14..].Trim();
                    else if(header.StartsWith("Range:",StringComparison.OrdinalIgnoreCase))LastRange=header[6..].Trim();
                    else if(header.StartsWith("User-Agent:",StringComparison.OrdinalIgnoreCase))LastAgent=header[11..].Trim();
                    else if(header.StartsWith("Accept:",StringComparison.OrdinalIgnoreCase))LastAccept=header[7..].Trim();
                    else if(header.StartsWith("If-",StringComparison.OrdinalIgnoreCase))Interlocked.Increment(ref Conditional);
                if(size>0&&size<=2*1024*1024)await src.ReadBlockAsync(new char[size],0,size);
            }
            await SkipHeaders(reader);
            while(line.StartsWith("CONNECT "))
            {
                Interlocked.Increment(ref ProxyRequests);
                await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n"));
                line=await reader.ReadLineAsync();
                if(line==null)return;
                LastRequest=line;
                await SkipHeaders(reader);
            }
            if(line.StartsWith("HEAD "))Interlocked.Increment(ref HeadRequests);
            if(line.Contains("/route/")) Seen.Enqueue(line.Split("/route/")[1].Split(' ')[0]);
            if(line.Contains(" http://")) Interlocked.Increment(ref ProxyRequests);
            if(line.Contains("/paced-payload"))Interlocked.Increment(ref PayloadRequests);
            if(BeforeReply is {} before)await before(line);
            string status = "200 OK";
            string content="verified via OneClash";
            string extra="";
            if(line.Contains("/subscription"))
            {
                Interlocked.Increment(ref SubscriptionRequests);
                Arrived.TrySetResult(true);
                if(FeedPause>0)await Task.Delay(FeedPause);
                extra="subscription-userinfo: upload=5; download=23; total=512; expire=2100000000\r\nETag: \"stable\"\r\n";
                if(line.Contains("/subscription/bare"))extra="";
                content=AuthBody?.Invoke(credential)??Body;
            }
            if(line.Contains("/generic"))extra+="Content-Type: text/html; charset=utf-8\r\n";
            if(line.Contains("/redirect-page")){status="302 Found";extra="Location: /bad\r\n";}
            if(line.Contains("/notmodified"))status="304 Not Modified";
            if(line.Contains("/partial"))status="206 Partial Content";
            if(line.Contains("/hold")) await Hold.Task.WaitAsync(HoldTimeout);
            if(FailHealth&&line.Contains("/delay"))return;
            if(line.Contains("/delay")){await Task.Delay(22);status="204 No Content";content="";}
            if(line.Contains("/slow"))await Task.Delay(2400);
            if(line.Contains("/bad"))content="<html>Error</html>";
            if(line.Contains("/payload")||line.Contains("/paced-payload"))content=new string('z',1024*1024);
            if(line.Contains("/chunk/") && int.TryParse(line.Split("/chunk/")[1].Split(' ')[0],out var length))
                content=new string('a',Math.Clamp(length,0,2*1024*1024));
            if(Unavailable&&line.Contains("/subscription")){status="503 Service Unavailable";content="offline";}
            var bytes=Binary!=null&&!Unavailable&&line.Contains("/subscription")?Binary:Encoding.UTF8.GetBytes(content);
            var header=Encoding.ASCII.GetBytes("HTTP/1.1 "+status+"\r\nContent-Length: "+bytes.Length+"\r\n"+extra+"Connection: close\r\n\r\n");
            if(line.Contains("/route/")) Interlocked.Add(ref RoutedWireBytes,header.Length+bytes.Length);
            await stream.WriteAsync(header);
            if(line.Contains("/paced-payload"))
            {
                await stream.WriteAsync(bytes.AsMemory(0,32768));
                await Task.Delay(1250);
                await stream.WriteAsync(bytes.AsMemory(32768));
            }
            else await stream.WriteAsync(bytes);
        }
        catch(Exception) { }
    }
    public void Dispose(){ Hold.TrySetResult(true);listener.Stop(); }
}
