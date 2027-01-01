using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace OneClash.Tests;

// Per-run PKI, never exported to the OS or the user's trust store.
internal sealed class LabAuthority : IDisposable
{
    readonly RSA rootKey=RSA.Create(2048);
    internal readonly X509Certificate2 Root;
    internal readonly X509Certificate2 Server;
    internal readonly X509Certificate2 Client;
    internal readonly HttpClient Http;
    internal int External;
    internal LabAuthority()
    {
        var request=new CertificateRequest("CN=OneClash isolated "+Guid.NewGuid().ToString("N"),rootKey,
            HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true,false,0,true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign|X509KeyUsageFlags.CrlSign,true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey,false));
        Root=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(2));
        Server=Issue("onevpn-server",true);Client=Issue("onevpn-client",false);
        Http=new HttpClient(new SocketsHttpHandler
        {
            UseProxy=false,UseCookies=false,AllowAutoRedirect=false,
            SslOptions=new(){CertificateChainPolicy=new(){
                TrustMode=X509ChainTrustMode.CustomRootTrust,CustomTrustStore={Root},
                RevocationMode=X509RevocationMode.NoCheck,DisableCertificateDownloads=true}},
            ConnectCallback=async (context,ct)=>
            {
                if(!IPAddress.TryParse(context.DnsEndPoint.Host,out var ip)||!IPAddress.IsLoopback(ip))
                {Interlocked.Increment(ref External);throw new IOException("Non-loopback test endpoint");}
                var sock=new Socket(ip.AddressFamily,SocketType.Stream,ProtocolType.Tcp);
                try
                {
                    await sock.ConnectAsync(ip,context.DnsEndPoint.Port,ct);
                    return new NetworkStream(sock,true);
                }
                catch{sock.Dispose();throw;}
            }
        }){Timeout=TimeSpan.FromSeconds(8)};
    }
    X509Certificate2 Issue(string name,bool server)
    {
        using var key=RSA.Create(2048);
        var request=new CertificateRequest("CN="+name,key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature|X509KeyUsageFlags.KeyEncipherment,true));
        var usages=new OidCollection{new Oid("1.3.6.1.5.5.7.3."+(server?"1":"2"))};
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(usages,true));
        var san=new SubjectAlternativeNameBuilder();
        san.AddDnsName("local.invalid");san.AddDnsName("nodes.test");san.AddDnsName("resolver.test");
        san.AddIpAddress(IPAddress.Parse("10.0.2.2"));
        san.AddIpAddress(IPAddress.Parse("10.73.0.1"));san.AddIpAddress(IPAddress.Loopback);san.AddIpAddress(IPAddress.IPv6Loopback);
        request.CertificateExtensions.Add(san.Build());
        using var leaf=request.Create(Root,DateTimeOffset.UtcNow.AddHours(-1),DateTimeOffset.UtcNow.AddDays(1),
            RandomNumberGenerator.GetBytes(16));
        using var signed=leaf.CopyWithPrivateKey(key);
        if(!server)return leaf.CopyWithPrivateKey(key);
        // Schannel needs a handle to a named private key on Windows. The
        // loader's transient key is removed on Dispose. No store is changed.
        byte[] pfx=signed.Export(X509ContentType.Pkcs12);
        try{return X509CertificateLoader.LoadPkcs12(pfx,null,X509KeyStorageFlags.Exportable);}
        finally{CryptographicOperations.ZeroMemory(pfx);}
    }
    internal static string Private(X509Certificate2 identity)
    {
        using var key=identity.GetRSAPrivateKey()!;
        return key.ExportPkcs8PrivateKeyPem();
    }
    public void Dispose(){Http.Dispose();Client.Dispose();Server.Dispose();Root.Dispose();rootKey.Dispose();}
}

