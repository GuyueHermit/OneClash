namespace OneClash.Engine;

internal sealed partial class Client
{
    // Refresh timestamps may change without changing a single input
    // to the live core. Keep the worker, connections and health history intact.
    static bool SameFrozenInputs(Profile before,Profile after)
    {
        if(before with{ProxySnapshot=after.ProxySnapshot,RuleSnapshot=after.RuleSnapshot}!=after)return false;
        if(before.ProxySnapshot!=after.ProxySnapshot)
        {
            if(before.ProxySnapshot is not {} a||after.ProxySnapshot is not {} b||a.Revision!=b.Revision||
                a.Pins!=b.Pins||a.Feeds.Count!=b.Feeds.Count||a.Feeds.Any(f=>f.Value.Text!=b.Feeds.GetValueOrDefault(f.Key)?.Text))
                return false;
        }
        if(before.RuleSnapshot!=after.RuleSnapshot)
        {
            if(before.RuleSnapshot is not {} a||after.RuleSnapshot is not {} b||a.Revision!=b.Revision||
                a.Values.Count!=b.Values.Count||(a.Files?.Count??0)!=(b.Files?.Count??0)||
                a.Values.Any(f=>!b.Values.TryGetValue(f.Key,out var rows)||!f.Value.SequenceEqual(rows))||
                a.Files?.Any(f=>b.Files?.GetValueOrDefault(f.Key) is not {} file||f.Value.Behavior!=file.Behavior||
                    !f.Value.Bytes.AsSpan().SequenceEqual(file.Bytes))==true)return false;
        }
        return true;
    }

    // Caller owns Exclusive. Downloads complete before this transaction. The
    // current worker continues to serve while a replacement is being checked.
    internal async Task CommitFrozen(Profile before,Profile next,IEngineSession? live,EnginePackage package,CancellationToken ct)
    {
        if(Active!=before||Runtime!=live||EngineFor(before)!=package)
            throw new OperationCanceledException();
        Catalog catalog;
        bool switched=false;
        try
        {
            if(live!=null)
            {
                if(before!=next&&!SameFrozenInputs(before,next))
                {
                    await live.Reload(next,Prefs,ct);
                    switched=true;
                }
                catalog=live.Catalog;
            }
            else
            {
                await using var preview=await EngineWorker.Prepare(new(Vault),package,next,Prefs,ct);
                await preview.Start(ct);
                catalog=preview.Plan.Catalog;
            }
            ct.ThrowIfCancellationRequested();
            var bound=catalog.BindSources(next);
            if(before!=bound)await Save(State.Put(bound));
        }
        catch
        {
            if(switched&&live!=null)
            {
                if(StopRequested)await StopInternal();
                else try
                {
                    using var undo=new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    await live.Reload(before,Prefs,undo.Token);
                    Catalog=live.Catalog;
                }
                catch{await StopInternal();}
            }
            throw;
        }
        Catalog=catalog;
        Counts[next.Id]=catalog.Count;
        CheckMissingChoice();
        _probeUsed=DateTimeOffset.Now;
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<(string Id,string Name,bool Rule),DateTimeOffset> _retryFeeds=new();
    void ScheduleFrozenRefresh(DateTimeOffset now)
    {
        if(_stopping||Testing||Changing||ProviderLoading||Runtime is not {Alive:true,Probe:false} live||Active is not {} profile)return;
        // Avoid retrying one broken feed on every UI tick or starving the
        // other sources. Only an existing, explicitly captured feed is due.
        IEnumerable<(string Name,bool Rule,string? Request)> Pending()
        {
            if(live.Catalog.Frozen&&profile.ProxySnapshot is {} source)
                foreach(var (name,feed) in source.Feeds.OrderBy(p=>p.Value.At))
                    if(feed.Interval>0&&(now-feed.At).TotalSeconds>=feed.Interval)yield return (name,false,feed.RequestKey);
            if(profile.RuleSnapshot!=null)
                foreach(string rule in EngineRules.Due(profile,now))
                    yield return (rule,true,profile.RuleSnapshot.Stamps![rule].RequestKey);
        }
        var due=Pending().Where(f=>now>=_retryFeeds.GetValueOrDefault((profile.Id,f.Name,f.Rule))).ToArray();
        if(due.Length==0)return;
        var (name,rule,request)=due[0];
        // Share a transfer only among due declarations. A later timer or a
        // manual single-source refresh must not advance its neighbours' clocks.
        var batch=due.Where(f=>f.Rule==rule&&(f.Name==name||request!=null&&f.Request==request))
            .Select(f=>f.Name).ToHashSet(StringComparer.Ordinal);
        if(_retryFeeds.Count>=512)_retryFeeds.Clear();
        foreach(var item in batch)_retryFeeds[(profile.Id,item,rule)]=now.AddMinutes(1);
        _=AutomaticRefresh();
        async Task AutomaticRefresh()
        {
            try
            {
                await ReadDirectory(name,rule,profile.Id,_close.Token,batch);
                foreach(var item in batch)_retryFeeds.TryRemove((profile.Id,item,rule),out _);
            }
            catch(OperationCanceledException){}
            catch(Exception ex)when(ex is not OutOfMemoryException)
            {
                if(!_stopping&&Active?.Id==profile.Id)
                    Log.Add("集合自动更新未完成，已保留上次验证的快照。","warning");
            }
        }
    }
}
