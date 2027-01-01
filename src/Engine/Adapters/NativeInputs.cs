using static OneClash.Engine.YamlTools;
using static OneClash.Engine.EnginePlan;
using Map=YamlDotNet.RepresentationModel.YamlMappingNode;
using Seq=YamlDotNet.RepresentationModel.YamlSequenceNode;

namespace OneClash.Engine;

internal static class ExternalInputs
{
    internal static (bool Proxies,bool Rules) Required(Profile p)
    {
        if(!ProviderSnapshot.Needed(p)&&!EngineRules.Needed(p))return (false,false);
        var document=ShareLinks.Parse(p.Body);
        bool Remote(string section)=>document.Map(section)?.Children.Values.OfType<Map>().Any(m=>m.Text("type")=="http")==true;
        return (Remote("proxy-providers"),Remote("rule-providers"));
    }
    internal static bool Missing(Profile p)
    {
        var (proxies,rules)=Required(p);
        return proxies&&(p.ProxySnapshot==null||p.ProxySnapshot.Feeds.Count==0)||rules&&p.RuleSnapshot==null;
    }

#if !ONECLASH_TUNNEL
    // Called on a user-requested first import/connection only. A bad or
    // out-of-date snapshot is an error, never permission to redownload it.
    internal static async Task<Profile> First(Profile p,CancellationToken ct,SourceFetch? context=null)
    {
        var (proxies,rules)=Required(p);
        if(proxies&&(p.ProxySnapshot==null||p.ProxySnapshot.Feeds.Count==0))
            p=p with{ProxySnapshot=await ProviderSnapshot.Capture(p,null,ct,context)};
        if(rules&&p.RuleSnapshot==null)p=p with{RuleSnapshot=await EngineRules.Capture(p,null,ct,context:context)};
        return p;
    }
#endif
}

internal sealed partial class EngineWorker
{
    sealed class UnknownOutbound(string type):Exception
    {
        internal string Protocol=>type;
    }

    // Keep the original Catalog and profile. Remove only nodes independently
    // rejected by this exact parser, and never erase a saved pin or a rule.
    static void ExcludeUnavailable(Map data,Catalog catalog,IReadOnlySet<string> excluded,Profile p,string version)
    {
        if(data.Seq("proxies") is not {} entries)return;
        var denied=new HashSet<string>(StringComparer.Ordinal);
        foreach(var row in entries.Children.Cast<Map>().ToArray())
        {
            var type=row.Text("type");
            if(type.ToLowerInvariant() is "module" or "script" or "tailscale" or "easytier")
                throw Unsupported("可执行模块或额外网络接口",incompatible:true);
            if(!excluded.Contains(type))continue;
            var key=row.Text("name");
            denied.Add(key);
            catalog.Nodes[key]=catalog.Nodes[key] with{Restriction=$"Mihomo {version} 无法解析此协议，原节点已保留"};
            entries.Children.Remove(row);
        }
        if(denied.Count==0)return;
        if(data.Map("proxy-providers")?.Children.Count>0)throw Unsupported("集合依赖包含不受支持的节点",incompatible:true);
        if(entries.Children.Cast<Map>().Any(m=>denied.Contains(m.Text("dialer-proxy"))))
            throw Unsupported("前置代理不可用",incompatible:true);
        if(p.Selection.Any(pair=>denied.Contains(Catalog.Unwrap(pair.Value))))
            throw new UserError("手选节点在此版本不可用，请先重选。"){Incompatible=true,RequiresSelection=true};
        foreach(var g in data.Seq("proxy-groups")!.Children.Cast<Map>())
        {
            if(g.Seq("proxies") is not {} members)continue;
            var valid=members.Children.Select(x=>x.Str()).Where(name=>!denied.Contains(name)).ToArray();
            if(valid.Length==0)throw Unsupported("策略组已没有可用成员",incompatible:true);
            g.Set("proxies",Strings(valid));
        }
    }
}
