namespace OneClash.Engine;

internal sealed record LastMeasurement(BenchmarkPlan Plan,BenchmarkReport Report,bool Cancelled);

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
            if(x.Provider is {} source&&(!a.ProviderRevisions.TryGetValue(source,out var version)||
                !b.ProviderRevisions.TryGetValue(source,out var next)||next!=version))return false;
            if(!x.Group)return true;
            if(x.Now!=y.Now||!x.Members.SequenceEqual(y.Members)||x.Now.Length==0)return false;
            name=x.Now;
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
    internal bool Matches(Client c,string name)=>Matches(c)&&SameMember(Directory,c.Catalog,name);
}

internal sealed partial class Client
{
    readonly object _samples=new();
    internal int Unavailable {get;private set;}
    internal long MeasurementRevision {get; private set;}
    internal SampleScope Samples=>new(Active?.Id,MeasurementRevision,Catalog);
    internal LastMeasurement? LastMeasurement {get;private set;}
    readonly Dictionary<string,Transfer> _rates=new(StringComparer.Ordinal);
    internal Transfer? Rate(string name){lock(_samples)return _rates.GetValueOrDefault(name);}
    (string Address,string Target,int Timeout,long Cap,long Budget,bool Single)? _rateContext;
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
                foreach(string name in Latencies.Keys.Where(Invalid).ToArray())Latencies.Remove(name);
                foreach(string name in _rates.Keys.Where(Invalid).ToArray())_rates.Remove(name);
                if(LastMeasurement?.Plan.Names.Any(Invalid)==true)LastMeasurement=null;
                _catalog=value;
            }
        }
    }
    void ResetMeasurements()
    {
        CancelTests();
        lock(_samples)
        {
            MeasurementRevision++;
            Latencies.Clear();_rates.Clear();_rateContext=null;LastMeasurement=null;
        }
    }
    void BeginDownload(BenchmarkPlan plan)
    {
        lock(_samples)
        {
            var context=(plan.Address,plan.Target,plan.Timeout,plan.Cap,plan.Budget,plan.DownloadOnly);
            if(_rateContext!=context)_rates.Clear();
            _rateContext=context;LastMeasurement=null;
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
    bool CompleteDownload(SampleScope scope,BenchmarkPlan plan,BenchmarkReport report,bool cancelled)
    {
        lock(_samples)
        {
            if(!scope.Matches(this)||plan.Names.Any(name=>!scope.Matches(this,name)))return false;
            LastMeasurement=new(plan,report,cancelled);
            return true;
        }
    }
}
