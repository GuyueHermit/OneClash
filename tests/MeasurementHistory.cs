using System.IO;
using System.Text;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task CheckMeasurementHistory(Vault root)
    {
        var vault=new Vault(Path.Combine(root.Root,"recent-tests"));
        using var server=new LocalServer();using var target=new LocalServer();
        var profile=Single($$"""
            proxies: [{name: retained-example, type: http, server: 127.0.0.1, port: {{server.Port}}}]
            rules: ['MATCH,retained-example']
            """) with{Url=target.Url+"/subscription?token=private-example",UpdateMinutes=0};
        const string name="retained-example";
        var plan=new BenchmarkPlan([name],target.Url+"/chunk/4096",target.Url+"/delay",5242880,5242880,3000);
        var prefs=new Preferences{Transport=Transport.Local,TestUrl=plan.Target,Port=WindowsIntegration.FreePort()};
        vault.Save(new ClientState{Settings=prefs}.Put(profile));
        await using(var owner=new Client(vault,new FakeInternet()))
        {
            await owner.Initialize();
            var benchmark=await owner.Benchmark(profile.Id,plan,null);
            var batch=await owner.TestNodes([name],Ct);
            Expect(batch.Responses==1&&benchmark.Used==4096&&owner.HistoryWarning==""&&owner.RecentDelays is {Responses:1},
                "M1 archive receives only settled independent reports");
        }
        var history=new MeasurementHistory(vault);
        string path=history.FileName;
        var raw=await File.ReadAllBytesAsync(path);
        var json=JsonSerializer.Serialize(Vault.ReadReport<MeasurementHistory.Book>(path,MeasurementHistory.Limit));
        Expect(!Encoding.UTF8.GetString(raw).Contains(name)&&!json.Contains(target.Url)&&!json.Contains("private-example")&&
            !json.Contains("127.0.0.1")&&!json.Contains("/chunk/"),"M1 DPAPI archive omits subscriptions and test URLs");
        bool wrongPurpose=false;
        try{Vault.Read<MeasurementHistory.Book>(path);}
        catch(System.Security.Cryptography.CryptographicException){wrongPurpose=true;}
        Expect(wrongPurpose,"M1 protected reports cannot be opened as settings or usage");
        int requests=target.SubscriptionRequests;
        await using(var restarted=new Client(vault,new FakeInternet()))
        {
            await restarted.Initialize();
            Expect(restarted.LastMeasurement is {Historical:true,Report.Used:4096} report&&
                report.Plan.Address.Length==0&&report.Plan.Target.Length==0&&!report.Current(restarted)&&!report.RetryNames().Any()&&
                report.Path.Contains(MihomoLock.Factory.Digest[..12])&&restarted.LastAttempt==null&&
                restarted.RecentDelays?.Items.Single() is {Status:SampleStatus.Response,Milliseconds:>0}&&
                restarted.Delay(name)==null&&restarted.PreviousDelay(name)==null&&restarted.Rate(name)==null&&
                target.SubscriptionRequests==requests,"M1 restart shows a read-only dated snapshot without live ranks or HTTP");
            var other=Single(profile.Body) with{Title="Unrelated"};
            await restarted.Import(other,true);
            Expect(restarted.LastMeasurement==null&&restarted.RecentDelays==null,"M1 equal names cannot transfer between subscriptions");
            await restarted.Use(profile.Id);
            Expect(restarted.LastMeasurement is {Historical:true}&&restarted.RecentDelays!=null,"M1 returning to the same subscription restores reports");
            await restarted.Edit(profile.Id,p=>p with{Url=target.Url+"/replacement"});
            Expect(restarted.LastMeasurement==null&&restarted.RecentDelays==null&&
                !Vault.ReadReport<MeasurementHistory.Book>(path,MeasurementHistory.Limit).Items.Any(),"M1 replaced subscription retires old evidence");
        }
        var state=vault.Load();
        var current=state.Active!;
        var elapsed=new DelayReport(DateTimeOffset.Now,"probe",3000,[new(name,SampleStatus.Response,21)]);
        history.Load();
        history.Update(()=>state,current,latency:elapsed);
        await using(var next=new Client(vault,new FakeInternet()))
        {
            await next.Initialize();
            Expect(next.RecentDelays?.Items.Single().Milliseconds==21,"M1 latency-only round trip");
            await next.ClearMeasurements(current);
            Expect(next.RecentDelays==null&&next.Active?.Id==current.Id&&
                !Vault.ReadReport<MeasurementHistory.Book>(path,MeasurementHistory.Limit).Items.Any(),"M1 clear history without deleting profile");
        }
        history.Load();
        var many=new ClientState();
        for(var i=0;i<=MeasurementHistory.MaxSources;i++)
        {
            var p=Single(profile.Body);
            many=many.Put(p);
            history.Update(()=>many,p,latency:elapsed);
        }
        var list=Vault.ReadReport<MeasurementHistory.Book>(path,MeasurementHistory.Limit).Items;
        Expect(list.Length==MeasurementHistory.MaxSources&&many.Profiles.Count(p=>history.For(p)!=null)==list.Length&&
            history.For(many.Profiles[0])==null&&history.For(many.Profiles[^1])!=null,"M1 keep only eight most recently measured sources");
        var corrupt=raw[..(raw.Length/2)];await File.WriteAllBytesAsync(path,corrupt);
        history.Update(()=>state,current,latency:elapsed);
        Expect(history.Warning.Length!=0&&(await File.ReadAllBytesAsync(path)).SequenceEqual(corrupt),
            "M1 a late writer preserves a changed archive");
        await using(var recovered=new Client(vault,new FakeInternet()))
        {
            await recovered.Initialize();
            Expect(recovered.LastMeasurement==null&&recovered.HistoryWarning.Length!=0&&recovered.Active?.Id==current.Id,
                "M1 an unreadable history does not block startup");
            var batch=await recovered.TestNodes([name],Ct);
            Expect(batch.Responses==1&&(await File.ReadAllBytesAsync(path)).SequenceEqual(corrupt),
                "M1 new measurements leave unreadable history untouched");
        }
    }
}
