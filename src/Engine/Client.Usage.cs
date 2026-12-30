using System.Globalization;
using System.Security.Cryptography;

namespace OneClash.Engine;

internal readonly record struct UsageBytes(long Down,long Up)
{
    public long Sum=>Down+Up;
    public static UsageBytes operator +(UsageBytes a,UsageBytes b)=>new(a.Down+b.Down,a.Up+b.Up);
}

internal sealed class UsagePeriod
{
    public UsageBytes Total {get;set;}
    public Dictionary<string,UsageBytes> Nodes {get;set;}=[];
    public Dictionary<string,UsageBytes> Apps {get;set;}=[];

    static void Add(Dictionary<string,UsageBytes> target,string label,UsageBytes bytes)
    {
        if(target.Count>=256&&!target.ContainsKey(label))label=UsageLedger.Unknown;
        target[label]=target.GetValueOrDefault(label)+bytes;
    }
    public void Add(string node,string app,UsageBytes bytes)
    {
        Total+=bytes;
        Add(Nodes,node,bytes);
        Add(Apps,app,bytes);
    }
    public void Merge(UsagePeriod other)
    {
        Total+=other.Total;
        foreach(var (label,value) in other.Nodes)Add(Nodes,label,value);
        foreach(var (label,value) in other.Apps)Add(Apps,label,value);
    }
}

internal sealed record UsageBook
{
    public int Schema {get;init;}=1;
    public Dictionary<string,UsagePeriod> Days {get;init;}=[];
    public long LimitMiB {get;init;}
    public List<string> Notified {get;init;}=[];
}

internal sealed class UsageLedger
{
    public const string Unknown="未知";
    readonly string path;
    readonly SemaphoreSlim writes=new(1,1);
    readonly object sync=new();
    UsageBook book=new();
    WeakReference<object>? owner;
    readonly Dictionary<long,string> profiles=[];
    readonly record struct Key(long Epoch,string Node,string Provider,string App);
    readonly Dictionary<Key,UsageBytes> previous=[];
    readonly Dictionary<Key,(string Node,string App)> labels=[];
    bool dirty,urgent;
    long lastWrite=Environment.TickCount64;
    public bool Unreadable {get;private set;}
    public long LimitMiB {get{lock(sync)return book.LimitMiB;}}
    internal string FileName=>path;

