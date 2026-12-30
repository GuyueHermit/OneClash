namespace OneClash.Engine;

internal sealed record ResponseSamples(double? Median,double? Jitter,int Valid,int Attempts,int Timeouts,int Failed,int Interrupted);
internal sealed record BenchmarkRow(string Name,ResponseSamples Idle,ResponseSamples Loaded,double? Delta,
    long Bytes,long Limit,double Elapsed,double? Mbps,double? MiBs,string Status)
{
    public int Valid=>Idle.Valid+Loaded.Valid;
    public int Attempts=>Idle.Attempts+Loaded.Attempts;
    public int Timeouts=>Idle.Timeouts+Loaded.Timeouts;
    public string Message=>Status switch
    {
        "ok"=>"完成","short"=>"数据不足","html"=>"返回网页","missing"=>"来源失效或非代理节点",
        "timeout"=>"下载超时","range"=>"分段响应不符","incomplete"=>"下载未完成",
        var text when text.StartsWith("HTTP ",StringComparison.Ordinal)=>text,
        _=>"请求失败"
    };
}

internal sealed record BenchmarkPlan(string[] Names,string Address,string Target,long Cap,long Budget,int Timeout,
    bool DownloadOnly=false)
{
    public const long MiB=1024*1024;
    public long Estimate=>Math.Min(Names.LongLength*Cap,Budget);
    public void Validate()
    {
        if(Names.Length is <1 or >256||Names.Any(string.IsNullOrWhiteSpace)||Names.Distinct().Count()!=Names.Length)
            throw new UserError("请选择 1 至 256 个独立节点，可先用搜索缩小范围。");
        if(Cap is <131072 or >32*MiB||Budget is <131072 or >128*MiB||Timeout is <200 or >15000)
            throw new UserError("测速预算或超时超出范围。");
        static void Check(string value,string label)
        {
            var url=SubscriptionSource.CheckUrl(value,label);
            if(Encoding.UTF8.GetByteCount(value)>4096||url.Fragment.Length!=0)
                throw new UserError(label+"最长 4096 字节，不能包含 # 片段。");
        }
        Check(Address,"下载地址");
        if(!DownloadOnly)Check(Target,"响应地址");
    }
}
internal sealed record BenchmarkProgress(BenchmarkRow? Item,long Used,long Reserved,int Finished,int Skipped,bool End);
internal sealed record BenchmarkReport(IReadOnlyList<BenchmarkRow> Rows,long Used,int Skipped);

internal sealed partial class Client
{
    public async Task<BenchmarkReport> Benchmark(string profileId,BenchmarkPlan plan,Action<BenchmarkProgress>? progress,
        CancellationToken ct=default)
    {
        if(Testing)throw new UserError("已有测速任务正在进行。");
        if(Active is not {} profile||profile.Id!=profileId||Changing)throw new UserError("订阅已变化，请重新选择测速节点。");
        plan.Validate();
        var targets=plan.Names.Select(n=>Catalog.Nodes.GetValueOrDefault(n)).ToList();
        if(targets.Any(n=>n==null||n.BuiltIn||n.Group))throw new UserError("测速节点已变化，请重新选择。");
        var prefs=Prefs;
        var scope=Samples;
        var rows=new List<BenchmarkRow>();
        long used=0;int skipped=0;
        using var test=CancellationTokenSource.CreateLinkedTokenSource(ct,_close.Token);
        _test=test;
        Tested=Unavailable=0;TestCount=plan.Names.Length;
        BeginDownload(plan);
        try
        {
            Changed?.Invoke();
            var result=await DownloadTest.Execute(Package,prefs,profile,plan,step=>
            {
                test.Token.ThrowIfCancellationRequested();
                if(_test!=test||!scope.Matches(this))throw new OperationCanceledException();
                if(step.Item is {} row)
                {
                    if(!RecordDownload(scope,row))throw new OperationCanceledException();
                    rows.Add(row);
                }
                used=step.Used;skipped=step.Skipped;
                Tested=step.Finished;
                progress?.Invoke(step);
                TestProgress?.Invoke();
            },test.Token);
            if(!CompleteDownload(scope,plan,result,false))throw new OperationCanceledException();
            return result;
        }
        catch(OperationCanceledException)
        {
            CompleteDownload(scope,plan,new(rows.ToArray(),used,skipped),true);
            throw;
        }
        finally
        {
            _test=null;
            if(!_stopping)Changed?.Invoke();
        }
    }
}
