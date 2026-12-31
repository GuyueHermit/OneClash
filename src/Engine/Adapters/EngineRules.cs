using System.Security.Cryptography;
using static OneClash.Engine.YamlTools;
using Map=YamlDotNet.RepresentationModel.YamlMappingNode;
using Seq=YamlDotNet.RepresentationModel.YamlSequenceNode;

namespace OneClash.Engine;

// Only explicit refresh performs I/O. Each copy is bound to the precise source
// document, kept in the encrypted vault and validated before switching workers.
internal sealed record EngineRules(string Revision,Dictionary<string,string[]> Values)
{
    internal static string Fingerprint(Profile p)=>Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes(p.Id+"\n"+p.Url+"\n"+p.Body)));
    static IEnumerable<(string Name,Map Provider)> Remote(Map map)
    {
        if(map.Map("rule-providers") is not {} providers)yield break;
        foreach(var item in providers.Children)
            if(item.Value is Map provider&&provider.Text("type")=="http")yield return (item.Key.Str(),provider);
    }
    // A hint only. Parse and validate the potentially large document in the refresh operation.
    internal static bool Needed(Profile p)=>p.Body.Contains("rule-providers",StringComparison.Ordinal)&&
        (p.Body.Contains("http://",StringComparison.OrdinalIgnoreCase)||p.Body.Contains("https://",StringComparison.OrdinalIgnoreCase));
    static void Validate(Map provider)
    {
        if(provider.Text("format") is not ("" or "yaml" or "text")||
            provider.Text("behavior") is not ("domain" or "ipcidr" or "classical")||
            provider.Text("proxy") is not ("" or "DIRECT")||
            provider.Children.Keys.Any(k=>k.Str() is not ("url" or "type" or "behavior" or "format" or "path" or "interval" or "proxy")))
            throw EnginePlan.Unsupported("此规则源暂不支持本机快照");
    }
    internal static async Task<EngineRules> Capture(Profile p,CancellationToken ct)
    {
        Dictionary<string,string[]> values=new(StringComparer.Ordinal);
        long total=0;
        foreach(var (name,provider) in Remote(ShareLinks.Parse(p.Body)))
        {
            Validate(provider);
            if(values.Count>=64)throw EnginePlan.Unsupported("规则源数量过多");
            var content=await SubscriptionSource.Download(new Profile{Title="规则快照",Url=provider.Text("url")},false,true,ct);
            total+=Encoding.UTF8.GetByteCount(content.Body);
            if(total>SubscriptionSource.Limit)throw EnginePlan.Unsupported("规则快照超过 8 MiB");
            string[] entries;
            if(provider.Text("format")=="text")
                entries=content.Body.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
                    .Where(x=>!x.StartsWith('#')).ToArray();
            else
            {
                var data=Read(content.Body);
                if(data.Children.Count!=1||data.Seq("payload") is not Seq payload)
                    throw EnginePlan.Unsupported("规则源缺少 payload");
                entries=payload.Children.Select(item=>item.Str()).ToArray();
            }
            if(entries.Length==0||entries.Any(x=>string.IsNullOrWhiteSpace(x)||x.Length>4096||x.Any(char.IsControl)))
                throw EnginePlan.Unsupported("规则源内容不完整");
            values.Add(name,entries);
        }
        if(values.Count==0)throw new UserError("当前订阅没有远程规则。");
        return new(Fingerprint(p),values);
    }
    internal static Profile Materialize(Profile p)
    {
        if(p.RuleSnapshot==null||p.RuleSnapshot.Revision!=Fingerprint(p))return p;
        var source=ShareLinks.Parse(p.Body);
        foreach(var (name,provider) in Remote(source))
        {
            Validate(provider);
            if(!p.RuleSnapshot.Values.TryGetValue(name,out var rows)||rows.Length==0)
                throw EnginePlan.Unsupported("缺少已验证的规则快照");
            string behavior=provider.Text("behavior");
            provider.Children.Clear();
            provider.Set("type",S("inline"));provider.Set("behavior",S(behavior));provider.Set("payload",Strings(rows));
        }
        return p with{Body=source.ToYaml(),RuleSnapshot=null};
    }
}
internal sealed partial class Client
{
    internal Task CacheRules(Profile expected,CancellationToken ct)=>Exclusive(async token=>
    {
        if(Active!=expected||Testing||ProviderLoading)throw new UserError("当前订阅或测速状态已变化。");
        var candidate=expected with{RuleSnapshot=await EngineRules.Capture(expected,token)};
        var resolved=EngineRules.Materialize(candidate);
        if(EngineFor(expected) is {} package)
        {
            await using var check=await EngineWorker.Prepare(new(Vault),package,resolved,Prefs,token);
            await check.Start(token);
        }
        else await CoreSession.Validate(Package,Vault,resolved,Prefs,token);
        token.ThrowIfCancellationRequested();
        if(Active!=expected)throw new UserError("订阅已变化，请重试。");
        await Save(State.Put(candidate));
    },ct);
}
