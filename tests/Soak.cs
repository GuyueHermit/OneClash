using System.Diagnostics;
using System.IO;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task Soak(Vault root,int seconds)
    {
        if(seconds is <30 or >86400)throw new ArgumentOutOfRangeException(nameof(seconds));
        using var a=new LocalServer();
        using var b=new LocalServer();
        using var direct=new LocalServer();
        using var feed=new LocalServer{Body=RouteFeed(a,b,"AB")};
        var vault=new Vault(Path.Combine(root.Root,"soak"));
        var prefs=new Preferences{Transport=Transport.Local,Mode=Routing.Global,Port=WindowsIntegration.FreePort(),IdentifyProcesses=false};
        var p=Single($$"""
            proxy-providers:
              Lab: {type: http, proxy: DIRECT, url: '{{feed.Url}}/subscription', interval: 86400}
            proxy-groups:
              - {name: Main, type: select, proxies: [DIRECT], use: [Lab], filter: '^(A|B)$'}
            rules: ['MATCH,Main']
            """) with {Selection=new(){{"GLOBAL","Main"},{"Main","B"}}};
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        await using var app=new Client(vault,new FakeInternet());
        await app.Initialize();
        var launch=new List<double>();
        var restore=new List<double>();
        var heal=new List<double>();
        var response=new List<double>();
        var started=DateTimeOffset.UtcNow;
        var run=Stopwatch.StartNew();
        int sent=0,viaA=0,viaB=0,leaked=0,blocked=0,errors=0,cycles=0,crashes=0,refreshFailures=0;
        int orphan=0,handles=0,coreHandles=0,samples=0,late=0;
        long peak=0,corePeak=0,body=0,down=0,up=0,previousDown=0,previousUp=0;
        var changed=new LinkChanges();
        using var self=Process.GetCurrentProcess();
        int pid=0;
        DateTime childStart=default;
        IEngineSession? accounted=null;
        var observed=new Dictionary<(int Pid,DateTime Started),int>();
        int transitions=0,wrongReceiver=0;
        long diskPeak=0;
        string digest=MihomoLock.Factory.Digest;
        long initialCpu=(long)self.TotalProcessorTime.TotalMilliseconds;
        void ChildStopped()
        {
            if(pid==0)return;
            try
            {
                using var child=Process.GetProcessById(pid);
                if(!child.HasExited&&child.StartTime==childStart)orphan++;
            }
            catch(ArgumentException){}
            pid=0;
        }
        void Attach()
        {
            if(app.Runtime is not CoreSession live||live.Package.Digest!=digest||!live.Alive||
                !WindowsIntegration.OwnsMixedPort(prefs.Port,live.ProcessId)||
                !WindowsIntegration.OwnsPort(live.ApiPort,live.ProcessId))
                throw new InvalidOperationException("lost isolated worker ownership");
            pid=live.ProcessId;
            using var child=Process.GetProcessById(pid);
            childStart=child.StartTime;
            if(!observed.TryAdd((pid,childStart),live.ApiPort))throw new InvalidOperationException("reused process generation");
            // Reload can rotate the child while the same session's meter
            // continues to account for earlier generations draining old flows.
            if(!ReferenceEquals(accounted,live)){previousDown=previousUp=0;accounted=live;}
            else transitions++;
        }
        async Task Start()
        {
            var watch=Stopwatch.StartNew();
            await app.Connect();Attach();
            launch.Add(watch.Elapsed.TotalMilliseconds);
        }
        static object Timing(List<double> list)
        {
            var sorted=list.Order().ToArray();
            double At(double q)=>sorted.Length==0?0:Math.Round(sorted[(int)Math.Ceiling(sorted.Length*q)-1],2);
            return new{n=list.Count,p50=At(.5),p95=At(.95),max=At(1)};
        }
        void Report(bool final)
        {
            self.Refresh();
            var ledger=app.Usage.Read(DateTimeOffset.Now,true).Total;
            Console.WriteLine(JsonSerializer.Serialize(new {final,version=ProductInfo.Version,started,
                seconds=Math.Round(run.Elapsed.TotalSeconds,2),sent,samples,cycles,viaA,viaB,leaked,blocked,errors,orphan,
                crashes,refreshFailures,late,body,down,up,ledger,peak,handles,corePeak,coreHandles,digest,
                transitions,workers=observed.Count,wrongReceiver,diskPeak,cpuMs=(long)self.TotalProcessorTime.TotalMilliseconds-initialCpu,
                httpResponses=a.RoutedWireBytes+b.RoutedWireBytes+direct.RoutedWireBytes,
                currentRss=self.WorkingSet64,currentHandles=self.HandleCount,launch=Timing(launch),recovery=Timing(restore),
                returnOfB=Timing(heal),response=Timing(response)}));
        }
        string Member(string name)=>app.Catalog.Nodes.Values.Single(n=>n.Provider=="Lab"&&
            (n.Name==name||n.Name.EndsWith("⟧ "+name,StringComparison.Ordinal))).Name;
        await Start();
        // Same numbered schedule on both versions. Late ticks are counted;
        // no skipped requests and no unbounded catch-up bursts after sleep.
        long next=run.ElapsedMilliseconds;
        for(int i=0;i<seconds;i++)
        {
            var pause=next-run.ElapsedMilliseconds;
            if(pause>0)await Task.Delay((int)pause);
            if(pause< -1000)late++;
            next=Math.Max(next+1000,run.ElapsedMilliseconds+100);
            int step=i%30, cycle=i/30;
            Stopwatch? back=null;
            try
            {
                switch(step)
                {
                    case 3:
                        feed.Unavailable=true;
                        try{await app.RefreshProvider("Lab",false);errors++;}
                        catch(UserError){refreshFailures++;}
                        finally{feed.Unavailable=false;}
                        break;
                    case 5:
                        feed.FeedPause=250;
                        try{await app.RefreshProvider("Lab",false);}
                        finally{feed.FeedPause=0;}
                        break;
                    case 8:feed.Body=RouteFeed(a,b,"A");await app.RefreshProvider("Lab",false);break;
                    case 11:
                        back=Stopwatch.StartNew();
                        feed.Body=RouteFeed(a,b,"AB");await app.RefreshProvider("Lab",false);break;
                    case 12:await app.Customize(prefs with{Mode=Routing.Rule});break;
                    case 13:await app.Customize(prefs);break;
                    case 15:await app.Choose("Main",Member("A"));break;
                    case 17:await app.Choose("Main",Member("B"));break;
                    case 20:app.Resumed();break;
                    case 22:
                        // Simulated family transition and real configuration reload.
                        var v4=new AddressPolicy(true,false);
                        var v6=new AddressPolicy(false,true);
                        long now=Environment.TickCount64;
                        changed.Reset(now);
                        if(changed.Observe(now+6000,v4,v6)||!changed.Observe(now+9000,v4,v6)||
                            !changed.NeedsReload(p.Body,false,v4,v6))errors++;
                        await app.Edit(p.Id,old=>old with{Body=p.Body+"\n# cycle "+cycle});break;
                    case 25:
                        if(cycle%4==3)
                        {
                            using var child=Process.GetProcessById(pid);
                            if(child.StartTime!=childStart||!string.Equals(child.MainModule?.FileName,app.Package.PathToExe,
                                StringComparison.OrdinalIgnoreCase)||!app.Package.PathToExe.StartsWith(vault.Root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                                throw new InvalidOperationException("not the isolated test child");
                            var watch=Stopwatch.StartNew();
                            child.Kill();crashes++;
                            while((!app.Connected||app.Runtime!.ProcessId==pid||app.Recovering)&&watch.Elapsed.TotalSeconds<12)
                                await Task.Delay(20);
                            if(!app.Connected||app.Runtime!.ProcessId==pid)throw new Exception("failed recovery");
                            ChildStopped();Attach();restore.Add(watch.Elapsed.TotalMilliseconds);
                        }
                        else {await app.Disconnect();ChildStopped();await Start();}
                        cycles++;break;
                }
                if(app.Runtime?.ProcessId!=pid||!ReferenceEquals(accounted,app.Runtime))Attach();
                int size=i%6==0?65536:4096;
                string id=i.ToString("D6");
                var request=Stopwatch.StartNew();
                string status="";
                bool ok=await RouteRequest(prefs.Port,direct,id,"/chunk/"+size,value=>status=value);
                response.Add(request.Elapsed.TotalMilliseconds);sent++;
                bool Hit(LocalServer s)
                {
                    if(!s.Seen.TryDequeue(out var seen))return false;
                    if(seen!=id+"/chunk/"+size||!s.Seen.IsEmpty)wrongReceiver++;
                    return true;
                }
                bool aa=Hit(a),bb=Hit(b),dd=Hit(direct);
                if(aa)viaA++;if(bb)viaB++;if(dd)leaked++;
                if(dd)Console.WriteLine("direct "+id);
                if(ok)body+=size;
                if(step is >=8 and <=10&&!ok&&!aa&&!bb&&!dd)blocked++;
                else if(step is >=8 and <=10||!ok||dd||aa==bb||aa!=(step is 15 or 16))
                {
                    errors++;
                    Console.WriteLine($"miss {DateTimeOffset.UtcNow:O} tick={id} step={step} ms={request.Elapsed.TotalMilliseconds:F2} "+
                        $"ok={ok} A={aa} B={bb} direct={dd} status=[{status}] Main={app.Catalog.Nodes["Main"].Now} "+
                        $"GLOBAL={app.Catalog.Nodes["GLOBAL"].Now} pid={pid} connected={app.Connected}");
                }
                if(back!=null&&bb)heal.Add(back.Elapsed.TotalMilliseconds);
                await app.Poll(i%5==0);
                var counters=app.Traffic;
                down+=Math.Max(0,counters.Down-previousDown);up+=Math.Max(0,counters.Up-previousUp);
                previousDown=counters.Down;previousUp=counters.Up;
                if(i%5==0)
                {
                    using var child=Process.GetProcessById(pid);
                    diskPeak=Math.Max(diskPeak,LoadBytes(vault.Root));
                    self.Refresh();peak=Math.Max(peak,self.WorkingSet64);handles=Math.Max(handles,self.HandleCount);
                    corePeak=Math.Max(corePeak,child.WorkingSet64);coreHandles=Math.Max(coreHandles,child.HandleCount);
                    samples++;
                }
            }
            catch(Exception ex)
            {
                errors++;
                Console.WriteLine($"error tick={i} {ex.GetType().Name}: {Journal.Friendly(ex)}");
                if(errors>12)throw;
            }
            if(step==29)Report(false);
            if(i==3599&&seconds>3600)
            {
                long untilHour=3600000-run.ElapsedMilliseconds;
                if(untilHour>0)await Task.Delay((int)untilHour);
                Report(false);
            }
        }
        long remaining=seconds*1000L-run.ElapsedMilliseconds;
        if(remaining>0)await Task.Delay((int)remaining);
        await app.Disconnect();ChildStopped();
        if(!WindowsIntegration.PortAvailable(prefs.Port)||Directory.EnumerateDirectories(new EngineStore(vault).Root,"session-*").Any())orphan++;
        foreach(var (key,api) in observed)
        {
            try
            {
                using var child=Process.GetProcessById(key.Pid);
                if(child.StartTime==key.Started&&(!child.HasExited||WindowsIntegration.OwnsPort(api,key.Pid)))orphan++;
            }
            catch(ArgumentException){}
        }
        Report(true);
        int denied=Enumerable.Range(0,seconds).Count(n=>n%30 is >=8 and <=10);
        Expect(sent==seconds&&leaked==0&&wrongReceiver==0&&errors==0&&orphan==0&&down>=body&&
            viaA+viaB==seconds-denied&&blocked==denied&&a.Seen.IsEmpty&&b.Seen.IsEmpty&&direct.Seen.IsEmpty,
            "continuous isolated mixed load");
    }
}
