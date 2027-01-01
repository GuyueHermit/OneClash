namespace OneClash.Engine;

internal sealed partial class CoreSession
{
    internal int ControllerPort=>_worker.Plan.Api;
    public bool CompactDirectory=>Catalog.Nodes.Values.Any(n=>n.Automatic&&!_profile.Selection.ContainsKey(n.Name));

    public async Task<Catalog> Observe(CancellationToken ct)
    {
        await _transition.WaitAsync(ct);
        try{return CompactDirectory?await _worker.ReadWinners(_profile,ct):Catalog;}
        finally{_transition.Release();}
    }
}

internal sealed partial class EngineWorker
{
    internal async Task<Catalog> ReadWinners(Profile profile,CancellationToken ct)
    {
        var current=Plan.Catalog;
        using var doc=await ReadDirectoryJson("proxies",ct);
        var live=doc.RootElement.Get("proxies");
        Dictionary<string,Node>? changed=null;
        foreach(var n in current.Nodes.Values)
        {
            if(!n.Automatic||profile.Selection.ContainsKey(n.Name)||Plan.FixedRoutes?.ContainsKey(n.Name)==true)continue;
            string now=live.Get(n.Name).Get("now").RequiredName();
            var names=n.Members.Where(x=>current.Nodes.GetValueOrDefault(x)?.RawName==now).Distinct().Take(2).ToArray();
            if(names.Length!=1||current.DirectAlias(names[0])||names[0] is "PASS" or "COMPATIBLE" or "PASS-RULE")
                throw EnginePlan.Unsupported("自动策略返回了无法核对的来源");
            if(n.Now!=names[0])(changed??=new(current.Nodes,StringComparer.Ordinal))[n.Name]=n with{Now=names[0]};
        }
        if(changed!=null)Plan=Plan with{Catalog=current with{Nodes=changed}};
        return Plan.Catalog;
    }
}
