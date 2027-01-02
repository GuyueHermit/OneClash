namespace OneClash.Engine;

// Only an accepted run owns this cancellation handle. Holding on to a stop
// command after its button disappeared cannot affect a later run.
internal enum SampleStatus { Waiting, Response, Timeout, Failed, Missing, Changed, Cancelled, Unverified }
internal readonly record struct ProbeProgress(int Received,int Verified,int Pending,int Unavailable,int Total);
internal sealed record LatencyBatch(DateTimeOffset Started,string Path,int Timeout,Dictionary<string,SampleStatus> Items)
{
    public int Responses=>Items.Values.Count(x=>x==SampleStatus.Response);
    public int Missing=>Items.Values.Count(x=>x is SampleStatus.Missing or SampleStatus.Changed);
}

internal sealed partial class Client
{
    TaskCompletionSource? _testDone;
    bool _newParameters;
    internal CancellationTokenSource? TestHandle=>Volatile.Read(ref _test);
    internal LatencyBatch? LastLatency {get;private set;}
    bool _latency;
    int _received,_pending;
    internal ProbeProgress? Probes
    {
        get
        {
            lock(_samples)return _latency&&Testing?new(_received,Tested,_pending,Unavailable,TestCount):null;
        }
    }
    readonly Dictionary<string,DateTimeOffset> _delayTimes=new(StringComparer.Ordinal);
    internal long TestBytes {get;private set;}
    internal long TestAllowance {get;private set;}
    internal string? TestEndReason {get;private set;}
    internal string SamplePath=>Engines.Choice(Active,Prefs).RequiresConfirmation?"内核待确认":
        Prefs.Transport==Transport.Tun?
        (KnownEngineFor(Active) is {} pkg&&ProbeMatches(pkg)?"桌面探测 · "+pkg.Release.Name+" "+pkg.Release.Tag:"服务版本未核实 · 暂不能测速"):(Connected?Describe(Prefs.Transport):"离线")+" · "+EngineName+" "+EngineVersion;
    internal bool ChangingTestPath=>Testing&&!Connected&&Prefs.Transport==Transport.Tun;
    sealed class ProbeActivity(Client client,EngineWorker worker,EnginePackage package):IDisposable
    {
        internal EngineWorker Worker=>worker;
        internal EnginePackage Package=>package;
        public void Dispose(){lock(client._samples)client._activeProbes.Remove(this);}
    }
    readonly HashSet<ProbeActivity> _activeProbes=[];
    IDisposable ObserveProbe(EngineWorker worker,EnginePackage package)
    {
        var entry=new ProbeActivity(this,worker,package);
        lock(_samples)_activeProbes.Add(entry);
        return entry;
    }
    internal (int Pid,EnginePackage Package)[] ActiveProbes
    {
        get
        {
            lock(_samples)return _activeProbes.Where(p=>p.Worker.Alive)
                .Select(p=>(p.Worker.Pid,p.Package)).OrderBy(p=>p.Pid).ToArray();
        }
    }
    internal string ProbeSummary
    {
        get
        {
            var entries=ActiveProbes;
            if(entries.Length==0)return Testing?"准备或结束中 · 暂无运行实例":"未运行";
            return string.Join(" / ",entries.GroupBy(x=>x.Package).Select(g=>
                g.Key.Release.Tag+" · "+g.Key.Digest[..12]+" · PID "+string.Join("、",g.Select(p=>p.Pid))));
        }
    }
    internal bool ProbeMatches(EnginePackage pkg)
    {
        if(KnownEngineFor(Active)!=pkg)return false;
        if(Runtime is CoreSession current)return current.Package==pkg;
        if(Prefs.Transport!=Transport.Tun||Runtime==null)return true;
        var identity=(Runtime as TunSession)?.Identity??(Runtime as ITunInstance)?.Identity;
        return identity!=null&&identity.Id==pkg.Release.Id&&identity.Version==pkg.Release.Tag&&
            identity.Digest.Equals(pkg.Digest,StringComparison.OrdinalIgnoreCase);
    }

    CancellationTokenSource BeginTest(int count,CancellationToken ct,bool latency=false)
    {
        ct.ThrowIfCancellationRequested();
        lock(_samples)
        {
            if(Testing)throw new UserError("已有测速任务正在进行。");
            if(Active==null)throw new UserError("请先导入一份配置。");
            if(Engines.Choice(Active,Prefs).RequiresConfirmation)throw new UserError(ReviewMessage);
            if(_stopping||Changing||Disconnecting||Connecting||Recovering)
                throw new UserError("连接状态正在变化，请稍后测速。");
            var handle=CancellationTokenSource.CreateLinkedTokenSource(ct,_close.Token);
            _latency=latency;_received=_pending=0;
            Tested=Unavailable=0;TestCount=count;
            TestBytes=TestAllowance=0;TestEndReason=null;
            _testDone=new(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _test,handle);
            return handle;
        }
    }
    void EndTest(CancellationTokenSource handle)
    {
        lock(_samples)
        {
            if(_test!=handle)return;
            Volatile.Write(ref _test,null);
            if(_newParameters){_newParameters=false;ResetMeasurements(keepReport:true);}
            _testDone?.TrySetResult();_testDone=null;
        }
        _probeUsed=DateTimeOffset.Now;
        if(_recheckLink)
        {
            _recheckLink=false;
            _links.Reset(Environment.TickCount64-6000);
        }
        if(!_stopping)Changed?.Invoke();
    }
    Task? PendingTest {get {lock(_samples)return _testDone?.Task;}}
    public void CancelTests()=>CancelTests(TestHandle);
    internal void CancelTests(CancellationTokenSource? expected,string reason="已停止")
    {
        lock(_samples)
        {
            if(expected==null||_test!=expected)return;
            TestEndReason??=reason;
        }
        Interrupt(expected);
    }
    internal Action BindStopTest()
    {
        var expected=TestHandle;
        return ()=>CancelTests(expected);
    }
    internal async Task StopForConnection(CancellationTokenSource expected,CancellationToken ct)
    {
        Task? waiting;
        lock(_samples)
        {
            if(_test==null)return;
            if(_test!=expected)throw new UserError("已有另一轮测速，请重新确认。");
            waiting=_testDone?.Task;
        }
        CancelTests(expected,"已停止测速并准备连接");
        if(waiting!=null)await waiting.WaitAsync(ct);
    }