internal sealed class LoopbackHttps : IAsyncDisposable
{
    readonly TcpListener listener;
    readonly X509Certificate2 identity;
    readonly CancellationTokenSource stop=new();
    readonly Task accept;
    readonly ConcurrentDictionary<int,Task> pending=new();
    internal readonly ConcurrentDictionary<string,byte[]> Files=new();
    internal readonly ConcurrentQueue<(int Id,string Name,int Type,string Answer)> Questions=[];
    internal readonly ConcurrentQueue<string> Paths=[];
    internal int Requests,Head,Get,Conditional,Connections,Handshakes,Errors,Unmatched;
    internal volatile int Delay=0,Status=204;
    internal volatile bool Offline;
    internal IPAddress Answer4=IPAddress.Loopback;
    internal readonly int Port;
    internal readonly string Url;
    internal LoopbackHttps(LabAuthority ca,bool ipv6=false)
    {
        identity=ca.Server;
        listener=new(ipv6?IPAddress.IPv6Loopback:IPAddress.Loopback,0){ExclusiveAddressUse=true};
        if(ipv6)listener.Server.DualMode=false;
        listener.Start();
        Port=((IPEndPoint)listener.LocalEndpoint).Port;
        Url="https://"+(ipv6?"[::1]":"127.0.0.1")+":"+Port;
        accept=Accept(stop.Token);
    }
    async Task Accept(CancellationToken ct)
    {
        try
        {
            while(!ct.IsCancellationRequested)
            {
                var client=await listener.AcceptTcpClientAsync(ct);
                int id=Interlocked.Increment(ref Connections);
                pending[id]=Answer(client,ct);
                _=Remove(id);
            }
        }
        catch(Exception)when(ct.IsCancellationRequested){}
    }
    async Task Remove(int id)
    {
        try{await pending[id];}
        finally{pending.TryRemove(id,out _);}
    }
    static async Task<string[]> Headers(Stream stream,CancellationToken ct)
    {
        var buf=new byte[16384];int length=0;
        while(length<buf.Length)
        {
            await stream.ReadExactlyAsync(buf.AsMemory(length++,1),ct);
            if(length>=4&&buf.AsSpan(length-4,4).SequenceEqual("\r\n\r\n"u8))
                return Encoding.ASCII.GetString(buf,0,length-4).Split("\r\n");
        }
        throw new InvalidDataException("HTTP header limit");
    }
    async Task Answer(TcpClient peer,CancellationToken ct)
    {
        using(peer)
        using(var limit=CancellationTokenSource.CreateLinkedTokenSource(ct))
        try
        {
            limit.CancelAfter(TimeSpan.FromSeconds(12));
            var token=limit.Token;
            using var stream=new SslStream(peer.GetStream());
            await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions{
                EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,ServerCertificate=identity,
                ApplicationProtocols=[SslApplicationProtocol.Http11]},token);
            Interlocked.Increment(ref Handshakes);
            string[] headers=await Headers(stream,token);
            string[] start=headers[0].Split(' ');
            string method=start[0],path=start[1];
            Interlocked.Increment(ref Requests);
            if(method=="GET")Interlocked.Increment(ref Get);
            if(method=="HEAD")Interlocked.Increment(ref Head);
            if(headers.Any(x=>x.StartsWith("If-",StringComparison.OrdinalIgnoreCase)))Interlocked.Increment(ref Conditional);
            Paths.Enqueue(path.Split('?')[0]);
            byte[] data=[];
            int status=200;
            string contentType="application/octet-stream";
            if(Offline)status=503;
            else if(path=="/generate_204")
            {
                if(Delay>0)await Task.Delay(Delay,token);
                status=Status;
            }
            else if(path.StartsWith("/dns-query",StringComparison.Ordinal))
            {
                byte[] query;
                if(method=="POST")
                {
                    var field=headers.Single(x=>x.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase));
                    int length=int.Parse(field.Split(':')[1]);
                    if(length<12||length>4096)throw new InvalidDataException();
                    query=new byte[length];await stream.ReadExactlyAsync(query,token);
                }
                else
                {
                    string b64=path.Split("dns=")[1].Split('&')[0].Replace('-','+').Replace('_','/');
                    query=Convert.FromBase64String(b64.PadRight((b64.Length+3)/4*4,'='));
                }
                data=Dns(query);contentType="application/dns-message";
            }
            else if(Files.TryGetValue(path,out var resource))data=resource;
            else {Interlocked.Increment(ref Unmatched);status=404;}
            string validators=path.EndsWith(".yaml",StringComparison.Ordinal)?
                "ETag: \"isolated-v2\"\r\nLast-Modified: Tue, 13 Oct 2026 20:28:00 GMT\r\n":"";
            byte[] response=Encoding.ASCII.GetBytes($"HTTP/1.1 {status} Result\r\n{validators}Content-Type: {contentType}\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(response,token);
            if(method!="HEAD"&&data.Length!=0)await stream.WriteAsync(data,token);
            await stream.FlushAsync(token);
        }
        catch(Exception)when(ct.IsCancellationRequested){}
        catch(Exception ex)
        {
            if(Interlocked.Increment(ref Errors)==1)
                Console.Error.WriteLine("Loopback HTTPS "+ex.GetType().Name+" "+ex.HResult.ToString("x")+" "+ex.InnerException?.HResult.ToString("x"));
        }
    }
    byte[] Dns(byte[] wire)
    {
        static int U16(byte[] buf,int offset)=>BinaryPrimitives.ReadUInt16BigEndian(buf.AsSpan(offset));
        if(wire.Length<17||U16(wire,4)!=1)throw new InvalidDataException();
        var labels=new List<string>();int i=12;
        while(wire[i]!=0)
        {
            int size=wire[i++];
            if(size>63||i+size>wire.Length||i>267)throw new InvalidDataException();
            labels.Add(Encoding.ASCII.GetString(wire,i,size));i+=size;
        }
        int type=U16(wire,++i);
        string name=string.Join('.',labels).ToLowerInvariant();
        i+=4;
        var addr=type==28?IPAddress.IPv6Loopback:Answer4;
        if(name.StartsWith("ip-rule.",StringComparison.Ordinal))addr=IPAddress.Parse(type==28?"2001:db8:42::1":"192.0.2.7");
        byte[] ip=type is 1 or 28?addr.GetAddressBytes():[];
        Questions.Enqueue((U16(wire,0),name,type,ip.Length>0?addr.ToString():"nodata"));
        byte[] result=wire[..i];
        result[2]=0x81;result[3]=0x80;
        result.AsSpan(6,6).Clear();
        if(ip.Length==0)return result;
        result[7]=1;
        return [..result,0xc0,0x0c,0,(byte)type,0,1,0,0,0,10,0,(byte)ip.Length,..ip];
    }
    public async ValueTask DisposeAsync()
    {
        stop.Cancel();listener.Stop();
        await accept;
        await Task.WhenAll(pending.Values);
        stop.Dispose();
    }
}
