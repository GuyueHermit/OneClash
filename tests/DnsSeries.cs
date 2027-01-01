using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    readonly record struct Method(string Path,ushort Type,ulong? Flags=null,DnsTarget? Target=null);
    static IEnumerable<Method> Matrix(TunView view)
    {
        yield return new("AF_UNSPEC",0);
        yield return new("AF_INET",1);
        yield return new("AF_INET6",28);
        foreach(ushort type in new ushort[]{1,28,64,65})
        {
            yield return new("Windows",type,0);
            yield return new("TUN",type,8,view.Primary);
            foreach(var server in new[]{view.Primary,view.Secondary}.OfType<DnsTarget>())
            {
                yield return new("UDP",type,null,server);
                yield return new("TCP",type,null,server);
            }
            if(type is 1 or 28)yield return new("Mihomo",type);
            foreach(ulong flags in new ulong[]{0x1888,0x3888,0x5888,0x7888})
            {
                if((flags&0x4000)!=0&&type!=28||(flags&0x2000)!=0&&type is not (1 or 28))continue;
                yield return new("Windows",type,flags);
                yield return new("Windows",type,flags|2);
            }
        }
    }

    // Explicit disposable-VM mode. The fixture is a local YAML supplied by the
    // operator. Do not import a subscription, install services or enable NRPT.
    static async Task<int> FixtureLab(Vault vault,string file,string family,string strict,string[] args)
    {
        if(!WindowsIntegration.IsAdministrator||TunHealth.Inspect()!=TunLink.Absent||
           family is not ("Auto" or "Dual" or "V4")||strict is not ("on" or "off")||
           args is not ["--dns-series" or "--dns-tls",_,_,_,_,_]||!File.Exists(file))
        {Console.Error.WriteLine("Need an idle disposable VM, admin, fixture and explicit policy.");return 2;}
        try
        {
            if(!ValidArguments(args))return 2;
            var source=new FileInfo(file);
            if(source.Length>SubscriptionSource.Limit||source.Attributes.HasFlag(FileAttributes.ReparsePoint))return 2;
            var p=Single(await File.ReadAllTextAsync(file)) with{Family=Enum.Parse<TunFamily>(family)};
            var prefs=new Preferences{Transport=Transport.Tun,StrictRoute=strict=="on",Port=WindowsIntegration.FreePort()};
            using var boot=new CancellationTokenSource(TimeSpan.FromMinutes(3));
            await using var core=await CoreSession.Start(new CorePackage(vault),vault,new Journal(),p,prefs,false,boot.Token);
            if(args[3]=="reload")await core.Reload(p,prefs,boot.Token);
            return await ReadOnlyLab(args,core);
        }
        catch(Exception e) when(e is not OutOfMemoryException)
        {Console.Error.WriteLine("Fixture unavailable. No verified session. "+e.GetType().Name);return 2;}
    }

    static bool ValidArguments(string[] args)
    {
        static bool Zone(string z)=>z.Length<=190&&Regex.IsMatch(z,
            @"\A(?:(?!-)[a-z0-9-]{1,63}(?<!-)\.)+[a-z]{2,63}\z");
        return args is ["--dns-series" or "--dns-tls",var zone,var repeat,"start" or "reload" or "steady","serial" or "paired",var control]&&
            Zone(zone)&&(control=="-"||Zone(control)&&control!=zone)&&int.TryParse(repeat,out int rounds)&&rounds is >=1 and <=10000;
    }

    // This entry never opens the service pipe, starts a TUN or applies configuration.
    // It attaches only to a pre-existing disposable Mihomo lab controller.
    static async Task<int> ReadOnlyLab(string[] args,CoreSession? fixture=null)
    {
        static string? Env(string suffix)=>Environment.GetEnvironmentVariable("ONECLASH_LAB_"+suffix);
        if(!ValidArguments(args))
        {Console.Error.WriteLine("Expected controlled zone, rounds, start|reload|steady, serial|paired and control zone or -");return 2;}
        string zone=args[1],phase=args[3],order=args[4],control=args[5];
        int rounds=int.Parse(args[2]);
        int pid=fixture?.ProcessId??0,port=fixture?.ApiPort??0;
        string? secret=Env("SECRET");
        if(fixture==null&&(!int.TryParse(Env("PID"),out pid)||pid<=0||!int.TryParse(Env("PORT"),out port)||
            port is <1024 or >65535||secret is not {Length:>=16}))
        {Console.Error.WriteLine("Missing isolated Mihomo controller PID, port or secret. No queries sent.");return 2;}
        using var quit=new CancellationTokenSource();
        void Cancel(object? _,ConsoleCancelEventArgs e){e.Cancel=true;quit.Cancel();}
        Console.CancelKeyPress+=Cancel;
        var ct=quit.Token;
        bool observed=false;
        try
        {
            using var process=Process.GetProcessById(pid);
            using var file=File.OpenRead(process.MainModule!.FileName);
            string digest=Convert.ToHexStringLower(await SHA256.HashDataAsync(file,ct));
            var image=fixture?.Package??ReplayKits().Single(k=>digest.Equals(k.Digest,StringComparison.OrdinalIgnoreCase));
            if(!digest.Equals(image.Digest,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException();
            async ValueTask<Stream> Connect(SocketsHttpConnectionContext context,CancellationToken token)
            {
                if(context.DnsEndPoint.Host!="127.0.0.1"||context.DnsEndPoint.Port!=port)throw new IOException();
                var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(IPAddress.Loopback,port,token);
                    if(process.HasExited||!WindowsIntegration.OwnsPort(port,pid))throw new IOException();
                    return new NetworkStream(socket,true);
                }
                catch{socket.Dispose();throw;}
            }
            using var client=new HttpClient(new SocketsHttpHandler{UseProxy=false,UseCookies=false,
                AllowAutoRedirect=false,ConnectCallback=Connect})
                {BaseAddress=new Uri($"http://127.0.0.1:{port}/"),Timeout=Timeout.InfiniteTimeSpan,MaxResponseContentBufferSize=4*1024*1024};
            if(fixture==null)client.DefaultRequestHeaders.Authorization=new("Bearer",secret);
            async Task<JsonElement> Get(string path,CancellationToken token)
            {
                if(process.HasExited||!WindowsIntegration.OwnsPort(port,pid))throw new InvalidOperationException();
                return JsonSerializer.Deserialize<JsonElement>(await client.GetByteArrayAsync(path,token));
            }
            async Task<(TunView View,string Stamp)> Observe()
            {
                using var check=CancellationTokenSource.CreateLinkedTokenSource(ct);
                check.CancelAfter(8000);
                if(fixture!=null)
                {
                    var state=await fixture.TunnelState(check.Token);
                    return (TunView.Find(state.Tun)??throw new InvalidOperationException(),state.Epoch);
                }
                // This read-only path has no host lease. Compare snapshots
                // of the official API on this PID before and after each pair.
                if((await Get("version",check.Token)).Str("version")!=image.Release.Tag)throw new InvalidOperationException();
                var config=await Get("configs",check.Token);
                if(config.Num("mixed-port") is not (>=1 and <=65535)||
                    !WindowsIntegration.OwnsMixedPort((int)config.Num("mixed-port"),pid)||
                    config.Get("tun").Get("enable").ValueKind!=JsonValueKind.True||
                    TunView.Find(config.Get("tun")) is not {} view||process.HasExited)
                    throw new InvalidOperationException();
                return (view,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(config.GetRawText()))));
            }
            async Task<(int,int)> Query(string name,ushort type,CancellationToken token)
            {
                if(fixture!=null)return await fixture.QueryStatus(name,type==28,token);
                var row=await Get("dns/query?type="+(type==1?"A":"AAAA")+"&name="+name,token);
                if(!row.Get("Status").TryGetInt32(out int status))return (-1,0);
                if(status!=0)return (9000+status,0);
                int count=CoreSession.Addresses(row,type==28).Length;
                return (count==0?9501:0,count);
            }
            var first=await Observe();
            observed=true;
            var view=first.View;
            var session=Guid.NewGuid().ToString("N");
            var methods=Matrix(view).ToArray();
            for(int i=1;i<=rounds;i++)
            {
                if(first!=await Observe())throw new InvalidOperationException();
                if(args[0]=="--dns-tls")
                {
                    var pool=AddressPlan.Range(Env("POOL")??AddressPlan.DefaultPool);
                    if(view.V6==null)throw new InvalidOperationException();
                    foreach(bool synthetic in new[]{true,false})
                    {
                        if(first!=await Observe())throw new InvalidOperationException();
                        await TlsAttempt(zone,phase,view,pool,synthetic,ct);
                    }
                }
                else
                {
                    // Cold and warm use different request IDs. Only a warm follow-up
                    // reuses the cold FQDN, and it is linked by NameId.
                    foreach(var method in methods)
                    {
                        var pair=Guid.NewGuid().ToString("N");
                        string contrast=$"{method.Path}-{method.Type}-{method.Flags}-{(method.Target?.Server.Contains(':')==true?6:4)}";
                        (Method Method,string Zone,string Arm)[] arms=order=="serial"?[(method,zone,"trial")]:
                            [(method,zone,"trial"),(control=="-"?new Method("Windows",method.Type,0):method,
                                control=="-"?zone:control,"control")];
                        if(order=="paired"&&method.Type==0&&control=="-")arms[1]=(new("AF_INET",1),zone,"control");
                        if(order=="paired")Random.Shared.Shuffle(arms);
                        foreach(var arm in arms)
                        {
                            var m=arm.Method;
                            string nameId=Guid.NewGuid().ToString("N");
                            foreach(string cache in new[]{"cold","warm"})
                            {
                                var at=DateTimeOffset.UtcNow;
                                var row=await DnsProbe.Measure(m.Path,m.Type,arm.Zone,m.Target,ct,timeout:20000,flags:m.Flags,
                                    sampleName:"oc-"+nameId+"."+arm.Zone,controller:Query);
                                string transport=m.Path is "UDP" or "TCP"?m.Path:m.Path=="Mihomo"?"controller":
                                    (m.Flags&2)==2?"TCP requested":"system unknown";
                                var family=m.Target==null?"auto":m.Target.Server.Contains(':')?"IPv6":"IPv4";
                                Console.WriteLine(JsonSerializer.Serialize(new{at,session,phase,round=i,order,pair,contrast,arm.Arm,cache,NameId=nameId,
                                    Id=cache=="cold"?nameId:row.Id,row.Path,row.Type,row.Options,transport,family,row.Ms,row.Code,row.Status,row.Count,row.V4,row.V6,
                                    row.Types,row.Rcode,row.Censored,dual=view.V6!=null,view.Strict,os=Environment.OSVersion.Version.Build,
                                    version=ProductInfo.Version,core=image.Release.Tag,sha256=digest,physical="unverified"}));
                                ct.ThrowIfCancellationRequested();
                            }
                        }
                        if(first!=await Observe())throw new InvalidOperationException();
                    }
                }
                if(first!=await Observe())throw new InvalidOperationException();
            }
            return 0;
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){Console.Error.WriteLine("Sampling cancelled");return 2;}
        catch(Exception e) when(e is not OutOfMemoryException)
        {
            Console.Error.WriteLine("Unverified Mihomo session, controller, adapter, DNS or route. Discard incomplete group. "+e.GetType().Name);
            return observed?1:2;
        }
        finally{Console.CancelKeyPress-=Cancel;}
    }

    static async Task TlsAttempt(string zone,string phase,TunView view,IPNetwork pool,bool synthetic,CancellationToken token)
    {
        string id=Guid.NewGuid().ToString("N"),host="oc-"+id+"."+zone;
        var at=DateTimeOffset.UtcNow;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(45000);
        var ct=limit.Token;
        double? dns=null,connect=null,tls=null,firstByte=null;
        string stage="DNS",status="unverified",family="unknown";
        var watch=Stopwatch.StartNew();
        try
        {
            var ips=synthetic?await Dns.GetHostAddressesAsync(host+".",AddressFamily.InterNetworkV6,ct):
                await Dns.GetHostAddressesAsync(host+".",ct);
            dns=watch.Elapsed.TotalMilliseconds;stage="route";
            var remote=ips.First();
            if(synthetic&&(!pool.Contains(remote)||new IPNetwork(pool.BaseAddress,126).Contains(remote)))throw new InvalidDataException();
            family=remote.AddressFamily==AddressFamily.InterNetworkV6?"IPv6":"IPv4";
            if(Routes.Best(remote)!=view.Primary.Index)throw new InvalidOperationException();
            stage="TCP";
            using var socket=new TcpClient(remote.AddressFamily);
            await socket.ConnectAsync(remote,443,ct);
            connect=watch.Elapsed.TotalMilliseconds-dns;
            stage="TLS";
            using var stream=new SslStream(socket.GetStream());
            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost=host},ct);
            tls=watch.Elapsed.TotalMilliseconds-connect-dns;
            stage="HTTP";
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET / HTTP/1.1\r\nHost: {host}\r\nConnection: close\r\n\r\n"),ct);
            byte[] b=new byte[8192];
            await stream.ReadExactlyAsync(b.AsMemory(0,1),ct);
            firstByte=watch.Elapsed.TotalMilliseconds;
            await stream.ReadExactlyAsync(b.AsMemory(1,11),ct);
            if(!Encoding.ASCII.GetString(b,0,12).StartsWith("HTTP/1.1 200",StringComparison.Ordinal))throw new InvalidDataException();
            int size=12;
            while(size<=1048576)
            {
                int read=await stream.ReadAsync(b,ct);
                if(read==0)break;
                size+=read;
            }
            status=size<=1048576?"HTTP 200":"limit";
        }
        catch(OperationCanceledException){status=token.IsCancellationRequested?"cancelled":"timeout";}
        catch(Exception ex) when(ex is not OutOfMemoryException){status=ex.GetType().Name;}
        Console.WriteLine(JsonSerializer.Serialize(new{at,phase,Id=id,Path=synthetic?"fake-v6":"default-first-address",family,
            dns,connect,tls,firstByte,Ms=watch.Elapsed.TotalMilliseconds,stage,status,physical="unverified",exit="unverified"}));
        token.ThrowIfCancellationRequested();
    }
}
