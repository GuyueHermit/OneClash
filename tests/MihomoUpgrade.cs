using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using OneClash.Engine;
using static OneClash.Tests.MihomoEvidence;

namespace OneClash.Tests;

internal static partial class Program
{
    // One subscription acquisition for a case family. Freeze before the
    // first assertion. No simulated operating system changes enter a verdict.
    sealed partial class RouteLab(Vault vault,EnginePackage[] kits,CancellationToken ct):IDisposable
    {
        internal readonly LocalServer Left=new(),Right=new(),Target=new(),Feed=new();
        internal readonly EngineStore Store=new(vault);
        internal Preferences Settings=null!;
        internal MihomoRun Run=null!;
        internal readonly List<(int pid,int api)> Processes=[];
        int expectedWarmups=1;
        internal Profile Frozen=null!;
        internal string subscriptionId=>Frozen.Id;
        internal async Task Warm(string scope,string cache,string output)
        {
            Feed.Body=RouteFeed(Left,Right,"AB");
            Settings=OfficialPreferences(Target);
            foreach(var pkg in kits)
                if(await Replay(Store,pkg.Release,Path.Combine(cache,"mihomo-"+pkg.Release.Tag,pkg.Release.Asset),ct)!=pkg)
                    throw new InvalidDataException("Replay mismatch");
            var profile=OfficialRemote(Feed) with{Stars=[Node.SourceKey("Lab","B")]};
            OfficialSeed(vault,Settings,profile,kits[0]);
            await using(var client=new Client(vault,new FakeInternet()))
            {
                await client.Initialize();
                await client.CacheRules(client.Active!,ct);
                Frozen=client.Active!;
            }
            Feed.Unavailable=true;
            var fixture=RouteInput(Frozen,Feed);
            var inputs=new Dictionary<string,Fixture>{{"route",fixture}};
            if(scope=="selection")PrepareSelection(inputs);
            Run=new MihomoRun(output,new(Current(scope),Images(kits),inputs));
        }
        internal async Task Case(string key,Func<Dictionary<string,bool>,List<Event>,Task> test)
        {
            string reason="verified";
            var watch=Stopwatch.StartNew();
            var checks=new Dictionary<string,bool>();
            var events=new List<Event>();
            try{await test(checks,events);}
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                reason=error.GetType().Name;
                Console.WriteLine($"{key} "+ProfileProblem(error));
            }
            bool ok=reason=="verified"&&events.All(point=>point.Owner)&&checks.Values.All(flag=>flag);
            Run.Add(key,watch.ElapsedMilliseconds,ok?"passed":"failed","observed",ok?reason:reason=="verified"?"assertion":reason,
                AfterWarmup(Feed),checks,[..events]);
            Console.WriteLine($"{key} ok={ok} events={events.Count} "+string.Join(' ',checks.Where(p=>!p.Value).Select(p=>p.Key)));
        }
        internal async Task<Event> Packet(Client client,int index,bool direct=false)
        {
            var current=(CoreSession)client.Runtime!;
            int pid=current.ProcessId;
            Processes.Add((pid,current.ControllerPort));
            string number=Ticket();
            bool response=await RouteRequest(Settings.Port,Target,number,"/chunk/4096");
            bool delivered=(direct?Target:Right).Seen.TryDequeue(out var item)&&item==number+"/chunk/4096";
            int wrong=Left.Seen.Count+Right.Seen.Count,unexpected=Target.Seen.Count;
            bool owner=current.Alive&&current==client.Runtime&&pid==current.ProcessId&&current.Package==kits[index]&&
                RouteInput(client.Active!,Feed)==Run.Plan.Fixtures["route"]&&WindowsIntegration.OwnsMixedPort(Settings.Port,pid);
            return new(index==0?"A":"B",current.Package.Digest.ToLowerInvariant(),pid,current.ConfigDigest,
                number,direct?"direct":"proxy",delivered&&response?number:"",wrong,unexpected,owner&&delivered&&response&&wrong==0&&unexpected==0);
        }
        internal async Task<bool> Clean()
        {
            if(AfterWarmup(Feed,expectedWarmups)!=Requests.None||!Left.Seen.IsEmpty||!Right.Seen.IsEmpty||!Target.Seen.IsEmpty||
                !WindowsIntegration.PortAvailable(Settings.Port))return false;
            foreach(var (pid,api) in Processes.Distinct())
                if(!await Released(Store,pid,Settings.Port,api))return false;
            return !Directory.EnumerateDirectories(Store.Root,"session-*").Any();
        }
        internal async Task Upgrade()
        {
            await Case("upgrade/ordinary",async (flags,events)=>{
                string sample=Node.SourceKey("Lab","A");
                long beforeRestart=0;
                DateTimeOffset started=default;
                int requests=0;
                bool Retained(Client c)=>c.LastMeasurement is {Historical:true,Report.Used:524288} report&&
                    report.Started==started&&report.Path.Contains(kits[0].Digest[..12])&&!report.RetryNames().Any()&&
                    c.RecentDelays is {Responses:1} delays&&delays.Items.Single().Name==sample&&
                    delays.Path.Contains(kits[0].Digest[..12])&&c.Rate(sample)==null&&c.Delay(sample)==null&&
                    Left.PayloadRequests+Left.HeadRequests==requests&&c.HistoryWarning.Length==0;
                await using(var first=new Client(vault,new FakeInternet()))
                {
                    await first.Initialize();
                    await first.Connect(ct);
                    events.Add(await Packet(first,0));
                    await first.TestNodes([sample],ct);
                    await first.Benchmark(subscriptionId,new BenchmarkPlan([sample],Target.Url+"/paced-payload",
                        Settings.TestUrl,524288,524288,5000),null,ct);
                    started=first.LastMeasurement?.Started??default;
                    requests=Left.HeadRequests+Left.PayloadRequests;
                    using var locked=await Store.Lock(kits[1],ct);
                    flags["factory"]=new CorePackage(vault).Factory==kits[1];
                    flags["trust"]=FileHash(locked.Exe)==Run.Plan.Images["B"].Binary&&first.EngineFor(first.Active)==kits[0];
                    var preview=await first.ReviewEngine(kits[1],false,false,null,ct);
                    if(!preview.Ready||preview.Active?.Status!=EngineStatus.Checked||!preview.CanSwitchNow||
                        preview.Directory?.Nodes["Main"].Now!=Node.SourceKey("Lab","B"))throw new InvalidDataException("Review");
                    await first.UseEngine(kits[1],false,ct,review:preview);
                    flags["staged"]=first.Engines.Default.Pending&&first.Runtime!.ProcessId==events[0].Pid&&
                        first.EngineFor(first.Active)==kits[0]&&first.State.LastEngine?.Digest==kits[0].Digest&&(await Packet(first,0)).Owner;
                    await first.UseEngine(kits[1],true,ct);
                    events.Add(await Packet(first,1));
                    flags["first-request"]=events[1].Owner&&events[0].Owner&&events[0].Pid!=events[1].Pid;
                    flags["history-B"]=Retained(first);
                    await first.Poll(true);await first.Disconnect();
                    beforeRestart=first.Usage.Read(DateTimeOffset.Now,false).Total.Down;
                }
                await using(var second=new Client(vault,new FakeInternet()))
                {
                    await second.Initialize();
                    flags["history-restart"]=Retained(second)&&second.LastAttempt==null&&
                        second.State.LastEngine==EngineVisit.Seen(Settings.Transport,false,kits[1]);
                    flags["usage-restart"]=beforeRestart>=3*4096&&second.Usage.Read(DateTimeOffset.Now,false).Total.Down==beforeRestart;
                    await second.Connect(ct);
                    events.Add(await Packet(second,1));
                    var setting=second.Engines.Default;
                    flags["restart"]=setting.Artifact==kits[1]&&!setting.Pending&&events[2].Pid!=events[1].Pid&&
                        second.State.LastEngine?.Digest==kits[1].Digest;
                    flags["rollback"]=setting.CanRollback&&setting.Previous==kits[0];
                    if(flags["rollback"])await second.UseEngine(setting.Previous,true,ct);
                    events.Add(await Packet(second,0));
                    await second.Poll(true);
                    flags["history-A"]=Retained(second);
                    flags["usage-A"]=second.Usage.Read(DateTimeOffset.Now,false).Total.Down>=beforeRestart+2*4096;
                    await second.Disconnect();
                }
                flags["no-rebuild"]=FileHash(typeof(Client).Assembly.Location)==Run.Plan.Build.Host&&
                    FileHash(typeof(Program).Assembly.Location)==Run.Plan.Build.Driver;
            });
            await Case("upgrade/recovery",async (flags,events)=>{
                await using var client=new Client(vault,new FakeInternet());
                await client.Initialize();await client.UseEngine(kits[0],false,ct);await client.Connect(ct);
                var original=(CoreSession)client.Runtime!;
                int pid=original.ProcessId;
                events.Add(await Packet(client,0));
                bool occupied=false,crashed=false;
                original.BeforeStart=port=>{
                    var holder=new TcpListener(IPAddress.Loopback,port){ExclusiveAddressUse=true};
                    holder.Start();occupied=true;return holder;
                };
                try{await client.UseEngine(kits[1],true,ct);flags["port-conflict"]=false;}
                catch(UserError){flags["port-conflict"]=occupied&&client.Engines.Default.Artifact==kits[0];}
                finally{original.BeforeStart=null;}
                events.Add(await Packet(client,0));
                original.BeforeCommit=async candidate=>{
                    using var child=Process.GetProcessById(candidate.Pid);
                    var image=child.MainModule?.FileName;
                    if(candidate.Pid==pid||!candidate.Owns()||image==null||
                        !Path.GetFullPath(image).StartsWith(Path.GetFullPath(Store.Root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||
                        FileHash(image)!=Run.Plan.Images["B"].Binary)throw new InvalidDataException("Unexpected test child");
                    Processes.Add((candidate.Pid,candidate.Plan.Api));
                    child.Kill();
                    await child.WaitForExitAsync(ct);
                    crashed=true;
                };
                try{await client.UseEngine(kits[1],true,ct);flags["candidate-crash"]=false;}
                catch(UserError){flags["candidate-crash"]=crashed&&client.Engines.Default.Artifact==kits[0];}
                finally{original.BeforeCommit=null;}
                events.Add(await Packet(client,0));
                flags["previous-live"]=original.Alive&&client.Runtime==original&&events.All(e=>e.Pid==pid);
                flags["ownership"]=events.All(e=>e.Owner);
                await client.Disconnect();
            });
        }
        public void Dispose(){Feed.Dispose();Target.Dispose();Right.Dispose();Left.Dispose();}
    }
    static async Task<int> RecordRouteFamily(Vault vault,string scope,string cache,string output)
    {
        var kits=OrderedKits();
        if(kits.Length!=2||kits.Any(k=>!File.Exists(Path.Combine(cache,"mihomo-"+k.Release.Tag,k.Release.Asset))))return 2;
        using var budget=new CancellationTokenSource(TimeSpan.FromMinutes(35));
        using var lab=new RouteLab(vault,kits,budget.Token);
        try
        {
            await lab.Warm(scope,cache,output);
            switch(scope)
            {
                case "probes":await lab.Measurements();break;
                case "upgrade":await lab.Upgrade();break;
                default:return lab.Run.Complete(null,false);
            }
            return lab.Run.Complete(await lab.Clean());
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            Console.WriteLine($"Failure {scope} "+ProfileProblem(ex));
            return lab.Run?.Complete(false,false)??1;
        }
    }
}
