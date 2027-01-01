using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task<object> OfficialAlias(Vault vault,EnginePackage package,CancellationToken ct)
    {
        using var proxy=new LocalServer();using var forbidden=new LocalServer();using var permitted=new LocalServer();
        string key=Node.SourceKey("Lab","Office");
        var prefs=OfficialPreferences(forbidden);
        var p=Single($$"""
            proxy-providers:
              Lab:
                type: inline
                payload:
                  - {name: Office, type: direct}
                  - {name: B, type: http, server: 127.0.0.1, port: {{proxy.Port}}}
            proxy-groups:
              - {name: Main, type: select, use: [Lab]}
            rules: ['MATCH,Main']
            """) with{Selection=new(){{"GLOBAL","Main"},{"Main",key}}};
        OfficialSeed(vault,prefs,p,package);
        await using var client=new Client(vault,new FakeInternet());
        await client.Initialize();await client.Connect(ct);
        Expect(client.Catalog.NeedsChoice(client.Active!)&&!await RouteRequest(prefs.Port,forbidden,"unapproved"),
            "a direct alias needs a source-bound grant");
        await Reject(()=>client.Choose("Main",key,ct),"ordinary selection cannot grant a direct alias");
        await client.Choose("Main",key,ct,true);
        Expect(await RouteRequest(prefs.Port,permitted,"granted")&&permitted.Seen.Contains("granted"),"confirmed alias reached its receiver");
        await client.Restart(ct);
        Expect(await RouteRequest(prefs.Port,permitted,"again")&&permitted.Seen.Contains("again")&&
            permitted.Seen.Count==2&&proxy.Seen.IsEmpty&&forbidden.Seen.IsEmpty,"explicit alias grant survives a cold start");
        await client.Disconnect();
        return new{permitted=permitted.Seen.Count,forbidden=forbidden.Seen.Count,wrong=proxy.Seen.Count};
    }

    static async Task<object> OfficialFilter(Vault vault,EnginePackage package,CancellationToken ct)
    {
        using var excluded=new LocalServer();using var target=new LocalServer();
        string key=Node.SourceKey("Lab","REJECT");
        var prefs=OfficialPreferences(target);
        var p=Single($$"""
            proxy-providers:
              Lab: {type: inline, payload: [{name: REJECT, type: http, server: 127.0.0.1, port: {{excluded.Port}}}]}
            proxy-groups:
              - {name: Main, type: select, use: [Lab], filter: '^different$'}
            rules: ['MATCH,Main']
            """) with{Selection=new(){{"GLOBAL","Main"},{"Main",key}}};
        OfficialSeed(vault,prefs,p,package);
        await using var client=new Client(vault,new FakeInternet());
        await client.Initialize();await client.Connect(ct);
        bool routed=await RouteRequest(prefs.Port,target,"filtered");
        Expect(!routed&&!client.Catalog.Nodes["Main"].Members.Contains(key)&&
            client.Catalog.NeedsChoice(client.Active!)&&excluded.Seen.IsEmpty&&target.Seen.IsEmpty,
            "empty-fallback cannot match a filtered source member named REJECT");
        await client.Disconnect();
        return new{excluded=excluded.Seen.Count,wrong=target.Seen.Count};
    }

    static async Task<object> OfficialTransition(Vault vault,EnginePackage package,CancellationToken ct)
    {
        using var first=new LocalServer();using var second=new LocalServer();using var target=new LocalServer();
        var prefs=OfficialPreferences(target);
        var p=Single($$"""
            proxies: [{name: HK, type: http, server: 127.0.0.1, port: {{first.Port}}}]
            proxy-groups: [{name: Main, type: select, proxies: [HK]}]
            rules: ['MATCH,Main']
            """) with{Selection=new(){{"GLOBAL","Main"},{"Main","HK"}}};
        string changed=$$"""
            proxy-providers:
              Lab: {type: inline, payload: [{name: HK, type: http, server: 127.0.0.1, port: {{second.Port}}}]}
            proxy-groups: [{name: Main, type: select, use: [Lab]}]
            rules: ['MATCH,Main']
            """;
        string group=$$"""
            proxies: [{name: Origin, type: http, server: 127.0.0.1, port: {{first.Port}}}]
            proxy-providers:
              Lab: {type: inline, payload: [{name: Spare, type: http, server: 127.0.0.1, port: {{second.Port}}}]}
            proxy-groups:
              - {name: Main, type: select, proxies: [HK]}
              - {name: HK, type: select, proxies: [Origin]}
            rules: ['MATCH,Main']
            """;
        OfficialSeed(vault,prefs,p,package);
        await using var client=new Client(vault,new FakeInternet());
        await client.Initialize();await client.Connect(ct);
        Expect(await RouteRequest(prefs.Port,target,"static")&&first.Seen.Count==1,"initial static node");
        await client.Edit(p.Id,x=>x with{Body=changed},ct);
        Expect(!await RouteRequest(prefs.Port,target,"forbid-feed")&&client.Catalog.NeedsChoice(client.Active!)&&second.Seen.IsEmpty,
            "static member cannot become its homonym in a new source");
        await client.Choose("Main",Node.SourceKey("Lab","HK"),ct);
        Expect(await RouteRequest(prefs.Port,target,"source")&&second.Seen.Count==1,"explicit new source");
        await client.Edit(p.Id,x=>x with{Body=group},ct);
        Expect(!await RouteRequest(prefs.Port,target,"forbid-group")&&client.Catalog.NeedsChoice(client.Active!)&&
            target.Seen.IsEmpty&&first.Seen.Count==1&&second.Seen.Count==1,"a same-label group cannot impersonate a removed member");
        await client.Disconnect();
        return new{original=first.Seen.Count,replacement=second.Seen.Count,direct=target.Seen.Count};
    }

    static async Task<object> OfficialSampleRace(Vault vault,EnginePackage package,CancellationToken ct)
    {
        using var first=new LocalServer();using var second=new LocalServer();using var target=new LocalServer();
        using var feed=new LocalServer{Body=RouteFeed(first,second,"AB")};
        var prefs=OfficialPreferences(target);var p=OfficialRemote(feed);
        OfficialSeed(vault,prefs,p,package);
        await using var client=new Client(vault,new FakeInternet());
        await client.Initialize();await client.CacheRules(client.Active!,ct);await client.Connect(ct);
        string key=Node.SourceKey("Lab","A");
        static TaskCompletionSource Gate()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready=Gate();var release=Gate();
        client.BeforeProbe=token=>{ready.TrySetResult();return release.Task.WaitAsync(TimeSpan.FromSeconds(15),token);};
        var pending=client.TestNodes([key],ct);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10),ct);
        feed.Body=RouteFeed(second,second,"AB");
        try{await client.RefreshProvider("Lab",false,ct);}finally{release.TrySetResult();}
        var initial=await pending;
        Expect(initial.Items[key]==SampleStatus.Changed&&first.HeadRequests+second.HeadRequests+target.HeadRequests==0&&client.Delay(key)==null,
            "stale generation cannot dispatch a latency request");
        client.BeforeProbe=null;
        ready=Gate();release=Gate();
        second.BeforeReply=line=>
        {
            if(!line.StartsWith("HEAD "))return Task.CompletedTask;
            ready.TrySetResult();return release.Task.WaitAsync(TimeSpan.FromSeconds(15),ct);
        };
        pending=client.TestNodes([key],ct);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10),ct);
        feed.Body=RouteFeed(first,second,"AB");
        try{await client.RefreshProvider("Lab",false,ct);}finally{release.TrySetResult();}
        var late=await pending;
        Expect(late.Items[key]==SampleStatus.Changed&&client.Delay(key)==null,
            "a previous member's delayed HEAD cannot overwrite the current result");
        ready=Gate();release=Gate();
        first.BeforeReply=line=>
        {
            if(!line.Contains("/paced-payload"))return Task.CompletedTask;
            ready.TrySetResult();return release.Task.WaitAsync(TimeSpan.FromSeconds(15),ct);
        };
        var transfer=client.Benchmark(p.Id,new([key],target.Url+"/paced-payload",prefs.TestUrl,262144,262144,5000),null,ct);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10),ct);
        feed.Body=RouteFeed(second,second,"AB");
        try{await client.RefreshProvider("Lab",false,ct);}finally{release.TrySetResult();}
        var result=await transfer;
        var row=result.Rows.Single();
        Expect(row.Status=="missing"&&row.Mbps==null&&row.Valid==0&&client.Rate(key)==null&&
            client.LastAttempt?.Historical==true&&result.Used==row.Bytes&&result.Used<=262144,
            "changed identity cannot publish prior speed or HEAD samples");
        Expect(await RouteRequest(prefs.Port,target,"actual-B")&&second.Seen.Contains("actual-B")&&target.Seen.IsEmpty&&
            first.Seen.IsEmpty,"live B keeps its original proof during independent A replacements");
        await client.Disconnect();
        return new{suppressed=3,result.Used,wrong=first.Seen.Count+target.Seen.Count};
    }

    // Test-only observer. Match the exact established loopback pair while
    // the receiving socket is still open. Never record unrelated endpoints.
    [System.Runtime.InteropServices.DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(IntPtr table,ref int size,bool ordered,int family,int kind,uint reserved);

    static int LoopbackSender(int port,int receiver)
    {
        int size=0;
        GetExtendedTcpTable(IntPtr.Zero,ref size,false,2,4,0);
        if(size<4||size>16*1024*1024)return 0;
        size+=4096;
        var table=Marshal.AllocHGlobal(size);
        try
        {
            if(GetExtendedTcpTable(table,ref size,false,2,4,0)!=0)return 0;
            int count=Marshal.ReadInt32(table);
            if(count<0||count>(size-4)/24)return 0;
            static int Port(IntPtr row,int offset)=>Marshal.ReadByte(row,offset)*256+Marshal.ReadByte(row,offset+1);
            for(int i=0;i<count;i++)
            {
                var row=table+4+i*24;
                if(Marshal.ReadInt32(row)==5&&Port(row,8)==port&&Port(row,16)==receiver&&
                    Marshal.ReadInt32(row,4)==0x0100007f&&Marshal.ReadInt32(row,12)==0x0100007f)
                    return Marshal.ReadInt32(row,20);
            }
            return 0;
        }
        finally{Marshal.FreeHGlobal(table);}
    }

    static async Task<object> OfficialDesktopTun(Vault vault,EnginePackage package,string cache,CancellationToken ct)
    {
        using var a=new LocalServer();using var b=new LocalServer();using var target=new LocalServer();
        var prefs=OfficialPreferences(target) with{Transport=Transport.Tun};
        var p=OfficialStatic(a,b);
        var other=ReplayKits().Single(k=>k!=package);
        var store=new EngineStore(vault);
        await Replay(store,other.Release,Path.Combine(cache,"mihomo-"+other.Release.Tag,other.Release.Asset),ct);
        vault.Save(new ClientState{Settings=prefs,Engines=new DesktopEngines
        {
            Installed=[package,other],Default=new(Selected:other,Pending:true),Tunnel=new(Selected:package,Pending:true)
        }}.Put(p));
        await using var client=new Client(vault,new FakeInternet());
        await client.Initialize();
        Expect(client.EngineFor(p)==package&&client.Engines.For(p).Artifact==other&&package.Digest!=other.Digest,
            "offline TUN and desktop deliberately select different artifacts");
        int pid=0;string digest="";
        a.RequestOwner=async port=>
        {
            int candidate=LoopbackSender(port,a.Port);
            if(candidate<=0)return;
            using var process=Process.GetProcessById(candidate);
            if(process.MainModule?.FileName is not {} path||
                !path.Equals(Path.Combine(store.Root,package.Release.Key,"mihomo.exe"),StringComparison.OrdinalIgnoreCase))return;
            using var exe=File.OpenRead(path);
            string sha=Convert.ToHexStringLower(await SHA256.HashDataAsync(exe,ct));
            if(!process.HasExited&&candidate==LoopbackSender(port,a.Port)){pid=candidate;digest=sha;}
        };
        var probes=await client.TestNodes(["A"],ct);
        Expect(probes.Responses==1&&a.HeadRequests>0&&target.Requests==0&&b.Requests==0&&client.Runtime==null&&
            probes.Path=="桌面探测 · "+package.Release.Name+" "+package.Release.Tag&&WindowsIntegration.PortAvailable(prefs.Port),
            "offline TUN preference launches only the matching desktop measurement worker");
        Expect(pid>0&&digest.Equals(package.Digest,StringComparison.OrdinalIgnoreCase),
            "measurement socket originates from the exact TUN selection in the desktop store");
        return new{path=probes.Path,probes.Responses,pid,digest,desktop=other.Digest,realTun=false};
    }

    static async Task<object> OfficialRebind(Vault vault,EnginePackage package,CancellationToken ct)
    {
        using var a=new LocalServer();using var b=new LocalServer();using var target=new LocalServer();
        using var feed=new LocalServer{Body=RouteFeed(a,b,"AB")};
        using var replacement=new LocalServer{Body=RouteFeed(b,a,"AB")};
        using var subscription=new LocalServer();
        var prefs=OfficialPreferences(target) with{UpdateViaProxy=false};
        var p=OfficialRemote(feed) with{Url=subscription.Url+"/subscription"};
        OfficialSeed(vault,prefs,p,package);
        await using var client=new Client(vault,new FakeInternet());
        await client.Initialize();await client.CacheRules(client.Active!,ct);await client.Connect(ct);
        feed.Unavailable=true;
        await client.Edit(p.Id,current=>current with{Body=current.Body+"\n# local note"},ct);
        Expect(await RouteRequest(prefs.Port,target,"local")&&b.Seen.Contains("local")&&
            client.Active!.ProxySnapshot!.Revision==EngineRules.Fingerprint(client.Active!),
            "local edit retained the exact authorized source");
        subscription.Body=p.Body+"\n# remote note";
        var result=await client.Refresh(p.Id,true,ct);
        Expect(result==RefreshOutcome.Updated&&client.Active!.Body==subscription.Body&&
            await RouteRequest(prefs.Port,target,"updated")&&b.Seen.Contains("updated")&&
            client.Active.ProxySnapshot!.Revision==EngineRules.Fingerprint(client.Active),
            "subscription refresh revalidated unchanged provider inputs");
        int pid=client.Runtime!.ProcessId;
        await Reject(()=>client.Edit(p.Id,current=>current with{Body=current.Body.Replace(feed.Url,replacement.Url)},ct),
            "new HTTP source cannot silently use the prior authorization");
        Expect(client.Runtime.ProcessId==pid&&await RouteRequest(prefs.Port,target,"kept")&&b.Seen.Contains("kept")&&
            b.Seen.Count==3&&feed.SubscriptionRequests==1&&replacement.Requests==0&&target.Seen.IsEmpty&&a.Seen.IsEmpty,
            "rejected replacement neither fetched nor changed the active route");
        await client.Disconnect();
        return new{same=feed.SubscriptionRequests,other=replacement.Requests,retained=b.Seen.Count};
    }
}
