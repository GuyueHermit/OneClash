using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    // The upstream acceptance gate reports an upstream defect as a failure.
    // Nothing here installs a service, opens a TUN, changes DNS or uses a live
    // profile. Pressure on the OS TCP table is bounded by the per-case budget.
    static async Task<int> TunUpstream(Vault vault,string cacheFolder,string outputFolder,bool policyOnly=false)
    {
        if(WindowsIntegration.IsAdministrator)return 2;
        Directory.CreateDirectory(outputFolder);
        var output=Path.Combine(outputFolder,policyOnly?"udp-policy.jsonl":"tun-upstream.jsonl");
        using var writer=new StreamWriter(File.Open(output,FileMode.CreateNew,FileAccess.Write,FileShare.Read)){AutoFlush=true};
        void Record(object data)=>writer.WriteLine(JsonSerializer.Serialize(data));
        bool bad=false,incomplete=false;
        var store=new EngineStore(vault);
        var kits=ReplayReleases().Where(p=>p.Id=="mihomo").OrderBy(p=>p.Tag).ToArray();
        if(kits.Length<2)return 2;
        var live=AddressPolicy.Inspect();
        Record(new{scope="localhost-only",suite=policyOnly?"udp-policy":"tun-upstream",tun="not-tested",service="not-tested",external="not-tested",
            host=new{live.V4,live.V6,live.Source6},os=Environment.OSVersion.Version.ToString(),arch=EngineRelease.Architecture});
        if(!policyOnly)
        {
            foreach(bool ipv6 in new[]{false,true})
            foreach(int nlm in new[]{0x240,0x440})
            foreach(bool pool in new[]{false,true})
            {
                string source=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"OneVPN.example.yaml")).ReplaceLineEndings("\n");
                if(!ipv6)source=source.Replace("ipv6: true","ipv6: false");
                if(pool)source=source.Replace("dns:\n","dns:\n  fake-ip-range6: 'fd99::1/64'\n");
                var network=InternetHint.WithConnectivity(new(true,true),nlm);
                var build=Configuration.Build(Single(source),new(){Transport=Transport.Tun,TunRealDns=false},network:network);
                var effective=YamlTools.Read(build.Yaml);
                bool v6=effective.Text("ipv6")=="true",dns6=effective.Map("dns")!.Text("ipv6")=="true";
                var range=effective.Map("dns")!.Text("fake-ip-range6");
                bool ok=v6==(ipv6&&nlm==0x440)&&dns6==v6&&(!string.IsNullOrEmpty(range))==v6&&
                    (!v6||range==(pool?"fd99::1/64":AddressPlan.DefaultPool));
                Record(new{test="dns-182-generated",simulatedNlm="0x"+nlm.ToString("X"),ipv6,pool,v6,dns6,range,ok});
                bad|=!ok;
            }
        }
        foreach(var release in kits.Cast<EngineRelease?>().Append(null))
        {
            string variant=release==null?"factory":"official",tag=release?.Tag??ProductInfo.CoreVersion;
            using var budget=new CancellationTokenSource(TimeSpan.FromMinutes(7));
            var ct=budget.Token;
            EngineFiles? held=null;
            try
            {
                string exe,digest;
                if(release!=null)
                {
                    string zip=Path.Combine(cacheFolder,release.Id+"-"+release.Tag,release.Asset);
                    if(policyOnly&&!File.Exists(zip)){Record(new{test="missing",variant,tag});incomplete=true;continue;}
                    var package=await Replay(store,release,zip,ct);
                    held=await store.Lock(package,ct);
                    exe=held.Exe;digest=package.Digest;
                }
                else
                {
                    var core=new CorePackage(vault);await core.Verify(ct);
                    exe=core.PathToExe;digest=core.Digest.ToLowerInvariant();
                }
                using var image=File.Open(exe,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(Convert.ToHexStringLower(await SHA256.HashDataAsync(image,ct))!=digest)throw new InvalidDataException();
                if(policyOnly)
                {
                    var dir=Directory.CreateDirectory(Path.Combine(vault.Root,Guid.NewGuid().ToString("N")));
                    bad|=!await PacketPolicy(exe,dir.FullName,variant,tag,digest,release?.Sha256,Record,ct);
                    continue;
                }
                foreach(bool dual in new[]{false,true})
                {
                    string phase=dual?"pool-requested":"disabled";
                    string dir=Directory.CreateDirectory(Path.Combine(vault.Root,Guid.NewGuid().ToString("N"))).FullName;
                    await using var local=new ControlledResolver();
                    int port=WindowsIntegration.FreePort(),api=WindowsIntegration.FreePort(false,port);
                    int dns=WindowsIntegration.FreePort(false,api);
                    if(dns==port)throw new InvalidOperationException();
                    string secret=Guid.NewGuid().ToString("N");
                    using var job=new ChildJob();
                    using var child=PacketProcess(exe,dir,false);
                    child.Start();
                    try
                    {
                        job.Assign(child);child.BeginOutputReadLine();child.BeginErrorReadLine();
                        string ipv6=dual?"true":"false";
                        // No system resolver, untrusted rules, public test targets or
                        // API extensions on the official binaries. Everything except
                        // the explicit local destinations is denied by the final rule.
                        await child.StandardInput.WriteAsync($$"""
                            ipv6: {{ipv6}}
                            mode: rule
                            allow-lan: false
                            tun: {enable: false}
                            mixed-port: {{port}}
                            external-controller: 127.0.0.1:{{api}}
                            secret: '{{secret}}'
                            dns:
                              enable: true
                              listen: 127.0.0.1:{{dns}}
                              ipv6: {{ipv6}}
                              nameserver: ['{{local.Address}}']
                              direct-nameserver: ['{{local.Address}}']
                              default-nameserver: [127.0.0.1]
                              enhanced-mode: fake-ip
                              fake-ip-range: 198.18.0.1/16
                              fake-ip-range6: "{{AddressPlan.DefaultPool}}"
                              use-hosts: false
                              use-system-hosts: false
                            rules:
                              - DOMAIN-SUFFIX,oneclash.invalid,DIRECT
                              - IP-CIDR,127.0.0.0/8,DIRECT,no-resolve
                              - MATCH,REJECT
                            """);
                        child.StandardInput.Close();
                        for(int i=0;!WindowsIntegration.OwnsMixedPort(port,child.Id)||
                            !WindowsIntegration.OwnsMixedPort(dns,child.Id)||!WindowsIntegration.OwnsPort(api,child.Id);i++)
                        {
                            if(child.HasExited||i>=160)throw new InvalidOperationException("listener");
                            await Task.Delay(50,ct);
                        }
                        using var client=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false})
                            {BaseAddress=new($"http://127.0.0.1:{api}/"),Timeout=TimeSpan.FromSeconds(4),MaxResponseContentBufferSize=1024*1024};
                        client.DefaultRequestHeaders.Authorization=new("Bearer",secret);
                        var version=await client.GetFromJsonAsync<JsonElement>("version",ct);
                        if(version.Str("version")!=tag)throw new InvalidDataException("version");
                        Record(new{test="verified-image",variant,tag,digest,archive=release?.Sha256,phase,pid=child.Id});
                        if(!dual)
                        {
                            foreach(string scenario in new[]{"shared-443","shared-fast","shared-3478","shared-mixed","distinct-443","ordinary-3478","literal-443"})
                            {
                                try
                                {
                                    var row=await CheckDatagrams(local,dns,port,scenario,ct);
                                    Record(new{test="socks5-udp",variant,tag,scenario,row});
                                    bad|=!row.Passed;
                                }
                                catch(Exception e) when(e is not OutOfMemoryException)
                                {
                                    Record(new{test="socks5-udp",variant,tag,scenario,incomplete=e.GetType().Name,
                                        code=(e as SocketException)?.NativeErrorCode});
                                    incomplete=true;
                                }
                            }
                            foreach(string close in new[]{"fresh","passive-reuse","active-timewait"})
                            {
                                var row=await CheckConnections(port,close,ct);
                                Record(new{test="socks5-tcp",variant,tag,close,row});
                                bad|=row.Misdelivered!=0||row.Timeouts!=0||row.Errors!=0;
                                incomplete|=row.OsRejected!=0&&(close!="active-timewait"||row.TimeWait==0||!row.Retried);
                            }
                        }
                        foreach(bool tcp in new[]{false,true})
                        foreach(ushort type in new ushort[]{1,28,64,65})
                        {
                            var samples=new List<double>();
                            var codes=new Dictionary<int,int>();
                            using var batch=new DnsBatch(dns);
                            for(int i=0;i<1000;i++)
                            {
                                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                                timeout.CancelAfter(16000);
                                var watch=Stopwatch.StartNew();
                                int code;
                                try
                                {
                                    int count;
                                    if(tcp)(code,count)=await batch.Ask(type,timeout.Token);
                                    else
                                    {
                                        var row=await DnsProbe.Loopback(type,dns,false,timeout.Token);
                                        (code,count)=(row.Code,row.Count);
                                    }
                                    if(!(count==1&&code==0&&(type==1||type==28&&dual)||
                                       count==0&&code==9501&&type!=1))bad=true;
                                }
                                catch(OperationCanceledException) when(!ct.IsCancellationRequested){code=1460;bad=true;}
                                catch(SocketException ex){code=ex.NativeErrorCode;bad=true;}
                                double ms=Math.Round(watch.Elapsed.TotalMilliseconds,3);
                                codes[code]=codes.GetValueOrDefault(code)+1;samples.Add(ms);
                                if(ms>=1000||code is not (0 or 9501))
                                    Record(new{test="dns-slow-or-error",variant,tag,phase,tcp,type,i,ms,code});
                                if(ms>=10000||code is not (0 or 9501))break;
                            }
                            samples.Sort();
                            double Percent(int p)=>samples[(int)Math.Ceiling(samples.Count*p/100.0)-1];
                            Record(new{test="dns-loopback",variant,tag,phase,tcp,type,samples.Count,codes,
                                p50=Percent(50),p95=Percent(95),p99=Percent(99),max=samples[^1],slow=samples.Count(m=>m>=1000)});
                        }
                        if(child.HasExited||!WindowsIntegration.OwnsMixedPort(dns,child.Id))throw new InvalidOperationException("lost");
                    }
                    finally
                    {
                        if(!child.HasExited)child.Kill();
                        await child.WaitForExitAsync();
                    }
                    if(!WindowsIntegration.PortAvailable(port)||!WindowsIntegration.PortAvailable(dns))incomplete=true;
                }
            }
            catch(Exception e) when(e is not OutOfMemoryException)
            {
                Record(new{test="incomplete",variant,tag,error=e.GetType().Name,status=(e as HttpRequestException)?.StatusCode,
                    stage=e.Message is "listener" or "version" or "generation" or "lost"?e.Message:"other"});
                if(policyOnly)bad=true;
                else incomplete=true;
            }
            finally{held?.Dispose();}
        }
        Record(new{test="summary",bad,incomplete});
        string name=policyOnly?"N1 policy":"N1/N2";
        Console.WriteLine($"{name} loopback only · failed={bad} incomplete={incomplete}");
        return bad?1:incomplete?2:0;
    }

    // Minimal raw upstream control for destination routing. Use no
    // subscription, package-specific YAML generation, TUN, DNS or Internet.
    static async Task<bool> PacketPolicy(string exe,string dir,string variant,string tag,string digest,
        string? archive,Action<object> record,CancellationToken ct)
    {
        byte[] nonce=RandomNumberGenerator.GetBytes(16);
        var arrivals=new System.Collections.Concurrent.ConcurrentQueue<UdpArrival>();
        await using var east=new DatagramReceiver(3,nonce,arrivals);
        await using var west=new DatagramReceiver(4,nonce,arrivals);
        int port=WindowsIntegration.FreePort(),api=WindowsIntegration.FreePort(false,port);
        string secret=Guid.NewGuid().ToString("N");
        using var job=new ChildJob();
        using var child=PacketProcess(exe,dir,false);
        child.Start();
        bool matched;
        int pid=child.Id;
        bool Owns()=>!child.HasExited&&WindowsIntegration.OwnsMixedPort(port,pid)&&WindowsIntegration.OwnsPort(api,pid);
        try
        {
            job.Assign(child);child.BeginOutputReadLine();child.BeginErrorReadLine();
            await child.StandardInput.WriteAsync($$"""
                mode: rule
                allow-lan: false
                mixed-port: {{port}}
                external-controller: 127.0.0.1:{{api}}
                secret: '{{secret}}'
                dns: {enable: false}
                tun: {enable: false}
                proxies:
                  - {name: East, type: socks5, server: 127.0.0.1, port: {{east.Port}}, udp: true}
                  - {name: West, type: socks5, server: 127.0.0.1, port: {{west.Port}}, udp: true}
                rules:
                  - IP-CIDR,127.0.0.3/32,East,no-resolve
                  - IP-CIDR,127.0.0.4/32,West,no-resolve
                  - MATCH,REJECT
                """);
            child.StandardInput.Close();
            for(int i=0;!Owns();i++)
            {
                if(i>=160||child.HasExited)throw new InvalidOperationException("listener");
                await Task.Delay(50,ct);
            }
            using var client=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false})
                {BaseAddress=new($"http://127.0.0.1:{api}/"),Timeout=TimeSpan.FromSeconds(4),MaxResponseContentBufferSize=1024*1024};
            client.DefaultRequestHeaders.Authorization=new("Bearer",secret);
            var version=await client.GetFromJsonAsync<JsonElement>("version",ct);
            if(version.Str("version")!=tag)throw new InvalidDataException("version");
            var config=await client.GetFromJsonAsync<JsonElement>("configs",ct);
            if(config.Str("mode")!="rule"||config.GetProperty("mixed-port").GetInt32()!=port||
                config.GetProperty("allow-lan").GetBoolean()||config.GetProperty("tun").GetProperty("enable").GetBoolean()||
                !Owns())throw new InvalidDataException("listener");
            var policy=await CheckUdpRules(port,nonce,arrivals,ct);
            bool control=policy.Confirm(false),alternating=policy.Confirm(true);
            matched=control&&alternating&&Owns();
            record(new{test="udp-policy",variant,tag,digest,archive,pid,control,alternating,matched,policy});
            Console.WriteLine($"{variant} {tag} control={control} alternating={alternating} receivers={string.Join(',',policy.Arrivals.Select(f=>f.Receiver))}");
        }
        finally
        {
            if(!child.HasExited)child.Kill();
            await child.WaitForExitAsync();
        }
        bool released=WindowsIntegration.PortAvailable(port)&&WindowsIntegration.PortAvailable(api);
        record(new{test="udp-released",variant,tag,pid,released});
        return matched&&released;
    }
}
