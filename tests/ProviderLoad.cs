using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using static OneClash.Tests.MihomoEvidence;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using OneClash.Engine;
using OneClash.UI;

namespace OneClash.Tests;

internal static partial class MihomoEvidence
{
    internal sealed record LoadScreen(long PreflightMs,long FirstPageMs,long FilterMs,int Displayed);
    internal sealed record LoadPhase(string Action,long ReadyMs,long HostCpuMs,long WorkerCpuMs,long HostPeak,long WorkerPeak,
        int HostHandles,int WorkerHandles,long SealedBytes,long RuntimeBytes,int Pid,int Api,int Entry,bool Crash);
    internal sealed record LoadSample(int Nodes,int Sources,long RawBytes,long FetchMs,int InitialRequests,int FaultRequests,
        long CancelMs,LoadPhase[] Phases,LoadScreen Screen,long TotalCpuMs,long RemainingBytes,int SessionResidue);
    internal static bool ConfirmLoad(LoadSample sample,Event[] packets)
    {
        if(sample is not {Nodes:21000,Sources:2,RawBytes:>0,FetchMs:>=0,InitialRequests:2,FaultRequests:2,
            CancelMs:>=0,TotalCpuMs:>0,RemainingBytes:>0,SessionResidue:0,Phases.Length:3,
            Screen:{Displayed:>0 and <=36,PreflightMs:>0,FirstPageMs:>0,FilterMs:>=0}}||packets.Length!=3)return false;
        if(packets.Any(e=>e==null)||packets.Select(e=>(e.Pid,e.Runtime)).Distinct().Count()!=3)return false;
        string[] actions=["last","restart","first"];
        for(int i=0;i<actions.Length;i++)
        {
            var step=sample.Phases[i];
            if(step is not {ReadyMs:>0,HostCpuMs:>=0,WorkerCpuMs:>=0,HostPeak:>0,WorkerPeak:>0,HostHandles:>0,
                WorkerHandles:>0,SealedBytes:>0,RuntimeBytes:>0,Api:>=1024 and <=65535,Entry:>=1024 and <=65535}||
                step.Entry==step.Api||step.Pid!=packets[i]?.Pid||step.Action!=actions[i]||step.Crash!=(i==0))return false;
        }
        return true;
    }
}

internal static partial class Program
{
    static int CheckProviderLoad(Vault root,string cache,string output)
    {
        var kits=OrderedKits();
        if(kits.Length!=2||!Directory.Exists(cache)||!Digest(Environment.GetEnvironmentVariable("ONECLASH_CODE_SHA"),40)||
            !Digest(Environment.GetEnvironmentVariable("ONECLASH_DIFF_SHA")))
        {
            Console.WriteLine("Use tools/Invoke-MihomoEvidence.ps1 -Suite Load with both trusted archives and a bound build.");
            return 2;
        }
        MihomoRun? run=null;
        bool clean=false;
        try
        {
            RunWpfChecks(root,root.Root,false,inspect:async ()=>
            {
                Ui.Palette(Appearance.Light);
                clean=await ProviderLoad(root,kits,cache,output,value=>run=value);
            });
        }
        catch(Exception e) when(e is not OutOfMemoryException)
        {
            Console.Error.WriteLine("Load verification failed: "+e.GetBaseException().GetType().Name);
            if(run!=null)run.Complete(false,false);
            return 1;
        }
        return run?.Complete(clean)??2;
    }
    static async Task<LoadScreen> LoadNodePage(Vault vault,EnginePackage kit,CancellationToken ct)
    {
        var watch=Stopwatch.StartNew();
        await using var client=new Client(vault,new FakeInternet());
        await client.Initialize();
        await client.UseEngine(kit,false,ct);
        long preflightMs=watch.ElapsedMilliseconds;
        Expect(client.Catalog.Count==21000&&client.EngineFor(client.Active!)==kit,
            "T12 live client builds its own directory from encrypted inputs");
        watch.Restart();
        var shell=new MainShell(client,true){ShowActivated=false,ShowInTaskbar=false,Opacity=0,
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-30000,Top=-30000};
        async Task Layout()
        {
            await shell.Dispatcher.InvokeAsync(()=>shell.UpdateLayout(),DispatcherPriority.ApplicationIdle,ct);
        }
        Button[] Actions()=>Children<Button>(shell.Root).Where(b=>b.IsVisible&&
            AutomationProperties.GetAutomationId(b).StartsWith("node.delay.",StringComparison.Ordinal)).ToArray();
        try
        {
            shell.Show();shell.Go(Section.Nodes);
            await Layout();
            var buttons=Actions();
            long firstPageMs=watch.ElapsedMilliseconds;
            bool hasPages=Children<TextBlock>(shell.Root).Any(t=>t.IsVisible&&t.Text=="1 / 584");
            Console.WriteLine($"T12 first viewport actions={buttons.Length}, pages={hasPages}");
            Expect(hasPages&&buttons.Length is >0 and <=36&&buttons.All(b=>b.ActualWidth>0&&b.ActualHeight>0)&&
                buttons.Any(b=>AutomationProperties.GetName(b).Contains(LoadName('a',0))),
                "T12 first WPF viewport shows the first member and a bounded subset of 584 pages");
            var search=Children<TextBox>(shell.Root).Single(c=>c.IsVisible&&
                AutomationProperties.GetAutomationId(c)=="nodes.search");
            watch.Restart();
            search.Text="b10499";
            await Layout();
            while(Actions().Length!=1&&watch.ElapsedMilliseconds<5000)
            {
                await Task.Delay(10,ct);
                await Layout();
            }
            var found=Actions();
            long filterMs=watch.ElapsedMilliseconds;
            Expect(found.Length==1&&AutomationProperties.GetName(found[0]).Contains(LoadName('b',10499))&&
                client.Active!.Selection["Main"]==Node.SourceKey("Alpha",LoadName('a',0)),
                "T12 WPF locates the last source member without changing selection");
            Console.WriteLine($"T12 WPF preflight={preflightMs}ms first={firstPageMs}ms filter={filterMs}ms");
            return new(preflightMs,firstPageMs,filterMs,buttons.Length);
        }
        finally{shell.EmergencyClose();shell.Close();}
    }

