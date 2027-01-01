#if !ONECLASH_TUNNEL
namespace OneClash.Engine;

internal sealed partial class CoreSession
{
    internal async Task<BenchmarkReport> Measure(BenchmarkPlan plan,Action<BenchmarkProgress>? progress,
        CancellationToken ct,IReadOnlyDictionary<string,string>? proofs=null)
    {
        if(!Probe)throw new UserError("请使用独立测速实例。");
        bool Authorized(string name)=>proofs==null||!proofs.TryGetValue(name,out var expected)||Catalog.Proof(name)==expected;
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct,_lifetime.Token);
        return await new EngineProbe(_packages,Package,_profile,_prefs,Catalog,Authorized).Measure(plan,p=>progress?.Invoke(p),linked.Token);
    }

    internal async Task<int> Test(Node node,Preferences prefs,CancellationToken ct)
    {
        if(node.Restriction!=null||Catalog.DirectAlias(node.Name))return 0;
        using var api=_worker.DelayClient();
        return await _worker.LookupDelay(api,node,prefs,ct)??0;
    }
}
#endif
