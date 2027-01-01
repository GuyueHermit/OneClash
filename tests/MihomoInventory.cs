using System.IO;
using System.Text.Json;

namespace OneClash.Tests;

// The installation observer runs outside the application. Check its original
// files against the precommitted host and the PIDs seen by the packet tests.
internal static partial class MihomoEvidence
{
    private abstract record Inventory
    {
        public required string Scope {get;init;}
        public required string Run {get;init;}
        public required string Phase {get;init;}
        public required DateTimeOffset Utc {get;init;}
        public required string Platform {get;init;}
        public required string Abi {get;init;}
        public required string Mode {get;init;}
        public required Dictionary<string,string> Files {get;init;}
        public required string Environment {get;init;}
        public required string Kind {get;init;}
        public required int Code {get;init;}
        public required string[] Failed {get;init;}
        public required string[] Incomplete {get;init;}
    }
    private sealed record Registration(bool System,bool Bound,bool Running,int Pid,string? Version=null);
    private sealed record Listeners(int[] Tcp,int[] Udp);
    private sealed record Worker(int Pid,int Parent,string Sha256,string Owner,string Store,string Tag,string Archive);
    private sealed record WindowsSample:Inventory
    {
        public required bool ObserverElevated {get;init;}
        public required Registration? Service {get;init;}
        public required int Port {get;init;}
        public required Listeners Listener {get;init;}
        public Worker? Worker {get;init;}
        public required string Proxy {get;init;}
        public required bool ProxyTargetsPort {get;init;}
        public required int TunInterfaces {get;init;}
        public required int TunRoutes {get;init;}
        public required string Nrpt {get;init;}
    }
    private sealed record InstalledFile(string Sha256,long Logical,long Allocated);
    private sealed record Footprint(long Logical,long Allocated,InstalledFile Apk,InstalledFile Core,InstalledFile Bridge);
    private sealed record Child(int Pid,int Parent);
    private sealed record Apk(string Package,int Uid,string Sha256,string Abi,long Code,string Version,
        Footprint Installed,Child[] Workers,int OtherChildren);
    private sealed record Peer(string Package,int Uid);
    private sealed record AndroidSample:Inventory
    {
        public required int Api {get;init;}
        public required Apk Main {get;init;}
        public required Apk? Component {get;init;}
        public required Peer Peer {get;init;}
        public required bool TunnelService {get;init;}
        public required bool Foreground {get;init;}
        public string? Owner {get;init;}
    }
    private static readonly string[] WindowsSlots=["before","a","b","restart-b","back-a","after"];
    private static readonly string[] AndroidSlots=["before","factory","a","b","restart-b","builtin","resumed","back-a","after"];

