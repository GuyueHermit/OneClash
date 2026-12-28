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

internal sealed partial class Client
{
    readonly SessionChecks _checks=new();
    int _resumeGeneration;
    internal void Resumed()
    {
        if(_stopping||!Connected)return;
        Interlocked.Increment(ref _resumeGeneration);
        _checks.Restart(Environment.TickCount64,true);
        _lastProxyCheck=default;
        _lastCatalog=default;
        History.Clear();
        Log.Add("系统已唤醒，将检查本机内核与网络接入。");
    }

    async Task<bool> CheckSession(IEngineSession session,int revision,Func<bool> stale)
    {
        if(Testing||!_checks.Due(Environment.TickCount64))return true;
        bool healthy=false;
        using var gate=CancellationTokenSource.CreateLinkedTokenSource(_close.Token);
        gate.CancelAfter(TimeSpan.FromSeconds(4));
        try{healthy=await session.Healthy(Prefs.Port,gate.Token);}
        catch(Exception error) when(error is OperationCanceledException or ObjectDisposedException or
            HttpRequestException or UserError or IOException or JsonException or System.ComponentModel.Win32Exception){}
        if(stale()||Testing)return false;
        if(_checks.Observe(Environment.TickCount64,healthy))
        {
            await HandleExit(session,revision);
            return false;
        }
        if(!healthy)Log.Add($"本机内核或接入状态异常，稍后复查（{_checks.Misses}/3）。","warning");
        return healthy;
    }
}
