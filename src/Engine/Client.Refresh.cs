using System.Collections.Concurrent;

namespace OneClash.Engine;

internal enum RefreshOutcome { Updated, Unchanged, Skipped, Failed }
internal sealed record RefreshSummary(int Updated,int Unchanged,int Skipped,int Failed)
{
    public int Total=>Updated+Unchanged+Skipped+Failed;
    public string Describe()
    {
        List<string> parts=[];
        if(Updated>0)parts.Add($"已更新 {Updated} 份");
        if(Unchanged>0)parts.Add($"无变化 {Unchanged} 份");
        if(Skipped>0)parts.Add($"已跳过 {Skipped} 份");
        if(Failed>0)parts.Add($"失败 {Failed} 份，已保留原配置");
        return string.Join(" · ",parts);
    }
}

internal sealed partial class Client
{
    readonly record struct RefreshResult(RefreshOutcome Outcome,string Error="");
    readonly ConcurrentDictionary<string,TaskCompletionSource<RefreshResult>> _refreshing=new();
    readonly SemaphoreSlim _downloads=new(3,3);
    // A write failure can prevent even the failure timestamp being persisted.
    // Avoid fetching the same body on every 25 s maintenance tick in that case.
    readonly ConcurrentDictionary<string,long> _storageRetry=new();
    bool RetryAllowed(string id)=>!_storageRetry.TryGetValue(id,out var until)||Environment.TickCount64>=until;
    public bool Refreshing(string id)=>_refreshing.ContainsKey(id);

    // The timer, tray and profile page can ask for the same update. Share one
    // download and one commit. Cancelling a waiter must not cancel its owner.
    public async Task<RefreshOutcome> Refresh(string id,bool manual,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(!manual && !RetryAllowed(id))return RefreshOutcome.Skipped;
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct,_close.Token);
        var source=new TaskCompletionSource<RefreshResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var flight=_refreshing.GetOrAdd(id,source);
        if(source==flight)
        {
            try
            {
                Changed?.Invoke();
                await _downloads.WaitAsync(linked.Token);
                try
                {
                    var completed=await RefreshOne(id,manual,linked.Token);
                    if(completed.Outcome!=RefreshOutcome.Skipped)_storageRetry.TryRemove(id,out _);
                    source.TrySetResult(completed);
                }
                finally { _downloads.Release(); }
            }
            catch(OperationCanceledException) when(linked.IsCancellationRequested)
            {
                source.TrySetResult(new(RefreshOutcome.Skipped));
                throw;
            }
            catch(Exception e)
            {
                if(!_stopping&&State.Profiles.Any(p=>p.Id==id))_storageRetry[id]=Environment.TickCount64+300_000;
                var msg=Journal.Friendly(e);
                Log.Add("订阅更新失败 · "+msg,"warning");
                source.TrySetResult(new(RefreshOutcome.Failed,msg));
            }
            finally { _refreshing.TryRemove(id,out _);if(!_stopping)Changed?.Invoke(); }
        }
        var result=await flight.Task.WaitAsync(linked.Token);
        if(manual&&result.Outcome==RefreshOutcome.Failed)throw new UserError(result.Error+" 已保留上次可用配置。");
        return result.Outcome;
    }

    async Task<RefreshResult> RefreshOne(string id,bool manual,CancellationToken ct)
    {
        var initial=State.Profiles.FirstOrDefault(x=>x.Id==id);
        if(initial is not {Remote:true}||!manual&&(!(initial.NextUpdate<=DateTimeOffset.Now)||
            Engines.Choice(initial,Prefs).RequiresConfirmation))
            return new(RefreshOutcome.Skipped);
        // Changes to the title, rules and node choice are safe to merge. An
        // edited source or newer body always wins, including on failed fetches.
        Profile? Current()=>State.Profiles.FirstOrDefault(p=>p.Id==id&&p.Url==initial.Url&&
            p.UserAgent==initial.UserAgent&&p.Body==initial.Body&&p.Updated==initial.Updated&&(manual||p.UpdateMinutes>0));
        var result=new RefreshResult(RefreshOutcome.Skipped);
        try
        {
            var latest=await SubscriptionSource.Download(initial,Prefs.UpdateViaProxy,manual,ct);
            // Keep one downloaded candidate in this flight. Never hold the
            // client gate waiting for a test, and revalidate on each wakeup.
            while(true)
            {
                Task? wait=null;
                await Exclusive(async token=>
                {
                    if(Current() is not { } current)return;
                    if(!manual&&Active?.Id==id&&latest.Body!=current.Body&&PendingTest is {} pending)
                    {
                        wait=pending;
                        return;
                    }
                    var merged=latest with {Family=current.Family,Overrides=current.Overrides,Selection=current.Selection,
                        ProxySnapshot=current.ProxySnapshot,Stars=current.Stars,Title=current.Title,UpdateMinutes=current.UpdateMinutes};
                    await CommitProfile(merged,false,token);
                    result=new(latest.Body==current.Body?RefreshOutcome.Unchanged:RefreshOutcome.Updated);
                    Log.Add(result.Outcome==RefreshOutcome.Unchanged?"已检查订阅，内容无变化。":manual?"订阅更新完成。":"订阅已自动更新。");
                },ct);
                if(wait==null)break;
                await wait.WaitAsync(ct);
            }
        }
        catch(Exception e) when(!ct.IsCancellationRequested)
        {
            string msg=Journal.Friendly(e);
            await Exclusive(async _=>
            {
                if(Current() is not { } current)return;
                await Save(State.Put(current with {Error=msg,LastAttempt=DateTimeOffset.Now,
                    ConsecutiveFailures=Math.Clamp(current.ConsecutiveFailures,0,4)+1}));
                result=new(RefreshOutcome.Failed,msg);
                Log.Add("订阅更新失败 · "+msg,"warning");
                if(!manual&&current.Error.Length==0)Alert?.Invoke("订阅自动更新失败，已保留原配置。",true);
            },ct);
        }
        return result;
    }

    public async Task<RefreshSummary> RefreshMany(IEnumerable<string> ids,bool manual,Action<int>? progress,CancellationToken ct)
    {
        int finished=0;
        async Task<RefreshOutcome> One(string id)
        {
            try { return await Refresh(id,manual,ct); }
            catch(UserError) { return RefreshOutcome.Failed; }
            finally { progress?.Invoke(Interlocked.Increment(ref finished)); }
        }
        var results=await Task.WhenAll(ids.Distinct().Select(One));
        int Count(RefreshOutcome outcome)=>results.Count(x=>x==outcome);
        return new(Count(RefreshOutcome.Updated),Count(RefreshOutcome.Unchanged),Count(RefreshOutcome.Skipped),Count(RefreshOutcome.Failed));
    }
}
