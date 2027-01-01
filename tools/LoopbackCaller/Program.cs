using System.Net;
using System.Net.Sockets;
using System.Text;

// Real second process for the Windows routing fixture. No remote targets,
// credential arguments, arbitrary URLs or dependence on desktop proxy state.
if(args.Length!=4||args[0] is not ("http" or "connect" or "socks")||
    !int.TryParse(args[1],out int entry)||entry is <1024 or >65535||
    !int.TryParse(args[2],out int target)||target is <1024 or >65535||
    args[3].Length is <1 or >48||args[3].Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='-'))return 2;
try
{
    using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(8));
    var ct=limit.Token;
    using var socket=new TcpClient();
    await socket.ConnectAsync(IPAddress.Loopback,entry,ct);
    using var stream=socket.GetStream();
    using var reader=new StreamReader(stream,Encoding.ASCII,false,1024,true);
    async Task Send(string text)=>await stream.WriteAsync(Encoding.ASCII.GetBytes(text),ct);
    string destination="127.0.0.1:"+target;
    if(args[0]=="socks")
    {
        await stream.WriteAsync(new byte[]{5,1,0},ct);
        var method=new byte[2];await stream.ReadExactlyAsync(method,ct);
        if(method[0]!=5||method[1]!=0)return 3;
        await stream.WriteAsync(new byte[]{5,1,0,1,127,0,0,1,(byte)(target>>8),(byte)target},ct);
        var prefix=new byte[4];await stream.ReadExactlyAsync(prefix,ct);
        if(prefix[0]!=5||prefix[1]!=0)return 4;
        int length=prefix[3] switch{1=>4,4=>16,_=>throw new InvalidDataException()};
        await stream.ReadExactlyAsync(new byte[length+2],ct);
    }
    else if(args[0]=="connect")
    {
        await Send($"CONNECT {destination} HTTP/1.1\r\nHost: {destination}\r\n\r\n");
        if((await reader.ReadLineAsync(ct))?.Contains(" 200 ")!=true)return 5;
        while(await reader.ReadLineAsync(ct) is {Length:>0}){}
    }
    string path=(args[0]=="http"?"http://"+destination:"")+"/route/"+args[3];
    await Send($"GET {path} HTTP/1.1\r\nHost: {destination}\r\nConnection: close\r\n\r\n");
    if((await reader.ReadLineAsync(ct))?.Contains(" 200 ")!=true)return 6;
    while(await reader.ReadLineAsync(ct) is {Length:>0}){}
    return await reader.ReadToEndAsync(ct)=="verified via OneClash"?0:7;
}
catch(Exception e)when(e is SocketException or IOException or OperationCanceledException){return 8;}