    // A blocking launcher is injected only by loopback tests. Preparation and
    // teardown must not extend the main connection's exclusive section.
    internal Func<CancellationToken,Task>? BeforeProbe {get;set;}
    public async Task<LatencyBatch> TestNodes(IEnumerable<string> names,CancellationToken ct=default)
    {
        var directory=Catalog;
        var requested=names.Distinct(StringComparer.Ordinal)
            .Where(name=>directory.Nodes.GetValueOrDefault(name)?.Restriction==null).ToArray();
        if(requested.Length==0)throw new UserError("当前没有可测速的节点。");
        var subject=Samples;
        var profile=Active??throw new UserError("请先导入一份配置。");
        var prefs=Prefs;
        using var test=BeginTest(requested.Length,ct,latency:true);
        var token=test.Token;
        var batch=new LatencyBatch(DateTimeOffset.Now,SamplePath,prefs.Timeout,
            requested.ToDictionary(n=>n,_=>SampleStatus.Waiting,StringComparer.Ordinal));
        var verified=new Dictionary<string,int>(StringComparer.Ordinal);
        void Commit(string name,int delay,bool valid)
        {
            if(!valid||!subject.Matches(this,name))
            {
                batch.Items[name]=SampleStatus.Changed;
                Unavailable++;
                return;
            }
            batch.Items[name]=delay>0?SampleStatus.Response:delay<0?SampleStatus.Timeout:SampleStatus.Failed;
            if(delay>0)verified[name]=delay;
            _previousDelays.Remove(name);
            Latencies[name]=delay;_delayTimes[name]=DateTimeOffset.Now;DelayRevision++;
            Tested++;
        }
        try
        {
            Changed?.Invoke();
            await CheckMeasurementPath(test);
            if(_sandbox&&BeforeProbe!=null)await BeforeProbe(token);
            token.ThrowIfCancellationRequested();
            var pkg=EngineFor(profile);
            {
                if(!ProbeMatches(pkg))throw new UserError("当前服务内核与桌面探测版本不一致。");
                bool Current(string name)=>ProbeMatches(pkg)&&subject.Matches(this,name);
                var probe=new EngineProbe(new(Vault),pkg,profile,prefs,subject.Directory,Current,w=>ObserveProbe(w,pkg),Connected);
                await probe.Delays(requested,(name,delay)=>
                {
                    var n=subject.Directory.Nodes.GetValueOrDefault(name);
                    bool verify=delay.HasValue&&n is {Group:true} or {Provider:not null};
                    lock(_samples)
                    {
                        token.ThrowIfCancellationRequested();
                        if(_test!=test||!subject.Matches(this))throw new OperationCanceledException();
                        _received++;
                        if(verify){_pending++;batch.Items[name]=SampleStatus.Unverified;}
                    }
                    // Check the *current* content and winner after reporting
                    // receipt. Cancellation or a concurrent edit invalidates it.
                    if(verify)TestProgress?.Invoke();
                    lock(_samples)
                    {
                        token.ThrowIfCancellationRequested();
                        if(_test!=test||!subject.Matches(this))throw new OperationCanceledException();
                        if(verify)_pending--;
                        if(!Current(name)&&subject.Directory.Nodes.ContainsKey(name))
                        {Unavailable++;batch.Items[name]=SampleStatus.Changed;}
                        else if(!delay.HasValue){Unavailable++;batch.Items[name]=SampleStatus.Missing;}
                        else Commit(name,delay.Value,true);
                    }
                    TestProgress?.Invoke();
                },token);
                await CheckMeasurementPath(force:true);
                token.ThrowIfCancellationRequested();
            }
            if(subject.Matches(this)&&batch.Responses>0)
            {
                var delays=new DelayReport(batch.Started,batch.Path+" · "+pkg.Digest[..12],batch.Timeout,
                    batch.Items.Select(pair=>new DelayResult(pair.Key,pair.Value,
                        pair.Value==SampleStatus.Response?verified[pair.Key]:null)).ToArray());
                await Task.Run(()=>_reports.Update(()=>State,profile,latency:delays));
            }
            Log.Add($"延迟测试完成 · {batch.Responses} / {requested.Length} 项收到响应。");
            return batch;
        }
        finally
        {
            foreach(var name in requested)
                if(batch.Items[name]==SampleStatus.Waiting)
                    batch.Items[name]=test.IsCancellationRequested?SampleStatus.Cancelled:SampleStatus.Failed;
            if(subject.Matches(this))LastLatency=batch;
            EndTest(test);
        }
    }
}
