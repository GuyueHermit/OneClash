using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Http;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task CheckTunnel(Vault vault)
    {
        await CheckDnsLease();
        using var identity=WindowsIdentity.GetCurrent();
        var sid=identity.User!;
        Expect(TunService.CompatibleHost("1.1.0.0")&&TunService.CompatibleHost("1.2.0.0")&&TunService.CompatibleHost("1.2.1.0")&&
            TunService.CompatibleHost("1.2.2.0")&&TunService.CompatibleHost("1.2.3.0")&&TunService.CompatibleHost("1.2.4.0")&&TunService.CompatibleHost("1.2.5.0")&&TunService.CompatibleHost("1.2.6.0")&&
            TunService.CompatibleHost("1.3.0.0")&&TunService.CompatibleHost(ProductInfo.Version+".0")&&!TunService.CompatibleHost("1.0.0.0")&&!TunService.CompatibleHost(null),
            "the interface upgrade keeps compatible TUN services without reinstalling");
        Expect(TunService.SupportsIdleExit("1.3.0.0")&&TunService.SupportsIdleExit("1.3.1.0")&&
            TunService.SupportsIdleExit("1.3.2.0")&&TunService.SupportsIdleExit("1.3.3.0")&&TunService.SupportsIdleExit("1.3.4.0")&&TunService.SupportsIdleExit(ProductInfo.Version+".0")
            &&!TunService.SupportsIdleExit("1.2.6.0")&&!TunService.SupportsIdleExit("9.9.9.0")&&!TunService.SupportsIdleExit(null),
            "hotfixes reuse known 1.3.x hosts without sending exit-idle to legacy or unknown services");
        var legacy=new TunService.HostStatus("1.1.0.0",4,false);
        var recent=new TunService.HostStatus("1.3.1.0",1,false);
        var previous=new TunService.HostStatus("1.3.4.0",4,false);
        var udp1=new TunService.HostStatus("1.3.5.0",4,false);
        var v136=new TunService.HostStatus("1.3.6.0",4,false);
        Expect(v136.Supported&&v136.HasUdpIsolation&&v136.ReadsAddressPolicy&&!v136.HasRouteGuard,
            "1.3.6 retains static and UDP support without promising dynamic protection");
        await Reject(()=>Task.Run(()=>Configuration.CheckLegacy(Single("""
              proxy-providers:
                Feed: {type: inline, payload: [{name: X, type: http, server: 127.0.0.1, port: 8}]}
              """),new Preferences{Mode=Routing.Global},true)),"dynamic profiles require a capable service before starting TUN");
        var v137=new TunService.HostStatus("1.3.7.0",4,false);
        Expect(v137.Supported&&v137.HasRouteGuard&&v137.HasUdpIsolation&&v137.Modern,
            "1.3.7 remains a compatible guarded host");
        var v140=new TunService.HostStatus("1.4.0.0",4,false);
        Expect(v140.Supported&&v140.HasRouteGuard&&v140.HasUdpIsolation&&v140.Modern&&v140.UpdateAvailable,
            "1.4.0 remains compatible during the recovery upgrade");
        var v150=new TunService.HostStatus("1.5.0.0",4,false);
        Expect(v150.Supported&&v150.Modern&&v150.HasRouteGuard&&v150.HasUdpIsolation&&v150.ReadsAddressPolicy&&v150.UpdateAvailable,
            "1.5.0 keeps guarded selections and UDP isolation until the user updates the service");
        var v160=new TunService.HostStatus("1.6.0.0",4,false);
        Expect(v160.Supported&&v160.Modern&&v160.HasRouteGuard&&v160.HasUdpIsolation&&v160.ReadsAddressPolicy&&v160.UpdateAvailable,
            "1.6.0 remains usable without silently granting new service capabilities");
        var v170=new TunService.HostStatus("1.7.0.0",4,false);
        Expect(v170.Supported&&v170.Modern&&v170.HasRouteGuard&&v170.HasUdpIsolation&&v170.ReadsAddressPolicy&&v170.UpdateAvailable,
            "1.7.0 continues to use the v1 pipe after a patch update");
        var v180=new TunService.HostStatus("1.8.0.0",4,false);
        Expect(v180.Supported&&v180.Modern&&v180.HasRouteGuard&&v180.HasUdpIsolation&&v180.ReadsAddressPolicy&&v180.UpdateAvailable,
            "1.8.0 service remains usable after the desktop font update");
        var v181=new TunService.HostStatus("1.8.1.0",4,false);
        var v182=new TunService.HostStatus("1.8.2.0",4,false);
        Expect(v182.Supported&&v182.HasRouteGuard&&v182.SupportsFamily&&v182.ReadsAddressPolicy&&v182.UpdateAvailable,
            "1.8.2 retains explicit dual-stack verbs across the major update");
        Expect(v181.HasRouteGuard&&v181.ReadsAddressPolicy&&v181.UpdateAvailable&&!v181.SupportsFamily&&
            TunProtocol.Verb(false,TunFamily.Auto,false)=="start"&&TunProtocol.Verb(true,TunFamily.Auto,false)=="reload",
            "1.8.1 remains a Route4 host and receives the legacy verbs for automatic mode");
        foreach(bool reload in new[]{false,true})
        foreach(var family in new[]{TunFamily.Dual,TunFamily.V4})
        {
            await Reject(()=>Task.FromResult(TunProtocol.Verb(reload,family,false)),"unsupported override rejected before handoff");
            Expect(TunProtocol.Decode(TunProtocol.Verb(reload,family,true))==family,"explicit request round-trip");
        }
        var unlisted=v170 with {FileVersion="1.7.0.1"};
        Expect(!unlisted.Supported&&!unlisted.HasRouteGuard&&!unlisted.HasUdpIsolation&&!unlisted.UpdateAvailable,
            "unlisted service revisions are not assumed compatible");
        var latest=new TunService.HostStatus(ProductInfo.Version+".0",4,false);
        var unknown=new TunService.HostStatus("C:\\private-token",0,true);
        var prior=new TunService.HostStatus("2.0.0.0",1,false);
        var v201=new TunService.HostStatus("2.0.1.0",4,false);
        var v202=new TunService.HostStatus("2.0.2.0",4,false);
        var v203=new TunService.HostStatus("2.0.3.0",4,false);
        var v204=new TunService.HostStatus("2.0.4.0",4,false);
        Expect(v204.Supported&&v204.HasV2&&!v204.CanMaintain&&v204.HasRouteGuard&&v204.SupportsFamily&&v204.UpgradeWithApp&&
            v203.Supported&&v203.HasV2&&!v203.CanMaintain&&v203.HasRouteGuard&&v203.SupportsFamily&&v203.UpgradeWithApp&&
            v202.Supported&&v202.HasV2&&!v202.CanMaintain&&v202.HasRouteGuard&&v202.SupportsFamily&&v202.UpgradeWithApp&&
            v201.Supported&&v201.HasV2&&!v201.CanMaintain&&v201.HasRouteGuard&&v201.SupportsFamily&&v201.UpgradeWithApp&&
            prior.UpgradeWithApp&&(prior with{State=4}).UpgradeWithApp&&v182.UpgradeWithApp&&
            !(prior with{Disabled=true}).UpgradeWithApp&&!latest.UpgradeWithApp&&
            !default(TunService.HostStatus).UpgradeWithApp&&!unlisted.UpgradeWithApp&&
            !(prior with{FileVersion="9.9.9.0"}).UpgradeWithApp,
            "setup upgrades only an owned, enabled and recognized older service");
        Expect(latest.CanMaintain&&!prior.CanMaintain&&!v201.CanMaintain&&!v202.CanMaintain&&!v203.CanMaintain&&!v204.CanMaintain,
            "service copies are offered for maintenance only with the current worker");
        Expect(TunService.NeedsSetup(true,true,true,false)&&TunService.NeedsSetup(false,false,false,false)&&
            TunService.NeedsSetup(true,false,true,false)&&!TunService.NeedsSetup(true,true,false,true)&&
            !TunService.NeedsSetup(false,false,true,false),
            "old services request an update, compatible services connect and administrators can still start directly");
        Expect(TunService.CompatibleRuntimeWorker(ProductInfo.Version+".0","AA","AA")&&
            !TunService.CompatibleRuntimeWorker(ProductInfo.Version+".0","AA","BB")&&
            !TunService.CompatibleRuntimeWorker(ProductInfo.Version+".0",null,"AA")&&
            TunService.CompatibleRuntimeWorker("2.0.4.0","old","current")&&
            TunService.CompatibleRuntimeWorker("2.0.3.0","old","current")&&
            TunService.CompatibleRuntimeWorker("2.0.2.0","old","current")&&
            TunService.CompatibleRuntimeWorker("2.0.1.0","old","current")&&
            TunService.CompatibleRuntimeWorker("2.0.0.0","old","current")&&
            !TunService.CompatibleRuntimeWorker("2.9.0.0","old","current")&&
            !TunService.CompatibleRuntimeWorker("1.8.2.0","old","current")&&
            TunHealth.Summary(TunProtocol.UpgradeService)==TunProtocol.UpgradeService,
            "runtime accepts compatible older v2 hosts, pins the current worker and keeps upgrade diagnostics");
        Expect(legacy.Supported&&legacy.LegacyGeo&&!legacy.Modern&&legacy.Summary=="服务 1.1.0 · 运行中"&&
            !legacy.Summary.Contains("已连接"),"diagnostics distinguish the helper process from a connected VPN");
        Expect(recent.Modern&&!recent.LegacyGeo&&recent.Summary.Contains("未运行")&&
            (recent with{State=3}).Summary.Contains("正在停止"),"on-demand host reports idle and transition states");
        Expect(!unknown.Supported&&unknown.Summary.Contains("已禁用")&&!unknown.Summary.Contains("private"),
            "diagnostics redact unexpected host metadata and flag a disabled service");
        Expect(previous.ReadsAddressPolicy&&previous.Modern&&previous.UpdateAvailable&&!previous.HasUdpIsolation&&
            udp1.Supported&&udp1.ReadsAddressPolicy&&udp1.Modern&&udp1.UpdateAvailable&&udp1.HasUdpIsolation&&
            legacy.UpdateAvailable&&!legacy.ReadsAddressPolicy&&!unknown.UpdateAvailable&&
            latest.ReadsAddressPolicy&&!latest.UpdateAvailable&&latest.HasUdpIsolation,
            "1.3.5 retains UDP and address support while offering the global route guard upgrade");
        Expect(TunService.AccountAllowed(sid)&&!TunService.AccountAllowed(new SecurityIdentifier(WellKnownSidType.WorldSid,null)),
            "installation accepts the user SID and rejects Everyone");
        var damage=new RawSecurityDescriptor("D:(A;;GA;;;SY)(A;;GA;;;BA)");
        var buffer=new byte[damage.BinaryLength];damage.GetBinaryForm(buffer,0);
        var update=TunService.AddStartPermission(buffer,sid);
        var allowed=update.DiscretionaryAcl!.OfType<CommonAce>().Single(x=>x.SecurityIdentifier==sid);
        Expect(allowed.AccessMask==0x14&&allowed.AceQualifier==AceQualifier.AccessAllowed,"owner gets SCM start and query only");
        var req=TunService.Request(false,@"C:\Example Folder\OneClash.exe",sid.Value);
        Expect(req.Verb=="runas"&&req.Arguments=="--tun-install "+sid.Value&&!req.Arguments.Contains("restart"),"only the installation action asks for elevation");
        Expect(TunService.Request(true,req.FileName,sid.Value).Arguments=="--tun-uninstall "+sid.Value,"uninstall is a separate explicit action");
        var upgrade=TunService.Request(false,req.FileName,sid.Value,upgradeOnly:true);
        Expect(upgrade.Verb=="runas"&&upgrade.Arguments=="--tun-upgrade "+sid.Value&&upgrade.FileName==req.FileName,
            "app upgrades request a bound worker upgrade, never a fresh install or uninstall");
        using var upstream=new LocalServer();
        var settings=new Preferences{Transport=Transport.Tun,Port=WindowsIntegration.FreePort(),TestUrl=upstream.Url+"/delay"};
        var profile=Single($$"""
            proxies:
              - {name: "节点 A", type: http, server: 127.0.0.1, port: {{upstream.Port}}}
              - {name: "节点 B", type: http, server: 127.0.0.1, port: {{upstream.Port}}}
            proxy-groups:
              - {name: "手动", type: select, proxies: ["节点 A","节点 B"]}
            rules:
              - MATCH,手动
            """) with {Url="https://subscription.invalid/never-send-this",Previous="never-send-previous",Selection=new(){{"手动","节点 B"}}};
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(65));
        var ct=limit.Token;
        await CheckTunStartup(sid,ct);
        await CheckTunNegotiation(vault,sid,ct);
        var start=TunnelInput.From(profile,settings with{FixedPort=true});
        await Reject(()=>Task.Run(()=>(start with{Settings=settings with{Transport=Transport.Local}}).AsProfile()),"service rejects a non-TUN launch");
        await Reject(()=>Task.Run(()=>(start with{Settings=settings with{TunStack="bogus"}}).AsProfile()),"service enforces the allowed tunnel stacks");
        using(var stream=new MemoryStream())
        {
            await TunProtocol.Write(stream,new TunRequest("start",start),ct);
            string text=System.Text.Encoding.UTF8.GetString(stream.ToArray());
            Expect(!text.Contains("FixedPort"),"port policy is client-side and never expands the v1 service request");
            Expect(!text.Contains("never-send")&&!text.Contains("subscription.invalid"),"request excludes subscription URL and previous revisions");
        }
        bool large=false;
        try {await TunProtocol.Read<TunRequest>(new MemoryStream([255,255,255,127]),ct);}
        catch(InvalidDataException){large=true;}
        Expect(large,"oversized control frames are refused before allocating their payload");

        // Simulate an idle host being replaced as Windows opens the pipe.
        uint localPid=(uint)Environment.ProcessId;
        string handoff="OneClash.Handoff."+Guid.NewGuid().ToString("N");
        using(var server=TunBroker.Listen(handoff,sid))
        {
            var accepted=server.WaitForConnectionAsync(ct);
            using var stale=await TunService.ConnectToHost(handoff,localPid,()=>0,3000,ct);
            await accepted;
            int sent=await server.ReadAsync(new byte[8],ct);
            Expect(stale==null&&sent==0,"a service stopping during handshake receives no credentials");
        }
        using(var server=TunBroker.Listen(handoff,sid))
        {
            var accepted=server.WaitForConnectionAsync(ct);
            await Reject(()=>TunService.ConnectToHost(handoff,uint.MaxValue,()=>uint.MaxValue,3000,ct),
                "wrong live peer identity is never retried as a service restart");
            await accepted;
            Expect(await server.ReadAsync(new byte[8],ct)==0,"an unexpected service peer receives no data");
        }
        using(var server=TunBroker.Listen(handoff,sid))
        {
            var accepted=server.WaitForConnectionAsync(ct);
            using var session=await TunService.ConnectToHost(handoff,localPid,()=>localPid,3000,ct);
            await accepted;
            using var stop=new CancellationTokenSource();
            var launching=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var released=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<CoreSession> Blocked(Journal log,Profile p,Preferences config,CancellationToken token)
            {
                launching.TrySetResult();
                try{await Task.Delay(Timeout.Infinite,token);throw new Exception("unexpected start");}
                finally{released.TrySetResult();}
            }
            var startup=TunBroker.Serve(server,sid,Blocked,ct);
            var pendingStart=TunSession.Start(session!,new Journal(),profile,settings,stop.Token);
            await launching.Task.WaitAsync(TimeSpan.FromSeconds(5),ct);
            stop.Cancel();
            try{await pendingStart;throw new Exception("start ignored cancellation");}catch(OperationCanceledException){}
            await Task.WhenAll(startup,released.Task).WaitAsync(TimeSpan.FromSeconds(4),ct);
            Expect(!server.IsConnected||session?.IsConnected==false,
                "cancelling an unfinished tunnel launch releases the lease and cancels the service operation");
        }
        int launches=0;
        System.Net.Sockets.TcpListener? race=null;
        var pkg=new CorePackage(vault);
        async Task<CoreSession> LocalOnly(Journal log,Profile p,Preferences config,CancellationToken token)
        {
            // Real pipe and real core. Only the OS-facing transport is stubbed.
            if(config.Transport!=Transport.Tun)throw new InvalidOperationException("Expected TUN request");
            launches++;
            if(race!=null&&!race.Server.IsBound)
            {
                race.Server.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback,config.Port));
                race.Server.Listen(1);
            }
            return await CoreSession.Start(pkg,vault,log,p,config with{Transport=Transport.Local,AllowLan=false},false,token);
        }
        {
            string name="OneClash.Check."+Guid.NewGuid().ToString("N");
            using var check=TunBroker.Listen(name,sid);
            var opening=check.WaitForConnectionAsync(ct);
            using var test=TunService.NewPipe(name);
            await test.ConnectAsync(3000,ct);await opening;
            var handshake=TunBroker.Serve(check,sid,LocalOnly,ct);
            await TunService.VerifyVersion(test,ct);
            await handshake;
            Expect(launches==0,"service post-install check succeeds without sending a profile or starting a core");
        }
        foreach(string action in new[]{"version","start"})
        {
            string name="OneClash.Recovery."+Guid.NewGuid().ToString("N");
            using var check=TunBroker.Listen(name,sid);
            var opening=check.WaitForConnectionAsync(ct);
            using var test=TunService.NewPipe(name);
            await test.ConnectAsync(3000,ct);await opening;
            var handshake=TunBroker.Serve(check,sid,LocalOnly,ct,recoveryRequired:true);
            string? message=null;
            if(action=="version")
            {
                try{await TunService.VerifyVersion(test,ct);}catch(UserError e){message=e.Message;}
            }
            else
            {
                await TunProtocol.Write(test,new TunRequest("start"),ct);
                message=(await TunProtocol.Read<TunReply>(test,ct)).Error;
            }
            await handshake;
            Expect(launches==0&&message==DnsStatus.RepairNotice&&TunHealth.Summary(message)==message,
                "unresolved DNS recovery blocks "+action+" and reports a safe repair action");
        }
        for(int iteration=0;iteration<3;iteration++)
        {
            string name="OneClash.Test."+Guid.NewGuid().ToString("N");
            using var listener=TunBroker.Listen(name,sid);
            async Task Accept()
            {
                await listener.WaitForConnectionAsync(ct);
                bool idle=false;
                await TunBroker.Serve(listener,sid,LocalOnly,ct,()=>idle=true);
                Expect(!idle,"disconnect or pipe loss does not signal desktop quit");
                listener.Disconnect();
            }
            var handling=Accept();
            using var pipe=TunService.NewPipe(name);
            await pipe.ConnectAsync(3000,ct);
            Expect(TunService.IsPeer(pipe,(uint)Environment.ProcessId)&&!TunService.IsPeer(pipe,uint.MaxValue),"named pipe verifies the actual server PID");
            await using var client=await TunSession.Start(pipe,new Journal(),profile,settings,ct);
            Expect(client.Identity is {Id:"mihomo"} runningEngine&&runningEngine.Version==ProductInfo.CoreVersion&&
                runningEngine.Digest==ProductInfo.CoreSha256&&runningEngine.Pid==client.ProcessId&&runningEngine.Generation>0,
                "v2 negotiated instance identity matches running file and PID");
            await client.ConfigureDns(true,ct);
            Expect(client.PolicyState==DnsState.Legacy,"no optional DNS verb sent to a host without the capability");
            await client.ConfigureDns(false,ct);
            Expect(client.PolicyState==DnsState.Off,"explicit DNS disable keeps the tunnel");
            Expect(client.Alive&&client.Catalog.CurrentNode(Routing.Rule)=="节点 B","independent service session restores user selection");
            Expect(await client.Healthy(settings.Port,ct),"authenticated service health probe checks the isolated controller and its listener");
            if(iteration==0)
            {
                await Reject(()=>client.Reload(profile with{Family=TunFamily.Dual},settings,ct),"old service refuses new policy before reload");
                Expect(client.Alive&&client.Catalog.CurrentNode(Routing.Rule)=="节点 B","unsupported policy preserves the active pipe and pin");
                using(var second=TunService.NewPipe(name))
                {
                    bool blocked=false;
                    try{await second.ConnectAsync(150,ct);}catch(TimeoutException){blocked=true;}
                    Expect(blocked&&client.Alive,"idle shutdown cannot take over a live service pipe");
                }
                await client.Select("手动","节点 A",ct);
                Expect((await client.Observe(ct)).CurrentNode(Routing.Rule)=="节点 A","first observation sees the directory replaced by selection");
                Expect((await client.Nodes(ct)).CurrentNode(Routing.Rule)=="节点 A","service supports explicit proxy switching");
                await Reject(()=>client.Select("手动","不存在",ct),"unknown proxy denied without dropping service session");
                await Reject(()=>client.Select("手动","",ct),"manual group cannot be cleared through the tunnel protocol");
                await client.ChangeMode(Routing.Global,ct);
                await client.ChangeMode(Routing.Rule,ct);
                using var http=new HttpClient(new SocketsHttpHandler{Proxy=new WebProxy("http://127.0.0.1:"+settings.Port),UseProxy=true});
                var payload=await http.GetByteArrayAsync("http://broker-test.invalid/payload",ct);
                var stats=await client.Stats(true,ct);
                Expect(payload.Length==1048576&&stats.Down>0,"service communication with real proxy traffic and counters");
                Expect(stats.Usage is {Epoch:>0} snapshot&&snapshot.Values.All(x=>x.Node is "" or "节点 A")&&
                    snapshot.Values.Sum(x=>x.Down)==stats.Down&&snapshot.Values.Sum(x=>x.Up)==stats.Up,
                    "service attributes observed streams and keeps unobserved closed bytes unknown");
                await Task.WhenAll(Enumerable.Range(0,9).Select(_=>client.Stats(false,ct)));
                Expect(client.Alive,"concurrent UI commands remain serialized");
                await client.DisposeAsync();
            }
            else if(iteration==1)
            {
                pipe.Dispose();
            }
            else
            {
                var notice=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                client.Exited+=_=>notice.TrySetResult();
                using var core=Process.GetProcessById(client.ProcessId);
                core.Kill();
                await notice.Task.WaitAsync(TimeSpan.FromSeconds(5),ct);
                Expect(!client.Alive,"service notifies the client after a core crash");
            }
            await handling.WaitAsync(TimeSpan.FromSeconds(7),ct);
            Expect(WindowsIntegration.PortAvailable(settings.Port),iteration switch {
                0=>"service disconnect releases the listener before acknowledgement",
                1=>"unexpected pipe closure tears down the engine",
                _=>"a crashed service session releases resources"});
        }
        Expect(launches==3,"connect, disconnect and reconnect use one desktop process");
        await CheckModernLease(vault,sid,profile,settings,LocalOnly,ct);
        // Exercise the old caller shape against the real new broker. A v1
        // reader rejects any extra JSON member, even when its value is null.
        {
            string name="OneClash.Legacy.Test."+Guid.NewGuid().ToString("N");
            using var listener=TunBroker.Listen(name,sid);
            var waiting=listener.WaitForConnectionAsync(ct);
            using var old=TunService.NewPipe(name);
            await old.ConnectAsync(3000,ct);await waiting;
            var handling=TunBroker.Serve(listener,sid,LocalOnly,ct);
            await TunProtocol.Write(old,new TunRequest("start",start),ct);
            var connected=await TunProtocol.Read<TunReply>(old,ct);
            await TunProtocol.Write(old,new TunRequest("stats"),ct);
            var legacyTraffic=await TunProtocol.Read<Dictionary<string,JsonElement>>(old,ct);
            Expect(connected.Pid>0&&legacyTraffic["Traffic"].TryGetProperty("Down",out _)&&
                !legacyTraffic["Traffic"].TryGetProperty("Usage",out _),"1.3 desktop stats wire shape is unchanged");
            old.Dispose();
            await handling.WaitAsync(TimeSpan.FromSeconds(7),ct);
        }

        // An invalid operation cannot start a core or dispatch a control API request.
        int beforeInvalid=launches;
        string isolated="OneClash.Test."+Guid.NewGuid().ToString("N");
        using var invalid=TunBroker.Listen(isolated,sid);
        var pending=invalid.WaitForConnectionAsync(ct);
        using var caller=TunService.NewPipe(isolated);
        await caller.ConnectAsync(3000,ct); await pending;
        var serving=TunBroker.Serve(invalid,sid,LocalOnly,ct);
        await TunProtocol.Write(caller,new TunRequest("unsupported"),ct);
        var response=await TunProtocol.Read<TunReply>(caller,ct);
        Expect(response.Error!=null&&launches==beforeInvalid,"invalid command is refused without launching an executable");
        await serving;

        // Exercise the actual Client transition logic over the pipe. Only the
        // OS proxy backend and the adapter itself are replaced with test peers.
        var fake=new FakeInternet{Current=new(1,"","","")};
        var original=fake.Read();
        var proxy=settings with{Transport=Transport.SystemProxy};
        vault.Save(new ClientState{Settings=proxy}.Put(profile with{Url="",Previous=""},true));
        var servingTasks=new List<Task>();
        bool fail=true;
        async Task<TunSession> Launch(Journal log,Profile p,Preferences prefs,CancellationToken cancel)
        {
            Expect(fake.Read()==original&&WindowsIntegration.PortAvailable(prefs.Port),
                "system proxy is restored and its listener released before the service is contacted");
            if(fail)throw new UserError("simulated service unavailable");
            string channel="OneClash.Switch."+Guid.NewGuid().ToString("N");
            var listener=TunBroker.Listen(channel,sid);
            async Task Accept()
            {
                using(listener)
                {
                    await listener.WaitForConnectionAsync(ct);
                    await TunBroker.Serve(listener,sid,LocalOnly,ct);
                }
            }
            servingTasks.Add(Accept());
            var pipe=TunService.NewPipe(channel);
            try
            {
                await pipe.ConnectAsync(3000,cancel);
                return await TunSession.Start(pipe,log,p,prefs,cancel);
            }
            catch {pipe.Dispose();throw;}
        }
        await using var app=new Client(vault,fake,Launch);
        await app.Initialize();await app.Connect(ct);
        Expect(fake.Read().Enabled&&app.Proxy.Active&&app.Runtime is CoreSession,"system transport owns exactly one proxy lease");
        var originalSession=app.Runtime;
        var originalPrefs=app.Prefs;
        await Reject(()=>app.Customize(settings with{TunRealDns=false},ct),"Fake-IP stops the switch before releasing the proxy");
        Expect(app.Runtime==originalSession&&app.Proxy.OwnsCurrent()&&app.Prefs==originalPrefs,
            "a blocked Fake-IP switch keeps the same session and preferences");
        Expect(settings.TunRealDns,"TUN uses real DNS by default without an extra settings edit");
        await Reject(()=>app.Customize(settings,ct),"unavailable service reports a failed switch");
        Expect(app.Connected&&app.Proxy.OwnsCurrent()&&app.Prefs.Transport==Transport.SystemProxy&&app.Runtime is CoreSession,
            "a failed switch restores the previous running proxy");
        var desktop=app.Runtime;
        await app.UpdateTunnel(desktop,ct,()=>Task.CompletedTask);
        Expect(app.Runtime==desktop&&app.Connected&&app.Proxy.OwnsCurrent(),"service maintenance leaves a desktop proxy running");
        fail=false;
        await app.Customize(settings,ct);
        Expect(app.Connected&&app.Runtime is TunSession&&!app.Proxy.Active&&fake.Read()==original&&app.Prefs.Transport==Transport.Tun,
            "the TUN session cannot coexist with an active system proxy lease");
        int tunnelPid=app.Runtime!.ProcessId;
        await app.TestNodes(["节点 A"],ct);
        Expect(app.Latencies["节点 A"]>0&&app.Runtime.ProcessId==tunnelPid&&app.Catalog.CurrentNode(Routing.Rule)=="节点 B",
            "measuring another node leaves the service session and selected node intact");
        await app.Disconnect();
        Expect(!app.Connected&&!app.Proxy.Active&&WindowsIntegration.PortAvailable(settings.Port),"TUN disconnect leaves both transports inactive");
        await app.Connect(ct);
        Expect(app.Runtime is TunSession&&app.Connected&&!app.Proxy.Active&&app.Prefs.Transport==Transport.Tun,
            "one connect action reuses the installed service after disconnect");
        var running=app.Runtime;
        await Reject(()=>app.UpdateTunnel(desktop,ct,()=>throw new Exception("stale confirmation")),"a stale update confirmation cannot switch a newer session");
        Expect(app.Runtime==running&&app.Connected,"a stale service action leaves the current lease alone");
        await app.UpdateTunnel(running,ct,()=>
        {
            Expect(!app.Connected&&app.Runtime==null&&WindowsIntegration.PortAvailable(settings.Port),
                "the service installer runs only after relinquishing the old tunnel");
            return Task.CompletedTask;
        });
        Expect(app.Runtime is TunSession&&app.Runtime!=running&&app.Connected&&app.Catalog.CurrentNode(Routing.Rule)=="节点 B",
            "confirmed service upgrade reconnects with the same selected node");
        await Reject(()=>app.UpdateTunnel(app.Runtime,ct,()=>throw new UserError("declined")),"declined elevation is reported");
        Expect(app.Connected&&app.Catalog.CurrentNode(Routing.Rule)=="节点 B","a declined UAC prompt recovers the old session");
        Task? disconnect=null;
        int before=launches;
        await app.UpdateTunnel(app.Runtime,ct,()=>{disconnect=app.Disconnect();return Task.CompletedTask;});
        await disconnect!;
        Expect(app.Runtime==null&&launches==before,"a newer stop request wins over resuming after maintenance");
        await app.Connect(ct);
        await app.Customize(proxy,ct);
        await Task.WhenAll(servingTasks).WaitAsync(TimeSpan.FromSeconds(6),ct);
        Expect(app.Runtime is CoreSession&&app.Proxy.OwnsCurrent()&&app.Prefs.Transport==Transport.SystemProxy&&
            app.Catalog.CurrentNode(Routing.Rule)=="节点 B","switching back waits for tunnel shutdown and keeps the manual node");
        await app.Disconnect();
        Expect(fake.Read()==original&&!app.Proxy.Active&&!app.Connected,"no handler or proxy left over after the round trip");
        await app.Customize(settings,ct);
        using var conflict=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,settings.Port);
        conflict.Start();
        using var other=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
        race=other;
        int count=launches;
        await app.Connect(ct);
        Expect(app.Connected&&app.Runtime is TunSession&&launches==count+2&&app.Prefs.Port!=settings.Port&&
            app.Prefs.Port!=((System.Net.IPEndPoint)other.Server.LocalEndPoint!).Port&&
            WindowsIntegration.OwnsMixedPort(app.Prefs.Port,app.Runtime.ProcessId)&&vault.Load().Settings==app.Prefs&&
            fake.Read()==original,"TUN resolves a pre-existing conflict and a second conflict after service handoff");
        await app.Disconnect();
        await Task.WhenAll(servingTasks).WaitAsync(TimeSpan.FromSeconds(6),ct);
        await CheckRecoveryWindow(vault);
    }
}
