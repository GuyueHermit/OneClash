using System.Text;
using System.Text.Json;

namespace OneClash.Tests;

// These synthetic checks never produce a deployable report. A separate
// command executes real, numbered cold starts and is judged by the same code.
internal static partial class MihomoEvidence
{
    internal static readonly Dictionary<string,int> Samples=new(StringComparer.Ordinal)
    {
        ["winner-ok"]=0,["winner-early"]=1,["winner-checks"]=1,["winner-changed"]=1,["winner-new-sample"]=1,
        ["winner-calibration"]=1,["winner-retried"]=1,["winner-wrong"]=1,["winner-outside"]=1,
        ["products-ok"]=0,["products-stale"]=1,["products-emulator"]=2,["products-setup"]=1,
        ["products-gap"]=2,["products-missing"]=2,["products-mixed"]=1,["products-sandbox"]=1,
        ["products-worker"]=1,["products-dll"]=1,["products-extra"]=1,["products-duplicate"]=1,
        ["products-payload"]=1,["products-bridge"]=1,["products-universal"]=1,["products-dex"]=1,["products-metadata"]=1,
        ["udp-ok"]=0,["udp-same-source"]=1,["udp-wrong-receiver"]=1,["udp-echo"]=1,
        ["udp-duplicate"]=1,["udp-order"]=1,["udp-control"]=1,["udp-missing"]=1,["udp-foreign"]=1,
        ["inventory-ok"]=0,["inventory-missing"]=2,["inventory-mixed"]=1,["inventory-initial"]=1,
        ["inventory-store"]=1,["inventory-parent"]=1,["inventory-owner"]=1,["inventory-binary"]=1,["inventory-run"]=1,
        ["inventory-unrelated"]=1,["inventory-restored"]=2,["inventory-receiver"]=1,
        ["inventory-apk-ok"]=0,["inventory-apk-short"]=2,["inventory-apk-replay"]=1,["inventory-apk-binary"]=1,
        ["inventory-apk-owner"]=1,["inventory-apk-peer"]=1,
        ["installed-local"]=0,["installed-service"]=0,["installed-admin"]=0,["installed-system-registered"]=0,
        ["installed-missing-worker"]=1,["installed-service-absent"]=1,["installed-admin-registered"]=1,
        ["installed-wrong-dll"]=1,["installed-extra"]=1,["installed-android"]=0,["installed-wrong-apk"]=1,
        ["load-complete"]=0,["load-missing"]=2,["load-pages"]=1,["load-workers"]=1,["load-stale"]=1,
        ["load-residue"]=1,["load-faults"]=1,["load-rss"]=1,["complete"]=0,["failure"]=1,["missing"]=2,["preflight"]=2,["build"]=2,["unrun"]=2,["wrong-key"]=1,
        ["duplicate-key"]=1,["duplicate-json"]=1,["wrong-abi"]=1,["changed-binary"]=1,["wrong-image"]=1,
        ["wrong-mode"]=1,["stale-run"]=1,["old-source"]=1,["wrong-fixture"]=1,["wrong-packet"]=1,
        ["duplicate-packet"]=1,["hidden-request"]=1,["failed-and-missing"]=1,["unfinished"]=2,
        ["clean-unknown"]=2,["clean-failed"]=1,["mock"]=1,["negative-only"]=2,["supplied-precheck"]=2,
        ["unknown-claim"]=1,["forged-cleanup"]=1,["unexpected-direct"]=1,["unowned"]=1,["incomplete-gate"]=2,
        ["bundle-ok"]=0,["bundle-missing"]=2,["bundle-empty"]=2,["bundle-mixed"]=1,["bundle-wrong"]=1,["duplicate-gap"]=1,
        ["wrong-commit"]=1,["wrong-time"]=1,["unknown-field"]=1,["missing-claim"]=2,["wrong-platform"]=1
    };
    static string H(string text)=>Hash(Encoding.UTF8.GetBytes(text));
    static int Counterexample(string name)
    {
        if(name.StartsWith("winner-",StringComparison.Ordinal))
        {
            DelayPair first=new(64,96,80,false),second=new(72,96,88,true);
            HealthWindow w=new([first,second],10460,true,42,4,4,3,3);
            var sample=name switch
            {
                "winner-ok"=>w,
                "winner-early"=>w with{HeldMs=9990},
                "winner-checks"=>w with{Checks=1},
                "winner-changed"=>w with{Retained=false},
                "winner-new-sample"=>w with{FirstAfter=5},
                "winner-calibration"=>w with{Attempts=[first,second with{Delay=70}]},
                "winner-retried"=>w with{Attempts=[first with{Challenger=89},second]},
                "winner-wrong"=>w with{Attempts=[first,second with{Held=false}]},
                "winner-outside"=>w with{Attempts=[first]},
                _=>throw new ArgumentOutOfRangeException(nameof(name))
            };
            return sample.Verified()?0:1;
        }
        if(name.StartsWith("udp-",StringComparison.Ordinal))
        {
            int[] ports=[33000,33001,33002,33003];
            int[] targets=[3,3,4,4,3,4,3,4,4,3,4,3];
            var arrivals=targets.Select((t,i)=>new Program.UdpArrival(i,41000+t,t,t)).ToArray();
            var replies=arrivals.Select(a=>a with{Source=ports[a.Number switch{<2=>0,<4=>1,<8=>2,_=>3}]}).ToArray();
            switch(name)
            {
                case "udp-ok":break;
                case "udp-same-source":ports[2]=ports[0];break;
                case "udp-wrong-receiver":arrivals[5]=arrivals[5] with{Receiver=3};break;
                case "udp-control":arrivals[2]=arrivals[2] with{Address=3};break;
                case "udp-echo":replies[10]=replies[10] with{Source=ports[1]};break;
                case "udp-duplicate":replies[9]=replies[8];break;
                case "udp-order":(arrivals[6],arrivals[7])=(arrivals[7],arrivals[6]);break;
                case "udp-missing":replies=replies[..^1];break;
                case "udp-foreign":arrivals=[..arrivals,new(12,41000,3,3)];break;
                default:return 2;
            }
            var route=new Program.UdpRoute(ports,arrivals,replies);
            return route.Confirm(false)&&route.Confirm(true)?0:1;
        }
        if(name.StartsWith("products-",StringComparison.Ordinal))return ProductExample(name);
        if(name.StartsWith("inventory-",StringComparison.Ordinal))return InventoryExample(name);
        if(name.StartsWith("installed-",StringComparison.Ordinal))
        {
            var files=new Dictionary<string,string>{{"exe",H("host")},{"dll",H("desktop")},{"worker",H("packaged")}};
            string host=files["dll"];
            string mode=name switch
            {
                "installed-admin" or "installed-admin-registered"=>"admin",
                "installed-service" or "installed-service-absent"=>"service",
                "installed-system-registered"=>"system",
                "installed-android" or "installed-wrong-apk"=>"component",
                _=>"local"
            };
            if(mode=="component"){files=new(){{"main-apk",H("main")}};host=files["main-apk"];}
            if(name is "installed-admin-registered" or "installed-system-registered" or "installed-service")files.Add("service",H("scm"));
            if(name=="installed-missing-worker")files.Remove("worker");
            if(name=="installed-extra")files.Add("foreign",H("other"));
            if(name is "installed-wrong-dll" or "installed-wrong-apk")host=H("changed");
            var lab=Labs[mode=="component"?"android-x86_64":"windows-x64-"+mode];
            return InstalledFiles(lab,files,host)?0:1;
        }
        string suite=name.StartsWith("load-",StringComparison.Ordinal)?"load":"upgrade";
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Build build=new(Ticket(),H("source")[..40],H("tree"),H("host"),H("driver"),"Windows","x64","local",suite,now,true);
        Fixture fixture=new(Ticket(),H("fixture"),H("profile"),H("snapshot"));
        Plan plan=new(build,new(){{"A",new("v1.0.0",H("zip-a"),H("exe-a"))},{"B",new("v1.0.1",H("zip-b"),H("exe-b"))}},
            new(){{suite=="load"?"large":"route",fixture}});
        string binding=Identity(plan);
        int sequence=0;
        Observation Create(Requirement req)
        {
            var events=new List<Event>();
            foreach(string step in req.Steps)
            {
                var parts=step.Split('.');
                string id=Ticket();
                int pid=req.Key.EndsWith("/recovery",StringComparison.Ordinal)?20:++sequence;
                events.Add(new(parts[0],plan.Images[parts[0]].Binary,pid,H("config-"+pid),id,parts[1],id,0,0,true));
            }
            Observation row=new(req.Key,binding,fixture,"passed","observed","verified",1234,Requests.None,
                req.Assertions.ToDictionary(k=>k,_=>true),events.ToArray());
            if(suite!="load")return row;
            var steps=events.Select((e,i)=>new LoadPhase(new[]{"last","restart","first"}[i],
                100,10,10,100,100,10,10,11,10,e.Pid,8010+i,8020,i==0)).ToArray();
            return row with{Load=new(21000,2,1000,120,2,2,2,steps,new(20,15,25,12),300,20,0)};
        }
        var rows=Expected(suite).Values.Select(Create).ToArray();
        Trace trace=new(build.Run,binding,now,true,true,rows);
        var entry=rows[0];var packet=entry.Events[0];
        switch(name)
        {
            case "complete":case "load-complete":break;
            case "load-missing":rows[0]=entry with{Load=null};break;
            case "load-stale":entry.Load!.Phases[1]=entry.Load.Phases[1] with{Pid=packet.Pid};break;
            case "load-pages":rows[0]=entry with{Load=entry.Load! with{Screen=entry.Load.Screen with{Displayed=0}}};break;
            case "load-workers":rows[0]=entry with{Load=entry.Load! with{Phases=entry.Load.Phases[..2]}};break;
            case "load-residue":rows[0]=entry with{Load=entry.Load! with{SessionResidue=1}};break;
            case "load-faults":rows[0]=entry with{Load=entry.Load! with{FaultRequests=0}};break;
            case "load-rss":entry.Load!.Phases[0]=entry.Load.Phases[0] with{WorkerPeak=0};break;
            case "bundle-ok":return MergeCodes([0,0]);
            case "bundle-missing":return MergeCodes([0,2,0]);
            case "bundle-empty":return MergeCodes([]);
            case "bundle-mixed":return MergeCodes([2,1,0]);
            case "bundle-wrong":return MergeCodes([0,1]);
            case "duplicate-gap":trace=trace with{Rows=[entry,entry]};break;
            case "failure":rows[0]=entry with{State="failed"};break;
            case "failed-and-missing":trace=trace with{Rows=[entry with{State="failed"}]};break;
            case "missing":trace=trace with{Rows=[entry]};break;
            case "preflight":case "build":case "unrun":rows[0]=entry with{Proof=name,State="incomplete",Events=[]};break;
            case "supplied-precheck":rows[0]=entry with{Proof="validation"};break;
            case "negative-only":rows[0]=entry with{Events=[]};break;
            case "wrong-key":rows[0]=entry with{Key="unknown"};break;
            case "duplicate-key":trace=trace with{Rows=[..rows,entry]};break;
            case "wrong-abi":plan=plan with{Build=build with{Abi="arm64"}};break;
            case "wrong-mode":plan=plan with{Build=build with{Mode="service"}};break;
            case "wrong-platform":plan=plan with{Build=build with{Platform="Android"}};break;
            case "changed-binary":plan=plan with{Build=build with{Host=H("changed")}};break;
            case "wrong-image":entry.Events[0]=packet with{Binary=H("exe-b")};break;
            case "wrong-commit":plan=plan with{Build=build with{Commit=H("other")[..40]}};break;
            case "wrong-time":trace=trace with{Ended=now-1};break;
            case "old-source":plan=plan with{Build=build with{Changes=H("older")}};break;
            case "stale-run":trace=trace with{Run=Ticket()};break;
            case "wrong-fixture":rows[0]=entry with{Fixture=fixture with{Snapshot=H("different")}};break;
            case "wrong-packet":entry.Events[0]=packet with{Seen=Ticket()};break;
            case "duplicate-packet":entry.Events[1]=entry.Events[1] with{Id=packet.Id,Seen=packet.Id};break;
            case "hidden-request":rows[0]=entry with{Requests=Requests.None with{Conditional=1}};break;
            case "unexpected-direct":entry.Events[0]=packet with{UnexpectedDirect=1};break;
            case "unowned":entry.Events[0]=packet with{Owner=false};break;
            case "unfinished":trace=trace with{Finished=false};break;
            case "clean-unknown":trace=trace with{Clean=null};break;
            case "clean-failed":trace=trace with{Clean=false};break;
            case "forged-cleanup":entry.Checks[entry.Checks.Keys.First()]=false;break;
            case "mock":return Evaluate(plan,binding,trace).Code;
            case "missing-claim":entry.Checks.Remove(entry.Checks.Keys.First());break;
            case "unknown-claim":entry.Checks.Add("never-measured",true);break;
            case "incomplete-gate":trace=trace with{Rows=[]};break;
            case "unknown-field":case "duplicate-json":
                string json=JsonSerializer.Serialize(trace,Format);
                string field=name=="duplicate-json"?"clean":"untrusted";
                try
                {
                    var value=JsonSerializer.Deserialize<Trace>("{\""+field+"\":true,"+json[1..],Format)!;
                    return Evaluate(plan,binding,value,true).Code;
                }
                catch(JsonException){return 1;}
            default:return 2;
        }
        return Evaluate(plan,binding,JsonSerializer.Deserialize<Trace>(Serialize(trace),Format)!,true).Code;
    }
    internal static int SelfTest(string? which=null)
    {
        if(which!=null)return Counterexample(which);
        int errors=0;
        foreach(var (name,expected) in Samples)
        {
            int actual=Counterexample(name);
            Console.WriteLine($"self-test {name} expected={expected} actual={actual}");
            if(actual!=expected)errors++;
        }
        var cases=Expected("profiles");
        var local=Suites.SelectMany(scope=>Expected(scope).Keys).ToArray();
        if(local.Distinct().Count()!=local.Length||local.Length!=1077||Labs.Count!=11||
           Labs.Keys.Any(key=>Expected(key).Count==0))errors++;
        if(cases.Keys.Count(k=>k.StartsWith("leaf/",StringComparison.Ordinal))!=38||
           cases.Keys.Count(k=>k.StartsWith("switch/",StringComparison.Ordinal))!=2||
           Expected("first").Count!=1000)errors++;
        Console.WriteLine($"Self-tests {Samples.Count} errors={errors}. Synthetic tests only.");
        return errors==0?0:1;
    }
}
