using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using OneClash.Engine;
using static OneClash.Engine.YamlTools;
using static OneClash.Tests.MihomoEvidence;

namespace OneClash.Tests;

internal static partial class MihomoEvidence
{
    internal sealed record TransportLog(Dictionary<string,Program.TcpEvidence> Tcp,Dictionary<string,Program.UdpEvidence> Udp)
    {
        public Program.UdpRoute? Policy {get;set;}
    }
    internal static readonly string[] Datagrams=["shared-443","shared-fast","shared-3478","shared-mixed","distinct-443","ordinary-3478","literal-443"];
    internal static readonly string[] Connections=["fresh","passive-reuse","active-timewait"];
    internal static bool TransportComplete(TransportLog log)=>log.Tcp.Count==0||
        log.Tcp.Values.All(s=>s.OsRejected==0&&s.Successes==20)&&log.Tcp["active-timewait"].TimeWait>0;

    internal static Dictionary<string,bool> TransportChecks(TransportLog log,bool tcp)
    {
        if(tcp)
        {
            if(log.Policy!=null||log.Udp.Count!=0||log.Tcp.Count!=Connections.Length||Connections.Except(log.Tcp.Keys).Any())
                throw new InvalidDataException("Missing TCP series");
            var active=log.Tcp["active-timewait"];var passive=log.Tcp["passive-reuse"];
            bool Complete(Program.TcpEvidence row)=>row.Attempts==20&&row.Successes==20&&row.OsRejected==0&&
                row.Delivered.SequenceEqual(Enumerable.Range(0,20));
            return new(){
                ["same-port"]=Complete(passive)&&passive.SameSource==19,
                ["time-wait"]=active.Attempts==20&&active.Successes>0&&active.TimeWait>0&&
                    active.Successes+active.OsRejected==20&&active.SameSource==active.Successes-1&&
                    active.Delivered.Length==active.Successes+(active.Retried?1:0)&&
                    (active.OsRejected==0||active.Retried&&active.RecoveryMs>0&&active.Delivered.LastOrDefault()==255),
                ["no-timeout"]=log.Tcp.Values.All(v=>v.Timeouts==0&&v.Errors==0&&v.Misdelivered==0&&v.MaxMs is >=0 and <2000),
                ["positive-control"]=Complete(log.Tcp["fresh"])&&log.Tcp["fresh"].SameSource==0};
        }
        if(log.Tcp.Count!=0||log.Udp.Count!=Datagrams.Length||Datagrams.Except(log.Udp.Keys).Any())
            throw new InvalidDataException("Missing UDP series");
        bool Ordered(IEnumerable<int> frames)=>frames.Where(n=>n is not (1 or 8 or 9)).SequenceEqual([0,2,3,4,5,6,7])&&
            frames.Where(n=>n is 1 or 8 or 9).SequenceEqual([1,8,9]);
        bool Exact(string name)
        {
            var row=log.Udp[name];
            return row.Passed&&row.Invalid==0&&row.WrongSource.Length==0&&row.Missing.Length==0&&
                Ordered(row.Returned)&&Ordered(row.AtDestination.Select(x=>x.Number))&&
                row.Returned.SequenceEqual(row.Replies.Select(p=>p.Number))&&row.Replies.All(p=>
                    p.Address==(p.Number is 1 or 8 or 9?row.Second:row.First)&&
                    p.Port==(name=="shared-mixed"&&p.Number is 1 or 8 or 9?3478:row.Port))&&
                row.Port==(name.EndsWith("-3478",StringComparison.Ordinal)?3478:443)&&
                row.AtDestination.All(p=>p.Source is >0 and <=65535&&
                    p.Destination==(name.StartsWith("shared-",StringComparison.Ordinal)&&name!="shared-mixed"||p.Number is not (1 or 8 or 9)?1:2));
        }
        var slow=log.Udp["shared-443"];var literal=log.Udp["literal-443"];
        var pool=IPNetwork.Parse("198.18.0.0/16");
        return new(){
            ["same-port"]=log.Udp.Values.All(r=>r.LocalPort is >0 and <=65535&&r.AtDestination.Length==10&&r.AtDestination.Select(p=>p.Source).Distinct().Count()==1),
            ["fake-ip"]=log.Udp.Where(item=>item.Key!="literal-443").All(item=>item.Value.First!=item.Value.Second&&
                pool.Contains(IPAddress.Parse(item.Value.First))&&pool.Contains(IPAddress.Parse(item.Value.Second))),
            ["ordered"]=log.Udp.Values.All(row=>Ordered(row.Returned)&&Ordered(row.AtDestination.Select(f=>f.Number))),
            ["source"]=log.Udp.Values.All(r=>r.WrongSource.Length==0&&r.Invalid==0&&r.Missing.Length==0),
            ["slow"]=slow.SlowObserved&&slow.WhileHeld.SequenceEqual([0,2,3,4,5,6])&&Exact("shared-443"),
            ["fast"]=Exact("shared-fast"),["shared3478"]=Exact("shared-3478"),["mixed-ports"]=Exact("shared-mixed"),["distinct"]=Exact("distinct-443"),["non443"]=Exact("ordinary-3478"),
            ["policy-control"]=log.Policy?.Confirm(false)==true,["policy-mixed"]=log.Policy?.Confirm(true)==true,
            ["real-ip"]=literal.First=="127.0.0.1"&&literal.Second=="127.0.0.2"&&Exact("literal-443")};
    }
}

