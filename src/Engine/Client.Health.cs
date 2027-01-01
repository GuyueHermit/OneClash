namespace OneClash.Engine;

// A slow remote server, a failed subscription or a large flow table says
// nothing about local controller health. Only the dedicated probe counts.
internal sealed class SessionChecks
{
    long _next,_last;
    int _misses;
    internal int Misses=>_misses;
    internal bool Due(long now)=>now>=_next;
    internal void Restart(long now,bool resumed=false)
    {
        _misses=0;
        _next=now+(resumed?2500:30000);
        _last=now;
    }
    internal void Suspect(long now)
    {
        if(_misses==0)_next=Math.Min(_next,now);
    }
    internal bool Observe(long now,bool healthy)
    {
        if(healthy){Restart(now);return false;}
        if(now-_last>45000)_misses=0;
        _last=now;
        _next=now+4000;
        return ++_misses>=3;
    }
}

// Ignore one-off observations during roaming, DHCP renewals and TUN setup.
internal sealed class LinkChanges
{
    AddressPolicy _pending;
    WeakReference<string>? _source;
    AddressRules _rules;
    long _next;
    public bool Due(long now)=>now>=_next;
    public void BackOff(long now){_next=now+30000;_pending=default;}
    public void Reset(long now){_next=now+6000;_pending=default;}
    internal bool NeedsReload(string body,bool tun,AddressPolicy current,AddressPolicy observed,TunFamily family=TunFamily.Auto,bool realDns=false)
    {
        // Only called by the single-flight poll after debouncing. Do not
        // keep a subscription alive or reparse it on every link check.
        if(_source==null||!_source.TryGetTarget(out var prior)||!ReferenceEquals(body,prior))
        {
            _rules=AddressRules.Read(ShareLinks.Parse(body));
            _source=new(body);
        }
        var rules=_rules.Effective(tun&&realDns);
        return rules.Plan(current,tun,family)!=rules.Plan(observed,tun,family);
    }
    public bool Observe(long now,AddressPolicy current,AddressPolicy observed)
    {
        if(!observed.Known||observed==current){Reset(now);return false;}
        if(observed!=_pending){_pending=observed;_next=now+2500;return false;}
        Reset(now);
        return true;
    }
}

internal sealed partial class Client
{
    readonly LinkChanges _links=new();
    internal int LinkReloads {get;private set;}
    internal bool SkippedLinkReload {get;private set;}
    bool _recheckLink;

    async Task CheckLinks(IEngineSession session,int revision,Func<bool> stale)
    {
        if(!_links.Due(Environment.TickCount64))return;
        var observed=await Task.Run(AddressPolicy.Inspect,_close.Token);
        if(stale()||!_links.Observe(Environment.TickCount64,session.Catalog.Addresses,observed))return;
        if(Active is not {} active)return;
        var current=session.Catalog.Addresses;
        bool tun=Prefs.Transport==Transport.Tun;
        bool reload=await Task.Run(()=>_links.NeedsReload(active.Body,tun,current,observed,active.Family,Prefs.TunRealDns),_close.Token);
        if(stale())return;
        if(Testing&&reload)
        {
            _recheckLink=true;
            Log.Add("网络已变化，将在本次测速结束后重新检查地址策略。","warning");
            CancelTests(TestHandle,"网络路径已变化");
            return;
        }
        if(!reload){SkippedLinkReload=true;return;}
        int stop=Volatile.Read(ref _stopIntent);
        await Exclusive(async token=>
        {
            if(Runtime!=session||_revision!=unchecked(revision+1)||_stopping||Testing||Active is not {} profile||
                stop!=Volatile.Read(ref _stopIntent)||!session.Alive)return;
            if(Proxy.Active&&!Proxy.OwnsCurrent())return;
            try
            {
                LinkReloads++;
                await session.Reload(profile,Prefs,token);
                Catalog=session.Catalog;
                Log.Add("网络变化后已重新应用当前订阅的地址策略。");
                _links.Reset(Environment.TickCount64);
            }
            catch(Exception e) when(e is not OutOfMemoryException && !token.IsCancellationRequested)
            {
                if(tun&&profile.Family!=TunFamily.Auto&&!StopRequested)
                    await Rollback(profile,Prefs,Proxy.Previous);
                _links.BackOff(Environment.TickCount64);
                _checks.Suspect(Environment.TickCount64);
                Log.Add("网络协议调整失败，稍后重新检查。","warning");
            }
        });
    }

    readonly SessionChecks _checks=new();
    int _resumeGeneration;
    internal void Resumed()
    {
        if(_stopping)return;
        // A suspended laptop can invalidate a standalone offline sample too.
        CancelTests(TestHandle,"系统已唤醒，网络路径需重新确认");
        if(!Connected)return;
        Interlocked.Increment(ref _resumeGeneration);
        _links.Reset(Environment.TickCount64);
        _checks.Restart(Environment.TickCount64,true);
        _lastProxyCheck=default;
        _lastCatalog=default;
        History.Clear();
        Log.Add("系统已唤醒，将检查本机内核与网络接入。");
    }

    async Task<bool> CheckSession(IEngineSession session,int revision,Func<bool> stale)
    {
        if(!_checks.Due(Environment.TickCount64))return true;
        bool healthy=false;
        using var gate=CancellationTokenSource.CreateLinkedTokenSource(_close.Token);
        gate.CancelAfter(TimeSpan.FromSeconds(4));
        try{healthy=await session.Healthy(Prefs.Port,gate.Token);}
        catch(Exception error) when(error is OperationCanceledException or ObjectDisposedException or
            HttpRequestException or UserError or IOException or JsonException or System.ComponentModel.Win32Exception){}
        if(stale())return false;
        if(_checks.Observe(Environment.TickCount64,healthy))
        {
            await HandleExit(session,revision);
            return false;
        }
        if(!healthy)Log.Add($"本机内核或接入状态异常，稍后复查（{_checks.Misses}/3）。","warning");
        return healthy;
    }
}
