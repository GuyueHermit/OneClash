using System.Diagnostics;
using OneClash.Engine;
using static OneClash.Tests.MihomoEvidence;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task ReplaySwitch(MihomoRun run,ProfileLab lab,EngineStore store,Vault vault,Profile source,Preferences prefs,
        EnginePackage[] kits,string name,Requests baseline,CancellationToken ct)
    {
        var clock=Stopwatch.StartNew();
        string key="switch/"+name,manual=ProfileOracle.Label("anytls");
        var packets=new List<Event>();
        var flags=new Dictionary<string,bool>();
        string reason="core-restart";
        long minimum=0;
        void Assert(string field,bool value)=>flags[field]=flags.GetValueOrDefault(field,true)&&value;
        async Task Check(Client client,int index)
        {
            string role=index==0?"A":"B";
            var current=(CoreSession)client.Runtime!;
            var p=client.Active!;
            Assert("same-profile",source.Id==p.Id&&source.Url==p.Url&&p.Body==source.Body&&source.Title==p.Title);
            Assert("same-snapshot",BoundProfile(p,name)==run.Plan.Fixtures[name]&&current.Package==kits[index]);
            Assert("headers",source.UserAgent!=""&&source.ETag!=""&&source.LastModified!=null&&
                p.UserAgent==source.UserAgent&&p.ETag==source.ETag&&p.LastModified==source.LastModified);
            Assert("preferences",client.Prefs.Mode==prefs.Mode&&client.Prefs.Port==prefs.Port&&
                client.Prefs.TestUrl==prefs.TestUrl&&p.Stars.SequenceEqual(source.Stars));
            Assert("groups",client.Catalog.Nodes["OneVPN"].Now==manual&&
                client.Catalog.Nodes.ContainsKey("稳定优先")&&client.Catalog.Nodes.ContainsKey("自动优选"));
            Assert("pins",source.Selection.All(row=>p.Selection.GetValueOrDefault(row.Key)==row.Value));
            Assert("rules",p.Overrides.SequenceEqual(source.Overrides)&&(await current.Get("rules",ct)).Get("rules").Items()
                .Any(r=>r.Str("payload")=="user-rule.invalid"&&r.Str("proxy")=="REJECT"));
            Assert("schedule",source.UpdateMinutes==p.UpdateMinutes&&source.Updated==p.Updated&&p.NextUpdate==source.NextUpdate);
            var unit=new ProfileUnit(run,lab,store,client,prefs,kits[index],name,role,baseline,ct){Initial=[],BeforeDns=[]};
            var packet=await unit.Packet("proxy","allowed.ads.invalid",rule:"allowed.ads.invalid");
            packets.Add(packet);
            Assert("pins",packet.Owner);
            await client.Poll(false);
            await client.Usage.Flush(true);
            long down=client.Usage.Read(DateTimeOffset.Now,true).Total.Down;
            Assert("history",down>=minimum+4096);
            minimum=down;
        }
        try
        {
            await using(var first=new Client(vault,new FakeInternet()))
            {
                await first.Initialize();
                await first.UseEngine(kits[0],false,ct);
                await first.Connect(ct);
                await Check(first,0);
                var report=await first.Benchmark(source.Id,new([manual],lab.Direct.Url+"/paced-payload",prefs.TestUrl,262144,262144,5000),null,ct);
                Assert("history",report.Used==262144&&first.LastMeasurement is {Historical:false});
                await first.UseEngine(kits[1],true,ct);
                Assert("history",first.LastMeasurement is {Historical:true} saved&&saved.Report.Used==report.Used);
                await Check(first,1);
                await first.Disconnect();
            }
            await using(var reopened=new Client(vault,new FakeInternet()))
            {
                await reopened.Initialize();
                await reopened.Connect(ct);
                await Check(reopened,1);
                Assert("restart",packets[2].Pid!=packets[1].Pid&&reopened.Engines.Default.Artifact==kits[1]);
                var choice=reopened.Engines.Default;
                Assert("rollback",choice.CanRollback&&choice.Previous==kits[0]);
                if(choice.CanRollback)await reopened.UseEngine(choice.Previous,true,ct);
                await Check(reopened,0);
                await reopened.Disconnect();
            }
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            Console.WriteLine(key+" "+ProfileProblem(ex));reason=ex.GetType().Name;
        }
        bool ok=packets.Count==4&&flags.Values.All(x=>x)&&reason=="core-restart";
        run.Add(key,clock.ElapsedMilliseconds,ok?"passed":"failed","observed",reason,lab.Delta(baseline),flags,[..packets]);
        Console.WriteLine($"{key} packets={packets.Count} "+string.Join(' ',flags.Where(p=>!p.Value).Select(p=>p.Key)));
    }
}
