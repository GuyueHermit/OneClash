using System.Net.Sockets;
using System.Security.Cryptography;

namespace OneClash.Engine;

// A user-owned endpoint is never given a controller, subscription or process
// handle. Verify with a fresh nonce and an independent loopback receiver.
internal sealed record LinkedEndpoint(int Port,bool Socks)
{
    internal string Address=>(Socks?"socks5":"http")+"://127.0.0.1:"+Port;
    internal async Task Test(CancellationToken ct)
    {
        if(Port is <1 or >65535)throw new UserError("请填写有效的本机端口。");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        var token=limit.Token;
        using var server=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
        using var socket=new TcpClient();
        try
        {
            await socket.ConnectAsync(IPAddress.Loopback,Port,token);
            server.Start(1);
            int target=((IPEndPoint)server.LocalEndpoint).Port;
            using var stream=socket.GetStream();
            var reply=new byte[512];
            if(Socks)
            {
                await stream.WriteAsync(new byte[]{5,1,0},token);
                await stream.ReadExactlyAsync(reply.AsMemory(0,2),token);
                if(reply[0]!=5||reply[1]!=0)throw new IOException();
                await stream.WriteAsync(new byte[]{5,1,0,1,127,0,0,1,(byte)(target>>8),(byte)target},token);
                await stream.ReadExactlyAsync(reply.AsMemory(0,4),token);
                if(reply[0]!=5||reply[1]!=0||reply[2]!=0||reply[3] is not (1 or 4))throw new IOException();
                await stream.ReadExactlyAsync(reply.AsMemory(0,reply[3]==1?6:18),token);
            }
            else
            {
                string authority="127.0.0.1:"+target;
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT {authority} HTTP/1.1\r\nHost: {authority}\r\n\r\n"),token);
                int n=0;
                while(n<reply.Length)
                {
                    await stream.ReadExactlyAsync(reply.AsMemory(n++,1),token);
                    if(n>=4&&reply.AsSpan(n-4,4).SequenceEqual("\r\n\r\n"u8))break;
                }
                if(n>=reply.Length||!Regex.IsMatch(Encoding.ASCII.GetString(reply,0,n),@"\AHTTP/1\.[01] 200[ \r]"))
                    throw new IOException();
            }
            var challenge=RandomNumberGenerator.GetBytes(32);
            await stream.WriteAsync(challenge,token);
            using var peer=await server.AcceptTcpClientAsync(token);
            await peer.GetStream().ReadExactlyAsync(reply.AsMemory(0,challenge.Length),token);
            if(!challenge.SequenceEqual(reply.Take(challenge.Length)))throw new IOException();
        }
        catch(Exception ex)when(!ct.IsCancellationRequested&&ex is IOException or SocketException or OperationCanceledException)
        {throw new UserError("本机端点未通过回环转发检查，请确认端口、协议及本地访问权限。");}
    }
}

internal sealed partial class Client
{
    internal Task Link(LinkedEndpoint? endpoint,CancellationToken ct)=>Exclusive(async token=>
    {
        if(endpoint!=null)
        {
            if(endpoint.Port==Prefs.Port||Runtime is ManagedSession run&&endpoint.Port==run.PrivatePort)
                throw new UserError("不能关联当前应用的端口。");
            await endpoint.Test(token);
        }
        token.ThrowIfCancellationRequested();
        await Save(State with{Engines=Engines with{Endpoint=endpoint}});
    },ct);
}
