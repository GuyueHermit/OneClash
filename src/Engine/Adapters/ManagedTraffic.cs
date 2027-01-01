namespace OneClash.Engine;

internal sealed partial class EngineWorker
{
    readonly string _flowScope=Guid.NewGuid().ToString("N");
    internal static (long Down,long Up) ReadTotals(JsonElement data)
    {
        if(!data.TryCount("downloadTotal",out long down)||!data.TryCount("uploadTotal",out long up)||
           data.Get("connections").ValueKind is not (JsonValueKind.Array or JsonValueKind.Null))
            throw EnginePlan.Unsupported("内核计量响应不完整");
        return (down,up);
    }
    internal async Task<MeterFrame> Counters(bool details,CancellationToken ct)
    {
        using var reply=await ReadDirectoryJson("connections",ct);
        var data=reply.RootElement;
        var totals=ReadTotals(data);
        var seen=new HashSet<Guid>();
        var appRows=new List<FlowReading>();
        var visible=new List<Flow>();
        var sources=Plan.SourceAliases?.ToDictionary(x=>x.Value,x=>x.Key,StringComparer.Ordinal);
        var cat=Plan.Catalog;
        foreach(var row in data.Get("connections").Items())
        {
            ct.ThrowIfCancellationRequested();
            var meta=row.Get("metadata");
            var id=row.Str("id");
            if(!Guid.TryParseExact(id,"D",out var keyId)||!DateTimeOffset.TryParse(row.Str("start"),out var started)||
                !row.TryCount("download",out long down)||!row.TryCount("upload",out long up)||!seen.Add(keyId))continue;
            var app=Plan.Identify?meta.Str("process"):"";
            if(app.Length>260||app.Any(char.IsControl))app="";
            var origins=row.Get("providerChains").Items().Select(x=>x.ValueKind==JsonValueKind.String?x.GetString():null).ToArray();
            var chain=row.Get("chains").Items().Select(x=>x.ValueKind==JsonValueKind.String?x.GetString()!:"").ToArray();
            string node="",provider="";
            for(int i=0;i<chain.Length;i++)
            {
                if(i<origins.Length&&origins[i]==null)continue;
                string name=chain[i],source=origins.ElementAtOrDefault(i)??"";
                if(source!=""&&sources?.GetValueOrDefault(source) is {} label)
                {
                    var key=Node.SourceKey(label,name);
                    if(!cat.Nodes.ContainsKey(key))continue;
                    chain[i]=key;
                    if(i==0){node=name;provider=label;}
                }
                else if(i==0&&source.Length==0&&(origins.Length>0||cat.Providers.Count==0)&&
                        cat.Nodes.GetValueOrDefault(name) is {Group:false,Provider:null})node=name;
            }
            appRows.Add(new(id,started.UtcTicks,node,provider,app,down,up));
            if(!details)continue;
            string ip=meta.Str("destinationIP"),host=meta.Str("host");
            visible.Add(new(_flowScope+"/"+id,host.Length==0?ip:host,ip,meta.Str("destinationPort"),app,
                meta.Str("network").ToUpperInvariant(),(row.Str("rule")+" "+row.Str("rulePayload")).Trim(),
                string.Join("  ›  ",chain.Reverse()),down,up,started));
        }
        long memory=Math.Max(0,data.Num("memory"));
        if(memory<=0&&details&&Alive)
        {
            try{_process!.Refresh();memory=_process.WorkingSet64;}
            catch(Exception e)when(e is InvalidOperationException or System.ComponentModel.Win32Exception){}
        }
        return new(totals.Down,totals.Up,memory,appRows,visible);
    }

    internal bool HasFlowScope(string id)=>id.StartsWith(_flowScope+"/",StringComparison.Ordinal);
    internal async Task CloseFlow(string? id,CancellationToken ct)
    {
        string path="connections";
        if(id!=null)
        {
            string prefix=_flowScope+"/";
            if(!id.StartsWith(prefix,StringComparison.Ordinal)||!Guid.TryParseExact(id[prefix.Length..],"D",out var key))
                throw new UserError("此连接已过期，请刷新列表。");
            path+="/"+key.ToString("D");
        }
        await Send(HttpMethod.Delete,path,null,ct);
    }
}

