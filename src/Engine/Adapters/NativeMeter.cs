namespace OneClash.Engine;

internal readonly record struct UsageBytes(long Down,long Up)
{
    public long Sum=>Down+Up;
    public static UsageBytes operator +(UsageBytes a,UsageBytes b)=>new(a.Down+b.Down,a.Up+b.Up);
}

// No destinations, credentials or IPs in these watermarks. The process's
// cumulative totals are the only source of bytes. Active-flow deltas only
// explain how to split that total; a missed short stream stays unknown.
internal readonly record struct FlowReading(string Id,long Started,string Node,string Provider,string App,long Down,long Up);
internal sealed record MeterFrame(long Down,long Up,long Memory,IReadOnlyList<FlowReading> Active,IReadOnlyList<Flow> Details,int? Count=null);

internal sealed class NativeMeter
{
    readonly record struct Label(long Epoch,string Node,string Provider,string App);
    readonly Dictionary<Label,UsageBytes> _buckets=[];
    readonly Dictionary<(string Id,long Started),UsageBytes> _watermarks=[];
    long _epoch,_serial;
    UsageBytes _observed,_grand;
    Traffic _last=Traffic.Zero;
    internal UsageBytes Observed=>_observed;
    internal void AddDrain(long epoch,UsageBytes delta)
    {
        if(delta.Down<0||delta.Up<0||delta==default)return;
        _grand+=delta;
        var key=new Label(epoch,"","","");
        if(_buckets.Count>=4096&&!_buckets.ContainsKey(key))key=new(0,"","","");
        _buckets[key]=_buckets.GetValueOrDefault(key)+delta;
    }
    internal Traffic Sample(long epoch,long serial,MeterFrame frame)
    {
        if(epoch<_epoch||epoch==_epoch&&serial<=_serial)return _last;
        if(epoch!=_epoch)
        {
            _watermarks.Clear();
            _observed=default;
            _epoch=epoch;
        }
        _serial=serial;
        // A decreasing or repeated read within one instance cannot spend
        // bytes again. A replacement gets a new epoch before its first read.
        long down=Math.Max(0,frame.Down-_observed.Down),up=Math.Max(0,frame.Up-_observed.Up);
        var delta=new UsageBytes(down,up);
        _observed+=delta;
        _grand+=delta;
        void Add(Label key,long d,long u)
        {
            if(d+u==0)return;
            if(_buckets.Count>=4096&&!_buckets.ContainsKey(key))key=new(0,"","","");
            _buckets[key]=_buckets.GetValueOrDefault(key)+new UsageBytes(d,u);
        }
        var seen=new HashSet<(string,long)>();
        foreach(var item in frame.Active)
        {
            if(item.Down<0||item.Up<0||string.IsNullOrEmpty(item.Id)||item.Started<=0)continue;
            var key=(item.Id,item.Started);
            if(!seen.Add(key))continue;
            var prior=_watermarks.GetValueOrDefault(key);
            long d=Math.Max(prior.Down,item.Down),u=Math.Max(prior.Up,item.Up);
            _watermarks[key]=new(d,u);
            // The list of live sockets and the totals are not one atomic
            // read. Clamp each direction independently to the available pool.
            d=Math.Min(d-prior.Down,down);
            u=Math.Min(u-prior.Up,up);
            Add(new(epoch,item.Node,item.Provider,item.App),d,u);
            down-=d;up-=u;
        }
        Add(new(epoch,"","",""),down,up);
        if(_watermarks.Count>8192)
            foreach(var id in _watermarks.Keys.Where(id=>!seen.Contains(id)).ToArray())_watermarks.Remove(id);
        var rows=_buckets.Select(pair=>new UsageCounter(pair.Key.Epoch,pair.Key.Node,pair.Key.Provider,
            pair.Key.App,pair.Value.Down,pair.Value.Up)).ToArray();
        _last=new(_grand.Down,_grand.Up,frame.Memory,frame.Count??frame.Active.Count,[])
            {Usage=new UsageSnapshot(epoch,rows)};
        return frame.Details.Count==0?_last:_last with{Flows=frame.Details};
    }
}
