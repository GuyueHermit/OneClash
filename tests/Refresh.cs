using System.IO;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task CheckRefresh(Client app,LocalServer server,Profile good,int pid)
    {
        var failed=app.Active!;
        Expect(failed.ConsecutiveFailures==2 && failed.NextUpdate==failed.LastAttempt!.Value.AddMinutes(10),
            "two failed updates retry after ten minutes");
        Expect(Enumerable.Range(1,7).Select(Profile.RetryMinutes).SequenceEqual([5,10,20,40,60,60,60])&&
            (failed with {ConsecutiveFailures=9,UpdateMinutes=15}).NextUpdate==failed.LastAttempt!.Value.AddMinutes(15)&&
            (failed with {UpdateMinutes=0}).NextUpdate==null,"retry backoff is bounded and respects manual-only subscriptions");
        var unchanged=await SubscriptionSource.Download(failed with{Url=server.Url+"/notmodified"},false,false,Ct);
        Expect(unchanged.Error==""&&unchanged.ConsecutiveFailures==0&&unchanged.Body==good.Body&&unchanged.Updated>failed.Updated,
            "304 clears error/backoff without touching nodes");
        await Reject(()=>SubscriptionSource.Download(failed with{Url=server.Url+"/subscription/partial"},false,true,Ct),
            "a valid-looking partial subscription cannot replace the full profile");

        using var slow=new LocalServer{Body=good.Body};
        await app.Edit(good.Id,p=>p with {Url=slow.Url+"/subscription/hold"});
        var owner=app.Refresh(good.Id,true);
        await slow.Arrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var waiter=app.Refresh(good.Id,true);
        using(var cancellation=new CancellationTokenSource())
        {
            var extra=app.Refresh(good.Id,true,cancellation.Token);
            cancellation.Cancel();
            try { await extra;throw new Exception("waiter should have been cancelled"); }catch(OperationCanceledException){}
        }
        Expect(!waiter.IsCompleted&&app.Refreshing(good.Id),"duplicate callers wait for a real subscription result");
        await app.Edit(good.Id,p=>p with{Title="并发改名"});
        slow.Hold.SetResult(true);
        var both=await Task.WhenAll(owner,waiter);
        Expect(both.All(x=>x==RefreshOutcome.Unchanged)&&slow.SubscriptionRequests==1&&!app.Refreshing(good.Id)&&
            app.Active!.ConsecutiveFailures==0&&app.Active.Error==""&&app.Active.Title=="并发改名"&&app.Runtime?.ProcessId==pid,
            "one request, unchanged result, metadata preserved, active process stable");

        foreach(bool fail in new[]{true,false})
        {
            using var fake=new LocalServer{Body=good.Body+"\n# stale",Unavailable=fail};
            await app.Edit(good.Id,p=>p with {Url=fake.Url+"/subscription/hold"});
            var update=app.Refresh(good.Id,true);
            await fake.Arrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await app.Edit(good.Id,p=>p with{UserAgent="clash.test/"+fail});
            fake.Hold.SetResult(true);
            Expect(await update==RefreshOutcome.Skipped&&app.Active!.Error==""&&app.Active.Body==good.Body,
                fail?"a stale failure cannot poison the edited source":"old results do not replace an edited source");
        }
        using var paused=new LocalServer{Body=good.Body};
        await app.Edit(good.Id,p=>p with{Url=paused.Url+"/subscription/hold"});
        using(var cancellation=new CancellationTokenSource())
        {
            var update=app.Refresh(good.Id,true,cancellation.Token);
            await paused.Arrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            try { await update;throw new Exception("update should have been cancelled"); }catch(OperationCanceledException){}
        }
        Expect(app.Active!.Error==""&&!app.Refreshing(good.Id),"user cancellation is not counted as a failed refresh");
        server.Body=good.Body;
        await app.Edit(good.Id,p=>p with {Url=good.Url,UserAgent=good.UserAgent});
        using var broken=new LocalServer{Unavailable=true};
        var second=Single(good.Body) with{Url=broken.Url+"/subscription"};
        await app.Import(second,false);
        int done=0;
        var summary=await app.RefreshMany([good.Id,second.Id,"removed",good.Id],true,n=>Interlocked.Increment(ref done),Ct);
        Expect(summary==new RefreshSummary(0,1,1,1)&&done==3&&app.Runtime?.ProcessId==pid,
            "batch deduplicates and counts failures, skipped profiles and unchanged bodies separately");
        await app.Delete(second.Id);

        using var storage=new LocalServer{Body=good.Body};
        await app.Edit(good.Id,p=>p with{Url=storage.Url+"/subscription",Updated=DateTimeOffset.Now.AddDays(-2),UpdateMinutes=15});
        using(File.Open(app.Vault.Data,FileMode.Open,FileAccess.Read,FileShare.None))
        {
            await app.Maintenance();
            await app.Maintenance();
            Expect(storage.SubscriptionRequests==1 && app.Active!.Body==good.Body && app.Runtime?.ProcessId==pid,
                "locked storage prevents a refresh loop without tearing down the active profile");
        }
        Expect(await app.Refresh(good.Id,true)==RefreshOutcome.Unchanged && storage.SubscriptionRequests==2 &&
            app.Active!.NextUpdate>DateTimeOffset.Now,"manual refresh bypasses a storage retry delay after the lock is released");
        await app.Edit(good.Id,p=>p with{Url=good.Url});
    }
}
