using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using OneClash.Engine;
using OneClash.UI;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task CheckAudit(Vault root)
    {
        var vault=new Vault(Path.Combine(root.Root,"audit"));
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var ct=timeout.Token;
        using var a=new LocalServer();
        using var b=new LocalServer();
        using var feed=new LocalServer();
        var prefs=new Preferences{Transport=Transport.Local,Port=WindowsIntegration.FreePort(),TestUrl=a.Url+"/delay",
            UnifiedDelay=false,DisconnectOnSwitch=true};
        var profile=Single($$"""
            proxies:
              - {name: A, type: http, server: 127.0.0.1, port: {{a.Port}}}
              - {name: B, type: http, server: 127.0.0.1, port: {{b.Port}}}
            proxy-providers:
              Pool: {type: inline, payload: [{name: Member, type: http, server: 127.0.0.1, port: {{a.Port}}}]}
            proxy-groups:
              - {name: Main, type: select, proxies: [A, B]}
              - {name: Other, type: select, proxies: [B, A]}
              - {name: Auto, type: fallback, proxies: [A, B], url: "{{a.Url}}/delay", interval: 0}
            rules:
              - DOMAIN,beta.invalid,Other
              - MATCH,Main
            """) with{Url=feed.Url+"/subscription",UpdateMinutes=15,
                Updated=DateTimeOffset.Now.AddDays(-2),Selection=new(){{"Main","A"},{"Other","B"}}};
        vault.Save(new ClientState{Settings=prefs}.Put(profile,true));
        var fake=new FakeInternet();
        await using var client=new Client(vault,fake);
        await client.Initialize();
        foreach(var transport in Enum.GetValues<Transport>())
            Expect(AccessView.Map(true,transport,false,false,false,0,false,false,true,"未连接").Power==PowerAction.Start,
                "C01 "+transport+" accepts connection intent during an offline measurement");
        var clock=DateTimeOffset.Parse("2026-12-28T23:59:50+08:00");
        var complete=SubscriptionSource.ParseQuota("upload=0; download=0; total=0",clock)!;
        var partial=SubscriptionSource.ParseQuota("upload=5; download=-11; total=oops; expire=999999999999",clock)!;
        Expect(complete.Reported==clock&&complete.HasUsed&&complete.HasTotal&&MainShell.QuotaLabel(complete).Contains("0 B / 0 B")&&
               !partial.HasTotal&&!partial.HasUsed&&partial.HasUpload&&partial.Expires==0&&MainShell.QuotaLabel(partial).Contains("未知"),
            "P09 absent, partial and explicit zero quota fields remain distinct");
        Expect(SubscriptionSource.ParseQuota("garbage=4; expire=-1")==null&&
            MainShell.QuotaLabel(new Quota(1,3,45)).Contains("时间未知"),"P09 invalid headers and older profiles never manufacture a date");
        await CheckPorts(root,profile,ct);
        await CheckLatencyProgress(root);
        feed.Body=profile.Body;
        var previous=profile with {Quota=complete,ETag="\"valid\""};
        foreach(string path in new[]{"/subscription/bare","/notmodified"})
        {
            var refreshed=await SubscriptionSource.Download(previous with{Url=feed.Url+path},false,false,ct);
            Expect(refreshed.Quota==complete&&refreshed.Updated!=complete.Reported,
                "P09 headerless response preserves the original provider date "+path);
        }
        Expect(Ui.TimeAgo(clock,clock.AddMinutes(2))=="2 分钟前"&&Ui.TimeAgo(clock,clock.AddHours(1))=="1 小时前"&&
            Ui.TimeAgo(clock,clock.AddDays(1))==clock.ToLocalTime().ToString("MM-dd HH:mm"),"P12 time across midnight, hours, days");
        using(var doc=System.Text.Json.JsonDocument.Parse("""
            {"Status":0,"Answer":[{"type":5,"data":"name.invalid."},{"type":1,"data":"192.0.2.2"},
             {"type":28,"data":"2001:db8::3"},{"type":1,"data":"2001:db8::4"}]}
            """))
        {
            Expect(CoreSession.Addresses(doc.RootElement,false).SequenceEqual(["192.0.2.2"])&&
                   CoreSession.Addresses(doc.RootElement,true).SequenceEqual(["2001:db8::3"]),
                   "R05 only valid addresses of the requested family are returned, excluding aliases");
        }
        var exact="https://example.invalid/";
        exact=exact.PadRight(4096,'x');
        (prefs with{TestUrl=exact}).Validate();
        foreach(var bad in new[]{exact+"x",exact[..4095]+"测",a.Url+"/delay#demo",a.Url+"/delay#"})
        {
            await Reject(()=>Task.Run(()=>(prefs with{TestUrl=bad}).Validate()),"M09 shared URL byte/fragment boundary");
            await Reject(()=>Task.Run(()=>new BenchmarkPlan(["A"],a.Url,bad,131072,131072,1000).Validate()),"M09 plan applies the same boundary");
        }
        var named=new Node("东京 01","hysteria2",[],"",Provider:"校园线路");
        Expect(new[]{"校园线路","Hy2","Hysteria 2","东京"}.All(k=>MainShell.MatchesNode(named,k)),"N02 source and aliases");

        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.BeforePreview=_=>{started.TrySetResult();return release.Task.WaitAsync(TimeSpan.FromSeconds(16),ct);};
        var preview=client.LoadLiveNodes(ct);
        await started.Task.WaitAsync(ct);
        var old=client.Access;
        try{await client.Connect(ct);}catch{release.TrySetResult();throw;}
        var online=client.Runtime;
        Expect(client.Connected&&!client.Testing&&client.ProviderLoading,"C01 slow catalog load cannot own the power command");
        release.SetResult();
        try{await preview;}catch(OperationCanceledException){}
        Expect(!client.ProviderLoading&&client.Runtime==online,"C01 late preview never supplants the selected connection");
        client.BeforePreview=null;
        int managed=0;
        await Reject(()=>client.ManageTunnel(old,true,ct,()=>{managed++;return Task.CompletedTask;}),"C07 stale service repair/remove rejected");
        try{await client.PrepareClientUpdate(old,ct,(resume,_,_)=>{managed++;return Task.CompletedTask;});}catch(OperationCanceledException){}
        Expect(managed==0,"S03 obsolete offline confirmation cannot start installer after connection");
        var stamp=client.Access;
        bool? resumeSeen=null;
        await client.PrepareClientUpdate(stamp,ct,(resume,current,_)=>{if(current())resumeSeen=resume;return Task.CompletedTask;});
        Expect(resumeSeen==true,"S03 accepted install simulation gets the advertised reconnect intent");
        using var http=new HttpClient(new SocketsHttpHandler{Proxy=new WebProxy("http://127.0.0.1:"+prefs.Port),UseProxy=true});
        var transferA=http.GetStringAsync("http://alpha.invalid/hold",ct);
        var transferB=http.GetStringAsync("http://beta.invalid/hold",ct);
        while(a.LastRequest?.Contains("/hold")!=true||b.LastRequest?.Contains("/hold")!=true)await Task.Delay(10,ct);
        try
        {
            client.Latencies["B"]=42;DelayTimes(client)["B"]=DateTimeOffset.Now;
            await client.Choose("Main","A",ct);
            await client.Customize(prefs with{LanPassword="unused-placeholder"},ct,prefs);
            await client.Customize(prefs with{Mtu=1450,Level="warning"},ct,prefs);
            Expect(client.Runtime==online&&client.Delay("B")==42&&client.Prefs.LanPassword==""&&client.Prefs.Mtu==1450,
                "C06 S07 disabled LAN and inactive TUN settings leave core and samples intact");
            Expect(!transferA.IsCompleted&&!transferB.IsCompleted,"C05 two open transfers survive a repeated pin");
        }
        finally {a.Hold.TrySetResult(true);b.Hold.TrySetResult(true);}
        Expect((await Task.WhenAll(transferA,transferB)).All(v=>v=="verified via OneClash"),"C05 both groups deliver their original responses");
        var winner=client.Catalog.Nodes["Auto"].Now;
        if(winner is "A" or "B")
        {
            await client.Choose("Auto",winner,ct);
            Expect(client.Active!.Selection["Auto"]==client.Catalog.StoreKey(winner),"C05 an automatic winner still supports an explicit first pin");
        }

        var opened=client.Prefs;
        await client.Customize(opened with{Mode=Routing.Direct},ct);
        await client.Customize(opened with{Timeout=4000},ct,opened);
        Expect(client.Prefs.Mode==Routing.Direct&&client.Prefs.Timeout==4000&&client.Runtime==online,"S01 stale timeout edit merges on latest mode");
        await Reject(()=>client.Customize(opened with{Timeout=3000},ct,opened),"S01 simultaneous edit of same field is rejected");
        await client.Customize(client.Prefs with{Mode=Routing.Rule},ct);
        var member=Node.SourceKey("Pool","Member");
        var source=client.Catalog;
        Expect(source.Proof(member) is {Length:64} proof&&proof.All(char.IsAsciiHexDigit),"M03 effective provider member proof is present");
        async Task<Catalog> DirectoryFrom(string body)
        {
            var dir=new Vault(Path.Combine(root.Root,Guid.NewGuid().ToString("N")));
            await using var probe=await CoreSession.Start(client.Package,dir,new Journal(),profile with{Body=body},prefs,true,ct,measurement:true);
            return probe.Catalog;
        }
        var same=await DirectoryFrom(profile.Body);
        var address=await DirectoryFrom(profile.Body.Replace("port: "+a.Port,"port: "+b.Port));
        var protocol=await DirectoryFrom(profile.Body.Replace("Member, type: http","Member, type: socks5"));
        var origin=await DirectoryFrom(profile.Body.Replace("Pool:","Pool2:"));
        Expect(SampleScope.SameMember(source,same,member)&&!SampleScope.SameMember(source,address,member)&&
            !SampleScope.SameMember(source,protocol,member)&&!SampleScope.SameMember(source,origin,member),
            "M03 cross-core proofs accept identical content, reject changed endpoint, protocol or origin");
        var plan=new BenchmarkPlan([member],a.Url+"/paced-payload",a.Url+"/delay",1048576,1048576,2500,true);
        int calls=b.PayloadRequests;
        var missing=await DownloadTest.Execute(client.Package,prefs,profile with{Body=profile.Body.Replace("port: "+a.Port,"port: "+b.Port)},plan,null,ct,
            new Dictionary<string,string>{{member,source.Proof(member)!}});
        Console.WriteLine($"replaced member · {missing.Rows.Single().Status} · used {missing.Used} · substitute GETs {b.PayloadRequests-calls}");
        Expect(missing.Rows.Single().Status=="missing"&&missing.Used==0&&b.PayloadRequests==calls,"M03 no sample or budget charged to a substitute");
        int network=7;
        client.SimulatedNetwork=()=>network;
        client.Latencies["removed"]=47;
        var status=await client.TestNodes(["A","removed"],ct);
        Expect(status.Responses==1&&status.Missing==1&&status.Items.Count==2&&status.Items["A"]==SampleStatus.Response,
            "M05 stale delay does not inflate one response out of two");
        var last=client.PreviousDelay("A")!.Value;
        var moment=last.At!.Value;
        Expect(last.Historical(false,moment)&&!last.Historical(true,moment.AddMinutes(14))&&
            last.Historical(true,moment.AddMinutes(15))&&last.Historical(true,moment.AddDays(-1)),
            "V12 expired or offline delay uses history even across clock changes");
        network++;
        await client.CheckMeasurementPath(force:true);
        Expect(client.Delay("A")==null&&client.PreviousDelay("A") is {Changed:true} archive&&archive.At==last.At&&
            archive.Value==last.Value&&client.PreviousDelay("never")==null,"V12 changing network keeps history out of live sorting");
        var good=await client.Benchmark(profile.Id,plan,null,ct);
        Expect(good.Used>0&&client.LastMeasurement?.Report==good,"M06 previous verified report available");
        started=new(TaskCreationOptions.RunContinuationsAsynchronously);
        release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.BeforeProbe=_=>{started.TrySetResult();return release.Task.WaitAsync(TimeSpan.FromSeconds(16),ct);};
        var block=client.Benchmark(profile.Id,plan,null,ct);
        await started.Task.WaitAsync(ct);
        var cancelA=client.BindStopTest();
        var stop=client.Disconnect();
        await stop.WaitAsync(TimeSpan.FromSeconds(6));
        Expect(!client.Connected&&!block.IsCompleted,"C02 disconnect completes while probe launcher remains blocked");
        release.SetResult();
        try{await block;}catch(OperationCanceledException){}
        Expect(!client.Testing&&client.LastMeasurement?.Report==good&&client.LastAttempt is {Cancelled:true,Report.Rows.Count:0},
            "M06 zero-row cancel keeps last good report and a distinct attempt");
        try{await client.PrepareClientUpdate(stamp,ct,(resume,_,_)=>{managed++;return Task.CompletedTask;});}catch(OperationCanceledException){}
        Expect(managed==0,"S03 an explicit disconnect supersedes the previous resume promise");

        started=new(TaskCreationOptions.RunContinuationsAsynchronously);
        release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var next=client.TestNodes(["A"],ct);
        await started.Task.WaitAsync(ct);
        cancelA();
        Expect(client.TestHandle is {IsCancellationRequested:false},"M01 stopping the previous run does not cancel its successor");
        await client.Connect(ct);
        Expect(client.Connected&&client.Testing,"C01 offline latency and local connection coexist");
        feed.Body=profile.Body+"\n# revision two\n";
        var updating=client.Refresh(profile.Id,false,ct);
        await feed.Arrived.Task.WaitAsync(ct);
        await Task.Delay(200,ct);
        Expect(!updating.IsCompleted&&client.Active!.Body==profile.Body&&!client.TestHandle!.IsCancellationRequested,
            "M04 changed automatic refresh defers outside the connection gate");
        release.SetResult();
        var measured=await next;
        var updated=await updating;
        Expect(measured.Responses==1&&updated==RefreshOutcome.Updated&&client.Active!.Body==feed.Body.Trim()&&client.LastMeasurement is {Historical:true},
            "M04 deferred refresh applies after settlement and keeps the previous report marked historical");
        await client.Disconnect();
        started=new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.BeforeProbe=token=>{started.TrySetResult();return Task.Delay(Timeout.Infinite,token);};
        var asleep=client.TestNodes(["A"],ct);
        await started.Task.WaitAsync(ct);
        client.Resumed();
        try{await asleep;}catch(OperationCanceledException){}
        Expect(asleep.IsCanceled&&client.TestEndReason?.Contains("唤醒")==true&&!client.Testing&&!client.Connected,
            "C03 waking invalidates an offline batch without implicitly starting a connection");
        client.BeforeProbe=null;
    }
}