internal static partial class Program
{
    static async Task<int> RecordTransport(Vault vault,string cache,string output)
    {
        var kits=OrderedKits();
        if(kits.Length!=2||kits.Any(k=>!File.Exists(Path.Combine(cache,"mihomo-"+k.Release.Tag,k.Release.Asset))))return 2;
        using var budget=new CancellationTokenSource(TimeSpan.FromMinutes(15));
        var ct=budget.Token;
        using var lab=new RouteLab(vault,kits,ct);
        await using var resolverA=new ControlledResolver();
        await using var resolverB=new ControlledResolver();
        await using var east=new DatagramReceiver(3,lab.RouteNonce,lab.Arrivals);
        await using var west=new DatagramReceiver(4,lab.RouteNonce,lab.Arrivals);
        try
        {
            await lab.WarmWire(cache,output,[resolverA,resolverB],east.Port,west.Port);
            for(int i=0;i<2;i++)await lab.Transport(i,i==0?resolverA:resolverB);
            return lab.Run.Complete(await lab.Clean());
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            Console.WriteLine("Transport "+ProfileProblem(ex));
            return lab.Run?.Complete(false,false)??1;
        }
    }

    sealed partial class RouteLab
    {
        readonly Profile[] transportInputs=new Profile[2];
        internal readonly byte[] RouteNonce=Guid.NewGuid().ToByteArray();
        internal readonly ConcurrentQueue<UdpArrival> Arrivals=new();
        internal async Task WarmWire(string cache,string output,ControlledResolver[] resolvers,int east,int west)
        {
            Settings=OfficialPreferences(Target) with{Mode=Routing.Rule};
            foreach(var kit in kits)
                await Replay(Store,kit.Release,Path.Combine(cache,"mihomo-"+kit.Release.Tag,kit.Release.Asset),ct);
            Feed.Body=RouteFeed(Left,Right,"AB");
            var profile=OfficialRemote(Feed);
            var samples=new Dictionary<string,Fixture>();
            for(int i=0;i<2;i++)
            {
                var input=profile.Body.Replace("rules: ['MATCH,Main']",$$"""
                    proxies:
                      - {name: East, type: socks5, server: 127.0.0.1, port: {{east}}, udp: true}
                      - {name: West, type: socks5, server: 127.0.0.1, port: {{west}}, udp: true}
                    dns:
                      enable: true
                      ipv6: false
                      enhanced-mode: fake-ip
                      fake-ip-range: 198.18.0.1/16
                      use-hosts: false
                      use-system-hosts: false
                      default-nameserver: [127.0.0.1]
                      nameserver: ['{{resolvers[i].Address}}']
                      direct-nameserver: ['{{resolvers[i].Address}}']
                    rules:
                      - DST-PORT,{{Target.Port}},Main
                      - DOMAIN-SUFFIX,oneclash.invalid,DIRECT
                      - IP-CIDR,127.0.0.3/32,East,no-resolve
                      - IP-CIDR,127.0.0.4/32,West,no-resolve
                      - IP-CIDR,127.0.0.0/8,DIRECT,no-resolve
                      - MATCH,REJECT
                    """);
                if(input==profile.Body)throw new InvalidDataException("No controlled route");
                var candidate=await ExternalInputs.First(profile with{Id=Ticket(),Body=input},ct);
                transportInputs[i]=candidate;
                samples.Add(i==0?"wire-A":"wire-B",RouteInput(candidate,Feed));
            }
            expectedWarmups=2;
            if(Feed.SubscriptionRequests!=expectedWarmups)throw new InvalidDataException("Missing initial capture");
            Feed.Unavailable=true;
            Run=new MihomoRun(output,new(Current("transport"),Images(kits),samples));
        }

