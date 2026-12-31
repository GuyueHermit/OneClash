using System.IO;
using System.Net;
using OneClash.Engine;
using System.Text.Json;

namespace OneClash.Tests;

internal static partial class Program
{
    sealed class FakeStore:IDnsStore
    {
        public DnsIntent? Record,Live;
        public int Writes,Removes,Faults;
        public string Fault="";
        public bool Modified;
        public DnsIntent? Load()=>Record;
        void Fail(string point){if(Fault==point&&Faults++==0)throw new IOException();}
        public void Save(DnsIntent? item)
        {
            Fail(item?.Stage??"forget");
            Record=item;
        }
        public Task<DnsIntent> Add(DnsIntent item,CancellationToken ct)
        {
            Fail("before-add");
            if(Live!=null)throw new DnsConflict();
            Writes++;
            Live=item with{Rule=Guid.NewGuid().ToString(),Snapshot="config",Stage="created"};
            Fail("after-add");
            return Task.FromResult(Live);
        }
        public Task<bool> Effective(DnsIntent item,CancellationToken ct)
        {
            Fail("check");
            return Task.FromResult(!Modified&&Live?.Token==item.Token&&Live?.Target==item.Target);
        }
        public Task<bool> Remove(DnsIntent item,CancellationToken ct)
        {
            Fail("before-remove");
            if(Live!=null)
            {
                if(Live.Token!=item.Token)return Task.FromResult(true);
                if(Modified||Live.Rule!=item.Rule||Live.Snapshot!=item.Snapshot)return Task.FromResult(false);
                Live=null;Removes++;
            }
            Fail("after-remove");
            return Task.FromResult(true);
        }
    }
    static async Task CheckDnsLease()
    {
        const string yaml="""
        proxies: [{name: test, type: socks5, server: 192.0.2.1, port: 8000}]
        dns: {enable: true, enhanced-mode: fake-ip, nameserver: [192.0.2.53]}
        """;
        Expect(DnsStatus.Independent(yaml)&&!DnsStatus.Independent(yaml.Replace("192.0.2.53","system"))&&
            !DnsStatus.Independent(yaml.Replace("enable: true","enable: false"))&&
            !DnsStatus.Independent(yaml.Replace("192.0.2.53","127.0.0.1"))&&
            !DnsStatus.Independent(yaml.Replace("192.0.2.53","'::ffff:127.0.0.1'"))&&
            !DnsStatus.Independent(yaml.Replace("192.0.2.1","node.example.com"))&&
            !DnsStatus.Independent(yaml.Replace("192.0.2.53","https://resolver.example.com/dns-query"))&&
            !DnsStatus.Independent(yaml+"\nrule-providers: {}"),"bootstrap dependencies fail closed");
        var profile=Single("ipv6: false\n"+yaml.Replace("enable: true","enable: true, ipv6: false"));
        var settings=new Preferences{Transport=Transport.Tun};
        var network=new AddressPolicy(true,true);
        var relaxed=settings with{StrictRoute=false};
        var tun=YamlTools.Read(Configuration.Build(profile,relaxed,network:network).Yaml).Map("tun");
        Expect(tun?.Text("strict-route")=="false"&&tun.Text("enable")=="true"&&tun.Text("auto-route")=="true"&&
            tun.Seq("dns-hijack")!.Children.Any(item=>item.Str()=="tcp://any:53"),
            "disabling strict routing keeps the virtual adapter, automatic routes and DNS hijack");
        var built=Configuration.Build(profile,settings,network:network);
        Expect(DnsStatus.Independent(built.Yaml)&&YamlTools.Read(built.Yaml).Map("tun")?.Text("strict-route")=="true"&&built.Yaml.Contains("tcp://any:53"),
            "strict routing and DNS hijack stay on by default in the IPv4 lab configuration");
        Expect(JsonSerializer.Deserialize<Preferences>("{}")!.StrictRoute&&
            !JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(relaxed))!.StrictRoute,
            "missing preference defaults on and an explicit opt-out survives serialization");
        Expect(!new ClientState().AutoTunDns&&TunService.CompatibleHost("1.7.1.0")&&
            !JsonSerializer.Serialize(new TunnelInput("test",[],[],new())).Contains("AutoTunDns"),"default off and unchanged legacy wire");
        const string status="""
        {"enable":true,"auto-route":true,"strict-route":true,"device":"OneClash","inet4-address":["192.0.2.17/28"]}
        """;
        DnsTarget? Inspect(string config=status,int route=13,string? id=null,string server="192.0.2.23",
            string description="Meta Tunnel",bool conflict=false)=>DnsTarget.Match(JsonSerializer.Deserialize<JsonElement>(config),
                id??DnsTarget.AdapterId.ToString(),description,13,IPAddress.Parse("192.0.2.17"),28,IPAddress.Parse(server),route,conflict);
        Expect(Inspect() is {Index:13,Server:"192.0.2.23"},"discover actual DNS address from interface and matching core prefix");
        Expect(DnsStatus.Independent(yaml,Inspect())&&
            !DnsStatus.Independent(yaml.Replace("192.0.2.53","192.0.2.23"),Inspect())&&
            !DnsStatus.Independent(yaml.Replace("192.0.2.1","192.0.2.17"),Inspect())&&
            !DnsStatus.Independent(yaml.Replace("nameserver:","default-nameserver: [192.0.2.17], nameserver:"),Inspect()),
            "reject a resolver, bootstrap server or proxy pointing into the active TUN");
        Expect(Inspect(route:12)==null&&Inspect(id:Guid.NewGuid().ToString())==null&&Inspect(description:"Ethernet")==null&&
            Inspect(conflict:true)==null,"reject route, identity, device type and conflicting adapters");
        Expect(Inspect(server:"192.0.2.17")==null&&Inspect(server:"192.0.2.33")==null&&Inspect(server:"2001:db8::1")==null&&
            Inspect(status.Replace("/28","/30"))==null,"reject unrelated, local and unconfirmed DNS addresses");
        Expect(Inspect(status.Replace("OneClash","other"))==null&&
            new[]{"enable","auto-route","strict-route"}.All(key=>Inspect(status.Replace(key+"\":true",key+"\":false"))==null),
            "controller identity and both routing protections are mandatory");
        foreach(ushort type in new ushort[]{1,28,64,65})
        {
            // Native marshalling only. No resolver packets, no private names, no dependency on a populated cache.
            var (code,count)=DnsProbe.Query("localhost",type,0,cacheOnly:true);
            Expect(code==0?count>0:count==0&&code is not (87 or 997),$"cache-only DnsQueryEx type {type}, code={code}, records={count}");
        }
        var target=new DnsTarget(Guid.NewGuid().ToString(),23,"192.0.2.1","192.0.2.53");
        Task<bool> Success(CancellationToken ct)=>Task.FromResult(true);
        var f=new FakeStore();
        var manager=new DnsLease(f);
        await manager.Apply(null,".",Success,Ct);
        Expect(f.Writes==0&&manager.State==DnsState.Target,"no target, no mutation");
        await manager.Apply(target,".example.org",Success,Ct);
        await manager.Apply(target with{Index=0},".",Success,Ct);
        await manager.Apply(target with{Server="127.0.0.1"},".",Success,Ct);
        Expect(f.Writes==0&&f.Record==null&&manager.State==DnsState.Target,"reject arbitrary zone, stale index and loopback");
        await Task.WhenAll(Enumerable.Range(0,8).Select(i=>manager.Apply(target,".",Success,Ct)));
        Expect(f.Writes==1&&manager.State==DnsState.Effective,"repeat requests retain lease");
        Expect(!await new DnsLease(f).Release()&&f.Live!=null,"other session cannot clean a live lease");
        await manager.Apply(target with{Id=Guid.NewGuid().ToString()},".",Success,Ct);
        Expect(f.Writes==2&&f.Removes==1,"same interface index, new identity");
        f.Modified=true;
        await manager.Apply(f.Record!.Target,".",Success,Ct);
        Expect(manager.State==DnsState.Repair&&f.Live!=null&&f.Record!=null,"preserve modified rule and evidence");
        f.Modified=false;
        Expect(await new DnsLease(f).Release(true)&&f.Live==null&&f.Record==null,"exclusive startup recovery");
        await manager.Apply(target,".",Success,Ct);
        Expect(manager.State==DnsState.Repair&&f.Record==null&&f.Live==null,"pre-recovery session cannot reclaim the target");
        manager=new DnsLease(f);
        foreach(string fault in new[]{"missing","session","token","version","rule","stage","snapshot"})
        {
            var store=new FakeStore();
            var lease=new DnsLease(store);
            await lease.Apply(target,".",Success,Ct);
            var saved=store.Record!;
            store.Record=fault switch
            {
                "missing"=>null,"session"=>saved with{Session=Guid.NewGuid()},"token"=>saved with{Token=Guid.NewGuid()},
                "version"=>saved with{Version=99},"rule"=>saved with{Rule=null},"stage"=>saved with{Stage="unknown"},
                _=>saved with{Snapshot="changed"}
            };
            await lease.Apply(target,".",Success,Ct);
            Expect(lease.State==DnsState.Repair&&!await lease.Release()&&store.Live!=null&&store.Removes==0&&store.Writes==1,
                $"preserve evidence on {fault} journal during recheck and shutdown");
            store.Record=saved;
            Expect(await lease.Release()&&store.Removes==1&&store.Record==null,"retry with verified journal "+fault);
        }
        var interrupted=new FakeStore();
        var owner=new DnsLease(interrupted);
        await owner.Apply(target,".",ct=>{interrupted.Record=null;return Success(ct);},Ct);
        Expect(owner.State==DnsState.Repair&&interrupted.Writes==1&&interrupted.Removes==0&&interrupted.Record==null,
            "a vanished intent is never recreated by stale validation");
        var unrelated=new FakeStore{Live=interrupted.Live};
        var blocked=new DnsLease(unrelated);
        await blocked.Apply(target,".",Success,Ct);
        Expect(blocked.State==DnsState.Conflict&&unrelated.Live==interrupted.Live&&unrelated.Record==null&&unrelated.Removes==0,
            "foreign policy on the same target is preserved");
        foreach(string point in new[]{"intent","before-add","after-add","created","check","active","before-remove","after-remove","forget"})
        {
            var store=new FakeStore{Fault=point};
            var lease=new DnsLease(store);
            await lease.Apply(target,".",Success,Ct);
            bool clean=await lease.Release();
            Expect(point is "after-add" or "created"
                ?!clean&&store.Live!=null&&store.Record?.Rule==null&&lease.State==DnsState.Repair
                :clean&&store.Live==null&&store.Record==null,"fault injection "+point);
        }
        await manager.Apply(target,".",_=>Task.FromResult(false),Ct);
        Expect(manager.State==DnsState.RolledBack&&f.Record==null,"application mismatch rolls back");
        using var cancel=new CancellationTokenSource();
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var apply=manager.Apply(target,".",async ct=>{entered.SetResult();await Task.Delay(-1,ct);return true;},cancel.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var release=manager.Release();
        cancel.Cancel();
        try{await apply;throw new Exception("missing cancellation");}catch(OperationCanceledException){}
        Expect(await release&&await manager.Release()&&f.Live==null&&f.Record==null,"disconnect during validation and repeated release");
        byte[] q=[1,2,1,0,0,1,0,0,0,0,0,0,0,0,28,0,1];
        var answer=q.ToArray();answer[2]=129;
        string Label(int code)=>new DnsSample("","Windows",0,0,code,0,0,0).Label;
        Expect(Label(11001)!=Label(9003)&&Label(9003)=="NXDOMAIN"&&Label(9501)=="NODATA"&&
            Label(9002)=="SERVFAIL"&&Label(1460)==Label(10060)&&Label(5)==Label(10013),
            "Winsock host not found cannot prove a DNS response code");
        foreach(var pair in new[]{(0,9501),(2,9002),(3,9003)})
        {
            answer[3]=(byte)pair.Item1;
            Expect(DnsProbe.Parse(answer,q,28)==(pair.Item2,0),"wire response "+pair.Item2);
        }
        answer[3]=0;answer[7]=1;
        byte[] success=[..answer,0xc0,12,0,28,0,1,0,0,0,20,0,16,..IPAddress.IPv6Loopback.GetAddressBytes()];
        Expect(DnsProbe.Parse(success,q,28)==(0,1),"valid compressed AAAA answer");
        bool Invalid(byte[] b)
        {
            try{DnsProbe.Parse(b,q,28);return false;}catch(InvalidDataException){return true;}
        }
        Expect(Invalid(success[..^1])&&Invalid(success[..8])&&Invalid([0,..success[1..]])&&
            Invalid([..success[..2],131,..success[3..]])&&Invalid([..answer,0xc0,17,..success[19..]]),
            "truncated, mismatched and self-referencing replies cannot qualify as empty answers");
    }
}
