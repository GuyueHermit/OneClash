using System.Security.Cryptography;

namespace OneClash.Engine;

// Separate from subscriptions, portable backups, live rates and traffic totals.
// Loaded samples are display-only. A new process cannot attest the old network.
internal sealed record DelayResult(string Name,SampleStatus Status,int? Milliseconds);
internal sealed record DelayReport(DateTimeOffset Started,string Path,int Timeout,DelayResult[] Items)
{
    internal int Responses=>Items.Count(i=>i.Status==SampleStatus.Response);
}
internal sealed record SavedTests(string Source,LastMeasurement? Download,DelayReport? Latency);
internal sealed class MeasurementHistory(Vault vault)
{
    internal const int Limit=4*1024*1024;
    internal const int MaxSources=8;
    internal sealed record Book(int Format,SavedTests[] Items);
    internal string FileName=>Path.Combine(vault.Root,"measurements.dat");
    readonly object _writer=new();
    volatile SavedTests[] _items=[];
    string? _version;
    bool _loaded;
    public string Warning {get;private set;}="";
    static string Key(Profile profile)=>Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes(profile.Id+"\0"+profile.Url)));
    internal SavedTests? For(Profile? profile)=>profile==null?null:_items.FirstOrDefault(i=>i.Source==Key(profile));

    string? Version()
    {
        var file=new FileInfo(FileName);
        if((File.GetAttributes(vault.Root)&FileAttributes.ReparsePoint)!=0||file.LinkTarget!=null||
           Directory.Exists(FileName))throw new IOException();
        if(!file.Exists)return null;
        if(file.Length>Limit+64*1024||file.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
        using var read=file.OpenRead();
        return Convert.ToHexString(SHA256.HashData(read));
    }
    static bool Valid(ResponseSamples stats)=>stats.Attempts is >=0 and <=3&&stats.Valid>=0&&
        stats.Timeouts>=0&&stats.Failed>=0&&stats.Interrupted>=0&&
        (long)stats.Valid+stats.Timeouts+stats.Failed+stats.Interrupted==stats.Attempts&&
        (stats.Valid>0)==stats.Median.HasValue&&stats.Median is not <0&&stats.Jitter is not <0&&
        (!stats.Jitter.HasValue||stats.Valid>=2);
    static bool Valid(SavedTests entry)
    {
        if(entry.Source==null||!EngineRelease.ValidHash(entry.Source)||entry.Download==null&&entry.Latency==null)return false;
        if(entry.Download is {} item)
        {
            var p=item.Plan;var report=item.Report;
            if(!item.Historical||item.Cancelled||item.Unsettled!=0||item.Reason!=""||item.Path.Length is <1 or >320||item.Started==default||
               p.Address!=""||p.Target!=""||p.Names.Length is <1 or >256||p.Names.Any(string.IsNullOrEmpty)||
               p.Names.Distinct().Count()!=p.Names.Length||p.Timeout is <200 or >15000||
               p.Cap is <131072 or >32*BenchmarkPlan.MiB||p.Budget is <131072 or >128*BenchmarkPlan.MiB||
               report.Used<0||report.Used>p.Budget||report.Skipped<0||report.Skipped>p.Names.Length||
               report.Rows.Count+report.Skipped!=p.Names.Length||
               !report.Rows.Select(r=>r.Name).SequenceEqual(p.Names.Take(report.Rows.Count))||
               report.Rows.Any(r=>!Valid(r.Idle)||!Valid(r.Loaded)||r.Status.Length is <1 or >32||
                   r.Delta.HasValue!=(r.Idle.Valid>=2&&r.Loaded.Valid>=2)||r.Limit<131072||
                   r.Mbps.HasValue!=(r.Status=="ok")||r.MiBs.HasValue!=r.Mbps.HasValue||r.Mbps is <0||r.MiBs is <0||
                   r.Bytes<0||r.Bytes>r.Limit||r.Limit>p.Cap||r.Elapsed<0)||
               report.Rows.Sum(r=>r.Bytes)!=report.Used||!report.Rows.Any(r=>r.Completed||r.Valid>0))return false;
        }
        if(entry.Latency is {} latency&&(latency.Items.Length is <1 or >50000||latency.Path.Length is <1 or >320||
            latency.Timeout is <1000 or >30000||latency.Started==default||latency.Responses==0||
            latency.Items.Any(i=>string.IsNullOrEmpty(i.Name)||!Enum.IsDefined(i.Status)||
                i.Status is SampleStatus.Waiting or SampleStatus.Cancelled or SampleStatus.Unverified||
                (i.Status==SampleStatus.Response)!=i.Milliseconds.HasValue||i.Milliseconds is <=0)||
            latency.Items.Select(i=>i.Name).Distinct().Count()!=latency.Items.Length))return false;
        return true;
    }

    // Only call from a worker. Compare the encrypted file again immediately
    // before replacement. A concurrent writer or unreadable vault wins.
    internal void Load()
    {
        lock(_writer)
        {
            try
            {
                var version=Version();
                var book=version==null?new Book(1,[]):Vault.ReadReport<Book>(FileName,Limit);
                if(book.Format!=1||book.Items.Length>MaxSources||book.Items.Any(i=>!Valid(i))||
                   book.Items.Select(i=>i.Source).Distinct().Count()!=book.Items.Length||Version()!=version)
                    throw new InvalidDataException();
                _version=version;_items=book.Items;_loaded=true;Warning="";
            }
            catch(Exception e) when(e is not OutOfMemoryException)
            {
                _loaded=false;_items=[];
                Warning="无法读取测速历史，已保留原文件。新报告仅在本次运行中可用。";
            }
        }
    }
    internal void Update(Func<ClientState> current,Profile? owner=null,LastMeasurement? download=null,
                         DelayReport? latency=null,bool clear=false)
    {
        lock(_writer)
        {
            if(!_loaded)Load();
            if(!_loaded)return;
            try
            {
                var state=current();
                var allowed=state.Profiles.Select(Key).ToHashSet(StringComparer.Ordinal);
                string? source=owner==null?null:Key(owner);
                if(source!=null&&!allowed.Contains(source))return;
                var kept=_items.Where(i=>allowed.Contains(i.Source)&&i.Source!=source).ToList();
                if(source!=null&&!clear)
                {
                    var previous=For(owner);
                    // Never persist custom test addresses, headers, arbitrary
                    // interruption text, probe secrets or live catalogues.
                    if(download!=null)download=download with{Historical=true,Reason="",
                        Report=download.Report with{Rows=download.Report.Rows.ToArray()},
                        Plan=download.Plan with{Address="",Target="",Names=[..download.Plan.Names]}};
                    var item=new SavedTests(source,download??previous?.Download,latency??previous?.Latency);
                    if(!Valid(item))throw new InvalidDataException();
                    kept.Insert(0,item);
                }
                else if(kept.Count==_items.Length)return;
                if(kept.Count>MaxSources)kept.RemoveRange(MaxSources,kept.Count-MaxSources);
                static int Size(List<SavedTests> items)=>JsonSerializer.SerializeToUtf8Bytes(new Book(1,[..items])).Length;
                while(Size(kept)>Limit)
                {
                    if(kept.Count<=1){Warning="此次报告超过 4 MiB，仅在本次运行中保留。";return;}
                    kept.RemoveAt(kept.Count-1);
                }
                if(Version()!=_version)throw new IOException();
                var book=new Book(1,[..kept]);
                Vault.WriteReport(FileName,book);
                _version=Version();_items=book.Items;Warning="";
            }
            catch(Exception e) when(e is not OutOfMemoryException)
            {
                Warning="测速历史未能更新。请检查本机存储，已有记录已保留。";
            }
        }
    }
}
