using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OneClash.Tests;

// No pass count or expected case list comes from the result under test.
// Plans are frozen before the first execution, then checked by their
// independently retained SHA-256. JSON and Markdown share one verdict.
internal static partial class MihomoEvidence
{
    internal sealed record Build(string Run,string Commit,string Changes,string Host,string Driver,
        string Platform,string Abi,string Mode,string Scope,long Started,bool Synthetic);
    internal sealed record Image(string Version,string Artifact,string Binary);
    internal sealed record Fixture(string Id,string Source,string Input,string Snapshot);
    internal sealed record Plan(Build Build,Dictionary<string,Image> Images,Dictionary<string,Fixture> Fixtures)
    {
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
        public Installed? Installation {get;init;}
        public Dictionary<string,Fixture> Variants {get;init;}=[];
        public string Cases=>Hash(Serialize(Expected(Build.Scope).Values));
    }
    internal sealed record DelayPair(int Delay,long Incumbent,long Challenger,bool Held);
    internal sealed record HealthWindow(DelayPair[] Attempts,long HeldMs,bool Retained,int Checks,int FirstBefore,int FirstAfter,int OtherBefore,int OtherAfter)
    {
        internal bool Verified()
        {
            if(Attempts is not {Length:>=1 and <=12}||HeldMs is <10200 or >=67000||
                !Retained||Checks<3||Checks>HeldMs/250+1||FirstBefore<1||FirstBefore!=FirstAfter||OtherBefore<1||OtherBefore!=OtherAfter)
                return false;
            int delay=64;
            for(int i=0;i<Attempts.Length;i++)
            {
                var p=Attempts[i];
                if(p==null||p.Delay!=delay||p.Incumbent is <1 or >65535||p.Challenger is <1 or >65535)return false;
                int difference=(int)(p.Incumbent-p.Challenger);
                if(difference is >0 and <=15)return p.Held&&i==Attempts.Length-1;
                delay=Math.Clamp(delay+Math.Clamp(difference-8,-10,10),12,100);
            }
            return false;
        }
    }
    internal sealed record Event(string Role,string Binary,int Pid,string Runtime,string Id,string Path,string Seen,
        int Wrong,int UnexpectedDirect,bool Owner)
    {
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
        public HealthWindow? Health {get;init;}
    }
    internal sealed record Requests(int Head,int Get,int Conditional,int Background,int Geo,int Provider,int Rule)
    {
        public static readonly Requests None=new(0,0,0,0,0,0,0);
    }
    internal sealed record Observation(string Key,string Plan,Fixture Fixture,string State,string Proof,string Reason,
        long ElapsedMs,Requests Requests,Dictionary<string,bool> Checks,Event[] Events)
    {
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
        public TransportLog? Transport {get;init;}
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
        public LoadSample? Load {get;init;}
    }
    internal sealed record Trace(string Run,string Plan,long Ended,bool Finished,bool? Clean,Observation[] Rows)
    {
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
        public AfterTrial? Trial {get;init;}
        internal bool InstalledVerified {get;init;}
    }
    internal sealed record Requirement(string Key,string Sample,string[] Steps,string[] Assertions);
    internal sealed record Verdict(int Code,int Required,int Passed,string[] Failed,string[] Incomplete)
    {
        public string Status=>Code switch{0=>"passed",1=>"failed",_=>"incomplete"};
    }