    public UsageLedger(string root)
    {
        path=Path.Combine(root,"usage.dat");
        try
        {
            var saved=Vault.Read<UsageBook>(path);
            if(saved.Schema!=1||saved.Days==null||saved.Days.Count>64||saved.Notified==null||saved.Notified.Count>12||
                saved.LimitMiB is <0 or >10485760||
                saved.Days.Keys.Any(d=>!DateOnly.TryParseExact(d,"yyyyMMdd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _))||
                saved.Days.Values.Any(day=>day?.Nodes==null||day.Apps==null||day.Nodes.Count>257||day.Apps.Count>257))
                throw new InvalidDataException();
            book=saved;
        }
        catch(FileNotFoundException){}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or CryptographicException or InvalidDataException or JsonException)
        {Unreadable=true;}
    }

    static string Date(DateTimeOffset now)=>now.ToString("yyyyMMdd",CultureInfo.InvariantCulture);
    static string Tag(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..10];
    static (string,string) Label(string? scope,Key key)
    {
        string process=key.App;
        if(string.IsNullOrWhiteSpace(process)||process.Length>96||process.Any(char.IsControl)||process.IndexOfAny(['\\','/',':','@','?'])>=0)
            process=Unknown;
        if(string.IsNullOrEmpty(scope)||string.IsNullOrWhiteSpace(key.Node))return (Unknown,process);
        string label=string.IsNullOrEmpty(key.Provider)?key.Node:Node.SourceKey(key.Provider,key.Node);
        if(label=="DIRECT")return ("DIRECT",process);
        // Preserve aliases for offline use. Redact URL-, hostname-, IP- and
        // credential-like aliases, even when a subscription embeds them in a name.
        if(label.Length>96||label.Any(char.IsControl)||label.IndexOfAny(['/', '\\',':','@','?','#','.'])>=0)
            label="节点 "+Tag(label);
        return (label+" · "+Tag(scope),process);
    }

    // Home needs two counters, not a copy of every adapter and application.
    internal (long Today,long Month) Summary(DateTimeOffset now)
    {
        string key=Date(now),prefix=key[..6];
        lock(sync)
        {
            long today=book.Days.GetValueOrDefault(key)?.Total.Sum??0;
            long month=0;
            foreach(var (day,usage) in book.Days)
                if(day.StartsWith(prefix,StringComparison.Ordinal))month+=usage.Total.Sum;
            return (today,month);
        }
    }

    public UsagePeriod Read(DateTimeOffset now,bool month)
    {
        var key=Date(now);
        if(month)key=key[..6];
        var result=new UsagePeriod();
        lock(sync)foreach(var (date,day) in book.Days)
            if(date.StartsWith(key,StringComparison.Ordinal))result.Merge(day);
        return result;
    }

    // Core counters are lifetime, monotonic and indexed by the actual adapter,
    // including flows finished before any UI poll. No connection metadata is stored.
    public bool Observe(object session,string? profile,Traffic sample,DateTimeOffset now)
    {
        lock(sync)
        {
            if(owner==null||!owner.TryGetTarget(out var active)||!ReferenceEquals(session,active))
            {
                owner=new(session);previous.Clear();labels.Clear();profiles.Clear();
            }
            if(sample.Usage is {} usage&&profile!=null&&profiles.Count<4096)profiles[usage.Epoch]=profile;
            string date=Date(now),month=date[..6];
            void Accumulate(Key key,long down,long up)
            {
                var old=previous.GetValueOrDefault(key);
                long d=Math.Max(old.Down,down),u=Math.Max(old.Up,up);
                var delta=new UsageBytes(d-old.Down,u-old.Up);
                if(delta.Sum==0)return;
                previous[key]=new(d,u);
                if(!labels.TryGetValue(key,out var label))
                    labels[key]=label=Label(profiles.GetValueOrDefault(key.Epoch),key);
                if(!book.Days.TryGetValue(date,out var day))
                {
                    if(book.Days.Count>=64)book.Days.Remove(book.Days.Keys.Min(StringComparer.Ordinal)!);
                    book.Days[date]=day=new();
                }
                day.Add(label.Node,label.App,delta);dirty=true;
            }
            if(sample.Usage==null)Accumulate(new(0,"","",""),sample.Down,sample.Up);
            else foreach(var entry in sample.Usage.Values)
                Accumulate(new(entry.Epoch,entry.Node,entry.Provider,entry.App),entry.Down,entry.Up);
            if(book.LimitMiB<=0||book.Notified.Contains(month)||
                book.Days.Where(x=>x.Key.StartsWith(month,StringComparison.Ordinal)).Sum(x=>x.Value.Total.Sum)<book.LimitMiB*1048576L)return false;
            book.Notified.Add(month);
            if(book.Notified.Count>12)book.Notified.RemoveAt(0);
            dirty=urgent=true;
            return true;
        }
    }

    public async Task Flush(bool force)
    {
        await writes.WaitAsync();
        try
        {
            lock(sync)
            {
                if(Unreadable||!dirty||(!force&&!urgent&&Environment.TickCount64-lastWrite<30000))return;
                lastWrite=Environment.TickCount64;
                urgent=false;
            }
            await Task.Run(()=>
            {
                lock(sync)
                {
                    Vault.Write(path,book);
                    dirty=false;
                }
            });
        }
        finally{writes.Release();}
    }

    // Keep the current core watermarks after zeroing, so the next sample
    // cannot import the entire active session again.
    public async Task Configure(long limitMiB,bool clear)
    {
        if(limitMiB is <0 or >10485760)throw new UserError("提醒上限应在 0 至 10,485,760 MiB 之间。");
        await writes.WaitAsync();
        try
        {
            await Task.Run(()=>
            {
                lock(sync)
                {
                    if(Unreadable&&!clear)throw new UserError("旧统计文件无法读取，已保留。可明确清零后重新开始。");
                    var next=clear?new UsageBook{LimitMiB=limitMiB}:book with{LimitMiB=limitMiB};
                    Vault.Write(path,next);
                    book=next;Unreadable=dirty=urgent=false;lastWrite=Environment.TickCount64;
                }
            });
        }
        finally{writes.Release();}
    }
}

internal sealed partial class Client
{
    public UsageLedger Usage {get;}
    bool _usageWarning;
    void ObserveUsage(IEngineSession engine,Traffic snapshot,DateTimeOffset now)
    {
        if(Usage.Observe(engine,Active?.Id,snapshot,now)&&!_stopping)
            Alert?.Invoke($"本月客户端观测流量达到 {Usage.LimitMiB:N0} MiB，可在流量统计中关闭提醒。",false);
    }
    async Task FlushUsage(bool force)
    {
        try{await Usage.Flush(force);_usageWarning=false;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            if(!_usageWarning)Log.Add("流量统计暂未保存，将在下次写入时重试。","warning");
            _usageWarning=true;
        }
    }
    async Task SettleUsage(IEngineSession engine)
    {
        if(!engine.Probe&&engine.Alive)
        {
            using var timeout=new CancellationTokenSource(1000);
            try{ObserveUsage(engine,await engine.Stats(false,timeout.Token),DateTimeOffset.Now);}
            catch(Exception){Log.Add("无法取得断开前的最后流量读数，已保留上次采样。","warning");}
        }
        await FlushUsage(true);
    }
    public Task ConfigureUsage(long limitMiB,bool clear,CancellationToken ct=default)=>Exclusive(async token=>
    {
        if(clear&&Runtime is {Alive:true,Probe:false} live)
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(4));
            var latest=await live.Stats(false,deadline.Token);
            Usage.Observe(live,Active?.Id,latest,DateTimeOffset.Now);
        }
        await Usage.Configure(limitMiB,clear);
    },ct);
}
