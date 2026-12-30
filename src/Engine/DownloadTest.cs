namespace OneClash.Engine;

internal sealed record ResponseComparison(int? Before,int? During,int Samples,int Attempts);
internal sealed record Transfer(long Bytes,TimeSpan Elapsed,ResponseComparison? Responses=null)
{
    public double BytesPerSecond=>Bytes/Math.Max(.001,Elapsed.TotalSeconds);
}

internal static class DownloadTest
{
    public const string DefaultAddress="https://speed.cloudflare.com/__down?bytes=5242880";

    // A probe has only an authenticated controller. It retains the source,
    // DNS dependencies, dialer groups and pins without opening a mixed port.
    public static async Task<BenchmarkReport> Execute(CorePackage package,Preferences settings,Profile profile,
        BenchmarkPlan plan,Action<BenchmarkProgress>? progress,CancellationToken token,IReadOnlyDictionary<string,string>? proofs=null)
    {
        plan.Validate();
        var dir=Bootstrap.CheckDirectory();
        try
        {
            var scratch=new Vault(dir);
            var engine=package.Bundled?package:new CorePackage(scratch);
            await using var probe=await CoreSession.Start(engine,scratch,new Journal(),profile,settings,true,token,measurement:true);
            return await probe.Measure(plan,progress,token,proofs);
        }
        finally {await Task.Run(()=>Bootstrap.CleanupTemp(dir));}
    }

    // The single-node command and the batch UI use the same measured bytes.
    public static async Task<Transfer> Run(CorePackage package,Preferences settings,Profile profile,Node node,
        string address,CancellationToken token,bool compare=false)
    {
        if(node.BuiltIn||node.Group)throw new UserError("请选择一个独立节点测速。");
        const long cap=5*BenchmarkPlan.MiB;
        var report=await Execute(package,settings,profile,new BenchmarkPlan([node.RouteKey],address,settings.TestUrl,
            cap,cap,Math.Min(settings.Timeout,15000),!compare),null,token);
        var row=report.Rows.Single();
        if(row.Status is not ("ok" or "short"))throw new UserError(row.Message);
        static int? Rounded(double? value)=>value.HasValue?Math.Max(1,(int)Math.Round(value.Value)):null;
        ResponseComparison? comparison=compare?new(Rounded(row.Idle.Median),Rounded(row.Loaded.Median),
            row.Loaded.Valid,row.Loaded.Attempts):null;
        return new(row.Bytes,TimeSpan.FromMilliseconds(row.Elapsed),comparison);
    }
}