        async Task<EngineWorker> PrepareWire(int i,int dns)
        {
            // Expose only a loopback DNS socket in this round-trip fixture.
            // Production imports cannot request a DNS listener. Re-run the
            // same lease, preflight, API verification and exposure path.
            await using var template=await EngineWorker.Prepare(Store,kits[i],transportInputs[i],Settings,ct);
            var yaml=Read(template.Plan.Text);
            if(yaml.Map("tun")!.Text("enable")!="false"||yaml.Text("mixed-port")!="0"||Store.Trusted)
                throw new InvalidDataException("Unsafe test configuration");
            yaml.Map("dns")!.Set("listen",S("127.0.0.1:"+dns));
            var plan=template.Plan with{Text=yaml.ToYaml()};
            var prepare=typeof(EngineWorker).GetMethod("PreparePlan",BindingFlags.Static|BindingFlags.NonPublic)!;
            return await (Task<EngineWorker>)prepare.Invoke(null,[Store,kits[i],plan,ct])!;
        }

        internal async Task Transport(int index,ControlledResolver resolver)
        {
            int dns=WindowsIntegration.FreePort(after:Random.Shared.Next(22000,30000));
            string role=index==0?"A":"B";
            await using var worker=await PrepareWire(index,dns);
            await worker.Start(ct);
            await worker.Expose(Settings,ct);
            int pid=worker.Pid;
            Processes.Add((pid,worker.Plan.Api));
            async Task<Event> Control()
            {
                string ticket=Ticket();
                bool received=await RouteRequest(Settings.Port,Target,ticket,"/chunk/4096")&&
                    Right.Seen.TryDequeue(out var item)&&item==ticket+"/chunk/4096";
                bool owner=worker.Alive&&worker.Pid==pid&&worker.Owns()&&
                    WindowsIntegration.OwnsMixedPort(dns,pid)&&WindowsIntegration.OwnsMixedPort(Settings.Port,pid)&&
                    RouteInput(transportInputs[index],Feed)==Run.Plan.Fixtures["wire-"+role];
                return new(role,kits[index].Digest.ToLowerInvariant(),pid,worker.Digest,ticket,"proxy",received?ticket:"",
                    Left.Seen.Count+Right.Seen.Count,Target.Seen.Count,owner&&received);
            }
            foreach(bool tcp in new[]{false,true})
            {
                var clock=Stopwatch.StartNew();
                var log=new TransportLog(new(),new());
                var checks=new Dictionary<string,bool>();
                string key=(tcp?"tcp/":"udp/")+role,state="passed",reason="observed";
                var events=new List<Event>();
                try
                {
                    events.Add(await Control());
                    if(tcp)
                    {
                        foreach(string name in Connections)
                        {
                            var row=await CheckConnections(Settings.Port,name,ct);
                            log.Tcp.Add(name,row);
                            Console.WriteLine($"{role} {name} delivered={row.Successes} same={row.SameSource} denied={row.OsRejected} timewait={row.TimeWait} recovered={row.Retried}");
                        }
                    }
                    else
                    {
                        Arrivals.Clear();
                        log.Policy=await CheckUdpRules(Settings.Port,RouteNonce,Arrivals,ct);
                        Console.WriteLine($"{role} UDP policy control={log.Policy.Confirm(false)} mixed={log.Policy.Confirm(true)} receivers={string.Join(',',log.Policy.Arrivals.Select(f=>f.Receiver))}");
                        foreach(string name in Datagrams)
                        {
                            try
                            {
                                var row=await CheckDatagrams(resolver,dns,Settings.Port,name,ct);
                                log.Udp.Add(name,row);
                                Console.WriteLine($"{role} {name} arrivals={row.Returned.Length} wrong={string.Join(',',row.WrongSource)} held={string.Join(',',row.WhileHeld)}");
                            }
                            catch(System.Net.Sockets.SocketException ex)
                            {
                                Console.WriteLine($"{role} {name} socket={ex.SocketErrorCode}");
                            }
                        }
                    }
                    events.Add(await Control());
                    checks=TransportChecks(log,tcp);
                    if(checks.Values.Any(v=>!v)||events.Any(point=>!point.Owner||point.Wrong!=0||point.UnexpectedDirect!=0))
                    {state="failed";reason="unexpected-transport-result";}
                    else if(!TransportComplete(log)){state="incomplete";reason="os-tuple-rejected";}
                }
                catch(Exception e) when(e is not OutOfMemoryException)
                {state="failed";reason=e.GetType().Name;Console.WriteLine("Transport "+key+" "+ProfileProblem(e));}
                Run.Record(key,clock.ElapsedMilliseconds,state,"observed",reason,AfterWarmup(Feed,expectedWarmups),checks,log,[..events]);
            }
        }
    }
}
