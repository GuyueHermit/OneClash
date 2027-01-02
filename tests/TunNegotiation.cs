using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task CheckTunNegotiation(Vault vault,SecurityIdentifier sid,CancellationToken ct)
    {
        string channel="OneClash.Test.V2."+Guid.NewGuid().ToString("N");
        using var listener=TunBroker.Listen(channel,sid);
        var accepted=listener.WaitForConnectionAsync(ct);
        using var client=TunService.NewPipe(channel);
        await client.ConnectAsync(3000,ct);await accepted;
        int starts=0;
        Task<CoreSession> NoStart(Journal _,Profile p,Preferences prefs,CancellationToken token)
        {
            starts++;
            throw new InvalidOperationException("A version probe must not start an engine");
        }
        var ledger=TunLedger.Isolated(vault);
        var lease=new TunLease(ledger,(_,_,_,_,_)=>throw new InvalidOperationException(),
            (_,_,_,_)=>throw new InvalidOperationException());
        var serving=TunBroker.Serve(listener,sid,NoStart,ct,lease:lease);
        TunReply reply;
        try
        {
            await TunProtocol.Write(client,new TunRequest("hello-v2"),ct);
            reply=await TunProtocol.Read<TunReply>(client,ct);
        }
        finally{client.Dispose();await serving.WaitAsync(TimeSpan.FromSeconds(3),ct);}
        Expect(starts==0&&reply.Error==null&&reply.Pid==Environment.ProcessId&&reply.Answers is [{Length:>0}],
            "W2 idle broker negotiates an explicit protocol without launching a user profile");
        var info=JsonSerializer.Deserialize<JsonElement>(reply.Answers![0]);
        Expect(info.Num("Protocol")==2&&info.Str("HostVersion")==ProductInfo.Version&&info.Str("Selected")=="factory"&&
            info.Get("Installed").Items().Count()==0&&info.Get("Operations").Items().Any(o=>o.ToString()=="identity-v2")&&
            info.Get("Running").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined,
            "W2 separates service capabilities, installed set, selected engine and idle status");
        var json="""{"Action":"version","Action":"start","Name":"a","Name":"b"}"""u8.ToArray();
        var encoded=new byte[json.Length+4];BinaryPrimitives.WriteInt32LittleEndian(encoded,json.Length);json.CopyTo(encoded,4);
        bool refused=false;
        try{await TunProtocol.Read<TunRequest>(new MemoryStream(encoded),ct);}
        catch(JsonException){refused=true;}
        Expect(refused,"W2 rejects duplicate command and identity fields");
        var safe=new RawSecurityDescriptor("O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)");
        var publicRead=new RawSecurityDescriptor("O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FRFX;;;BU)");
        var publicWrite=new RawSecurityDescriptor("O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FW;;;BU)");
        Expect(TunPermissions.Trusted(safe,true,false)&&TunPermissions.Trusted(publicRead,true,true)&&
            !TunPermissions.Trusted(publicRead,true,false)&&!TunPermissions.Trusted(publicWrite,true,true),
            "W2 service data must be private, shared installer files may grant read and execute only");
        var reowned=new RawSecurityDescriptor("O:BUD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)");
        Expect(!TunPermissions.Trusted(reowned,true,false)&&!TunPermissions.Trusted(new("O:BAD:(A;;FA;;;SY)"),true,false),
            "W2 rejects an unprivileged owner and inherited root rights");
        foreach(string value in new[]{"mihomo.exe","C:\\core.exe","https://example.invalid/","ext.other@v1.2.3",
                "mihomo@v1.2.3\n","xray@v1.2.3+5","singbox@v1.2.3 --help","concord@v1.0.0+1/../"})
            await Reject(()=>Task.FromResult(TunInventory.Parse(value)),"W2 restricted package identifier");
        await Reject(()=>Task.FromResult(TunService.Request(false,"verified-worker.exe","S-1-5-18")),
            "W2 cannot bind the elevated installer to a service identity");
        // Synthetic receipts exercise transaction semantics only. No image is ever run here.
        EnginePackage[] fixtures=ReplayReleases().Where(r=>r.Id=="mihomo").Take(2)
            .Select(r=>new EnginePackage(r,new string('a',64),new string('b',64))).ToArray();
        string a=TunInventory.Key(fixtures[0]),b=TunInventory.Key(fixtures[1]);
        Expect(TunInventory.Parse(a)==("mihomo",fixtures[0].Release.Tag),"W2 canonical tag captured for protected lookup");
        await Reject(()=>Task.FromResult(TunInventory.Parse("plugin@v1.2.3")),"W2 unknown runtime is refused offline");
        var request=TunService.EngineRequest(false,false,"untrusted.exe",sid.Value,a);
        Expect(request is {UseShellExecute:true,Verb:"runas"}&&request.FileName==TunService.Binary&&
            request.ArgumentList.SequenceEqual(["--tun-stage",sid.Value,a])&&request.WorkingDirectory==Environment.SystemDirectory,
            "W2 UAC receives the protected service binary, canonical SID and version identifier only");
        var direct=TunService.EngineRequest(true,true,"verified-worker.exe",sid.Value,b);
        Expect(!direct.UseShellExecute&&direct.ArgumentList.SequenceEqual(["--direct-remove",sid.Value,b])&&
            new TunRoot(true).Data!=TunService.Data&&new TunRoot(true).Folder!=TunService.Folder,
            "W2 direct administrator maintenance has a distinct protected root without service installation");
        await Reject(()=>Task.FromResult(TunService.EngineRequest(false,false,"other.exe",sid.Value,a+" --untrusted")),
            "W2 invalid command fragments never reach ShellExecute");
        await Reject(()=>Task.FromResult(EngineStore.ProtectedReplica()),"W2 ordinary callers cannot open the private service package store");
        await Reject(()=>Task.FromResult(EngineStore.ProtectedReplica(new(true))),"W2 direct replica blocked for ordinary users");
        foreach(int status in new[]{42,43,44,45,46,47,48,50,51,52,53,54,1223})
            Expect(!TunService.MaintenanceError(status).Message.Contains("错误码"),"W2 explicit service recovery message "+status);
        string challenge=Guid.NewGuid().ToString("N");
        Expect(TunService.ProbeMatches(challenge,challenge+"/42",42)&&
            !TunService.ProbeMatches(challenge,challenge+"/42",43)&&!TunService.ProbeMatches(challenge,challenge+"/0",0)&&
            !TunService.ProbeMatches(Guid.Empty.ToString("N"),Guid.Empty.ToString("N")+"/42",42)&&
            !TunService.ProbeMatches(challenge,Guid.NewGuid().ToString("N")+"/42",42),
            "W2 startup confirmation belongs to this installation and live SCM PID");
        string audit="";
        int outcome=TunService.CompleteRegistration(()=>audit+="register/",()=>{audit+="check/";throw new InvalidDataException();},
            ()=>audit+="restore");
        Expect(outcome==53&&audit=="register/check/restore","W2 failed registration self-test rolls back");
        outcome=TunService.CompleteRegistration(()=>{},()=>throw new InvalidDataException(),()=>throw new IOException());
        Expect(outcome==54,"W2 a failed rollback is not called a restored installation");
        outcome=TunService.CompleteRegistration(()=>{},()=>{},()=>throw new Exception());
        Expect(outcome==0,"W2 completed self-test retains the new installation");
        await Reject(()=>Task.FromResult(TunPermissions.PrivateTree(vault.Root)),"W2 unprivileged directory cannot be treated as private installer data");
        await CheckProtectedPlans(fixtures[0]);
        var image=MihomoLock.Factory;
        if(!TunSafety.CanTestFakeIp(image))
        {
            // FreePort is only a preflight. Under active desktop traffic the
            // OS can reuse a checked ephemeral port before the probe starts.
            bool replies=false;
            for(int attempt=0;;attempt++)
            {
                try{replies=await EngineWorker.CheckUdpReplies(new(vault),image,ct);break;}
                catch(UserError e) when(attempt<2&&e.Message.Contains("临时端口")){await Task.Delay(250,ct);}
            }
            Expect(!replies&&!EngineWorker.VerifiedFakeIp(image),
                "W2 affected official binary reproduces the shared-IP UDP reply mismatch on loopback");
        }
        using(var started=new ManualResetEventSlim())
        {
            using var busy=File.Open(Path.Combine(vault.Root,"tunnel-packages-v2.lock"),FileMode.OpenOrCreate,
                FileAccess.ReadWrite,FileShare.None);
            var pendingRead=Task.Run(()=>{started.Set();return ledger.Change(s=>s);},ct);
            started.Wait(ct);
            await Task.Delay(90,ct);
            busy.Close();
            Expect((await pendingRead.WaitAsync(TimeSpan.FromSeconds(3),ct)).Selected=="factory",
                "W2 a short simultaneous ledger update does not break service startup");
        }
        var installed=ledger.Change(s=>s.Add(fixtures[0]).Add(fixtures[1]));
        Expect(installed.Selected=="factory"&&installed.Pending==null,"W2 installing two packages does not change selection");
        await Reject(()=>Task.FromResult(ledger.Change(s=>s.Add(fixtures[0] with{Digest=new string('c',64)}))),
            "W2 same tag different digest cannot overwrite a protected receipt");
        var pending=ledger.Change(s=>s.Queue(a));
        await Reject(()=>Task.FromResult(ledger.Change(s=>s.Cancel(b))),"W2 another package cannot cancel a pending change");
        Expect(ledger.Change(s=>s.Cancel(a)).Pending==null,"W2 cancelled package will not be activated");
        pending=ledger.Change(s=>s.Queue(a));
        await Reject(()=>Task.FromResult(ledger.Change(s=>s.Queue(b),installed.Revision)),
            "W2 a stale installer cannot override a newer choice");
        Expect(pending.Pending==a&&pending.Selected=="factory","W2 preparing A is not a successful TUN launch");
        var first=Guid.NewGuid();
        ledger.Change(s=>s.Begin(a,first));
        await Reject(()=>Task.FromResult(ledger.Change(s=>s.Remove(a))),"W2 in-use package removal refused");
        await Reject(()=>Task.FromResult(ledger.Change(s=>s.Finish(Guid.NewGuid(),true))),"W2 wrong generation cannot commit");
        ledger.Change(s=>s.Finish(first,true));
        var crash=Guid.NewGuid();
        ledger.Change(s=>s.Begin(b,crash));
        var restarted=TunLedger.Isolated(vault);
        restarted.Recover();
        var interrupted=restarted.Snapshot();
        Expect(interrupted is {Trial:null,Pending:null}&&interrupted.Selected==a&&interrupted.Interrupted==b,
            "W2 interrupted B retains the last working version and requires a deliberate retry");
        await Reject(()=>Task.FromResult(ledger.Change(s=>s.Begin(b,Guid.NewGuid()))),"W2 no implicit retry after interrupted takeover");
        var second=Guid.NewGuid();
        ledger.Change(s=>s.Queue(b).Begin(b,second));
        ledger.Change(s=>s.Finish(second,true));
        var rollback=Guid.NewGuid();
        var back=ledger.Change(s=>s.Begin(s.Previous!,rollback).Finish(rollback,true));
        Expect(back.Selected==a&&back.Previous==b&&back.Pending==null,
            "W2 fresh leases resolve A, B and rollback A without reusing a process-startup choice");
        var restore=Guid.NewGuid();
        ledger.Change(s=>s.Begin("factory",restore).Finish(restore,true).Remove(a).Remove(b));
        Expect(ledger.Snapshot().Installed.Length==0,"W2 restore factory, remove both copies, preserve immutable factory");
        ledger.Change(s=>s.Add(fixtures[0]));
        ledger.Change(s=>s.Add(fixtures[1]));
        File.WriteAllText(Path.Combine(vault.Root,TunLedger.Name),"{");
        bool corrupt=false;
        try{ledger.Snapshot();}catch(JsonException){corrupt=true;}
        ledger.Recover();
        Expect(corrupt&&ledger.Snapshot().Installed is [var prior]&&prior==fixtures[0],
            "W2 only startup recovery can restore a validated backup after an interrupted metadata write");
        ledger.Change(s=>s.Remove(a));
        foreach(bool modern in new[]{false,true})
        {
            string firstPipe="OneClash.Lease."+Guid.NewGuid().ToString("N"),nextPipe=firstPipe+".v2";
            var choosing=TunnelHost.Accept(firstPipe,nextPipe,sid,ct);
            using var chosen=TunService.NewPipe(modern?nextPipe:firstPipe);
            await chosen.ConnectAsync(3000,ct);
            var result=await choosing.WaitAsync(TimeSpan.FromSeconds(3),ct);
            using var retained=result.Pipe;
            using var other=TunService.NewPipe(modern?firstPipe:nextPipe);
            bool busy=false;try{await other.ConnectAsync(150,ct);}catch(TimeoutException){busy=true;}
            Expect(result.V2==modern&&chosen.IsConnected&&busy,"W2 one service account holds one lease across both protocol names");
        }
    }

    static async Task CheckProtectedPlans(EnginePackage package)
    {
        const string body="""
            proxies:
              - {name: A, type: socks5, server: 127.0.0.1, port: 9011, udp: true}
              - {name: B, type: socks5, server: 127.0.0.1, port: 9012, udp: true}
            proxy-groups:
              - {name: Test, type: select, proxies: [A,B]}
            rules: ["DST-PORT,22,REJECT", "MATCH,Test"]
            """;
        var settings=new Preferences{Transport=Transport.Tun,DnsServers="192.0.2.53"};
        var p=Single(body) with{Selection=new(){{"Test","B"}}};
        var forced=p with{Body="dns: {enable: true, enhanced-mode: fake-ip, fake-ip-range6: 'fd99::1/64', nameserver: [192.0.2.53]}\n"+body};
        var consent=settings with{DnsServers="",Port=7897,AutoGeo=true};
        var legacy=JsonSerializer.Deserialize<Preferences>("{}")!;
        var manual=consent with{TunRealDns=false};
        Expect(legacy.TunRealDns&&consent.TunRealDns&&
            !JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(manual))!.TunRealDns,
            "W2 absent 2.0.0 preference defaults to real DNS, explicit opt-in round trips");
        var implicitDns=Configuration.Build(p,settings,network:new(true,false)).Yaml;
        TunSafety.Check(implicitDns);
        Expect(YamlTools.Read(implicitDns).Map("dns")!.Text("enhanced-mode")=="redir-host",
            "W2 TUN does not synthesize blocked Fake-IP when the subscription omits DNS");
        var future=package with{Release=package.Release with{Tag="v1.19.100"}};
        Expect(TunSafety.CanTestFakeIp(future)&&!EngineWorker.VerifiedFakeIp(future),
            "W2 a future version number alone never grants Fake-IP");
        await Reject(()=>Task.Run(()=>TunSafety.Check(Configuration.Build(forced,manual,network:new(true,false)).Yaml,future)),
            "W2 unverified future image still denied");
        var input=TunnelInput.From(forced,consent,true,new(true,true)).Bind(forced);
        var protectedPlan=Configuration.Build(input.AsProfile(),input.Settings,network:new(true,true));
        var effective=YamlTools.Read(protectedPlan.Yaml);
        var effectiveDns=effective.Map("dns")!;
        TunSafety.CheckInput(effective,input.Settings,true);
        TunSafety.Check(protectedPlan.Yaml);
        var system=YamlTools.Read(Configuration.Build(forced,consent with{Transport=Transport.SystemProxy}).Yaml);
        Expect(!input.Settings.AutoGeo&&effective.Text("geo-auto-update")=="false"&&consent.AutoGeo&&system.Text("geo-auto-update")=="true",
            "W2 suspend GEO for the TUN request only, keep the global preference");
        await Reject(()=>Task.Run(()=>(input with{Settings=consent}).AsProfile()),"W2 refuse raw service GEO setting");
        await Reject(()=>Task.Run(()=>TunSafety.CheckInput(YamlTools.Read("geo-auto-update: true"),input.Settings,true)),
            "W2 refuse unprocessed GEO update in service YAML");
        foreach(int port in new[]{1023,65536})
            await Reject(()=>Task.Run(()=>TunSafety.CheckInput(effective,input.Settings with{Port=port},true)),"W2 service port range");
        await Reject(()=>Task.Run(()=>TunSafety.CheckInput(YamlTools.Read("proxy-providers: {remote: {type: http}}"),input.Settings,true)),
            "W2 reject unfrozen proxy feed");
        await Reject(()=>Task.Run(()=>TunSafety.Check(Configuration.Build(forced,input.Settings with{TunRealDns=false},network:new(true,false)).Yaml)),
            "W2 explicit Fake-IP stays blocked independently of GEO");
        Expect(input.Body==forced.Body&&effectiveDns.Text("enhanced-mode")=="redir-host"&&effectiveDns.Get("fake-ip-range6")==null&&
            effectiveDns.Seq("nameserver")?.Children.Single().Str()=="192.0.2.53"&&protectedPlan.Catalog.CurrentNode(Routing.Rule)=="B"&&
            system.Map("dns")!.Text("enhanced-mode")=="fake-ip",
            "W2 explicit TUN real DNS preserves nameservers, hand selection, system proxy and source");
        foreach(var release in ReplayReleases())
        {
            var pkg=package with{Release=release};
            var cfg=Configuration.Build(p,settings with{TunRealDns=false},network:new(true,false));
            var data=YamlTools.Read(cfg.Yaml);
            TunSafety.CheckInput(data,settings,true);
            Expect(cfg.Catalog.CurrentNode(Routing.Rule)=="B"&&data.Map("tun")?.Text("enable")=="true"&&
                data.Get("external-controller")==null,"W2 high-side native plan and static B");
            await Reject(()=>Task.Run(()=>TunSafety.Check(cfg.Yaml)),"W2 shared fake-address risk blocks capture only");
            var identity=new EngineIdentity(release.Id,release.Tag,pkg.Digest.ToUpperInvariant(),88,Guid.NewGuid(),1)
                {Archive=release.Sha256,Seal=pkg.Seal};
            identity.Verify(88,pkg);
            Expect(identity.MatchedImage(88,pkg)==pkg&&identity.MatchedImage(89,pkg)==null,
                "W2 only the owning PID resolves a selected service image");
            var stock=MihomoLock.Factory;
            var bundled=identity with{Version=stock.Release.Tag,Digest=stock.Digest.ToUpperInvariant(),Archive=null,Seal=null};
            var unknown=bundled with{Digest=new string('0',64)};
            unknown.Verify(88,null,true);
            Expect(bundled.MatchedImage(88,null)==stock&&unknown.MatchedImage(88,null)==null&&
                (bundled with{Archive=stock.Release.Sha256}).MatchedImage(88,null)==null,
                "W2 factory is identified by bytes, an unverified legacy service has no probe or provider image");
            (identity with{Pid=99,Generation=2}).VerifyChange(identity,99,pkg);
            foreach(var stale in new[]{identity with{Pid=99},identity with{Generation=3},identity with{Session=Guid.NewGuid()}})
                await Reject(()=>Task.Run(()=>stale.VerifyChange(identity,stale.Pid,pkg)),"W2 replacement must belong to this session and next generation");
            foreach(var bad in new[]{identity with{Archive=null},identity with{Seal=null},identity with{Digest=release.Sha256},
                identity with{Session=Guid.Empty},identity with{Generation=0},identity with{Pid=89}})
                await Reject(()=>Task.Run(()=>bad.Verify(88,pkg)),"W2 wrong native instance identity rejected");
        }
        foreach(string field in new[]{"external-controller: '0.0.0.0:9000'","external-ui: 'C:/tmp/ui'",
            "tun: {enable: true, device: changed}","script: 'ignored'"})
        {
            var clean=YamlTools.Read(Configuration.Build(p with{Body=body+"\n"+field},settings,network:new(true,false)).Yaml);
            Expect(clean.Get("external-ui")==null&&clean.Get("script")==null&&clean.Get("external-controller")==null&&
                clean.Map("tun")?.Text("device")==TunHealth.Device,"W2 host-owned privileged fields cannot be changed");
        }
        foreach(string raw in new[]{body.Replace("udp: true","udp: true, interface-name: user"),
            body.Replace("udp: true","udp: true, ca-file: 'C:/test.pem'"),
            body.Replace("udp: true","udp: true, command: run")})
            await Reject(()=>Task.Run(()=>TunSafety.CheckInput(YamlTools.Read(raw),settings,true)),
                "W2 privileged local paths and executables denied");
        foreach(var prefs in new[]{settings with{AutoGeo=true},settings with{Transport=Transport.Local}})
            await Reject(()=>Task.Run(()=>TunSafety.CheckInput(YamlTools.Read(body),prefs,true)),"W2 unsafe host settings denied");
        await Reject(()=>Task.Run(()=>TunSafety.CheckPins(p with{Selection=new(){{"Test","removed"}}},Configuration.Build(p,settings).Catalog)),
            "W2 a lost native selection never falls back to first or DIRECT");
        await Reject(()=>Task.Run(()=>TunSafety.CheckPins(p with{Selection=new(){{"GLOBAL","removed"}}},Configuration.Build(p,settings).Catalog)),
            "W2 stale GLOBAL pins cannot silently switch to a different static group");
    }

    static async Task CheckModernLease(Vault vault,SecurityIdentifier sid,Profile profile,Preferences settings,
        TunBroker.Factory localOnly,CancellationToken ct)
    {
        var ledger=TunLedger.Isolated(vault);
        int prescans=0;
        var host=new TunService.HostStatus("2.0.0.0",4,false);
        var current=host with{FileVersion=ProductInfo.Version+".0"};
        (TunHello.Idle(new()) with{HostVersion="2.0.0"}).Verify(null);
        (TunHello.Idle(new()) with{HostVersion="2.0.1"}).Verify(null);
        (TunHello.Idle(new()) with{HostVersion="2.0.2"}).Verify(null);
        (TunHello.Idle(new()) with{HostVersion="2.0.3"}).Verify(null);
        (TunHello.Idle(new()) with{HostVersion="2.0.4"}).Verify(null);
        await Reject(()=>Task.Run(()=>(TunHello.Idle(new()) with{HostVersion="2.9.0"}).Verify(null)),
            "W2 an unknown service cannot negotiate using a familiar protocol number");
        var previous=host with{FileVersion="2.0.1.0"};
        var previous202=host with{FileVersion="2.0.2.0"};
        var previous203=host with{FileVersion="2.0.3.0"};
        var previous204=host with{FileVersion="2.0.4.0"};
        Expect(previous204.HasV2&&previous204.Supported&&previous204.SupportsFamily&&previous204.UpdateAvailable&&
            previous203.HasV2&&previous203.Supported&&previous203.SupportsFamily&&previous203.UpdateAvailable&&
            previous202.HasV2&&previous202.Supported&&previous202.SupportsFamily&&previous202.UpdateAvailable&&
            previous.HasV2&&previous.Supported&&previous.SupportsFamily&&previous.UpdateAvailable&&
            host.HasV2&&host.Supported&&host.SupportsFamily&&host.UpdateAvailable&&current.HasV2&&current.Supported&&
            !current.UpdateAvailable&&!(host with{FileVersion="1.8.2.0"}).HasV2&&
            !(host with{FileVersion="2.9.0.0"}).HasV2&&TunService.Channel2!=TunService.Channel,
            "W2 uses a separate negotiation pipe only for supported binaries");
        var candidate=ReplayKits().First(p=>p.Release.Tag!=MihomoLock.Factory.Release.Tag);
        var keyForNext=TunInventory.Key(candidate);
        var next=new EngineChoice().Next(candidate,false);
        DeferredTunnel? deferred=null;
        foreach(string operation in new[]{"preflight","unauthorized","run","deferred","uncommitted","stale","legacy"})
        {
            string channel="OneClash.W2."+Guid.NewGuid().ToString("N");
            using var listener=TunBroker.Listen(channel,sid);
            var accepted=listener.WaitForConnectionAsync(ct);
            using var client=TunService.NewPipe(channel);
            await client.ConnectAsync(3000,ct);await accepted;
            var lease=new TunLease(ledger,(_,_,_,_,_)=>throw new InvalidOperationException(),
                (pkg,p,prefs,_)=>{if(pkg!=null&&pkg!=candidate||prefs.Transport!=Transport.Tun)throw new InvalidOperationException();
                    prescans++;return Task.CompletedTask;});
            var serving=TunBroker.Serve(listener,sid,localOnly,ct,lease:lease);
            var input=TunnelInput.From(profile,settings);
            try
            {
                if(operation=="legacy")
                {
                    await TunProtocol.Write(client,new TunRequest("start",input),ct);
                    // A v1 command may not be interpreted as a v2 handshake.
                    await serving.WaitAsync(TimeSpan.FromSeconds(3),ct);
                    Expect(ledger.Snapshot().Trial==null,"W2 raw v1 start rejected by v2 endpoint");
                }
                else if(operation=="run")
                {
                    await using var session=await TunSession.Start(client,new Journal(),profile,settings,ct,
                        prepared:input,readsAddressPolicy:true,supportsFamily:true,v2:true);
                    Expect(session.Identity?.Pid==session.ProcessId&&session.Alive&&session.VerifiedPackage==MihomoLock.Factory&&
                        ledger.Snapshot() is {Selected:"factory",Trial:null}&&session.Catalog.CurrentNode(Routing.Rule)=="节点 B",
                        "W2 real loopback session confirms PID, digest and selected node before activation");
                    var before=ledger.Change(s=>s.Add(candidate));
                    await session.CheckCandidate(new("check-v2",input,keyForNext,"start"),ct);
                    deferred=DeferredTunnel.Create(ledger.Snapshot(),next,false);
                    Expect(session.Alive&&ledger.Snapshot() is {Selected:"factory",Pending:null}&&deferred.Revision==before.Revision,
                        "W2 an active service validates the next package without switching or opening another pipe");
                }
                else if(operation=="deferred")
                {
                    var hello=await TunProtocol.Negotiate(client,candidate,ct);
                    deferred!.Check(hello,next);
                    await TunProtocol.Write(client,new TunRequest("choose-v2",input,keyForNext,"start"),ct);
                    TunSession.ConfirmCheck(await TunProtocol.Read<TunReply>(client,ct),keyForNext);
                    var staged=ledger.Snapshot();
                    Expect(staged.Pending==keyForNext&&staged.Selected==TunInventory.Factory,
                        "W2 deferred selection is queued only after an idle negotiation and a second service preflight");
                    ledger.Change(s=>s.Cancel(keyForNext).Remove(keyForNext),staged.Revision);
                }
                else
                {
                    await TunProtocol.Negotiate(client,null,ct);
                    if(operation is "uncommitted" or "stale")
                    {
                        await TunProtocol.Write(client,new TunRequest("start-v2",input,"factory","scope-v1/"+Guid.NewGuid().ToString("N")),ct);
                        var reply=await TunProtocol.Read<TunReply>(client,ct);
                        Expect(reply.Pid>0&&ledger.Snapshot().Trial!=null,"W2 service does not commit before a verified client acknowledgement");
                        var id=Guid.NewGuid();
                        if(operation=="stale")
                        {
                            await TunProtocol.Write(client,new TunRequest("identity-v2"),ct);
                            var proof=await TunProtocol.Read<TunReply>(client,ct);
                            id=JsonSerializer.Deserialize<EngineIdentity>(proof.Answers![0])!.Session;
                        }
                        await TunProtocol.Write(client,new TunRequest("commit-v2",Value:id.ToString("N")),ct);
                        if(operation=="stale")
                        {
                            Expect((await TunProtocol.Read<TunReply>(client,ct)).Answers is ["committed"],
                                "W2 matching activation challenge accepted");
                            await TunProtocol.Write(client,new TunRequest("stats"){Proof=new(id,0)},ct);
                        }
                        Expect((await TunProtocol.Read<TunReply>(client,ct)).Error!=null,"W2 stale session cannot acknowledge a trial");
                    }
                    else
                    {
                        var key=operation=="preflight"?"factory":"C:\\not-accepted.exe";
                        await TunProtocol.Write(client,new TunRequest("check-v2",input,key,"start"),ct);
                        var reply=await TunProtocol.Read<TunReply>(client,ct);
                        Expect(prescans==1&&(operation=="preflight"?reply.Answers is ["checked","factory"]:reply.Error!=null),
                            "W2 preflight accepts only a known release ID and no executable argument");
                    }
                }
            }
            finally{client.Dispose();await serving.WaitAsync(TimeSpan.FromSeconds(7),ct);}
            Expect(ledger.Snapshot().Trial==null&&WindowsIntegration.PortAvailable(settings.Port),
                "W2 pipe closure releases "+operation+" without an uncommitted state");
        }
    }
}
