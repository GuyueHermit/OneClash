namespace OneClash.Engine;

// Only the sealed process input contains credentials. It goes to stdin exactly once.
// Native MRS files stay in the private, leased directory for this process.
internal sealed partial record EnginePlan(Catalog Catalog,string Text,int Port,int Api,string Secret)
{
    internal bool Probe {get;init;}
    internal bool Targeted {get;init;}
    internal string Mode {get;init;}="rule";
    internal bool Capture {get;init;}
    internal bool Identify {get;init;}
    internal IReadOnlyDictionary<string,byte[]>? Resources {get;init;}
    internal bool ReparseTrust {get;init;}
    internal async Task WriteResourcesAsync(string dir,CancellationToken ct)
    {
        if(Resources==null)return;
        foreach(var (name,bytes) in Resources)
        {
            if(!Regex.IsMatch(name,@"\Aset-[0-9a-f]{64}\.mrs\z"))throw Unsupported("本地规则文件名");
            await using var file=new FileStream(Path.Combine(dir,name),FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
            await file.WriteAsync(bytes,ct);
        }
    }
    internal static UserError Unsupported(string where,bool incompatible=false)=>
        new($"此内核不能安全应用「{where}」，已保留原配置。"){Incompatible=incompatible};
}
