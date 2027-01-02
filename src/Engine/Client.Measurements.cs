namespace OneClash.Engine;

internal sealed partial record Catalog
{
    // The probe disables automatic health checks. Bind it to the observed
    // member instead of asking that separate process to elect the same one.
    internal string? ProbeTarget(string name,Profile profile,bool online)
    {
        bool Usable(string key)=>Nodes.TryGetValue(key,out var n)&&!n.Group&&!n.BuiltIn&&n.Restriction==null&&
            !DirectAlias(key)&&n.Type.ToLowerInvariant() is not ("reject" or "reject-drop")&&
            (n.Provider==null||Proof(key)!=null);
        if(!Nodes.TryGetValue(name,out var group)||!group.Group)return Usable(name)?name:null;
        if(!group.Automatic||group.BuiltIn||group.Restriction!=null)return null;
        if(profile.Selection.TryGetValue(name,out var saved)&&
            (RestoreKey(saved,group)!=group.Now||ChangedType(saved,group.Now)||Replaced(profile,name,group.Now)))return null;
        if(group.Now.Length==0)
            return online||saved!=null?null:group.Members.FirstOrDefault(Usable);
        return group.Members.Contains(group.Now)&&Usable(group.Now)?group.Now:null;
    }
}

internal sealed record LastMeasurement(BenchmarkPlan Plan,BenchmarkReport Report,bool Cancelled,
    DateTimeOffset Started,string Path,string Reason,long Unsettled,bool Historical=false)
{
    internal int Completed=>Report.Rows.Count(r=>r.Completed);
    internal int Failed=>Report.Rows.Count-Completed;
    internal int NotRun=>Plan.Names.Length-Report.Rows.Count-Report.Skipped;
    internal bool Current(Client c)=>!Historical&&(ReferenceEquals(this,c.LastAttempt)||ReferenceEquals(this,c.LastMeasurement));
    internal IEnumerable<string> RetryNames()=>Historical?[]:Plan.Names.Except(Report.Rows
        .Where(r=>r.Completed).Select(r=>r.Name),StringComparer.Ordinal);
    internal string Kind=>Plan.DownloadOnly?"下载测速":Plan.CompareDownload?"下载测速 · 响应对比":"综合测速";
}

// A batch owns an immutable directory reference and a client-local revision.
// The legacy service protocol carries no provider revisions, so on those
// sessions a replacement directory invalidates only unprovable provider rows.
internal readonly record struct SampleScope(string? Owner,long Revision,Catalog Directory)
{
    internal static bool SameMember(Catalog a,Catalog b,string name)
    {
        if(ReferenceEquals(a,b))return true;
        for(int depth=0;depth<16;depth++)
        {
            if(!a.Nodes.TryGetValue(name,out var x)||!b.Nodes.TryGetValue(name,out var y)||
                x.Provider!=y.Provider||!Equivalent(x.Type,y.Type)||x.Group!=y.Group)return false;
            if(x.Provider is {} source)
            {
                if(a.Proof(name)!=null||b.Proof(name)!=null)
                {
                    if(a.Proof(name)==null||a.Proof(name)!=b.Proof(name))return false;
                }
                else if(!a.ProviderRevisions.TryGetValue(source,out var version)||
                    !b.ProviderRevisions.TryGetValue(source,out var next)||next!=version)return false;
            }
            if(!x.Group)return true;
            if(x.Now!=y.Now||!x.Members.SequenceEqual(y.Members)||x.Now.Length==0)return false;
            name=x.Now;
        }
        return false;
    }
    internal static bool SameGeneration(Catalog a,Catalog b,string name)
    {
        for(int i=0;i<16;i++)
        {
            if(!a.Nodes.TryGetValue(name,out var n))return false;
            if(n.Provider is {} p&&(!a.ProviderRevisions.TryGetValue(p,out var rev)||b.ProviderRevisions.GetValueOrDefault(p)!=rev))return false;
            if(!n.Group)return true;
            name=n.Now;
        }
        return false;
    }
    static bool Equivalent(string a,string b)
    {
        static string Kind(string type)=>type.ToLowerInvariant() switch{
            "ss"=>"shadowsocks","ssr"=>"shadowsocksr","select"=>"selector","url-test"=>"urltest",
            "load-balance"=>"loadbalance",var value=>value
        };
        return Kind(a)==Kind(b);
    }
    internal bool Matches(Client c)=>Owner==c.Active?.Id&&Revision==c.MeasurementRevision;
    internal bool Matches(Client c,string name)
    {
        if(!Matches(c)||!SameMember(Directory,c.Catalog,name))return false;
        if(!Directory.Frozen)return true;
        // A frozen offline group has no winner yet. Check the sampled
        // provider's generation instead of trying to resolve an empty name.
        if(Directory.Nodes.TryGetValue(name,out var n)&&n.Automatic&&n.Now.Length==0)
            return c.Active is {} p&&Directory.ProbeTarget(name,p,c.Connected) is {} leaf&&
                SameGeneration(Directory,c.Catalog,leaf);
        return SameGeneration(Directory,c.Catalog,name);
    }
}

