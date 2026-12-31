using static OneClash.Engine.YamlTools;
using YamlDotNet.RepresentationModel;

namespace OneClash.Engine;

internal enum DnsState { Off, Checking, Effective, Legacy, Conflict, RolledBack, Repair, Direct, Locked, Loop, Target, Strict }
internal static class DnsStatus
{
    internal static string Describe(this DnsState s)=>s switch
    {
        DnsState.Checking=>"检查中",DnsState.Effective=>"NRPT 已生效",
        DnsState.Legacy=>"旧服务不支持，请更新服务",DnsState.Conflict=>"存在策略冲突或无法核验",
        DnsState.RolledBack=>"验证失败，已回滚",DnsState.Repair=>"待修复，请核对服务恢复记录",
        DnsState.Direct=>"管理员直启无独立恢复，未启用",DnsState.Locked=>"尚未通过隔离验收，未启用",
        DnsState.Loop=>"无法排除上游回环，未启用",DnsState.Target=>"无法确认 TUN DNS，未启用",
        DnsState.Strict=>"严格路由未开启",_=>"未启用"
    };
    // Conservative first deployment: no providers, host bootstrap, system resolvers,
    // fallback chains, conditional DNS or aliases. Inspect the generated configuration.
    internal static bool Independent(string yaml)
    {
        var root=Read(yaml);
        if(root.Map("dns") is not {} dns||dns.Text("enhanced-mode")!="fake-ip"||
           root.Get("proxy-providers")!=null||root.Get("rule-providers")!=null||
           dns.Children.Keys.Any(k=>k.Str() is not ("enable" or "ipv6" or "enhanced-mode" or "nameserver" or
             "default-nameserver" or "use-hosts" or "use-system-hosts")))return false;
        foreach(string key in new[]{"nameserver","default-nameserver"})
        {
            if(key=="default-nameserver"&&dns.Get(key)==null)continue;
            if(dns.Seq(key) is not {Children.Count:>0} list||list.Children.Any(n=>
                !IPAddress.TryParse(n.Str(),out var ip)||IPAddress.IsLoopback(ip)||ip.Equals(IPAddress.Any)||
                ip.Equals(IPAddress.IPv6Any)))return false;
        }
        return root.Seq("proxies") is {} proxies&&proxies.Children.All(n=>n is YamlMappingNode m&&
            m.Text("type") is "ss" or "socks5" or "http"&&IPAddress.TryParse(m.Text("server"),out _)&&
            m.Get("plugin")==null&&m.Get("dialer-proxy")==null);
    }
}

internal sealed record DnsIntent(int Version,Guid Session,Guid Token,DnsTarget Target,string Zone,string Stage,
    string? Rule=null,string? Snapshot=null);

internal interface IDnsStore
{
    DnsIntent? Load();
    void Save(DnsIntent? intent);
    Task<DnsIntent> Add(DnsIntent intent,CancellationToken ct);
    Task<bool> Effective(DnsIntent intent,CancellationToken ct);
    Task<bool> Remove(DnsIntent intent,CancellationToken ct);
}

// A broker lease is single-flight. Its watchdog and disconnect share this gate.
// Startup repair is allowed only with an exclusive service-data file handle.
internal sealed class DnsLease(IDnsStore store)
{
    readonly Guid session=Guid.NewGuid();
    readonly SemaphoreSlim gate=new(1);
    internal volatile DnsState State;
    internal async Task<bool> Release(bool recovery=false)
    {
        await gate.WaitAsync();
        try{return await Clear(recovery);}
        finally{gate.Release();}
    }
    async Task<bool> Clear(bool recovery=false)
    {
        using var limit=new CancellationTokenSource(6500);
        for(int i=0;i<2&&!limit.IsCancellationRequested;i++)
        {
            try
            {
                var current=store.Load();
                if(current==null){State=DnsState.Off;return true;}
                if(current.Version!=1||current.Session!=session&&!recovery)break;
                if(await store.Remove(current,limit.Token)&&store.Load()==current)
                {
                    store.Save(null);State=DnsState.Off;return true;
                }
            }
            catch(Exception e) when(e is not OutOfMemoryException){}
        }
        State=DnsState.Repair;return false;
    }

    internal async Task Apply(DnsTarget? target,string zone,Func<CancellationToken,Task<bool>> verify,CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            var prior=store.Load();
            if(prior!=null&&prior.Session!=session){State=DnsState.Repair;return;}
            if(prior!=null&&(prior.Target!=target||prior.Zone!=zone))
            {
                if(!await Clear())return;
                prior=null;
            }
            if(target==null){State=DnsState.Target;return;}
            State=DnsState.Checking;
            try
            {
                var item=prior??new DnsIntent(1,session,Guid.NewGuid(),target,zone,"intent");
                if(prior==null)
                {
                    store.Save(item);
                    ct.ThrowIfCancellationRequested();
                    item=await store.Add(item,ct);
                    store.Save(item);
                }
                if(!await store.Effective(item,ct)||!await verify(ct))throw new InvalidDataException();
                ct.ThrowIfCancellationRequested();
                if(prior==null)store.Save(item with{Stage="active"});
                State=DnsState.Effective;
            }
            catch(Exception e) when(e is not OutOfMemoryException)
            {
                if(await Clear())State=e is DnsConflict?DnsState.Conflict:DnsState.RolledBack;
                ct.ThrowIfCancellationRequested();
            }
        }
        finally{gate.Release();}
    }
}
internal sealed class DnsConflict:Exception {}