    internal static readonly JsonSerializerOptions Format=new()
    {
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,WriteIndented=true,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters=true,RespectNullableAnnotations=true,AllowDuplicateProperties=false,MaxDepth=32
    };
    internal static string Hash(byte[] data)=>Convert.ToHexStringLower(SHA256.HashData(data));
    internal static string FileHash(string path)
    {
        using var file=File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(file));
    }
    internal static byte[] Serialize<T>(T data)=>JsonSerializer.SerializeToUtf8Bytes(data,Format);
    internal static string Identity(Plan plan)=>Hash(Serialize(plan));
    internal static bool Digest(string? value,int size=64)=>value is not null&&value.Length==size&&
        value.All(char.IsAsciiHexDigitLower)&&value.Any(c=>c!='0');
    internal static string Ticket()=>Guid.NewGuid().ToString("N");
    static bool Safe(string? value)=>value is {Length:>0 and <=96}&&value.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_' or '.');

    internal static Dictionary<string,Requirement> Expected(string scope)
    {
        var result=new Dictionary<string,Requirement>(StringComparer.Ordinal);
        void Add(string name,string sample,string steps,string claims)
        {
            string[] Split(string s)=>s.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            result.Add(name,new(name,sample,Split(steps),Split(claims)));
        }
        Labs.TryGetValue(scope,out var lab);
        if(lab!=null)InstalledCases(lab,Add);
        if(scope=="profiles"||lab?.Templates==true)
        {
            foreach(string sample in ProfileOracle.Hashes.Keys)
            {
                foreach(string role in new[]{"A","B"})
                {
                    string id=sample+"/"+role;
                    Add("full/"+id,sample,$"{role}.proxy {role}.direct {role}.deny",
                        "accepted started layout rules mrs dns pin snapshot process");
                    foreach(string leaf in ProfileOracle.Keys(sample))
                        Add("leaf/"+id+"/"+leaf,sample,role+".proxy","identity native whole-profile selected isolated target");
                    Add("dns/"+id,sample,$"{role}.proxy {role}.direct",
                        "bootstrap proxy-node lan domestic steam-download steam-rest default a aaaa fake-ip ipv6 question answer");
                    Add("process/"+id,sample,$"{role}.proxy {role}.direct",
                        "original-process control-process same-target rule-hit local steam domestic geosite geoip-miss precedence");
                    Add("reject/"+id,sample,$"{role}.deny {role}.deny {role}.proxy {role}.direct"+(sample=="full"?$" {role}.deny":""),
                        "ads priority positive-control no-leak rule-hit"+(sample=="full"?" https-udp":""));
                    Add("health/"+id,sample,$"{role}.proxy {role}.proxy {role}.proxy {role}.proxy {role}.proxy {role}.proxy",
                        "default all off explicit endpoint interval timeout order tolerance failure recovery manual excluded-silent");
                }
                Add("switch/"+sample,sample,"A.proxy B.proxy B.proxy A.proxy",
                    "same-profile same-snapshot headers groups preferences pins rules schedule history restart rollback");
            }
        }
        if(scope=="selection"||lab?.Templates==true)
        {
            Add("S01","mixed","A.proxy A.proxy B.proxy B.proxy B.proxy B.proxy B.proxy","five two disabled-silent restored-five favorites");
            Add("S02","mixed","","disabled filter keyboard touch batch retry detail no-probe history restored");
            Add("S03","automatic","A.proxy B.proxy","order default all off explicit direct nested restricted silent");
            Add("S04","invalid","A.proxy A.proxy","zero invalid-pin nested nested-filter dns chain authentication certificate previous-active");
            Add("S05","route","A.proxy B.proxy B.proxy A.proxy","bindings sealed offline race missing corrupt no-change refresh");
        }
        if(scope=="upgrade")
        {
            Add("upgrade/ordinary","route","A.proxy B.proxy B.proxy A.proxy","factory trust staged first-request restart rollback no-rebuild history-B history-restart history-A usage-restart usage-A");
            Add("upgrade/recovery","route","A.proxy A.proxy A.proxy","port-conflict candidate-crash previous-live ownership");
        }
        if(scope=="first")
        {
            foreach(string role in new[]{"A","B"})
                for(int n=0;n<500;n++)Add($"first/{role}/{n:D3}","route",role+".proxy","cold early-receiver released");
        }
        if(scope=="load")
        {
            foreach(string role in new[]{"A","B"})
                Add("load/"+role,"large",role+".proxy "+role+".proxy "+role+".proxy",
                    "sources directory viewport interruptions offline released");
        }
        if(scope=="transport")
        {
            foreach(string role in new[]{"A","B"})
            {
                Add("tcp/"+role,"wire-"+role,role+".proxy "+role+".proxy","same-port time-wait no-timeout positive-control");
                Add("udp/"+role,"wire-"+role,role+".proxy "+role+".proxy","same-port fake-ip ordered source slow fast shared3478 mixed-ports distinct non443 real-ip policy-control policy-mixed");
            }
        }
        if(scope=="probes")
        {
            foreach(string role in new[]{"A","B"})
            {
                Add("probe/"+role,"route",role+".proxy "+role+".proxy","isolated concurrency budget latency download combined cancel unchanged");
                Add("usage/"+role,"route",role+".proxy "+role+".direct","watermark restart attribution reset excluded daily migration");
            }
        }
        if(result.Count==0)throw new ArgumentException("Unrecognized test scope");
        return result;
    }
    internal static Verdict Evaluate(Plan plan,string expected,Trace trace,bool selfTest=false)
    {
        var context=plan.Build;
        var required=Expected(context.Scope);
        var failed=new HashSet<string>(StringComparer.Ordinal);
        var missing=required.Keys.ToHashSet(StringComparer.Ordinal);
        var complete=new HashSet<string>(StringComparer.Ordinal);
        var entries=new HashSet<string>(StringComparer.Ordinal);
        var packets=new HashSet<string>(StringComparer.Ordinal);
        var binding=Identity(plan);
        if(!Digest(expected)||binding!=expected||trace.Plan!=expected||trace.Run!=context.Run||
           !Digest(context.Run,32)||!Digest(context.Commit,40)||!Digest(context.Changes)||
           !Digest(context.Host)||!Digest(context.Driver)||context.Synthetic&&!selfTest)
            failed.Add("run-or-build-mismatch");
        bool valid=context.Platform switch
        {
            "Windows"=>context.Abi is "x64" or "arm64"&&context.Mode is "local" or "system" or "service" or "admin",
            "Android"=>context.Abi is "arm64-v8a" or "armeabi-v7a" or "x86_64"&&
                context.Mode is "builtin" or "component" or "emulator-builtin" or "emulator-component",
            _=>false
        };
        if(!valid)failed.Add("unexpected-platform");
        if(context.Started<=0||trace.Ended<context.Started||trace.Ended>DateTimeOffset.UtcNow.ToUnixTimeSeconds()+300||
           trace.Ended-context.Started>7*86400)failed.Add("invalid-period");
        bool installedGap=Labs.ContainsKey(context.Scope)&&!trace.InstalledVerified;
        if(installedGap)missing.Add("installed-evidence");
        if(!trace.Finished)missing.Add("unfinished");
        if(trace.Clean==false)failed.Add("cleanup");
        if(trace.Clean==null)missing.Add("cleanup");
        var wanted=required.Values.Select(r=>r.Sample).ToHashSet();
        var ids=new HashSet<string>(StringComparer.Ordinal);
        foreach(var (k,f) in plan.Fixtures)
        {
            if(!wanted.Contains(k)||f==null||!Digest(f.Id,32)||!ids.Add(f.Id)||!Digest(f.Input)||!Digest(f.Snapshot)||
                !Digest(f.Source)||ProfileOracle.Hashes.TryGetValue(k,out var source)&&source!=f.Source)failed.Add("fixture-mismatch");
        }
        foreach(string name in wanted.Except(plan.Fixtures.Keys))missing.Add("fixture/"+name);
        var variants=new HashSet<string>(StringComparer.Ordinal);
        if(context.Scope=="profiles"||Labs.GetValueOrDefault(context.Scope)?.Templates==true)
            foreach(string sample in ProfileOracle.Hashes.Keys)
                foreach(string policy in new[]{"all","off","anytls,hy2,https"})variants.Add(sample+"/"+policy);
        foreach(var (name,variant) in plan.Variants)
            if(!variants.Remove(name)||variant==null||!Digest(variant.Id,32)||!ids.Add(variant.Id)||
                !Digest(variant.Input)||!Digest(variant.Snapshot)||variant.Source!=ProfileOracle.Hashes[name.Split('/')[0]])
                failed.Add("variant-mismatch");
        foreach(string name in variants)missing.Add("variant/"+name);
        foreach(var (key,image) in plan.Images)
            if(key is not ("A" or "B")||image==null||!Digest(image.Artifact)||!Digest(image.Binary)||
                image.Version==null||!Regex.IsMatch(image.Version,@"\Av(0|[1-9]\d{0,4})\.(0|[1-9]\d{0,4})\.(0|[1-9]\d{0,4})\z",RegexOptions.NonBacktracking))
                failed.Add("unexpected-image");
        foreach(string name in new[]{"A","B"}.Except(plan.Images.Keys))missing.Add("image/"+name);
        if(plan.Images.GetValueOrDefault("A") is {} a&&plan.Images.GetValueOrDefault("B") is {} b&&
            !failed.Contains("unexpected-image")&&(a.Binary==b.Binary||a.Artifact==b.Artifact||
            Version.Parse(a.Version[1..])>=Version.Parse(b.Version[1..])))failed.Add("identical-or-reversed-images");
        foreach(var row in trace.Rows)
        {
            if(row?.Key==null||!required.TryGetValue(row.Key,out var rule)){failed.Add("unexpected-case");continue;}
            string key=row.Key;
            if(!entries.Add(key)||row.Plan!=binding||row.ElapsedMs<0||row.Fixture==null||
               row.Fixture!=plan.Fixtures.GetValueOrDefault(rule.Sample)||row.Requests!=Requests.None||
               row.Checks==null||row.Events==null||row.Checks.Values.Any(flag=>!flag)||!Safe(row.Reason))
            {failed.Add(key);continue;}
            if(row.State=="failed"){failed.Add(key);continue;}
            if(rule.Sample.StartsWith("wire-",StringComparison.Ordinal))
            {
                if(row.Transport==null)continue;
                var actual=TransportChecks(row.Transport,key.StartsWith("tcp/",StringComparison.Ordinal));
                if(actual.Any(pair=>!pair.Value||!row.Checks.GetValueOrDefault(pair.Key))||
                    row.Checks.Keys.Except(actual.Keys).Any())failed.Add(key);
                if(!TransportComplete(row.Transport))continue;
            }
            else if(row.Transport!=null)failed.Add(key);
            if(context.Scope=="load")
            {
                if(row.Load==null)continue;
                if(!ConfirmLoad(row.Load,row.Events))failed.Add(key);
            }
            else if(row.Load!=null)failed.Add(key);
            if(row.State is not ("passed" or "incomplete")||row.Proof is not
                ("observed" or "limited" or "isolated" or "build" or "validation" or "preflight" or "unrun"))
            {failed.Add(key);continue;}
            bool partial=row.State=="incomplete"||row.Proof is "build" or "validation" or "preflight" or "unrun";
            if(row.Proof is "limited" or "isolated"&&!key.StartsWith("leaf/",StringComparison.Ordinal))
            {failed.Add(key);continue;}
            var assertions=rule.Assertions.ToHashSet(StringComparer.Ordinal);
            if(row.Proof=="isolated")
            {
                if(row.Reason!="parser-rejected-no-contact"){failed.Add(key);continue;}
                assertions=["identity","target-rejected","not-selectable","no-probes","control-forwarded"];
            }
            if(row.Proof=="limited")assertions.Add("boundary-rejected");
            if(row.Checks.Keys.Except(assertions).Any()||row.Events.Length>rule.Steps.Length)
                failed.Add(key);
            bool health=key.StartsWith("health/",StringComparison.Ordinal);
            for(int i=0;i<row.Events.Length;i++)
            {
                if(i>=rule.Steps.Length)break;
                var point=row.Events[i];var pair=rule.Steps[i].Split('.');
                if(point?.Health is {} window)
                {
                    if(!health||i!=4||!window.Verified()||window.HeldMs>row.ElapsedMs)failed.Add(key);
                }
                else if(health&&i==4)partial=true;
                if(point==null||point.Role!=pair[0]||point.Path!=pair[1]||point.Pid<=0||!Digest(point.Binary)||
                    plan.Images.GetValueOrDefault(point.Role)?.Binary!=point.Binary||!point.Owner||
                    point.Wrong!=0||point.UnexpectedDirect!=0||!Digest(point.Runtime)||!Digest(point.Id,32)||
                    !packets.Add(point.Id)||(point.Path=="deny"?point.Seen!="":point.Seen!=point.Id))
                    failed.Add(key);
            }
            if(partial||assertions.Except(row.Checks.Keys).Any()||row.Events.Length<rule.Steps.Length)
                continue;
            if(row.ElapsedMs==0)failed.Add(key);
            if((key.StartsWith("full/",StringComparison.Ordinal)||key=="upgrade/recovery"||rule.Sample.StartsWith("wire-",StringComparison.Ordinal))&&
               row.Events.Select(p=>(p.Pid,p.Runtime)).Distinct().Count()!=1)failed.Add(key);
            if((key.StartsWith("switch/",StringComparison.Ordinal)||key is "upgrade/ordinary" or "S05" or "T01" or "T08" or "T10")&&
               row.Events.Select(p=>p.Pid).Distinct().Count()!=4)failed.Add(key);
            if(!installedGap&&!failed.Contains(key)){complete.Add(key);missing.Remove(key);}
        }
        missing.ExceptWith(failed);
        complete.ExceptWith(failed);
        if(failed.Any(k=>!required.ContainsKey(k)))complete.Clear();
        return new(failed.Count>0?1:missing.Count>0?2:0,required.Count,complete.Count,
            failed.Order(StringComparer.Ordinal).ToArray(),missing.Order(StringComparer.Ordinal).ToArray());
    }

    internal static Build Current(string suite,string mode="local")
    {
        var id=Environment.GetEnvironmentVariable("ONECLASH_CODE_SHA")??"";
        var delta=Environment.GetEnvironmentVariable("ONECLASH_DIFF_SHA")??"";
        if(!Digest(id,40)||!Digest(delta))throw new InvalidOperationException("Source identity unavailable");
        return new(Ticket(),id,delta,FileHash(typeof(OneClash.Engine.Client).Assembly.Location),
            FileHash(typeof(Program).Assembly.Location),"Windows",System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture
                .ToString().ToLowerInvariant(),mode,suite,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),false);
    }
    internal static T Read<T>(string path)=>Decode<T>(ReadBytes(path));
    internal static void Save(string path,byte[] bytes)
    {
        string dest=Path.GetFullPath(path);
        for(var d=new DirectoryInfo(Path.GetDirectoryName(dest)!);d!=null;d=d.Parent)
            if(d.Exists&&d.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException("Linked evidence path");
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        using var file=new FileStream(dest,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        file.Write(bytes);file.Flush(true);
    }
    internal static int Report(string folder,Plan plan,string bound,Trace trace)
    {
        var result=Evaluate(plan,bound,trace);
        var cases=Expected(plan.Build.Scope);
        var summary=new StringBuilder();
        summary.AppendLine("# OneClash · Mihomo 证据核对").AppendLine();
        summary.AppendLine($"计划 SHA-256 \u0060{(Digest(bound)?bound:"invalid")}\u0060");
        summary.AppendLine().AppendLine($"通过 {result.Passed}/{result.Required}，失败 {result.Failed.Length}，未完成 {result.Incomplete.Length}，退出码 {result.Code}。");
        var rows=trace.Rows.Where(r=>r!=null&&r.Key!=null).GroupBy(r=>r.Key).Where(g=>g.Count()==1)
            .ToDictionary(g=>g.Key,g=>g.Single());
        if(Safe(plan.Build.Platform)&&Safe(plan.Build.Abi)&&Safe(plan.Build.Mode)&&Safe(plan.Build.Scope))
            summary.AppendLine().AppendLine($"范围 {plan.Build.Scope} · {plan.Build.Platform} {plan.Build.Abi} · {plan.Build.Mode}");
        if(Digest(plan.Build.Commit,40))summary.AppendLine().AppendLine("源码 `"+plan.Build.Commit+"`");
        if(Digest(plan.Build.Host))summary.AppendLine().AppendLine("宿主 SHA-256 `"+plan.Build.Host+"`");
        foreach(string role in new[]{"A","B"})
            if(plan.Images.GetValueOrDefault(role) is Image img&&Safe(img.Version)&&Digest(img.Binary))
                summary.AppendLine().AppendLine($"{role} {img.Version} · `{img.Binary}`");
        summary.AppendLine().AppendLine("|用例|状态|证据类型|原因|耗时 ms|").AppendLine("|---|---|---|---|---:|");
        bool invalid=result.Failed.Any(f=>!cases.ContainsKey(f));
        var items=new SortedDictionary<string,string>(StringComparer.Ordinal);
        var evidence=new SortedDictionary<string,object>(StringComparer.Ordinal);
        var leaves=new Dictionary<string,int>{{"observed",0},{"limited",0},{"isolated",0}};
        foreach(string key in cases.Keys.Order(StringComparer.Ordinal))
        {
            string state=invalid?"invalid-run":result.Failed.Contains(key)?"failed":result.Incomplete.Contains(key)?"incomplete":"passed";
            items.Add(key,state);
            var row=rows.GetValueOrDefault(key);
            string reason=row!=null&&Safe(row.Reason)?row.Reason:"-";
            string proof=row!=null&&Safe(row.Proof)?row.Proof:"-";
            if(state=="passed"&&key.StartsWith("leaf/",StringComparison.Ordinal))leaves[proof]++;
            long ms=row?.ElapsedMs??0;
            evidence.Add(key,new{state,proof,reason,ms,load=state=="passed"?row?.Load:null,
                health=state=="passed"?row?.Events.ElementAtOrDefault(4)?.Health:null});
            summary.AppendLine($"|{key}|{state}|{proof}|{reason}|{ms}|");
        }
        foreach(string key in result.Failed.Concat(result.Incomplete).Where(k=>!items.ContainsKey(k)))
            summary.AppendLine($"|{key}|{(result.Failed.Contains(key)?"failed":"incomplete")}|-|-|-|");
        if(plan.Build.Scope=="load"){
            summary.AppendLine().AppendLine("两组各 10,500 节点。首屏在独立预检后计时。峰值为进程自启动以来的工作集，单位 MiB。");
            summary.AppendLine().AppendLine("|用例|阶段|就绪 ms|首屏 ms|筛选 ms|宿主 / 内核 CPU ms|宿主 / 内核峰值|句柄|密封 / 会话字节|");
            summary.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|---:|");
            foreach(var (key,value) in items)
                if(value=="passed"&&rows[key].Load is {} load)
                    foreach(var phase in load.Phases)
                        summary.AppendLine($"|{key}|{phase.Action}|{phase.ReadyMs}|{load.Screen.FirstPageMs}|{load.Screen.FilterMs}|{phase.HostCpuMs} / {phase.WorkerCpuMs}|{phase.HostPeak>>20} / {phase.WorkerPeak>>20}|{phase.HostHandles} / {phase.WorkerHandles}|{phase.SealedBytes} / {phase.RuntimeBytes}|");
        }
        if(cases.Keys.Any(key=>key.StartsWith("health/",StringComparison.Ordinal)))
        {
            summary.AppendLine().AppendLine("|自动优选|校准次数|原线路 / 比较线路 ms|持续观察 ms|观察次数|区间内业务编号|");
            summary.AppendLine("|---|---:|---:|---:|---:|---|");
            foreach(var (key,state) in items)
                if(state=="passed"&&key.StartsWith("health/",StringComparison.Ordinal)&&rows[key].Events[4] is {Health:{} window} check)
                {
                    var chosen=window.Attempts[^1];
                    summary.AppendLine($"|{key}|{window.Attempts.Length}|{chosen.Incumbent} / {chosen.Challenger}|{window.HeldMs}|{window.Checks}|{check.Id}|");
                }
        }
        if(leaves.Values.Sum()!=0)summary.AppendLine().AppendLine($"协议实转 {leaves["observed"]}，受限实转 {leaves["limited"]}，确定拒绝并隔离 {leaves["isolated"]}。");
        Save(Path.Combine(folder,"report.json"),Serialize(new{plan=Digest(bound)?bound:"invalid",result,items,leaves,evidence}));
        Save(Path.Combine(folder,"report.md"),Encoding.UTF8.GetBytes(summary.ToString().ReplaceLineEndings("\n")));
        Console.WriteLine($"{plan.Build.Scope} {result.Status} {result.Passed}/{result.Required} exit={result.Code}");
        return result.Code;
    }
    // The same reader is used by a single verification and by the aggregate.
    // Never accept a previous report's counters, labels or verdict as input.
    private sealed record Input(Plan Plan,string Bound,Trace Trace,string? Matrix,string? TraceHash,string Journal);
    internal static byte[] ReadBytes(string path)
    {
        string full=Path.GetFullPath(path);
        for(var d=new DirectoryInfo(Path.GetDirectoryName(full)!);d!=null;d=d.Parent)
            if(d.Exists&&d.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException("Linked input");
        var file=new FileInfo(full);
        if(File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException("Linked evidence");
        using var stream=new FileStream(full,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length is <2 or >64*1024*1024)throw new InvalidDataException("Invalid evidence length");
        var raw=new byte[stream.Length];stream.ReadExactly(raw);
        if(stream.ReadByte()!=-1)throw new InvalidDataException();
        return raw;
    }
    private static T Decode<T>(byte[] data)=>JsonSerializer.Deserialize<T>(data,Format)??throw new InvalidDataException();
    private static Input Load(string folder,string? scope=null,string? expected=null)
    {
        var raw=ReadBytes(Path.Combine(folder,"plan.json"));
        string bound=Hash(raw);
        var plan=Decode<Plan>(raw);
        var key=plan.Build.Scope;
        if(expected!=null&&expected!=bound||Identity(plan)!=bound||scope!=null&&scope!=key)
            throw new InvalidDataException("Evidence identity");
        var local=Current(key);
        Labs.TryGetValue(key,out var lab);
        if(lab==null)
        {
            if(!Suites.Contains(key)||plan.Installation!=null||!Program.ImagesMatch(plan.Images))
                throw new InvalidDataException("Unexpected desktop image");
        }
        else
        {
            if(!MatchInstalled(plan,lab))throw new InvalidDataException("Installed image mismatch");
            local=local with{Platform=lab.Platform,Abi=lab.Abi,Mode=plan.Build.Mode,Host=plan.Build.Host};
        }
        if(plan.Build!=local with{Run=plan.Build.Run,Started=plan.Build.Started})throw new InvalidDataException("Build mismatch");
        string matrix=Path.Combine(folder,"cases.json"),dataFile=Path.Combine(folder,"trace.json");
        string? cases=File.Exists(matrix)?Hash(ReadBytes(matrix)):null;
        if(cases!=null&&cases!=plan.Cases)throw new InvalidDataException("Case list mismatch");
        var partial=new List<Observation>();
        var journal=new SortedDictionary<string,string>(StringComparer.Ordinal);
        int budget=64*1024*1024,maximum=Expected(key).Count;
        foreach(string file in Directory.EnumerateFiles(folder,"progress-*.json").Order(StringComparer.Ordinal))
        {
            var part=ReadBytes(file);budget-=part.Length;
            if(budget<0)throw new InvalidDataException();
            var rows=Decode<Observation[]>(part);
            partial.AddRange(rows);
            string name=Path.GetFileName(file);
            if(rows.Length==0||rows.Length>50||partial.Count>maximum||name!=$"progress-{partial.Count:D5}.json")
                throw new InvalidDataException("Unexpected progress record");
            journal.Add(name,Hash(part));
        }
        Trace trace;
        string? traceHash=null;
        if(File.Exists(dataFile))
        {
            var data=ReadBytes(dataFile);
            traceHash=Hash(data);trace=Decode<Trace>(data);
            if(partial.Count!=0&&!Serialize(partial).SequenceEqual(Serialize(trace.Rows.Take(partial.Count))))
                throw new InvalidDataException("Final trace differs from recorded observations");
        }
        else trace=new(plan.Build.Run,bound,plan.Build.Started,false,null,[..partial]);
        if(lab==null&&trace.Trial!=null)throw new InvalidDataException("Unexpected installed result");
        // A missing matrix must not suppress a failure in the installed run.
        if(lab!=null)trace=trace with{InstalledVerified=TrialComplete(plan,trace,folder,lab)};
        if(cases==null)trace=trace with{Finished=false};
        return new(plan,bound,trace,cases,traceHash,Hash(Serialize(journal)));
    }
    internal static int Verify(string folder,string bound,string report)
    {
        try
        {
            if(!Digest(bound))return 1;
            if(!File.Exists(Path.Combine(folder,"plan.json"))||
                !Digest(Environment.GetEnvironmentVariable("ONECLASH_CODE_SHA"),40)||
                !Digest(Environment.GetEnvironmentVariable("ONECLASH_DIFF_SHA")))return 2;
            var input=Load(folder,expected:bound);
            return Report(report,input.Plan,input.Bound,input.Trace);
        }
        catch(Exception error) when(error is not OutOfMemoryException)
        {
            Console.Error.WriteLine("Evidence rejected ("+error.GetType().Name+")");return 1;
        }
    }
}