    // The receiver at each end is unique. Every other member terminates at
    // another loopback observer, including an erroneous "first" fallback.
    static string LoadName(char source,int n)=>source+n.ToString("D5")+new string('x',240);
    static string LoadFeed(char source,int receiver,int other)
    {
        var result=new StringBuilder("proxies:\n");
        for(int i=0;i<10500;i++)
        {
            int port=i==(source=='a'?0:10499)?receiver:other;
            result.Append(" - {name: '").Append(LoadName(source,i))
                .Append("', type: http, server: 127.0.0.1, port: ").Append(port).Append("}\n");
        }
        return result.ToString();
    }

    static long LoadBytes(string root)
    {
        long bytes=0;
        foreach(string path in Directory.EnumerateFileSystemEntries(root))
        {
            var attrs=File.GetAttributes(path);
            if(attrs.HasFlag(FileAttributes.ReparsePoint))throw new IOException("Unexpected link");
            bytes+=attrs.HasFlag(FileAttributes.Directory)?LoadBytes(path):new FileInfo(path).Length;
        }
        return bytes;
    }
    static async Task<bool> ProviderLoad(Vault root,EnginePackage[] kits,string cache,string output,Action<MihomoRun> started)
    {
        using var first=new LocalServer();
        using var last=new LocalServer();
        using var other=new LocalServer();
        using var direct=new LocalServer();
        using var alpha=new LocalServer{Body=LoadFeed('a',first.Port,other.Port)};
        using var beta=new LocalServer{Body=LoadFeed('b',last.Port,other.Port)};
        var prefs=OfficialPreferences(direct) with{Mode=Routing.Rule};
        string a=Node.SourceKey("Alpha",LoadName('a',0)),b=Node.SourceKey("Beta",LoadName('b',10499));
        var draft=Single($$$"""
            proxy-providers:
              Alpha: {type: http, url: '{{{alpha.Url}}}/subscription', interval: 3600}
              Beta: {type: http, url: '{{{beta.Url}}}/subscription', interval: 7200}
            proxy-groups:
              - {name: Main, type: select, use: [Alpha, Beta]}
            rules: ['MATCH,Main']
            """) with{Selection=new(){{"Main",b}}};
        int TotalRequests()=>alpha.Requests+beta.Requests;
        using var warm=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var timer=Stopwatch.StartNew();
        var stored=await ExternalInputs.First(draft,warm.Token,new(new(root),kits[0],prefs));
        long fetchMs=timer.ElapsedMilliseconds;
        int initial=TotalRequests();
        Expect(alpha.SubscriptionRequests==1&&beta.SubscriptionRequests==1&&initial==2&&
            stored.ProxySnapshot?.Feeds.Count==2,"T12 fetch exactly two distinct sources");
        long rawBytes=Encoding.UTF8.GetByteCount(alpha.Body)+Encoding.UTF8.GetByteCount(beta.Body);
        var sample=new MihomoEvidence.Fixture(stored.Id,Hash(Serialize(new[]{alpha.Body,beta.Body})),ProfileOracle.Hash(stored.Body),
            Hash(Serialize(stored.ProxySnapshot)));
        var run=new MihomoRun(output,new(Current("load"),Images(kits),new(){{"large",sample}}));
        started(run);
        alpha.Unavailable=beta.Unavailable=true;
        bool clean=true;
        for(int i=0;i<kits.Length;i++)
        {
            string role=i==0?"A":"B",key="load/"+role;
            var kit=kits[i];var release=kit.Release;
            var file=Path.Combine(cache,"mihomo-"+release.Tag,release.Asset);
            var clock=Stopwatch.StartNew();
            var vault=new Vault(Path.Combine(root.Root,"version-"+role));
            var store=new EngineStore(vault);
            using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var events=new List<MihomoEvidence.Event>();
            try
            {
                if(!File.Exists(file))
                {
                    run.Add(key,0,"incomplete","unrun","archive",Requests.None,[]);
                    continue;
                }
                await Replay(store,release,file,limit.Token);
                var item=await Measure(store,kit,role,events,limit.Token);
                run.Record(key,clock.ElapsedMilliseconds,"passed","observed","measured",Requests.None,
                    new(){["sources"]=true,["directory"]=true,["viewport"]=true,["interruptions"]=true,
                        ["offline"]=true,["released"]=true},null,events.ToArray(),item);
            }
            catch(Exception e) when(e is not OutOfMemoryException)
            {
                string reason=e is OperationCanceledException?"deadline":e is UserError?"runtime":
                    e is IOException?"io":"assertion";
                if(e.Message.StartsWith("FAILED T12 ",StringComparison.Ordinal))Console.WriteLine(e.Message);
                run.Add(key,clock.ElapsedMilliseconds,"failed","observed",reason,Requests.None,[],events.ToArray());
            }
            finally
            {
                if(Directory.Exists(store.Root)&&Directory.EnumerateDirectories(store.Root,"session-*").Any())clean=false;
            }
        }
        return clean;

        async Task<LoadSample> Measure(EngineStore store,EnginePackage kit,string role,
            List<MihomoEvidence.Event> events,CancellationToken ct)
        {
            int baseline=TotalRequests();
            int Requests()=>TotalRequests()-baseline;
            using var app=Process.GetCurrentProcess();
            var startCpu=app.TotalProcessorTime;
            var p=stored;
            var vault=store.Vault;
            var phases=new List<LoadPhase>();
            bool NoSession()=>!Directory.EnumerateDirectories(store.Root,"session-*").Any();
            async Task Run(string label,string key,LocalServer receiver,bool crash)
            {
                string ticket=Ticket();
                var watch=Stopwatch.StartNew();
                var cpu=app.TotalProcessorTime;
                int api,pid,requests=Requests();
                long ready;
                await using(var session=await CoreSession.Start(store,kit,p,prefs,ct))
                {
                    ready=watch.ElapsedMilliseconds;
                    api=session.ApiPort;pid=session.ProcessId;
                    var catalog=session.Catalog;
                    var main=catalog.Nodes["Main"];
                    Expect(catalog.Count==21000&&main.Members.Length==21000&&main.Members[0]==a&&main.Members[^1]==b&&
                        catalog.Proof(a)!=null&&catalog.Proof(b)!=null&&main.Now==key&&session.Package==kit,
                        "T12 complete ordered directory, member proofs and requested selection "+label);
                    bool delivered=await RouteRequest(prefs.Port,direct,ticket);
                    bool observed=receiver.Seen.TryDequeue(out var seen);
                    Expect(delivered&&observed&&seen==ticket&&
                        first.Seen.IsEmpty&&last.Seen.IsEmpty&&other.Requests==0&&direct.Requests==0,
                        "T12 first numbered request used only the selected receiver "+label);
                    p=session.SealedProfile;
                    vault.Save(new ClientState{Settings=prefs}.Put(p));
                    var saved=vault.Load().Active!;
                    Expect(saved.Id==draft.Id&&saved.Body==draft.Body&&saved.Selection["Main"]==key&&
                        saved.ProxySnapshot?.Pins["Main"].Proof==catalog.Proof(key)&&
                        !ExternalInputs.Missing(saved)&&Requests()==requests,"T12 authenticated offline snapshot "+label);
                    p=saved;
                    using var child=Process.GetProcessById(pid);
                    using var exe=File.OpenRead(child.MainModule!.FileName);
                    string sha=Convert.ToHexStringLower(await SHA256.HashDataAsync(exe,ct));
                    Expect(sha.Equals(kit.Digest,StringComparison.OrdinalIgnoreCase)&&session.Alive&&
                        WindowsIntegration.OwnsPort(api,pid)&&WindowsIntegration.OwnsMixedPort(prefs.Port,pid),
                        "T12 child file, controller and entry belong to this session "+label);
                    app.Refresh();child.Refresh();
                    long sealedBytes=new FileInfo(vault.Data).Length;
                    long runtimeBytes=Directory.EnumerateDirectories(store.Root,"session-*").Sum(LoadBytes);
                    long hostPeak=app.PeakWorkingSet64,childPeak=child.PeakWorkingSet64;
                    long hostCpuMs=(long)(app.TotalProcessorTime-cpu).TotalMilliseconds;
                    long childCpuMs=(long)child.TotalProcessorTime.TotalMilliseconds;
                    int hostHandles=app.HandleCount,childHandles=child.HandleCount;
                    Expect(hostPeak>0&&childPeak>0&&hostHandles>0&&childHandles>0&&sealedBytes>0&&runtimeBytes>0,
                        "T12 CPU, working sets, handles and disk sample "+label);
                    events.Add(new(role,sha,pid,session.ConfigDigest,ticket,"proxy",seen!,other.Requests,direct.Requests,true));
                    phases.Add(new(label,ready,hostCpuMs,childCpuMs,hostPeak,childPeak,hostHandles,childHandles,
                        sealedBytes,runtimeBytes,pid,api,prefs.Port,crash));
                    Console.WriteLine($"T12 {label} ready={ready}ms get={requests} count={catalog.Count} rss={hostPeak}/{childPeak}");
                    if(crash)
                    {
                        // Only this temporary store's live test process is eligible.
                        string expected=Path.Combine(store.Root,kit.Release.Key,"mihomo.exe");
                        if(!Path.GetFullPath(exe.Name).Equals(expected,StringComparison.OrdinalIgnoreCase)||
                            child.HasExited||!session.Alive||!WindowsIntegration.OwnsPort(api,pid))throw new InvalidOperationException();
                        child.Kill();await child.WaitForExitAsync(ct);
                    }
                }
                bool gone;
                try{using var probe=Process.GetProcessById(pid);gone=probe.HasExited;}
                catch(ArgumentException){gone=true;}
                Expect(gone&&NoSession()&&WindowsIntegration.PortAvailable(api)&&WindowsIntegration.PortAvailable(prefs.Port)&&
                    Requests()==requests,"T12 no orphan, port, extra fetch or work directory "+label);
            }
            await Run("last",b,last,true);
            await Run("restart",b,last,false);
            Expect(Requests()==0,"T12 no warm GET, HEAD or conditional request");
            // Now and only now, authorize a refresh. Cancel while the loopback
            // server holds the response. A separate HTTP failure must be atomic too.
            var hit=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            beta.BeforeReply=async _=>{hit.TrySetResult();await resume.Task.WaitAsync(ct);};
            using var abort=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var attempt=ProviderSnapshot.Capture(p,"Beta",abort.Token,new(store,kit,prefs));
            await hit.Task.WaitAsync(TimeSpan.FromSeconds(5),ct);
            var cancelled=Stopwatch.StartNew();
            abort.Cancel();
            bool stopped=false;
            try{await attempt;}
            catch(OperationCanceledException)when(abort.IsCancellationRequested){stopped=true;}
            finally{resume.TrySetResult();beta.BeforeReply=null;}
            long cancelMs=cancelled.ElapsedMilliseconds;
            Expect(stopped&&Requests()==1&&NoSession(),"T12 cancelled in-flight provider refresh");
            await Reject(()=>ProviderSnapshot.Capture(p,"Alpha",ct,new(store,kit,prefs)),"T12 HTTP failure preserves prior generation");
            var restored=vault.Load().Active!;
            Expect(Requests()==2&&ReferenceEquals(restored,await ExternalInputs.First(restored,ct,new(store,kit,prefs)))&&
                restored.ProxySnapshot!.Feeds.All(x=>p.ProxySnapshot!.Feeds[x.Key]==x.Value)&&restored.Selection["Main"]==b,
                "T12 last encrypted snapshot still readable");
            p=restored with{Selection=new(){{"Main",a}}};
            await Run("first",a,first,false);
            var screen=await LoadNodePage(vault,kit,ct);
            Expect(Requests()==2&&alpha.HeadRequests+beta.HeadRequests+alpha.Conditional+beta.Conditional==0&&
                NoSession(),"T12 only two imports and two explicit fault requests");
            return new(21000,stored.ProxySnapshot!.Feeds.Count,rawBytes,fetchMs,initial,Requests(),cancelMs,
                phases.ToArray(),screen,(long)(app.TotalProcessorTime-startCpu).TotalMilliseconds,
                LoadBytes(vault.Root),Directory.EnumerateDirectories(store.Root,"session-*").Count());
        }
    }
}
