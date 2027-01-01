namespace OneClash.Engine;

internal sealed partial class CoreSession
{
    internal async Task<(int Code,int Count)> QueryStatus(string name,bool v6,CancellationToken ct)
    {
        var data=await Get("dns/query?type="+(v6?"AAAA":"A")+"&name="+Encode(name),ct);
        if(!data.TryCount("Status",out long status)||status>4095)return (-1,0);
        if(status!=0)return (9000+(int)status,0);
        int count=Addresses(data,v6).Length;
        return (count==0?9501:0,count);
    }
    internal DnsState PolicyState {get;private set;}
    internal bool DnsCapable=>_tun&&!Probe;
#if ONECLASH_TUNNEL
    NrptStore? _store;
    DnsLease? _lease;
    CancellationTokenSource? _monitor;
    Task? _watch;
    bool _strict,_requested;
    HashSet<IPAddress>? _peers;
    DnsTarget? _identity;
    internal void DnsConfig(Preferences prefs,string yaml)
    {
        _strict=prefs.StrictRoute;
        try{_peers=DnsCapable&&_strict&&File.Exists(NrptStore.Permit)?DnsStatus.FixedPeers(yaml):null;}
        catch{_peers=null;}
    }
    internal async Task<bool> StopDns()
    {
        _monitor?.Cancel();
        if(_watch!=null)try{await _watch;}catch(OperationCanceledException){}
        _monitor?.Dispose();_monitor=null;_watch=null;
        bool clean=PolicyState!=DnsState.Repair||_lease!=null;
        try{if(_lease!=null)clean=await _lease.Release();}
        catch{clean=false;}
        finally{_store?.Dispose();_store=null;_lease=null;_identity=null;}
        PolicyState=clean?DnsState.Off:DnsState.Repair;
        if(!clean)_log.Add(PolicyState.Describe(),"warning");
        return clean;
    }
    async Task<DnsTarget?> CurrentTarget(CancellationToken ct)
    {
        if(!Alive)return null;
        var tun=(await Get("configs",ct)).Get("tun");
        return await Task.Run(()=>DnsTarget.Find(tun),ct).WaitAsync(ct);
    }
    internal async Task ConfigureDns(bool enabled,CancellationToken ct)
    {
        _requested=enabled;
        if(enabled&&PolicyState==DnsState.Effective&&_identity!=null&&await CurrentTarget(ct)==_identity)return;
        if(!await StopDns())return;
        if(!DnsCapable||!enabled)return;
        if(!_strict){PolicyState=DnsState.Strict;return;}
        if(!NrptStore.LabReady()){PolicyState=DnsState.Locked;return;}
        if(_peers==null){PolicyState=DnsState.Loop;return;}
        PolicyState=DnsState.Checking;
        try
        {
            string zone=(await File.ReadAllTextAsync(NrptStore.Permit,ct)).Trim();
            if(!DnsIntent.ValidZone(zone))throw new InvalidDataException();
            var suffix=zone=="."?"example.com":zone[1..];
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(14000);
            var token=limit.Token;
            var target=await CurrentTarget(token);
            if(target==null){PolicyState=DnsState.Target;return;}
            if(target.Conflicts(_peers)){PolicyState=DnsState.Loop;return;}
            async Task<bool> Probe(bool system,CancellationToken cancel)
            {
                var samples=await Task.WhenAll((system?new ushort[]{0,1,28,65}:new ushort[]{1,28,65})
                    .Select(t=>DnsProbe.Measure(system?"Windows":"UDP",t,suffix,target,cancel,timeout:1600)));
                return samples.All(s=>s.Type is 0 or 1?s.Code==0&&s.V4==1&&s.V6==0:s.Code==9501&&s.Count==0)
                    &&await CurrentTarget(cancel)==target;
            }
            if(!await Probe(false,token)){PolicyState=DnsState.Target;return;}
            _store=new NrptStore();
            _lease=new DnsLease(_store);
            _identity=target;
            await _lease.Apply(target,zone,c=>Probe(true,c),token);
            PolicyState=_lease.State;
            if(PolicyState!=DnsState.Effective)
            {
                if(PolicyState!=DnsState.Repair)_identity=null;
                return;
            }
            _monitor=CancellationTokenSource.CreateLinkedTokenSource(ct,_lifetime.Token);
            _watch=WatchDns(target,zone,_monitor.Token);
        }
        catch
        {
            if(await StopDns())PolicyState=DnsState.RolledBack;
            ct.ThrowIfCancellationRequested();
        }
    }
    async Task WatchDns(DnsTarget target,string zone,CancellationToken ct)
    {
        try
        {
            while(true)
            {
                await Task.Delay(15000,ct);
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(7000);
                if(!NrptStore.LabReady()||await CurrentTarget(limit.Token)!=target)throw new InvalidDataException();
                await _lease!.Apply(target,zone,async c=>await CurrentTarget(c)==target,limit.Token);
                PolicyState=_lease.State;
                if(PolicyState!=DnsState.Effective)return;
            }
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        catch
        {
            PolicyState=await _lease!.Release()?DnsState.RolledBack:DnsState.Repair;
        }
    }
#else
    internal Task ConfigureDns(bool enabled,CancellationToken ct)
    {
        PolicyState=enabled?DnsState.Locked:DnsState.Off;
        return Task.CompletedTask;
    }
#endif
}
