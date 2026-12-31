using System.IO;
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
            !DnsStatus.Independent(yaml.Replace("192.0.2.1","node.example.com"))&&
            !DnsStatus.Independent(yaml.Replace("192.0.2.53","https://resolver.example.com/dns-query"))&&
            !DnsStatus.Independent(yaml+"\nrule-providers: {}"),"bootstrap dependencies fail closed");
        var profile=Single("ipv6: false\n"+yaml.Replace("enable: true","enable: true, ipv6: false"));
        var settings=new Preferences{Transport=Transport.Tun};
        var built=Configuration.Build(profile,settings,network:new AddressPolicy(true,true));
        Expect(DnsStatus.Independent(built.Yaml)&&built.Yaml.Contains("strict-route")&&built.Yaml.Contains("tcp://any:53"),
            "generated IPv4 lab configuration keeps strict routing and DNS hijack");
        Expect(!new ClientState().AutoTunDns&&TunService.CompatibleHost("1.7.1.0")&&
            !JsonSerializer.Serialize(new TunnelInput("test",[],[],new())).Contains("AutoTunDns"),"default off and unchanged legacy wire");
        var target=new DnsTarget(Guid.NewGuid().ToString(),23,"192.0.2.1","192.0.2.53");
        Task<bool> Success(CancellationToken ct)=>Task.FromResult(true);
        var f=new FakeStore();
        var manager=new DnsLease(f);
        await manager.Apply(null,".",Success,Ct);
        Expect(f.Writes==0&&manager.State==DnsState.Target,"no target, no mutation");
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
        foreach(var pair in new[]{(0,9501),(2,9002),(3,9003)})
        {
            answer[3]=(byte)pair.Item1;
            Expect(DnsProbe.Parse(answer,q,28)==(pair.Item2,0),"wire response "+pair.Item2);
        }
    }
}