internal sealed partial class CoreSession
{
    readonly NativeMeter _meter=new();
    long _trafficEpoch=1,_sample;
    // Only a listener-free instance of the same subscription and artifact
    // can finish a previous transfer. Serialise all its reads with the new
    // instance, including clear, disconnect and an explicit close-all.
    sealed class Drain(EngineWorker worker,long epoch,UsageBytes seen)
    {
        internal readonly EngineWorker Worker=worker;
        internal readonly long Epoch=epoch;
        internal readonly long Deadline=Environment.TickCount64+30_000;
        internal UsageBytes Seen=seen;
        internal readonly CancellationTokenSource Stop=new();
    }
    readonly List<Drain> _drains=[];
    async Task RetireTraffic(EngineWorker worker,bool drain)
    {
        if(!drain)await FinishDrains();
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(1));
        bool live=false;
        try
        {
            var frame=await worker.Counters(false,limit.Token);
            _meter.Sample(_trafficEpoch,++_sample,frame);
            live=frame.Active.Count>0;
        }
        catch(Exception e)when(e is not OutOfMemoryException){} // retain last successful watermark
        var epoch=_trafficEpoch++;
        if(!live||!drain){await worker.DisposeAsync();return;}
        if(_drains.Count>=2)await FinishDrain(_drains[0]);
        var item=new Drain(worker,epoch,_meter.Observed);
        _drains.Add(item);
        _=MonitorDrain(item,item.Stop.Token);
    }
    async Task MonitorDrain(Drain item,CancellationToken ct)
    {
        try
        {
            while(true)
            {
                await Task.Delay(750,ct);
                await _transition.WaitAsync(ct);
                try
                {
                    if(!_drains.Contains(item))return;
                    var frame=await Tail(item,false);
                    if(frame==null||frame.Active.Count==0||Environment.TickCount64>=item.Deadline)
                    {
                        await FinishDrain(item,false);
                        return;
                    }
                }
                finally{_transition.Release();}
            }
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
    }
    async Task<MeterFrame?> Tail(Drain item,bool details)
    {
        using var limit=new CancellationTokenSource(TimeSpan.FromMilliseconds(600));
        try
        {
            var frame=await item.Worker.Counters(details,limit.Token);
            var delta=new UsageBytes(Math.Max(0,frame.Down-item.Seen.Down),Math.Max(0,frame.Up-item.Seen.Up));
            item.Seen+=delta;
            _meter.AddDrain(item.Epoch,delta);
            return frame;
        }
        catch(Exception e)when(e is not OutOfMemoryException){return null;}
    }
    async Task FinishDrain(Drain item,bool read=true)
    {
        if(!_drains.Remove(item))return;
        item.Stop.Cancel();
        item.Stop.Dispose();
        if(read)await Tail(item,false);
        await item.Worker.DisposeAsync();
    }
    async Task FinishDrains()
    {
        foreach(var item in _drains.ToArray())await FinishDrain(item);
    }
    async Task<Traffic> ReadTraffic(bool details,CancellationToken ct)
    {
        await _transition.WaitAsync(ct);
        try
        {
            var frame=await _worker.Counters(details,ct);
            int count=frame.Active.Count;
            foreach(var item in _drains)
            {
                ct.ThrowIfCancellationRequested();
                if(await Tail(item,details) is not {} tail)continue;
                count+=tail.Active.Count;
                frame=frame with{Details=[..frame.Details,..tail.Details],Memory=frame.Memory+tail.Memory,Count=count};
            }
            return _meter.Sample(_trafficEpoch,++_sample,frame);
        }
        finally{_transition.Release();}
    }
    async Task CloseTraffic(string? id,CancellationToken ct)
    {
        await _transition.WaitAsync(ct);
        try
        {
            if(id==null)await FinishDrains();
            var owner=id==null?null:_drains.FirstOrDefault(item=>item.Worker.HasFlowScope(id));
            await (owner?.Worker??_worker).CloseFlow(id,ct);
        }
        finally{_transition.Release();}
    }
}
