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
    internal string SamplePath=>Runtime is TunSession service&&service.Identity?.Digest!=Package.Digest?
        "桌面探测 · Mihomo "+Package.Version:(Connected?Describe(Prefs.Transport):"离线")+" · "+EngineName+" "+EngineVersion;
    internal bool ChangingTestPath=>Testing&&!Connected&&Prefs.Transport==Transport.Tun;

    CancellationTokenSource BeginTest(int count,CancellationToken ct,bool latency=false)
    {
        ct.ThrowIfCancellationRequested();
        lock(_samples)
        {
            if(Testing)throw new UserError("已有测速任务正在进行。");
            if(Active==null)throw new UserError("请先导入一份配置。");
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
        var requested=names.Distinct(StringComparer.Ordinal).ToArray();
        if(requested.Length==0)throw new UserError("当前没有可测速的节点。");
        var subject=Samples;
        var profile=Active??throw new UserError("请先导入一份配置。");
        var prefs=Prefs;
        using var test=BeginTest(requested.Length,ct,latency:true);
        var token=test.Token;
        var batch=new LatencyBatch(DateTimeOffset.Now,SamplePath,prefs.Timeout,
            requested.ToDictionary(n=>n,_=>SampleStatus.Waiting,StringComparer.Ordinal));
        string? temp=null;
        try
        {
            Changed?.Invoke();
            await CheckMeasurementPath(test);
            if(_sandbox&&BeforeProbe!=null)await BeforeProbe(token);
            token.ThrowIfCancellationRequested();
            if(EngineFor(profile) is {} pkg)
            {
                var probe=new EngineProbe(new(Vault),pkg,profile,prefs,subject.Directory);
                foreach(var name in requested)
                {
                    token.ThrowIfCancellationRequested();
                    var delay=await probe.Delay(name,token);
                    lock(_samples)
                    {
                        token.ThrowIfCancellationRequested();
                        if(_test!=test||!subject.Matches(this))throw new OperationCanceledException();
                        _received++;
                        if(!delay.HasValue){Unavailable++;batch.Items[name]=SampleStatus.Missing;}
                        else Commit(name,delay.Value,true);
                    }
                    TestProgress?.Invoke();
                }
                await CheckMeasurementPath(force:true);
                token.ThrowIfCancellationRequested();
                return batch;
            }
            temp=Bootstrap.CheckDirectory();
            var scratch=new Vault(temp);
            // Do not reuse even a warm catalog core. Its controller and cache
            // may be released at any time by Connect or by maintenance.
            await using var session=await CoreSession.Start(Package,
                scratch,new Journal(),profile,prefs,true,token,measurement:true);
            token.ThrowIfCancellationRequested();
            if(!subject.Matches(this))throw new OperationCanceledException();
            var origin=session.Catalog;
            var queue=new Queue<Node>();
            var staged=new Dictionary<string,int>(StringComparer.Ordinal);
            void Commit(string name,int delay,bool valid)
            {
                if(!valid||!subject.Matches(this,name))
                {
                    batch.Items[name]=SampleStatus.Changed;
                    Unavailable++;
                    return;
                }
                batch.Items[name]=delay>0?SampleStatus.Response:delay<0?SampleStatus.Timeout:SampleStatus.Failed;
                _previousDelays.Remove(name);
                Latencies[name]=delay;_delayTimes[name]=DateTimeOffset.Now;DelayRevision++;
                Tested++;
            }
            foreach(var name in requested)
            {
                if(!subject.Directory.Nodes.ContainsKey(name)||!origin.Nodes.TryGetValue(name,out var node)||
                    node.Name is "REJECT" or "REJECT-DROP" or "PASS" or "PASS-RULE" or "COMPATIBLE")
                {batch.Items[name]=SampleStatus.Missing;Unavailable++;}
                else if(!SampleScope.SameMember(subject.Directory,origin,name))
                {batch.Items[name]=SampleStatus.Changed;Unavailable++;}
                else queue.Enqueue(node);
            }
            if(Unavailable!=0)TestProgress?.Invoke();
            bool dynamicSources=queue.Any(n=>n.Provider!=null||n.Group);
            async Task Worker()
            {
                while(!token.IsCancellationRequested)
                {
                    Node? n;
                    lock(queue){if(token.IsCancellationRequested||!queue.TryDequeue(out n))return;}
                    var value=await session.Test(n,prefs,token);
                    token.ThrowIfCancellationRequested();
                    lock(_samples)
                    {
                        if(test.IsCancellationRequested||_test!=test||!subject.Matches(this))return;
                        // Re-read changing provider directories after sampling.
                        // A lookup by name alone could have reached a successor.
                        _received++;
                        if(n.Provider!=null||n.Group)
                        {
                            staged[n.Name]=value;_pending++;
                            batch.Items[n.Name]=SampleStatus.Unverified;
                        }
                        else Commit(n.Name,value,true);
                    }
                    TestProgress?.Invoke();
                }
            }
            async Task Verify()
            {
                // Only include arrivals preceding this directory read. Replies
                // received during it need their own, later source check.
                KeyValuePair<string,int>[] ready;
                lock(_samples)
                {
                    if(staged.Count==0)return;
                    ready=staged.ToArray();staged.Clear();
                }
                token.ThrowIfCancellationRequested();
                var after=await session.Observe(token);
                lock(_samples)
                {
                    token.ThrowIfCancellationRequested();
                    if(_test!=test||!subject.Matches(this))throw new OperationCanceledException();
                    foreach(var (name,value) in ready)
                        Commit(name,value,SampleScope.SameMember(origin,after,name)&&SampleScope.SameGeneration(origin,after,name));
                    _pending-=ready.Length;
                }
                TestProgress?.Invoke();
            }
            var workers=Task.WhenAll(Enumerable.Range(0,Math.Min(prefs.Parallelism,queue.Count)).Select(_=>Worker()));
            if(dynamicSources)
            {
                try
                {
                    // Bound controller traffic even on a large, fast provider.
                    // A slow final request cannot hold up the rest of the batch.
                    while(!workers.IsCompleted)
                    {
                        await Task.WhenAny(workers,Task.Delay(200,token));
                        token.ThrowIfCancellationRequested();
                        if(!workers.IsCompleted)await Verify();
                    }
                }
                catch
                {
                    if(!workers.IsCompleted)test.Cancel();
                    try{await workers;}catch{ /* Preserve the verification failure. */ }
                    throw;
                }
            }
            await workers;
            token.ThrowIfCancellationRequested();
            if(dynamicSources)await Verify();
            await CheckMeasurementPath(force:true);
            token.ThrowIfCancellationRequested();
            Log.Add($"延迟测试完成 · {batch.Responses} / {requested.Length} 项收到响应。");
            return batch;
        }
        finally
        {
            foreach(var name in requested)
                if(batch.Items[name]==SampleStatus.Waiting)
                    batch.Items[name]=test.IsCancellationRequested?SampleStatus.Cancelled:SampleStatus.Failed;
            if(subject.Matches(this))LastLatency=batch;
            try {if(temp!=null)await Task.Run(()=>Bootstrap.CleanupTemp(temp));}
            catch(Exception ex){Log.Add("临时测速目录清理失败 · "+Journal.Friendly(ex),"warning");}
            EndTest(test);
        }
    }
}
