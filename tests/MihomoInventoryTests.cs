using System.IO;
using System.Text.Json;

namespace OneClash.Tests;

internal static partial class MihomoEvidence
{
    // These records use inert digests. They exercise the raw import, including
    // consistent outer hashes on deliberately contradictory inner records.
    static int InventoryExample(string example)
    {
        bool android=example.StartsWith("inventory-apk-",StringComparison.Ordinal);
        var lab=Labs[android?"android-x86_64":"windows-x64-service"];
        var slots=android?AndroidSlots:WindowsSlots;
        var started=DateTimeOffset.UtcNow.AddHours(-1);
        var b=new Build(Ticket(),H("tree")[..40],H("changes"),H("host"),H("test"),
            lab.Platform,lab.Abi,android?"emulator-component":"service",android?"android-x86_64":"windows-x64-service",started.ToUnixTimeSeconds(),true);
        var images=new Dictionary<string,Image>{{"A",new("v1.0.0",H("archive1"),H("core1"))},
            {"B",new("v1.0.1",H("archive2"),H("core2"))}};
        var files=android?new Dictionary<string,string>{{"main-apk",b.Host}}:
            new(){{"exe",H("desktop")},{"dll",b.Host},{"worker",H("worker")},{"service",H("installed")}};
        string env=H("lab"),kind=android?"emulator":"isolated-windows";
        var hashes=new Dictionary<string,string>();
        var pids=new Dictionary<string,int>();
        var folder=Directory.CreateTempSubdirectory("OneClash-sample-");
        var root=folder.CreateSubdirectory("inventory");
        try
        {
            int count=0;
            foreach(string slot in slots)
            {
                if(slot=="b"&&example is "inventory-missing" or "inventory-mixed")continue;
                string phase=slot is "before" or "after"?slot:"active";
                int pid=100+(++count);
                pids.Add(slot,pid);
                var at=started.AddSeconds(count*300);
                if(slot=="restart-b"&&android)at=at.AddSeconds(300);
                if(count>=6&&android)at=at.AddSeconds(300);
                bool active=phase=="active";
                var image=images[slot is "a" or "factory" or "back-a"?"A":"B"];
                byte[] bytes;
                if(android)
                {
                    bool builtin=slot is "factory" or "builtin";
                    Apk Package(bool host,bool owner)
                    {
                        string key=host?"host":slot is "a" or "factory"?"first":slot=="back-a"?"restore":"second";
                        long code=key=="first"?1:key=="second"?2:3;
                        if(slot=="back-a"&&!host&&example=="inventory-apk-replay")code=1;
                        string binary=host?images["A"].Binary:image.Binary;
                        if(slot=="builtin"&&host&&example=="inventory-apk-binary")binary=image.Binary;
                        return new(host?"app.oneclash.sandbox":"app.oneclash.core.mihomo.sandbox",host?10100:10101,
                            H(key),lab.Abi,code,host?"2.0.0":image.Version,new(300,600,new(H(key),100,200),
                                new(binary,100,200),new(H("bridge"),100,200)),owner?[new(pid,10)]:[],0);
                    }
                    bytes=Serialize(new AndroidSample{
                        Platform=lab.Platform,Mode=lab.Mode,Abi=lab.Abi,Environment=env,Scope="installed-observation-v1",Run=b.Run,
                        Utc=at,Phase=phase,Files=files,Kind=kind,Code=0,Failed=[],Incomplete=[],Api=36,
                        Main=Package(true,builtin),Component=active?Package(false,!builtin):null,
                        Owner=!active?null:builtin&&example!="inventory-apk-owner"?"builtin":"component",
                        Peer=new("app.oneclash.fixture",slot=="b"&&example=="inventory-apk-peer"?10101:10102),
                        TunnelService=active,Foreground=active});
                }
                else
                {
                    var worker=new Worker(pid,11,image.Binary,"system","service",image.Version,image.Artifact);
                    if(slot=="a")worker=example switch
                    {
                        "inventory-store"=>worker with{Store="desktop"},
                        "inventory-parent" or "inventory-mixed"=>worker with{Parent=12},
                        "inventory-owner"=>worker with{Owner="bound-user"},
                        "inventory-binary"=>worker with{Sha256=H("other")},
                        _=>worker
                    };
                    bytes=Serialize(new WindowsSample{
                        Platform=lab.Platform,Mode=lab.Mode,Abi=lab.Abi,Environment=env,Scope="installed-observation-v1",
                        Run=slot=="a"&&example=="inventory-run"?Ticket():b.Run,Utc=at,Phase=phase,Files=files,
                        Kind=kind,Code=0,Failed=[],Incomplete=[],ObserverElevated=true,Port=7899,
                        Service=new(true,true,active,active?11:0,"2.0.0.0"),Listener=active?new([pid],[pid]):new([],[]),
                        Worker=active?worker:null,Proxy=H("net"),ProxyTargetsPort=false,TunInterfaces=active?1:0,
                        TunRoutes=active?3:0,Nrpt=H(active||slot=="after"&&example=="inventory-restored"?"tunnel":"prior")});
                }
                Save(Path.Combine(root.FullName,slot+".json"),bytes);
                hashes.Add(slot,Hash(bytes));
            }
            var fixture=new Fixture(Ticket(),H("source"),H("input"),H("revision"));
            var plan=new Plan(b,images,new(){{"installation",fixture}}){Installation=new(env,kind,files,
                example=="inventory-initial"?H("another"):hashes["before"])};
            string binding=Identity(plan);
            var observed=new List<string>();
            Observation Case(string key,params string[] series)
            {
                var events=series.Select((slot,i)=>{
                    string id=Ticket(),role=i==0||i==3?"A":"B";
                    observed.Add(id);
                    int pid=pids.GetValueOrDefault(slot,400);
                    if(slot=="a"&&example=="inventory-unrelated")pid++;
                    return new Event(role,images[role].Binary,pid,H(slot),id,"proxy",id,0,0,true);
                }).ToArray();
                return new(key,binding,fixture,"passed","observed","ok",10,Requests.None,new(),events);
            }
            Observation[] rows=android?[Case("T01","factory","b","restart-b","builtin"),Case("T10","a","b","restart-b","back-a")]:
                [Case("T01","a","b","restart-b","back-a")];
            if(example=="inventory-receiver")observed.RemoveAt(0);
            var reception=Serialize(new Reception(b.Run,binding,env,[..observed]));
            Save(Path.Combine(folder.FullName,"receiver.json"),reception);
            var trial=new AfterTrial(files,android?example=="inventory-apk-short"?599:600:0,android?10100:0,
                android?10101:0,android?10102:0,Hash(reception),hashes);
            var trace=new Trace(b.Run,binding,started.AddSeconds(3500).ToUnixTimeSeconds(),true,true,rows){Trial=trial};
            return TrialComplete(plan,trace,folder.FullName,lab)?0:2;
        }
        catch(Exception ex)when(ex is JsonException or InvalidDataException){return 1;}
        finally
        {
            foreach(string slot in slots)File.Delete(Path.Combine(root.FullName,slot+".json"));
            File.Delete(Path.Combine(folder.FullName,"receiver.json"));
            root.Delete();folder.Delete();
        }
    }
}
