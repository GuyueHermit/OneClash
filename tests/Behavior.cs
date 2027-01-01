using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Diagnostics;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task CheckClient(Vault vault)
    {
        using var server=new LocalServer();
        var port=WindowsIntegration.FreePort();
        var settings=new Preferences {Transport=Transport.SystemProxy,Port=port,TestUrl=server.Url+"/delay",UnifiedDelay=false};
        var internet=new FakeInternet();var original=internet.Read();
        var valid=$$"""
            proxies:
              - name: 标准 A
                type: http
                server: 127.0.0.1
                port: {{server.Port}}
              - name: 标准 B
                type: http
                server: 127.0.0.1
                port: {{server.Port}}
            """;
        server.Body=valid;
        vault.Save(new ClientState{Settings=settings});
        await using var app=new Client(vault,internet);
        app.Alert+=(message,issue)=>Console.WriteLine($"alert {issue} - {message}");
        await app.Initialize();
        try
        {
            var profile=await SubscriptionSource.Download(new(){Url=server.Url+"/subscription?token=never-print-me"},false,true,Ct);
            await app.Import(profile,true);
            Expect(app.Active!=null&&app.Catalog.Count==2&&!app.Connected,"client imports validated YAML without launching persistent engine");
            string group=app.Catalog.Primary!;
            await app.Choose(group,"标准 B");
            await app.Star("标准 B");
            Expect(app.Active!.Selection[group]=="标准 B"&&app.Active.Stars.Contains("标准 B"),"offline group selection and favorite");
            await app.TestNodes(["标准 A","标准 B"]);
            Expect(app.Tested==2&&app.Latencies.Values.All(d=>d>0)&&app.Runtime==null&&internet.Read()==original,"batch latency tests leave network untouched");
            await Reject(()=>app.ConnectAutomatically(),"silent start does not replace another application’s proxy or PAC");
            Expect(internet.Read()==original&&!app.Connected,"deferred auto-connect leaves the system backend unchanged");
            await app.Connect();
            Expect(app.Connected&&app.Catalog.CurrentNode(Routing.Rule)=="标准 B","offline choice applied at connect");
            int mainPid=app.Runtime!.ProcessId;
            using(File.Open(vault.Data,FileMode.Open,FileAccess.Read,FileShare.None))
                await Reject(()=>app.Choose(group,"标准 A"),"a failed choice write reports a storage error");
            Expect(app.Runtime.ProcessId==mainPid && app.Active!.Selection[group]=="标准 B" &&
                (await app.Runtime.Nodes(Ct)).CurrentNode(Routing.Rule)=="标准 B" &&
                app.Catalog.CurrentNode(Routing.Rule)=="标准 B" && vault.Load().Active!.Selection[group]=="标准 B",
                "choice rollback restores the same node in the live core, UI and storage");
            var samplingBefore=(await app.Runtime.Nodes(Ct)).Nodes["标准 A"].Delay;
            await app.TestNodes(["标准 A"]);
            var afterTest=await app.Runtime.Nodes(Ct);
            Expect(app.Tested==1 && app.Latencies["标准 A"]>0 && afterTest.Nodes["标准 A"].Delay==samplingBefore,
                "manual ping cannot feed automatic selection in the running core");
            Expect(app.Active!.Selection[group]=="标准 B" && afterTest.CurrentNode(Routing.Rule)=="标准 B" && app.Runtime.ProcessId==mainPid,
                "latency measurement keeps the live proxy and saved choice");
            var payload=await DownloadTest.Run(app.Package,app.Prefs,app.Active!,app.Catalog.Nodes["标准 A"],"http://download-test.invalid/payload",Ct);
            Expect(payload.Bytes==1024*1024&&payload.BytesPerSecond>0&&server.LastRequest!.Contains("/payload"),"isolated node throughput measurement");
            Expect(app.Runtime.ProcessId==mainPid&&app.Catalog.CurrentNode(Routing.Rule)=="标准 B","download test keeps main session and selected node");
            Expect(internet.Read().Server=="127.0.0.1:"+port,"controller verified prior to applying test proxy");
            await app.Customize(app.Prefs with{Mode=Routing.Global});
            Expect(app.Connected&&app.Catalog.CurrentNode(Routing.Global)=="标准 B","GLOBAL uses primary group on initial connection");
            await app.Customize(app.Prefs with{Mode=Routing.Rule});
            await app.Edit(profile.Id,p=>p with { Overrides=[new("DOMAIN-SUFFIX","example.org","REJECT")] });
            Expect(app.Active!.Overrides.Count==1&&app.Connected,"user overrides survive live reconfiguration");
            await app.Edit(profile.Id,p=>p with{Updated=DateTimeOffset.Now.AddDays(-1)});
            server.Body=valid.Replace("标准 A","标准 C");
            await app.Maintenance();
            Expect(app.Active!.Body.Contains("标准 C")&&app.Active.Previous==valid&&app.Catalog.Nodes.ContainsKey("标准 C"),"due subscription reloads automatically and records rollback");
            Expect(app.Active!.Overrides.Count==1&&app.Active.Stars.Count==1&&app.Active.Selection[group]=="标准 B","personal choices survive subscription updates");
            int liveId=app.Runtime!.ProcessId;
            await app.Import(profile with {Title="更改名称",UpdateMinutes=30},true,Ct,profile);
            Expect(app.Active!.Title=="更改名称"&&app.Active.UpdateMinutes==30&&app.Active.Body==server.Body&&
                app.Active.Previous==valid&&app.Active.Overrides.Count==1&&app.Active.Stars.Count==1&&app.Runtime!.ProcessId==liveId,
                "editing metadata during automatic refresh does not overwrite new nodes or local preferences");
            await Reject(()=>app.Import(profile with {Body=valid+"\n# edited"},false,Ct,profile,true),"stale editor cannot overwrite a newer subscription body");
            var alternate=Single(valid.Replace("标准 B","独立配置节点"));
            await app.Import(alternate,false);
            Expect(app.Active.Id==profile.Id&&app.Connected,"importing an inactive profile leaves the existing session in place");
            await app.Use(alternate.Id);
            int newOwner=app.Runtime!.ProcessId;
            Expect(app.Catalog.Nodes.ContainsKey("独立配置节点")&&newOwner!=liveId&&WindowsIntegration.OwnsMixedPort(port,newOwner)&&
                !WindowsIntegration.OwnsPort(port,liveId),"profile replacement retains entry with one newly verified owner");
            await Reject(()=>app.Delete(alternate.Id),"cannot delete an active profile in use");
            await app.Use(profile.Id);
            liveId=app.Runtime!.ProcessId;
            Expect(app.Catalog.CurrentNode(app.Prefs.Mode)=="标准 B"&&liveId!=newOwner&&WindowsIntegration.OwnsMixedPort(port,liveId)&&
                !WindowsIntegration.OwnsPort(port,newOwner),"switching back restores original node selection and owns both listeners");
            await app.Delete(alternate.Id);
            await Reject(()=>app.Import(alternate,false,Ct,alternate,true),"an open editor cannot recreate a removed profile");
            var old=app.Active;
            server.Unavailable=true;
            await Reject(()=>app.Refresh(profile.Id,true),"HTTP 503 on a subscription refresh is reported");
            Expect(app.Active!.Body==old!.Body && app.Active.Error.Contains("503") && app.Runtime?.ProcessId==liveId
                && app.Connected && vault.Load().Active?.Body==old.Body,"outage retains saved subscription, live nodes and process");
            server.Unavailable=false;
            server.Body="proxies:\n  - name: missing-type";
            await Reject(()=>app.Refresh(profile.Id,true),"invalid remote update reported");
            Expect(app.Active!.Error.Length>0 && old!.Body==app.Active.Body && app.Connected, "failed subscription leaves good version running");
            var report=await LocalReport.Inspect(app,false,Ct);
            Expect(report.Text.Contains("本次连接尝试重载 0 次"),"network diagnostics count only automatic link reload attempts");
            Expect(report.Text.Contains("上次更新失败")&&report.Text.Contains("存在冲突")&&report.Text.Contains("认证正常")&&
                !new[]{app.Active!.Title,app.Active.Url,"never-print-me","127.0.0.1","标准 B","example.org","503",vault.Root}.Any(report.Text.Contains),
                "diagnostics contain actionable statuses but no subscription, error detail, endpoint, label, rule or path");
            await CheckRefresh(app,server,old!,liveId);
            Expect(!app.Log.Read().Any(x=>x.Message.Contains("never-print-me")),"subscription secrets not logged");
            await app.Customize(app.Prefs with{Transport=Transport.Local});
            Expect(app.Connected&&internet.Read()==original,"switch to local transport restores previous proxy");
            await Reject(()=>app.Customize(app.Prefs with{Port=server.Port,FixedPort=true}),"fixed port conflict reported");
            Expect(app.Prefs.Port==port&&app.Connected,"conflict does not tear down live core");
            await app.Poll(true);
            Expect(app.History.Count>0,"real traffic snapshot stored");
            await CheckWake(app,port);
            var id=app.Runtime!.ProcessId;
            using(var child=Process.GetProcessById(id))child.Kill();
            var watch=Stopwatch.StartNew();
            while((!app.Connected||app.Runtime?.ProcessId==id)&&watch.Elapsed<TimeSpan.FromSeconds(12))await Task.Delay(60);
            if(!app.Connected)Console.WriteLine($"reconnect elapsed {watch.Elapsed} port available {WindowsIntegration.PortAvailable(port)} gate {app.Changing} retry {app.Prefs.Reconnect}");
            Expect(app.Connected&&app.Runtime?.ProcessId!=id,"unexpected core exit triggers guarded reconnect");
            await app.Disconnect();
            Expect(!app.Connected&&internet.Read()==original,"full controller disconnect");
            var slow=app.Prefs with { TestUrl=server.Url+"/slow" };
            await app.Customize(slow);
            var testing=app.TestNodes(["标准 B"]);
            await Task.Delay(300);app.CancelTests();
            try {await testing;}catch(OperationCanceledException){}
            Expect(!app.Testing,"in-flight tests cancel cleanly");
            var backupFile=Path.Combine(vault.Root,"test.oneclash");
            await app.Backup(backupFile);
            var backup=ProfileBackup.Open(backupFile);
            Expect(backup.Profiles.Count==1&&!Encoding.UTF8.GetString(File.ReadAllBytes(backupFile)).Contains("never-print-me"),"profile backup uses protected local account storage");
            await Reject(()=>app.Merge(backup),"existing subscription is not overwritten on merge");
            await app.Delete(profile.Id);
            Expect(app.State.Profiles.Count==0&&!File.Exists(vault.Data+".bak"),"delete profile and clear stale backup");
            await app.Merge(backup);
            Expect(app.Active?.Id!=profile.Id&&app.Active!.Stars.Contains("标准 B")&&app.Active.Overrides.Count==1&&app.Active.Selection[group]=="标准 B","merge restores favorites and policies with fresh profile ID");
            await app.Customize(app.Prefs with{Transport=Transport.SystemProxy,TestUrl=server.Url+"/delay"});
            await app.Connect();
            using(var child=Process.GetProcessById(app.Runtime!.ProcessId))child.Kill();
            watch.Restart();
            while(!app.Recovering&&watch.Elapsed<TimeSpan.FromSeconds(7))await Task.Delay(20);
            Expect(app.Recovering&&internet.Read()==original,"recovery restores the original proxy before retrying");
            internet.Set(new ProxyValues(3,"claimed.invalid:2345","localhost",""));
            while(app.Recovering&&watch.Elapsed<TimeSpan.FromSeconds(10))await Task.Delay(40);
            Expect(!app.Connected&&!app.Recovering&&internet.Read().Server=="claimed.invalid:2345"&&!File.Exists(vault.CrashRecord),
                "an external change during the reconnect delay prevents proxy takeover");
            await app.Connect();
            internet.Set(new ProxyValues(3,"replacement.invalid:1234","localhost",""));
            await Reject(()=>app.Customize(app.Prefs with{Bypass="localhost"}),
                "a pending port or bypass change cannot reclaim another application's system proxy");
            Expect(internet.Read().Server=="replacement.invalid:1234" && app.Connected,
                "external proxy is untouched before the next ownership check");
            await app.Poll(false);
            Expect(!app.Connected&&internet.Read().Server=="replacement.invalid:1234","external proxy takeover is respected");
            Expect(!Directory.EnumerateFiles(vault.EngineFolder,"*.yaml",SearchOption.AllDirectories).Any(),"no plaintext runtime YAML created");
        }
        catch
        {
            foreach(var line in app.Log.Read().TakeLast(15))Console.WriteLine(line.Message);
            throw;
        }
    }

    static async Task CheckFormats(Vault vault)
    {
        var package=new CorePackage(vault);
        var prefs=new Preferences{Transport=Transport.Local, Port=WindowsIntegration.FreePort()};
        const string id="a93a408a-6680-4f09-8fea-c85736d62784";
        string vmess=Convert.ToBase64String(Encoding.UTF8.GetBytes($$"""{"v":"2","ps":"VMess","add":"127.0.0.1","port":"443","id":"{{id}}","aid":"0","net":"ws","path":"/ws","host":"example.net","tls":"tls"}"""));
        var uris=$"""
            vmess://{vmess}
            vless://{id}@127.0.0.1:443?security=tls&sni=example.net&type=ws&path=%2Ftest#VLESS
            hy2://my-example@127.0.0.1:443/?sni=example.net#HY2
            trojan://password@127.0.0.1:443?type=grpc&serviceName=Foo&sni=example.net#Trojan
            tuic://{id}:password@127.0.0.1:444?congestion_control=cubic&sni=example.net#TUIC
            anytls://example@127.0.0.1:443?sni=example.net#AnyTLS
            socks5://test:secret@127.0.0.1:10080#SOCKS
            """;
        var converted=await CoreSession.Validate(package,vault,Single(uris),prefs,Ct);
        Expect(converted.Count==7,"VMess / VLESS / Hysteria2 / Trojan / TUIC / AnyTLS / SOCKS5 URIs");
        await Reject(()=>Task.Run(()=>ShareLinks.Parse(new string('界',SubscriptionSource.Limit/3+1))),"pasted input limit also covers multibyte UTF-8");
        var inline="""
            proxy-providers:
              pool:
                type: inline
                payload:
                  - {name: TestInPool, type: http, server: 127.0.0.1, port: 11000}
            rule-providers:
              allow:
                type: inline
                behavior: domain
                payload:
                  - example.org
            proxy-groups:
              - name: Entry
                type: select
                use: [pool]
            rules:
              - RULE-SET,allow,DIRECT
              - MATCH,Entry
            """;
        var providers=await CoreSession.Validate(package,vault,Single(inline),prefs,Ct);
        Expect(providers.RuleSets.Contains("allow")&&providers.Providers.Contains("pool"),"proxy provider and rule provider");
        await using(var probe=await CoreSession.Start(package,vault,new Journal(),Single(inline),prefs,true,Ct))
        {
            Expect(probe.Catalog.Nodes[Node.SourceKey("pool","TestInPool")].Provider=="pool"&&probe.Catalog.Nodes["Entry"].Members.Contains(Node.SourceKey("pool","TestInPool")),"load provider members via authenticated API");
        }
        using var server=new LocalServer();
        var external=$$"""
            proxy-providers:
              nodes:
                type: http
                url: {{server.Url}}/subscription/slow
                interval: 3600
                path: ../../outside
            """;
        server.Body=$$"""
            proxies:
              - {name: Local, type: http, server: 127.0.0.1, port: {{server.Port}}}
            """;
        prefs=prefs with{TestUrl=server.Url+"/delay"};
        var remote=Single(external);
        await using(var probe=await CoreSession.Start(package,vault,new Journal(),remote,prefs,true,Ct))
        {
            Expect(probe.Catalog.Nodes[Node.SourceKey("nodes","Local")].Provider=="nodes","a slow HTTP provider is ready in the first snapshot, import path ignored");
            remote=probe.SealedProfile;
            var delay=await probe.Test(probe.Catalog.Nodes[Node.SourceKey("nodes","Local")],prefs,Ct);
            Expect(delay>0,"measure a provider-only node with dedicated healthcheck API");
        }
        int priorRequests=server.SubscriptionRequests;
        server.Unavailable=true;
        await using(var cachedProbe=await CoreSession.Start(package,vault,new Journal(),remote,prefs,true,Ct))
        {
            Expect(server.SubscriptionRequests==priorRequests,"cached startup never revalidates the source");
            Expect(cachedProbe.Catalog.Nodes.TryGetValue(Node.SourceKey("nodes","Local"),out var cached)&&cached.Provider=="nodes",
                "cached HTTP proxy provider usable after source outage");
        }
    }
}
