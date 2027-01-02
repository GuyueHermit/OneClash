using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static int passed;
    static void Expect(bool ok,string name)
    {
        if(!ok) throw new Exception("FAILED "+name);
        Console.WriteLine($"  ✓ {name}");passed++;
    }
    static async Task Reject(Func<Task> action,string name)
    {
        try { await action(); }
        catch(UserError) { Expect(true,name);return; }
        throw new Exception("Expected failure "+name);
    }
    static Profile Single(string body)=>new(){ Title="隔离联调", Body=body };
    static readonly CancellationToken Ct=CancellationToken.None;
    sealed class FakeInternet : IProxyBackend
    {
        public ProxyValues Current=new(13,"saved.proxy:1234","<local>","https://local.invalid/pac");
        public ProxyValues Read()=>Current;
        public bool RejectWrites;
        public ProxyValues? AfterRelease;
        public void Set(ProxyValues v)
        {
            if(RejectWrites)throw new UserError("测试中模拟 Windows 暂时拒绝代理写入。");
            Current=AfterRelease??v;AfterRelease=null;
        }
    }
    [STAThread]
    static int Main(string[] args)
    {
        if(args is ["--profile-caller",var profileEntry,var destinationPort,var requestNumber])
            return ProfileCaller(profileEntry,destinationPort,requestNumber).GetAwaiter().GetResult();
        if(args is ["--lease-owner",var leasePath])return LeaseOwner(leasePath);
        string root=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"OneClash-test-"+Guid.NewGuid().ToString("N")));
        var vault=new Vault(root);
        try
        {
            if(args is ["--mobile-profile-peer",var peerPath])
                return AndroidProfilePeer.Run(vault,peerPath).GetAwaiter().GetResult();
            if(args is ["--evidence-selection",var selectCache,var selectOutput,var selectPeer])
                return RecordSelection(vault,selectCache,selectOutput,selectPeer);
            if(args is ["--evidence-selection",_,_]){Console.WriteLine("A verified test-only server archive is required.");return 2;}
            if(args is ["--evidence-profiles",var profilesCache,var profilesOut,var fixturePeer])
                return RecordProfiles(vault,profilesCache,profilesOut,fixturePeer).GetAwaiter().GetResult();
            if(args is ["--evidence-profiles",_,_]){Console.WriteLine("A verified test-only server archive is required.");return 2;}
            if(args is ["--evidence-self-test"])return MihomoEvidence.SelfTest();
            if(args is ["--evidence-self-test",var example])return MihomoEvidence.SelfTest(example);
            if(args is ["--evidence-transport",var wireCache,var wireOutput])
                return RecordTransport(vault,wireCache,wireOutput).GetAwaiter().GetResult();
            if(args is ["--evidence-probes",var probeCache,var probeOutput])
                return RecordRouteFamily(vault,"probes",probeCache,probeOutput).GetAwaiter().GetResult();
            if(args is ["--evidence-upgrade",var upgradeCache,var upgradeOutput])
                return RecordRouteFamily(vault,"upgrade",upgradeCache,upgradeOutput).GetAwaiter().GetResult();
            if(args is ["--evidence-first",var firstCache,var firstOutput])
                return RecordFirst(vault,firstCache,firstOutput).GetAwaiter().GetResult();
            if(args is ["--evidence-release",var runs,var indexHash,var resultDir,var productDir])
                return MihomoEvidence.Aggregate(runs,indexHash,resultDir,true,productDir);
            if(args is [("--evidence-release" or "--evidence-desktop"),var bundle,var fingerprint,var destination])
                return MihomoEvidence.Aggregate(bundle,fingerprint,destination,args[0]=="--evidence-release");
            if(args is ["--evidence-verify",var traceFolder,var binding,var reportFolder])
                return MihomoEvidence.Verify(traceFolder,binding,reportFolder);
            if(args is ["--frozen-host",var sourceKind,var targetOutput])
                return FrozenUpgrade(vault,sourceKind,targetOutput).GetAwaiter().GetResult();
            if(args is ["--official-process",var processCache,var callerExe,var processOutput])
                return OfficialProcess(vault,processCache,callerExe,processOutput).GetAwaiter().GetResult();
            if(args is ["--evidence-load",var loadCache,var loadOutput])
                return CheckProviderLoad(vault,loadCache,loadOutput);
            if(args is ["--evidence-load",..])return 2;
            if(args is ["--mihomo-control"]){CheckControlResponses();return 0;}
            if(args is ["--mihomo-transfer"] or ["--mihomo-transfer",_])
                return CheckTransfers(vault,args.Length==2?args[1]:null).GetAwaiter().GetResult();
            if(args is ["--profile-contracts"])
                return ProfileContracts(vault).GetAwaiter().GetResult();
            if(args is ["--fixture-check"])return FixtureCheck();
            if(args is ["--official-routes",var routeCache,var routeOutput])
                return OfficialRoutes(vault,routeCache,routeOutput).GetAwaiter().GetResult();
            if(args is ["--official-route-edges",var edgeCache,var edgeOutput])
                return OfficialRoutes(vault,edgeCache,edgeOutput,true).GetAwaiter().GetResult();
            if(args is ["--evidence-verify-dns",var dnsSource,var dnsBinding,var dnsReport])
                return VerifyDns(dnsSource,dnsBinding,dnsReport);
            if(args is ["--evidence-dns",var dnsCache,var dnsOutput])
                return ObserveDnsMatrix(vault,dnsCache,dnsOutput).GetAwaiter().GetResult();
            if(args is ["--udp-policy",var udpCache,var udpOutput])
                return TunUpstream(vault,udpCache,udpOutput,true).GetAwaiter().GetResult();
            if(args is ["--udp-policy",..])return 2;
            if(args is ["--tun-upstream",var cacheFolder,var outputFolder])
                return TunUpstream(vault,cacheFolder,outputFolder).GetAwaiter().GetResult();
            if(args is ["--tun-native",var nativeCache,var nativeOutput])
                return TunNativeChecks(vault,nativeCache,nativeOutput).GetAwaiter().GetResult();
            if(args is ["--engine-review"]){CheckEngineReview(vault).GetAwaiter().GetResult();return 0;}
            if(args is ["--engine-lease"])
                return CheckEngineLease(vault).GetAwaiter().GetResult();
            if(args is ["--latest-mihomo"] or ["--upstream"] or ["--compatibility"])
                return CompareUpstream(vault,args[0]=="--compatibility").GetAwaiter().GetResult();
            if(args.Length>0&&args[0]=="--check-release")
            {
                CheckPublished(args.ElementAtOrDefault(1)).GetAwaiter().GetResult();
                return 0;
            }
            if(args is ["--crash-owner"])
            {
                RunCrashOwner(vault).GetAwaiter().GetResult();return 0;
            }
            if(args is ["--isolated-dns-lab",var suffix,var resolver,var rounds,var cycles])
                return RunDnsLab(suffix,resolver,int.Parse(rounds),int.Parse(cycles)).GetAwaiter().GetResult();
            if(args is ["--isolated-tun-sample",var fixture,var family,var strict,.. var sampleArgs])
                return FixtureLab(vault,fixture,family,strict,sampleArgs).GetAwaiter().GetResult();
            if(args.Length>0&&args[0] is "--dns-series" or "--dns-tls")
                return ReadOnlyLab(args).GetAwaiter().GetResult();
            if(args is ["--dns-loopback",var batches]&&int.TryParse(batches,out var n)&&n is >=1 and <=10000)
            {
                CheckLoopback(vault,n,true).GetAwaiter().GetResult();
                return 0;
            }
            if(args is ["--dns-policy"])
            {
                CheckDnsMatrix();
                CheckDnsLease().GetAwaiter().GetResult();
                CheckLoopback(vault,1,false).GetAwaiter().GetResult();
                Console.WriteLine($"PASS {passed} DNS policy checks");return 0;
            }
            if(args is ["--dns-sample",var zone])
            {
                if(!System.Text.RegularExpressions.Regex.IsMatch(zone,@"\A(?:[a-z0-9-]{1,63}\.)+[a-z]{2,63}\z")||zone.Length>200)return 2;
                var target=DnsTarget.Find();
                if(target==null){Console.Error.WriteLine("No unique IPv4 TUN DNS target");return 2;}
                using var limit=new CancellationTokenSource(21000);
                var samples=DnsProbe.Run(zone,target,limit.Token).GetAwaiter().GetResult();
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(samples));
                return 0;
            }
            if(args is ["--recovery"])
            {
                CheckRecovery(vault).GetAwaiter().GetResult();
                Console.WriteLine($"PASS {passed} recovery checks");
                return 0;
            }
            if(args is ["--usage"])
            {
                CheckUsage(vault).GetAwaiter().GetResult();
                return 0;
            }
            if(args is ["--overlap"])
            {
                CheckOverlap(vault).GetAwaiter().GetResult();
                Console.WriteLine($"PASS {passed} overlap checks");return 0;
            }
            if(args is ["--latency"])
            {
                CheckLatencyProgress(vault).GetAwaiter().GetResult();
                Console.WriteLine($"PASS {passed} latency progress checks");return 0;
            }
            if(args is ["--audit"])
            {
                CheckAudit(vault).GetAwaiter().GetResult();
                Console.WriteLine($"PASS {passed} audit checks");return 0;
            }
            if(args is ["--benchmark"])
            {
                CheckBenchmarks(vault).GetAwaiter().GetResult();
                return 0;
            }
            if(args is ["--integrity"])
            {
                CheckIntegrity(vault).GetAwaiter().GetResult();
                return 0;
            }
            if(args is ["--first-requests"])
            {
                FirstAfterStart(vault).GetAwaiter().GetResult();
                return 0;
            }
            if(args is ["--soak",var length])
            {
                Soak(vault,int.Parse(length)).GetAwaiter().GetResult();
                return 0;
            }
            if(args is ["--health-pin"])
            {
                HealthPin(vault).GetAwaiter().GetResult();
                return 0;
            }
            if(args is ["--static-window"])
            {
                RuleToGlobal(vault).GetAwaiter().GetResult();
                RemovedStatic(vault).GetAwaiter().GetResult();
                ReusedName(vault).GetAwaiter().GetResult();
                LostAutomatic(vault).GetAwaiter().GetResult();
                UnknownGlobalFeed(vault).GetAwaiter().GetResult();
                LateRules(vault).GetAwaiter().GetResult();
                return 0;
            }
            if(args is ["--rule-window"])
            {
                RuleWindow(vault).GetAwaiter().GetResult();
                return 0;
            }
            if(args is ["--type"])
            {
                ReplacedType(vault).GetAwaiter().GetResult();
                return 0;
            }
            if(args is ["--window"])
            {
                CheckRouteWindow(vault).GetAwaiter().GetResult();
                return 0;
            }
            if(args is ["--geo"])
            {
                CheckOfflineGeo(vault).GetAwaiter().GetResult();
                Console.WriteLine($"PASS {passed} offline GEO checks");
                return 0;
            }
            if(args.Length>0 && args[0]=="--measurement")
            {
                CheckMeasurements(vault).GetAwaiter().GetResult();
                Console.WriteLine($"PASS {passed} connected measurement checks");
                return 0;
            }
            if(args is ["--ui-soak",var duration])
            {
                int seconds=int.Parse(duration);
                if(seconds is <60 or >86400)throw new ArgumentOutOfRangeException(nameof(duration));
                RunWpfChecks(vault,root,false,seconds);
                Console.WriteLine($"PASS {passed} WPF stability checks");
                return 0;
            }
            if(args is ["--flow-view"])
            {
                RunWpfChecks(vault,root,false,flows:true);
                Console.WriteLine($"PASS {passed} flow checks");return 0;
            }
            if(args is ["--nodes"])
            {
                RunWpfChecks(vault,root,false,nodes:true);
                Console.WriteLine($"PASS {passed} node checks");return 0;
            }
            if(args is ["--editors"])
            {
                RunWpfChecks(vault,root,false,editors:true);
                Console.WriteLine($"PASS {passed} editor checks");return 0;
            }
            if(args is ["--keyboard"])
            {
                RunWpfChecks(vault,root,false,keyboard:true);
                Console.WriteLine($"PASS {passed} keyboard checks");return 0;
            }
            if(args.Length>0 && args[0]=="--ui")
            {
                RunWpfChecks(vault,$"artifacts/{ProductInfo.Version}/screens",args.Contains("--load"));
                Console.WriteLine($"PASS {passed} WPF checks");
                return 0;
            }
            if(args is ["--ui-samples",string output,..])
            {
                string? Comparison(string key)=>Array.IndexOf(args,key) is var index&&index>=2?args[index+1]:null;
                UiSamples(vault,output,args.Contains("--perf"),args.Contains("--matrix"),
                    args.Contains("--system-headings"),Comparison("--image"),Comparison("--font"));return 0;
            }
            if(args.Length>0 && args[0]=="--render")
            {
                RenderUi(vault,args.Length>1?args[1]:$"artifacts/{ProductInfo.Version}/screens");
                return 0;
            }
            if(args.Length>0 && args[0]=="--tunnel")
            {
                CheckTunnel(vault).GetAwaiter().GetResult();
                Console.WriteLine($"PASS {passed} service checks");return 0;
            }
            if(args is ["--pipe-window"]){PipeWindows(vault).GetAwaiter().GetResult();return 0;}
            if(args is ["--startup-window"]){StartupWindows(vault).GetAwaiter().GetResult();return 0;}
            if(args is ["--updates"]){CheckUpdates(vault).GetAwaiter().GetResult();return 0;}
            if(args.Length>0&&args is not (["--desktop"] or ["--fast"])) { Console.Error.WriteLine("Unknown or incomplete test scope.");return 2; }
            CheckAddressPolicy(vault);
            CheckReleaseDocumentation();
            CheckControlConnections().GetAwaiter().GetResult();
            CheckDesktop(vault);
            if(args is ["--desktop"])
            {
                CheckUpdates(vault).GetAwaiter().GetResult();
                Console.WriteLine($"PASS {passed} launch and update checks");
                return 0;
            }
            CheckDnsLease().GetAwaiter().GetResult();
            CheckLoopback(vault,1,false).GetAwaiter().GetResult();
            CheckOfflineGeo(vault).GetAwaiter().GetResult();
            Check(vault).GetAwaiter().GetResult();
            CheckClient(vault).GetAwaiter().GetResult();
            CheckFormats(vault).GetAwaiter().GetResult();
            CheckSelections(vault).GetAwaiter().GetResult();
            HealthPin(vault).GetAwaiter().GetResult();
            CheckIntegrity(vault).GetAwaiter().GetResult();
            CheckRouteWindow(vault).GetAwaiter().GetResult();
            CheckTunnel(vault).GetAwaiter().GetResult();
            CheckMeasurements(vault).GetAwaiter().GetResult();
            CheckBenchmarks(vault).GetAwaiter().GetResult();
            CheckAudit(vault).GetAwaiter().GetResult();
            CheckUsage(vault).GetAwaiter().GetResult();
            CheckRecovery(vault).GetAwaiter().GetResult();
            CheckUpdates(vault).GetAwaiter().GetResult();
            CheckWebImport().GetAwaiter().GetResult();
            Console.WriteLine($"PASS {passed} checks");
            return 0;
        }
        catch(Exception e) { Console.Error.WriteLine(e);return 1; }
        finally
        {
            Bootstrap.CleanupTemp(root);
        }
    }
    static async Task Check(Vault vault)
    {
        using var server=new LocalServer();
        var pkg=new CorePackage(vault);
        var journal=new Journal();
        int port=WindowsIntegration.FreePort();
        var prefs=new Preferences{Transport=Transport.Local,Port=port,TestUrl=server.Url+"/delay",UnifiedDelay=false};
        var content=$$"""
        mixed-port: 11111
        port: 11222
        allow-lan: true
        external-controller: 0.0.0.0:55317
        external-controller-pipe: foo
        secret: hostile
        dns:
          enable: false
          listen: 0.0.0.0:55553
        tun:
          enable: true
        listeners:
          - name: ShouldNotBeUsed
            type: http
            listen: 0.0.0.0
            port: 56789
        shared: &common {type: http, server: 127.0.0.1, port: {{server.Port}}}
        proxies:
          - <<: *common
            name: "测试 · 蓝 / A"
          - <<: *common
            name: "测试 B"
        proxy-groups:
          - name: "手动选择"
            type: select
            proxies: ["测试 · 蓝 / A", "测试 B", DIRECT]
        rules:
          - MATCH,手动选择
        """;
        var sample=Single(content);
        var built=Configuration.Build(sample,prefs,18231,new string('k',40),true);
        Expect(!built.Yaml.Contains("hostile")&&!built.Yaml.Contains("0.0.0.0")&&!built.Yaml.Contains("listeners")&&!built.Yaml.Contains("external-controller-pipe")&&!built.Yaml.Contains("11111"),"ignore imported network listeners and secrets");
        Expect(built.Catalog.Count==2&&built.Catalog.Rules.Count==1,"YAML merges, Unicode and rule index");
        var managed=Configuration.Build(Single("""
            dns: {Listen: '0.0.0.0:55550'}
            proxy-providers:
              group: {type: http, Type: file, PATH: banned, url: 'https://test.invalid/proxies', Url: 'file://banned'}
            """),prefs with{Transport=Transport.Tun});
        Expect(!managed.Yaml.Contains("banned")&&!managed.Yaml.Contains("55550")&&managed.Yaml.Contains("https://test.invalid/proxies"),
            "TUN config strips case aliases of imported listener and provider path controls");
        Expect(built.Yaml.Contains("mixed-port: 0") && built.Yaml.Contains("127.0.0.1:18231"),"probe config binds no inbound");
        var state=new ClientState{ Settings=prefs }.Put(sample);
        await CheckDurability(vault,state);
        await CheckVaultMigration(vault);
        await CheckEngineReview(vault);
        CheckControlResponses();
        await CheckTransfers(vault);
        await CheckProxyRecovery(vault,port);
        vault.Save(state);
        var decoded=vault.Load();
        Expect(decoded.Active?.Body==content&&!Encoding.UTF8.GetString(File.ReadAllBytes(vault.Data)).Contains("proxy-groups"),"DPAPI vault round trip");
        vault.Save(state.Put(sample with{Title="second"}));
        File.WriteAllText(vault.Data,"damaged");
        Expect(vault.Load().Active?.Title==sample.Title && vault.Recovered,"vault restores previous good copy");
        var internet=new FakeInternet();
        var initial=internet.Read();
        var lease=new ProxyLease(vault,internet,false);
        lease.Apply(port,"localhost");
        Expect(internet.Read().Server=="127.0.0.1:"+port,"test double applies system proxy");
        Expect(lease.Restore()&&internet.Read()==initial,"restore system proxy with PAC and bypass");
        lease.Apply(port,"localhost");
        internet.Set(new(3,"external:9000","other",""));
        Expect(!lease.Restore()&&internet.Read().Server=="external:9000","preserve external changes");
        lease.Apply(port,"localhost");
        Expect(new ProxyLease(vault,internet,false).Restore()&&internet.Read().Server=="external:9000","crash recovery from protected snapshot");
        var wininet=new InternetOptions().Read();
        Expect(wininet.Flags is >=0 and <256,"read-only WinINet interop");
        Expect(WindowsIntegration.StartupCommand(true).EndsWith("--startup --silent"),"silent autostart command quoting");
        Expect(WindowsIntegration.StartupMatches(WindowsIntegration.StartupCommand(true),true)&&
            !WindowsIntegration.StartupMatches(WindowsIntegration.StartupCommand(true),false)&&
            !WindowsIntegration.StartupMatches(@"""C:\old\OneClash.exe"" --startup",false),
            "moved and mismatched startup entries are detected without changing the registry");
        Expect(!Journal.Clean("x https://example.org/api/token?s=secret password=other").Contains("secret"),"redact addresses and parameters");
        await Reject(()=>Task.FromResult(Configuration.Build(Single("proxies: &x [*x]"),prefs)),"reject recursive aliases");
        await Reject(()=>Task.FromResult(Configuration.Build(Single("proxies: []\nproxies: []"),prefs)),"reject duplicate YAML keys");
        await Reject(()=>Task.FromResult(Configuration.Build(Single("proxy-providers: {p: {type: file, path: ../secret}}"),prefs)),"forbid provider path reads");
        server.Body=content;
        var remote=await SubscriptionSource.Download(new Profile {Url=server.Url+"/subscription"},false,false,Ct);
        Expect(remote.Body.Contains("手动选择")&&remote.Quota.Used==28&&remote.Quota.Total==512&&remote.ETag=="\"stable\"","remote subscription + quota + ETag");
        var saved=await SubscriptionSource.Download(remote with{Url=server.Url+"/notmodified"},false,false,Ct);
        Expect(saved.Body==remote.Body,"HTTP 304 retains content");
        await Reject(async()=>await SubscriptionSource.Download(remote with{Url=server.Url+"/bad"},false,false,Ct),"reject HTML subscription");
        await Reject(()=>CoreSession.Validate(pkg,vault,Single(content.Replace("MATCH,手动选择","MATCH,unknown-target")),prefs,Ct),"Mihomo rejects invalid policy");
        var simple="proxies:\n  - {name: solo, type: http, server: 127.0.0.1, port: "+server.Port+"}";
        var auto=await CoreSession.Validate(pkg,vault,Single(simple),prefs,Ct);
        Expect(auto.Primary=="节点选择"&&auto.Rules.Last().Target=="节点选择","generate groups and private bypass routes");
        Expect(!auto.Nodes.Values.Any(x=>x.Automatic),"a list of individual nodes creates manual selection only");
        string link="ss://"+Convert.ToBase64String("aes-128-gcm:example-password"u8)+"@127.0.0.1:8388#Tokyo";
        var imported=await CoreSession.Validate(pkg,vault,Single(Convert.ToBase64String(Encoding.UTF8.GetBytes(link))),prefs,Ct);
        Expect(imported.Nodes.ContainsKey("Tokyo"),"Base64 Shadowsocks subscription");
        var common=new Profile {Url=server.Url+"/subscription/generic?token=test%2Bonly%3D"};
        var yaml=await SubscriptionSource.Download(common,false,true,Ct);
        Expect(yaml.Body==remote.Body&&yaml.Quota.Used==28&&server.LastRequest!.Contains("token=test%2Bonly%3D")&&
            server.LastAgent=="clash.meta/"+ProductInfo.CoreVersion&&server.LastAccept!.Contains("application/yaml"),
            "read generic text/html YAML and quota without changing the signed query");
        foreach(var value in new[]{link,Convert.ToBase64String(Encoding.UTF8.GetBytes("# nodes\n"+link))})
        {
            server.Body="\uFEFF  "+value+"\r\n";
            var generic=await SubscriptionSource.Download(common with {UserAgent="custom/1.0"},false,true,Ct);
            var parsed=await CoreSession.Validate(pkg,vault,generic,prefs,Ct);
            Expect(parsed.Nodes.ContainsKey("Tokyo")&&server.LastAgent=="custom/1.0",
                "Mihomo validates mislabelled plain and Base64 node lists with custom agent");
        }
        foreach(var (body,expected) in new[]{("<html><input type=password>never-echo","登录页"),
            ("\uFEFF \r\n<!DOCTYPE html><title>Just a moment...</title>never-echo","安全验证页"),("<HTML>never-echo","网页")})
        {
            server.Body=body;
            try {await SubscriptionSource.Download(common,false,false,Ct);throw new Exception("HTML accepted");}
            catch(UserError e){Expect(e.Message.Contains(expected)&&!e.Message.Contains("never-echo")&&!e.Message.Contains("token"),
                "reject actual pages privately · "+expected);}
        }
        try {await SubscriptionSource.Download(common with {Url=server.Url+"/redirect-page"},false,false,Ct);throw new Exception("redirect accepted");}
        catch(UserError e){Expect(e.Message.Contains("跳转"),"identify redirects to web pages");}
        server.Body=content;
        var tun=await CoreSession.Validate(pkg,vault,sample,prefs with{ Transport=Transport.Tun,Sniff=true,AllowLan=true,LanPassword="sample-password1"},Ct);
        Expect(tun.Count==2,"TUN and LAN config validation only, no network changes");
        await CoreSession.Validate(pkg,vault,sample,prefs,Ct);
        try
        {
            await using(var probe=await CoreSession.Start(pkg,vault,journal,sample,prefs,true,Ct))
            {
                Expect(WindowsIntegration.PortAvailable(port),"probe does not listen on mixed port");
                Expect(WindowsIntegration.OwnsPort(probe.ApiPort,probe.ProcessId),"enforce controller PID ownership");
                using var client=new HttpClient(new HttpClientHandler{UseProxy=false});
                using var unauth=await client.GetAsync($"http://127.0.0.1:{probe.ApiPort}/proxies");
                Expect(unauth.StatusCode==HttpStatusCode.Unauthorized,"controller rejects missing token");
                var node=probe.Catalog.Nodes["测试 · 蓝 / A"];
                var ms=await probe.Test(node,prefs,Ct);
                Console.WriteLine($"delay={ms}, proxy count={server.ProxyRequests}, request={server.LastRequest}");
                Expect(ms>0&&server.ProxyRequests>0,"real Mihomo proxy delay via local HTTP server");
            }
            await using(var session=await CoreSession.Start(pkg,vault,journal,sample,prefs,false,Ct))
            {
                Expect(!WindowsIntegration.PortAvailable(port),"real mixed listener");
                await session.Select("手动选择","测试 B",Ct);
                Expect((await session.Nodes(Ct)).CurrentNode(Routing.Rule)=="测试 B","change proxy group via API");
                await session.ChangeMode(Routing.Global,Ct);
                await session.ChangeMode(Routing.Rule,Ct);
                using var http=new HttpClient(new HttpClientHandler{ Proxy=new WebProxy("http://127.0.0.1:"+port,false),UseProxy=true });
                string text=await http.GetStringAsync("http://oneclash.invalid/traffic");
                Expect(text=="verified via OneClash"&&server.LastRequest!.Contains("/traffic"),"end-to-end HTTP proxy to isolated upstream");
                await VerifySocks(port);
                var pending=http.GetAsync("http://oneclash.invalid/hold");
                await Task.Delay(120);
                var stats=await session.Stats(true,Ct);
                Expect(stats.Count>0&&stats.Flows.Any(f=>f.Host=="oneclash.invalid"),"live connection details");
                await session.Drop(stats.Flows.First(f=>f.Host=="oneclash.invalid").Id,Ct);
                server.Hold.TrySetResult(true);
                try { using var response=await pending; }catch(HttpRequestException){}
                await session.Drop(null,Ct);
                await session.Flush(false,Ct);
                await session.Reload(sample with {Overrides=[new("DOMAIN","oneclash.invalid","REJECT")]},prefs,Ct);
                try
                {
                    var blocked=await http.GetStringAsync("http://oneclash.invalid/blocked");
                    Expect(blocked!="verified via OneClash","custom rule takes effect");
                }
                catch(HttpRequestException){Expect(true,"custom rule hot-reload blocks request");}
            }
            Expect(WindowsIntegration.PortAvailable(port),"port released on disconnect");
        }
        catch { foreach(var row in journal.Read())Console.WriteLine(row.Message);throw; }
    }

    static async Task VerifySocks(int port)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var tcp=new TcpClient();
        var ct=timeout.Token;
        await tcp.ConnectAsync(IPAddress.Loopback,port,ct);
        using var stream=tcp.GetStream();
        await stream.WriteAsync(new byte[]{5,1,0},ct);
        byte[] greeting=new byte[2];
        await stream.ReadExactlyAsync(greeting,ct);
        Expect(greeting.SequenceEqual(new byte[]{5,0}),"SOCKS5 mixed-port handshake");
        var dest="oneclash.invalid"u8.ToArray();
        await stream.WriteAsync(new byte[]{5,1,0,3,(byte)dest.Length}.Concat(dest).Concat(new byte[]{0,80}).ToArray(),ct);
        byte[] status=new byte[4]; await stream.ReadExactlyAsync(status,ct);
        if(status[1]!=0)throw new IOException("SOCKS5 relay failed");
        var addrLength=status[3] switch {1=>4,4=>16,3=>stream.ReadByte(),_=>throw new IOException()};
        await stream.ReadExactlyAsync(new byte[addrLength+2],ct);
        await stream.WriteAsync("GET /socks5 HTTP/1.1\r\nHost: oneclash.invalid\r\nConnection: close\r\n\r\n"u8.ToArray(),ct);
        using var reader=new StreamReader(stream);
        string reply=await reader.ReadToEndAsync(ct);
        Expect(reply.EndsWith("verified via OneClash"),"end-to-end SOCKS5 relay via local upstream");
    }
}
