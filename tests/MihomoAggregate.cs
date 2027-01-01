using System.IO;
using System.Text;
using System.Text.Json.Serialization;

namespace OneClash.Tests;

internal static partial class MihomoEvidence
{
    private sealed record Reference(string Run,string Plan,string? Cases,string? Trace,string Journal,
        string Host,string Platform,string Abi,string Mode,string? Environment);
    private sealed record Bundle(string Revision,string Tree,string Driver,Dictionary<string,Reference> Runs)
    {
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
        public SortedDictionary<string,Delivery>? Products {get;init;}
    }
    private sealed record ScopeRow(int Code,int Required,int Passed,int Failed,int Incomplete,string Reason);
    private static int MergeCodes(IEnumerable<int> values)
    {
        bool any=false,missing=false;
        foreach(int code in values)
        {
            any=true;
            if(code==2)missing=true;
            else if(code!=0)return 1;
        }
        return !any||missing?2:0;
    }
    internal static int Aggregate(string folder,string pinned,string output,bool release,string? directory=null)
    {
        var scopes=release?Suites.Concat(Labs.Keys).ToArray():Suites;
        var required=scopes.ToDictionary(scope=>scope,scope=>Expected(scope).Values.ToArray(),StringComparer.Ordinal);
        var results=new Dictionary<string,ScopeRow>(StringComparer.Ordinal);
        var packages=new Dictionary<string,Reference>(StringComparer.Ordinal);
        var plans=new Dictionary<string,Plan>(StringComparer.Ordinal);
        var seenRuns=new HashSet<string>(StringComparer.Ordinal);
        var seenEvents=new HashSet<string>(StringComparer.Ordinal);
        var issues=new SortedSet<string>(StringComparer.Ordinal);
        var gaps=new SortedSet<string>(StringComparer.Ordinal);
        var local=Current(release?"release":"desktop");
        string destination=Path.GetFullPath(output),root=Path.GetFullPath(folder);
        string relative=Path.GetRelativePath(root,destination);
        if(Directory.Exists(destination)&&Directory.EnumerateFileSystemEntries(destination).Any()||
           !Path.IsPathRooted(relative)&&!relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal))
            throw new IOException("Use a separate, empty evidence destination");
        Save(Path.Combine(destination,"cases.json"),Serialize(required));
        // The input is a dedicated set of run directories. Do not pick a
        // convenient subset from a tree with stale or unrecognized reports.
        if(Directory.Exists(root))
        {
            var names=Directory.GetFileSystemEntries(root);
            if(names.Any(f=>!scopes.Contains(Path.GetFileName(f),StringComparer.Ordinal)||
               !Directory.Exists(f)||File.GetAttributes(f).HasFlag(FileAttributes.ReparsePoint)))
                issues.Add("unexpected-root-entry");
        }
        foreach(string scope in scopes)
        {
            string source=Path.Combine(root,scope),report=Path.Combine(destination,scope);
            int count=required[scope].Length;
            ScopeRow Empty(int code,string why)=>new(code,count,0,code==1?1:0,count,why);
            if(!File.Exists(Path.Combine(source,"plan.json")))
            {
                results.Add(scope,Empty(2,"missing-plan"));continue;
            }
            try
            {
                var run=Load(source,scope);
                var b=run.Plan.Build;
                if(!seenRuns.Add(b.Run))throw new InvalidDataException("Duplicate run");
                var verdict=Evaluate(run.Plan,run.Bound,run.Trace);
                foreach(var row in run.Trace.Rows)
                    foreach(var token in row.Events)
                        if(!seenEvents.Add(token.Id))throw new InvalidDataException("Reused packet number");
                if(run.Plan.Installation!=null)plans.Add(scope,run.Plan);
                packages.Add(scope,new(b.Run,run.Bound,run.Matrix,run.TraceHash,run.Journal,b.Host,b.Platform,
                    b.Abi,b.Mode,run.Plan.Installation?.Kind));
                Report(report,run.Plan,run.Bound,run.Trace);
                results.Add(scope,new(verdict.Code,count,verdict.Passed,verdict.Failed.Length,verdict.Incomplete.Length,verdict.Status));
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                // No untrusted text from source files, subscriptions or paths.
                results[scope]=Empty(1,"invalid-input");
                Save(Path.Combine(report,"rejected.json"),Serialize(new{scope,reason="invalid-input",type=error.GetType().Name}));
            }
        }
        if(release&&!packages.Values.Any(item=>item.Environment=="physical-device"))gaps.Add("android-physical-device");
        var products=release?ProductFiles(root,directory,plans,seenRuns,issues,gaps):null;
        var reference=Serialize(new Bundle(local.Commit,local.Changes,local.Driver,packages){Products=products});
        string hash=Hash(reference);
        Save(Path.Combine(destination,"reference.json"),reference);
        if(pinned=="-")gaps.Add("independent-reference");
        else if(!Digest(pinned)||pinned!=hash)issues.Add("changed-reference");
        int code=MergeCodes(results.Values.Select(row=>row.Code).Append(issues.Count!=0?1:gaps.Count!=0?2:0));
        string scopeName=release?"release":"desktop";
        int passed=results.Values.Sum(v=>v.Passed),total=results.Values.Sum(v=>v.Required);
        string status=code==0?"passed":code==1?"failed":"incomplete";
        Save(Path.Combine(destination,"report.json"),Serialize(new{scope=scopeName,reference=hash,code,status,
            required=total,passed,issues,gaps,results}));
        var md=new StringBuilder().AppendLine(release?"# OneClash · 发布验收":"# OneClash · Windows 本地回归")
            .AppendLine().AppendLine("源码 `"+local.Commit+"`").AppendLine()
            .AppendLine("证据索引 SHA-256 `"+hash+"`").AppendLine()
            .AppendLine($"逐项有效 {passed}/{total}，汇总 {status}，退出码 {code}。")
            .AppendLine().AppendLine("|范围|通过|必测|失败|未完成|判定|")
            .AppendLine("|---|---:|---:|---:|---:|---|");
        foreach(var (scope,r) in results)
        {
            string title=packages.TryGetValue(scope,out var source)&&r.Reason!="invalid-input"?
                $"[{scope}]({scope}/report.md) · {source.Mode}":scope;
            md.AppendLine($"|{title}|{r.Passed}|{r.Required}|{r.Failed}|{r.Incomplete}|{r.Reason}|");
        }
        if(products!=null)
        {
            md.AppendLine().AppendLine("|待交付文件|字节|SHA-256|当前安装观测组数|")
                .AppendLine("|---|---:|---|---:|");
            foreach(var (name,p) in products)
                md.AppendLine($"|{name}|{p.Size}|`{p.Sha256}`|{p.Observations.Count}|");
            md.AppendLine().AppendLine("通用 APK 按各 ABI 对照专用包的代码、资源和原生库。安装观测与旧版冻结演练分别取证。");
        }
        foreach(string i in issues)md.AppendLine().AppendLine("核验失败 · "+i);
        foreach(string m in gaps)md.AppendLine().AppendLine("仍缺证据 · "+m);
        if(!release||code!=0)md.AppendLine().AppendLine("未达到正式发布条件。");
        Save(Path.Combine(destination,"report.md"),Encoding.UTF8.GetBytes(md.ToString().ReplaceLineEndings("\n")));
        Console.WriteLine($"Evidence reference SHA-256 {hash}");
        Console.WriteLine($"{scopeName} {status} {passed}/{total} exit={code}");
        return code;
    }
}