    static void RequireSample(bool condition)
    {
        if(!condition)throw new InvalidDataException("Installed observation mismatch");
    }
    static bool CheckInventory(Plan plan,Trace trace,string folder,Lab lab,AfterTrial trial)
    {
        var expected=lab.Android?AndroidSlots:WindowsSlots;
        var digests=trial.Inventory??[];
        var initial=plan.Installation!;
        string root=Path.Combine(folder,"inventory");
        RequireSample(!digests.Keys.Except(expected).Any()&&digests.Values.All(d=>Digest(d)));
        if(Directory.Exists(root))
        {
            RequireSample(!File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint));
            foreach(var name in Directory.EnumerateFileSystemEntries(root))
                RequireSample(File.Exists(name)&&expected.Contains(Path.GetFileNameWithoutExtension(name))&&
                    Path.GetExtension(name)==".json"&&!File.GetAttributes(name).HasFlag(FileAttributes.ReparsePoint));
        }
        var entries=new Dictionary<string,Inventory>(StringComparer.Ordinal);
        bool complete=initial.Initial!=null;
        DateTimeOffset previous=DateTimeOffset.MinValue;
        foreach(string slot in expected)
        {
            string path=Path.Combine(root,slot+".json");
            if(!File.Exists(path)){complete=false;continue;}
            var raw=ReadBytes(path);
            RequireSample(raw.Length<=32768);
            string digest=Hash(raw);
            if(!digests.TryGetValue(slot,out string? recorded))complete=false;
            else RequireSample(digest==recorded);
            if(slot=="before"&&initial.Initial!=null)RequireSample(digest==initial.Initial);
            // A missing permission can result in a partial snapshot. A fault
            // in any other phase must still take priority over that gap.
            using var doc=JsonDocument.Parse(raw);
            var result=doc.RootElement;
            int code=result.GetProperty("code").GetInt32();
            RequireSample(code is 0 or 2&&result.GetProperty("failed").GetArrayLength()==0);
            if(code==2){complete=false;continue;}
            Inventory sample=lab.Android?Decode<AndroidSample>(raw):Decode<WindowsSample>(raw);
            var at=sample.Utc.ToUnixTimeSeconds();
            string phase=slot is "before" or "after"?slot:"active";
            string kind=initial.Kind=="physical-device"?"physical-test-device-declared":initial.Kind;
            RequireSample(sample.Code==0&&sample.Failed.Length==0&&sample.Incomplete.Length==0&&
                sample.Scope=="installed-observation-v1"&&sample.Phase==phase&&sample.Utc>previous&&
                at>=plan.Build.Started&&at<=trace.Ended&&sample.Run==plan.Build.Run&&sample.Environment==initial.Environment&&
                sample.Platform==lab.Platform&&sample.Abi==lab.Abi&&sample.Mode==lab.Mode&&sample.Kind==kind&&
                sample.Files.Count==initial.Before.Count&&initial.Before.All(p=>sample.Files.GetValueOrDefault(p.Key)==p.Value));
            previous=sample.Utc;
            entries.Add(slot,sample);
        }
        var pids=new Dictionary<string,int>(StringComparer.Ordinal);
        if(lab.Android)complete&=AndroidInventory(plan,trial,entries,pids);
        else complete&=WindowsInventory(plan,lab,entries,pids);
        RequireSample(pids.Values.Distinct().Count()==pids.Count);
        bool Match(string key,params string[] order)
        {
            var row=trace.Rows.SingleOrDefault(r=>r.Key==key);
            if(row==null)return false;
            for(int i=0;i<row.Events.Length&&i<order.Length;i++)
                if(pids.TryGetValue(order[i],out var pid))RequireSample(row.Events[i].Pid==pid);
            return row.Events.Length==order.Length;
        }
        if(lab.Android)
        {
            complete&=Match("T01","factory","b","restart-b","builtin");
            complete&=Match("T10","a","b","restart-b","back-a");
        }
        else complete&=Match("T01","a","b","restart-b","back-a");
        return complete;
    }
    static bool WindowsInventory(Plan plan,Lab lab,Dictionary<string,Inventory> entries,Dictionary<string,int> pids)
    {
        WindowsSample? start=null;
        bool complete=true;
        foreach(var (slot,snapshot) in entries)
        {
            var item=(WindowsSample)snapshot;
            start??=item;
            bool active=item.Phase=="active",tunnel=lab.Mode is "service" or "admin";
            RequireSample(item.Port is >=1024 and <=65535&&item.Port==start.Port&&Digest(item.Proxy)&&Digest(item.Nrpt)&&
                item.TunInterfaces>=0&&item.TunRoutes>=0&&item.Service?.Version==start.Service?.Version&&
                (item.Service?.Bound==true)==item.Files.ContainsKey("service"));
            if(item.Service is {} svc)
                RequireSample(lab.Mode!="admin"&&svc.Pid>=0&&svc.Running==(svc.Pid!=0)&&
                    (!svc.Bound||svc.System&&Version.TryParse(svc.Version,out _)));
            if(!active)
            {
                RequireSample(item.Worker==null&&item.Listener.Tcp.Length==0&&item.Listener.Udp.Length==0);
                if(item.Proxy!=start.Proxy||item.Nrpt!=start.Nrpt||item.TunInterfaces!=start.TunInterfaces||
                   item.TunRoutes!=start.TunRoutes||item.ProxyTargetsPort||item.TunInterfaces>0)complete=false;
                continue;
            }
            var image=plan.Images[slot is "a" or "back-a"?"A":"B"];
            var w=item.Worker??throw new InvalidDataException("Missing installed worker");
            RequireSample(w.Pid>0&&w.Parent>0&&w.Parent!=w.Pid&&w.Sha256==image.Binary&&w.Tag==image.Version&&
                w.Archive==image.Artifact&&w.Store==(tunnel?lab.Mode:"desktop")&&
                w.Owner==(lab.Mode=="service"?"system":"bound-user")&&
                item.Listener.Tcp.SequenceEqual([w.Pid])&&item.Listener.Udp.SequenceEqual([w.Pid]));
            if(lab.Mode=="service")RequireSample(item.Service is {Bound:true,System:true,Running:true}&&item.Service.Pid==w.Parent);
            else RequireSample(item.Service?.Pid!=w.Parent);
            if(tunnel)RequireSample(item.TunInterfaces>0&&item.TunRoutes>0);
            else RequireSample(item.TunInterfaces==0&&item.TunRoutes==start.TunRoutes);
            if(lab.Mode=="system")RequireSample(item.ProxyTargetsPort&&item.Proxy!=start.Proxy);
            else RequireSample(!item.ProxyTargetsPort&&item.Proxy==start.Proxy);
            pids.Add(slot,w.Pid);
        }
        return complete;
    }

    static void CheckApk(Apk apk,string name,int uid,string abi,string binary)
    {
        var disk=apk.Installed;
        InstalledFile[] files=[disk.Apk,disk.Core,disk.Bridge];
        RequireSample(apk.Package==name&&apk.Uid==uid&&apk.Abi==abi&&apk.Code>0&&apk.OtherChildren==0&&
            apk.Sha256==disk.Apk.Sha256&&binary==disk.Core.Sha256&&
            files.All(f=>Digest(f.Sha256)&&f.Logical is >0 and <=1073741824&&f.Allocated is >0 and <=2147483648L)&&
            files.Sum(f=>f.Logical)==disk.Logical&&files.Sum(f=>f.Allocated)==disk.Allocated);
    }
    static bool AndroidInventory(Plan plan,AfterTrial trial,Dictionary<string,Inventory> entries,Dictionary<string,int> pids)
    {
        AndroidSample? start=null;
        var releases=new Dictionary<string,Apk>();
        foreach(var (slot,snapshot) in entries)
        {
            var item=(AndroidSample)snapshot;
            start??=item;
            string suffix=start.Kind=="emulator"?".sandbox":start.Main.Package=="app.oneclash.dev"?".dev":"";
            var host=item.Main;
            CheckApk(host,"app.oneclash"+suffix,trial.DeviceUid,plan.Build.Abi,plan.Images["A"].Binary);
            bool active=item.Phase=="active",builtin=slot is "factory" or "builtin";
            RequireSample(item.Api>=28&&item.Api==start.Api&&host.Sha256==plan.Build.Host&&host.Code==start.Main.Code&&
                host.Version==start.Main.Version&&host.Installed==start.Main.Installed&&
                item.Peer==new Peer("app.oneclash.fixture",trial.PeerUid)&&
                item.TunnelService==active&&item.Foreground==active&&host.Workers.Length==(builtin?1:0));
            if(!active){RequireSample(item.Component==null&&item.Owner==null);continue;}
            var update=item.Component??throw new InvalidDataException("Missing installed component");
            string release=slot switch{"factory" or "a"=>"first","back-a"=>"recovery",_=>"second"};
            var image=plan.Images[release=="second"?"B":"A"];
            CheckApk(update,"app.oneclash.core.mihomo"+suffix,trial.ComponentUid,plan.Build.Abi,image.Binary);
            RequireSample(item.Owner==(builtin?"builtin":"component")&&update.Workers.Length==(builtin?0:1)&&update.Version==image.Version);
            if(releases.TryGetValue(release,out var old))
                RequireSample(old.Code==update.Code&&old.Sha256==update.Sha256&&old.Installed==update.Installed);
            else releases.Add(release,update);
            var child=(builtin?host:update).Workers.Single();
            RequireSample(child.Pid>0&&child.Parent>0&&child.Pid!=child.Parent);
            pids.Add(slot,child.Pid);
        }
        var versions=new[]{"first","second","recovery"}.Where(releases.ContainsKey).Select(key=>releases[key]).ToArray();
        RequireSample(versions.Select(a=>a.Sha256).Distinct().Count()==versions.Length);
        for(int i=1;i<versions.Length;i++)RequireSample(versions[i].Code>versions[i-1].Code);
        return entries.TryGetValue("b",out var b)&&entries.TryGetValue("restart-b",out var restart)&&
            (restart.Utc-b.Utc).TotalSeconds>=trial.DeviceSeconds;
    }
}
