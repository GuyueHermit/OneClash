namespace OneClash.Engine;

internal sealed record ResponseSamples(double? Median,double? Jitter,int Valid,int Attempts,int Timeouts,int Failed,int Interrupted);
internal sealed record BenchmarkRow(string Name,ResponseSamples Idle,ResponseSamples Loaded,double? Delta,
    long Bytes,long Limit,double Elapsed,double? Mbps,double? MiBs,string Status)
{
    public bool Completed=>Status is "ok" or "short";
    public int Valid=>Idle.Valid+Loaded.Valid;
    public int Attempts=>Idle.Attempts+Loaded.Attempts;
    public int Timeouts=>Idle.Timeouts+Loaded.Timeouts;
    public string Message=>Status switch
    {
        "ok"=>"完成","short"=>"短样本 · 不估算速率","html"=>"返回网页","missing"=>"来源失效或非代理节点",
        "timeout"=>"下载超时","range"=>"分段响应不符","incomplete"=>"下载未完成",
        var text when text.StartsWith("HTTP ",StringComparison.Ordinal)=>text,
        _=>"请求失败"
    };
}

internal sealed record BenchmarkPlan(string[] Names,string Address,string Target,long Cap,long Budget,int Timeout,
    bool DownloadOnly=false,bool CompareDownload=false)
{
    public const long MiB=1024*1024;
    public long Estimate=>Math.Min(Names.LongLength*Cap,Budget);
    public void Validate()
    {
        if(Names.Length is <1 or >256||Names.Any(string.IsNullOrWhiteSpace)||Names.Distinct().Count()!=Names.Length)
            throw new UserError("请选择 1 至 256 个测速目标，可先用搜索缩小范围。");
        if(Cap is <131072 or >32*MiB||Budget is <131072 or >128*MiB||Timeout is <200 or >15000)
            throw new UserError("测速预算或超时超出范围。");
        Preferences.ValidateTarget(Address,"下载地址");
        if(!DownloadOnly)Preferences.ValidateTarget(Target,"响应地址");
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
        if(targets.Any(n=>n==null||Catalog.ProbeTarget(n.Name,profile,Connected)==null))throw new UserError("测速节点已变化，请重新选择。");
        var prefs=Prefs;
        var scope=Samples;
        var rows=new List<BenchmarkRow>();
        long used=0;int skipped=0;
        var started=DateTimeOffset.Now;
        var path=SamplePath;
        using var test=BeginTest(plan.Names.Length,ct);
        BeginDownload(plan);
        long Allowance()=>Math.Min(plan.Budget-used,Math.Min(2,plan.Names.Length-rows.Count)*plan.Cap);
        TestAllowance=Allowance();
        var proofs=targets.Where(n=>n?.Provider!=null&&scope.Directory.Proof(n.Name)!=null)
            .ToDictionary(n=>n!.Name,n=>scope.Directory.Proof(n!.Name)!,StringComparer.Ordinal);
        try
        {
            Changed?.Invoke();
            await CheckMeasurementPath(test);
            if(_sandbox&&BeforeProbe!=null)await BeforeProbe(test.Token);
            test.Token.ThrowIfCancellationRequested();
            void Advance(BenchmarkProgress step)
            {
                if(_test!=test)throw new OperationCanceledException();
                if(step.Item is {} row)
                {
                    rows.Add(row);
                    if(!test.IsCancellationRequested&&row.Status!="missing"&&
                        (scope.Directory.Nodes[row.Name].Provider==null||proofs.ContainsKey(row.Name)))
                        RecordDownload(scope,row);
                }
                used=TestBytes=step.Used;skipped=step.Skipped;
                TestAllowance=step.End?0:Allowance();
                Tested=step.Finished;
                if(step.Item!=null||step.End)progress?.Invoke(step);
                TestProgress?.Invoke();
            }
            BenchmarkReport result;
            var pkg=EngineFor(profile);
            {
                if(!ProbeMatches(pkg))throw new UserError("当前服务内核与桌面探测版本不一致。");
                path+=" · "+pkg.Digest[..12];
                bool Current(string name)=>ProbeMatches(pkg)&&scope.Matches(this,name);
                result=await new EngineProbe(new(Vault),pkg,profile,prefs,scope.Directory,Current,w=>ObserveProbe(w,pkg),Connected)
                    .Measure(plan,Advance,test.Token);
            }
            await CheckMeasurementPath(force:true);
            test.Token.ThrowIfCancellationRequested();
            var completed=new LastMeasurement(plan,result,false,started,path,"",0);
            CompleteDownload(scope,completed);
            if(ReferenceEquals(completed,LastMeasurement))
                await Task.Run(()=>_reports.Update(()=>State,profile,download:completed));
            return result;
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            var cancelled=test.IsCancellationRequested||ex is OperationCanceledException;
            var reason=TestEndReason??(cancelled?"已取消":"意外中断");
            var report=new BenchmarkReport(rows.OrderBy(row=>Array.IndexOf(plan.Names,row.Name)).ToArray(),used,skipped);
            CompleteDownload(scope,new(plan,report,cancelled,started,path,reason,TestAllowance));
            throw;
        }
        finally {EndTest(test);}
    }
}