internal sealed partial class Client
{
    readonly object _samples=new();
    readonly MeasurementHistory _reports;
    internal string HistoryWarning=>_reports.Warning;
    internal DelayReport? RecentDelays=>_reports.For(Active)?.Latency;
    internal Task ClearMeasurements(Profile owner)=>Exclusive(async _=>
    {
        if(Testing||Active?.Id!=owner.Id||Active.Url!=owner.Url)throw new UserError("请先停止测速并确认当前订阅。");
        await Task.Run(()=>_reports.Update(()=>State,owner,clear:true));
        if(HistoryWarning.Length>0)throw new UserError(HistoryWarning);
        if(Active?.Id==owner.Id&&Active.Url==owner.Url&&!Testing)
        {
            lock(_samples)
            {
                LastAttempt=LastMeasurement=null;LastLatency=null;
                Latencies.Clear();_previousDelays.Clear();_delayTimes.Clear();_rates.Clear();DelayRevision++;
            }
            Changed?.Invoke();
        }
    });
    internal int Unavailable {get;private set;}
    internal long MeasurementRevision {get; private set;}
    internal SampleScope Samples=>new(Active?.Id,MeasurementRevision,Catalog);
    internal LastMeasurement? LastMeasurement {get;private set;}
    internal LastMeasurement? LastAttempt {get;private set;}
    void MarkReportsHistorical()
    {
        if(LastMeasurement is {} report)LastMeasurement=report with{Historical=true};
        if(LastAttempt is {} attempt)LastAttempt=attempt with{Historical=true};
    }
    readonly Dictionary<string,Transfer> _rates=new(StringComparer.Ordinal);
    internal Transfer? Rate(string name){lock(_samples)return _rates.GetValueOrDefault(name);}
    (string Address,string Target,int Timeout,long Cap,long Budget,bool Single,string Path)? _rateContext;
    Catalog _catalog=Catalog.Empty;
    public Catalog Catalog
    {
        get=>_catalog;
        private set
        {
            lock(_samples)
            {
                var prior=_catalog;
                if(ReferenceEquals(prior,value))return;
                bool Invalid(string name)=>!SampleScope.SameMember(prior,value,name);
                foreach(string name in Latencies.Keys.Where(Invalid).ToArray()){Latencies.Remove(name);_delayTimes.Remove(name);}
                foreach(string name in _previousDelays.Keys.Where(Invalid).ToArray())_previousDelays.Remove(name);
                foreach(string name in _rates.Keys.Where(Invalid).ToArray())_rates.Remove(name);
                // A failed attempt can cover different names than the last usable report.
                if(LastMeasurement is {Historical:false} report&&report.Plan.Names.Any(Invalid))
                    LastMeasurement=report with{Historical=true};
                if(LastAttempt is {Historical:false} attempt&&attempt.Plan.Names.Any(Invalid))
                    LastAttempt=attempt with{Historical=true};
                _catalog=value;
            }
        }
    }
    void ResetMeasurements(bool keepReport=false)
    {
        CancelTests();
        lock(_samples)
        {
            MeasurementRevision++;
            Latencies.Clear();_delayTimes.Clear();_previousDelays.Clear();_rates.Clear();_rateContext=null;LastLatency=null;
            if(keepReport)MarkReportsHistorical();
            else {LastAttempt=null;LastMeasurement=_reports.For(Active)?.Download;}
        }
    }
    void BeginDownload(BenchmarkPlan plan)
    {
        lock(_samples)
        {
            var context=(plan.Address,plan.Target,plan.Timeout,plan.Cap,plan.Budget,plan.DownloadOnly,SamplePath);
            if(_rateContext!=context)_rates.Clear();
            _rateContext=context;
        }
    }
    internal bool RecordDownload(SampleScope scope,BenchmarkRow row)
    {
        lock(_samples)
        {
            if(!scope.Matches(this,row.Name))return false;
            _rates.Remove(row.Name);
            if(row.Mbps.HasValue&&row.Elapsed>0)_rates[row.Name]=new(row.Bytes,TimeSpan.FromMilliseconds(row.Elapsed));
            return true;
        }
    }
    void CompleteDownload(SampleScope scope,LastMeasurement run)
    {
        lock(_samples)
        {
            if(scope.Owner!=Active?.Id)return;
            bool changed=!scope.Matches(this)||run.Plan.Names.Any(name=>!scope.Matches(this,name)||
                scope.Directory.Nodes.GetValueOrDefault(name)?.Provider!=null&&scope.Directory.Proof(name)==null);
            if(changed||run.Report.Rows.Any(row=>row.Status=="missing"))run=run with{Historical=true};
            LastAttempt=run;
            if(run.Report.Rows.Any(r=>r.Completed||r.Valid>0))LastMeasurement=run;
        }
    }
}
