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
        await CheckSourceChange(app,good,pid);
    }

    static async Task CheckSourceChange(Client app,Profile good,int pid)
    {
        using var feed=new LocalServer{Body=good.Body};
        var old=good with {Id=Guid.NewGuid().ToString("N"),Url=feed.Url+"/subscription/old",Previous=good.Body+"\n# older",
            ETag="\"old\"",LastModified=DateTimeOffset.UtcNow,Quota=new(2,3,100),Error="stale",ConsecutiveFailures=2};
        await app.Import(old,false);
        await Reject(()=>SubscriptionSource.Download(old with {Url=feed.Url+"/notmodified"},false,true,Ct),
            "an unsolicited 304 cannot confirm an unconditional request");
        await Reject(()=>SubscriptionSource.DownloadEdited(old,feed.Url+"/notmodified","",false,Ct),
            "replacement requires its own response body");
        feed.Body="proxies: []";
        var url=feed.Url+"/subscription/bare";
        var invalid=await SubscriptionSource.DownloadEdited(old,url,"",false,Ct);
        await Reject(()=>app.Import(invalid,false,Ct,old),"invalid replacement cannot remove the last working profile");
        Profile Saved()=>app.Vault.Load().Profiles.Single(p=>p.Id==old.Id);
        Expect(Saved().Previous==old.Previous&&Saved().Url==old.Url,"failed change retains original source and rollback");

        feed.Body=old.Body;
        var next=await SubscriptionSource.DownloadEdited(old,url,"",false,Ct);
        Expect(next.Body==old.Body&&next.Previous==""&&next.ETag==""&&next.LastModified==null&&next.Quota==new Quota()&&
            next.Error==""&&next.ConsecutiveFailures==0,"identical YAML at a new URL cannot inherit history, quota or validators");
        await app.Import(next,false,Ct,old);
        var saved=Saved();
        Expect(saved.Url==url&&saved.Previous==""&&!File.Exists(app.Vault.Data+".bak")&&
            saved.Stars.SequenceEqual(old.Stars)&&saved.Overrides.SequenceEqual(old.Overrides)&&
            saved.Selection.SequenceEqual(old.Selection)&&app.Runtime?.ProcessId==pid,
            "source replacement keeps personal choices but removes the old rollback and stale vault backup");
        await Reject(()=>app.Import(old with {Title="stale"},false,Ct,old),"stale metadata cannot rename another source");
        feed.Body=old.Body+"\n# second revision";
        await app.Refresh(old.Id,true);
        var changed=Saved();
        Expect(changed.Previous==next.Body&&changed.Body==feed.Body,"new updates remember only the current source");
        await Reject(()=>app.RestoreProfile(old),"a stale rollback confirmation cannot restore another revision");
        await app.RestoreProfile(changed);
        var restored=Saved();
        Expect(restored.Body==next.Body&&restored.Previous==changed.Body&&restored.Url==url&&
            restored.ETag==""&&restored.LastModified==null,"restore swaps revisions and clears validators");
        await app.Delete(old.Id);
    }
}
