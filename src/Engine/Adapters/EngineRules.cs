using System.Security.Cryptography;
using System.Text.Json.Serialization;
using static OneClash.Engine.YamlTools;
using Map=YamlDotNet.RepresentationModel.YamlMappingNode;
using Seq=YamlDotNet.RepresentationModel.YamlSequenceNode;

namespace OneClash.Engine;

internal sealed partial record Profile
{
    // The service can recompute the same binding without seeing the
    // subscription URL, conditional headers or update credentials.
    [JsonIgnore] internal string? SealedOrigin {get;init;}
    [JsonIgnore] internal string SourceOrigin=>SealedOrigin??(Url.Length==0?"":Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes(Url))));
    [JsonIgnore] internal IReadOnlyDictionary<string,EngineRules.Binary>? BinaryRules {get;init;}
}

// Only explicit refresh performs I/O. Each copy is bound to the precise source
// document, kept in the encrypted vault and validated before switching workers.
internal sealed record EngineRules(string Revision,Dictionary<string,string[]> Values)
{
    internal sealed record Binary(string Behavior,byte[] Bytes,string Digest,int Version);
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string,Binary>? Files {get;init;}
    public DateTimeOffset? Captured {get;init;}
    internal sealed record Stamp(DateTimeOffset At,int Interval,int Size,string Digest,string? RequestKey=null);
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string,Stamp>? Stamps {get;init;}
    internal static string[] Due(Profile p,DateTimeOffset now)
    {
        if(p.RuleSnapshot is not {Stamps:{} stamps} snapshot||snapshot.Revision!=Fingerprint(p))return [];
        return stamps.Where(pair=>pair.Value is {Interval:>0} s&&now-s.At>=TimeSpan.FromSeconds(s.Interval))
            .Select(pair=>pair.Key).ToArray();
    }
    static string Seal(string revision,string name,string kind,byte[] blob)
    {
        using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(Encoding.UTF8.GetBytes("mrs/1\n"+revision+"\n"+name+"\n"+kind+"\n"));
        sha.AppendData(blob);
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }
    internal static string Fingerprint(Profile p)=>Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes(p.Id+"\n"+p.SourceOrigin+"\n"+p.Body)));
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
        if(provider.Text("format") is not ("" or "yaml" or "text" or "mrs")||
            provider.Text("format")=="mrs"&&provider.Text("behavior")=="classical"||
            provider.Text("behavior") is not ("domain" or "ipcidr" or "classical")||
            provider.Get("interval")!=null&&(!int.TryParse(provider.Text("interval"),out var seconds)||seconds<0)||
            provider.Children.Any(k=>k.Key.Str()!="header"&&(k.Value is not YamlDotNet.RepresentationModel.YamlScalarNode||
                k.Key.Str() is not ("url" or "type" or "behavior" or "format" or "path" or "interval" or "proxy" or "size-limit"))))
            throw EnginePlan.Unsupported("规则源的下载选项或格式无法保留");
        _=new ProviderRequest(provider);
    }
#if !ONECLASH_TUNNEL
    internal static Task<EngineRules> Capture(Profile p,CancellationToken ct)=>Capture(p,null,ct);
    internal static async Task<EngineRules> Capture(Profile p,string? only,CancellationToken ct,HttpClient? transport=null,
        SourceFetch? context=null,IReadOnlySet<string>? also=null)
    {
        ct.ThrowIfCancellationRequested();
        Dictionary<string,Stamp> stamps=new(StringComparer.Ordinal);
        Dictionary<string,string[]> values=new(StringComparer.Ordinal);
        Dictionary<string,Binary> files=new(StringComparer.Ordinal);
        int remaining=SubscriptionSource.Limit,expanded=MrsReader.MaxBytes;
        var revision=Fingerprint(p);
        var providers=Remote(ShareLinks.Parse(p.Body)).ToArray();
        if(providers.Length>64)throw EnginePlan.Unsupported("规则源数量过多");
        foreach(var entry in providers)Validate(entry.Provider);
        if(only!=null)
        {
            if(!providers.Any(x=>x.Name==only))throw EnginePlan.Unsupported("未找到要刷新的规则源");
            if(providers.Length>1)
            {
                if(p.RuleSnapshot?.Stamps==null||p.RuleSnapshot.Revision!=revision)
                    throw EnginePlan.Unsupported("其他规则源缺少本地快照，请先更新全部规则");
                _=Materialize(p,ct);
            }
        }
        var fetched=new Dictionary<string,byte[]>(StringComparer.Ordinal);
        foreach(var (name,provider) in providers)
        {
            ct.ThrowIfCancellationRequested();
            if(only!=null&&only!=name&&also?.Contains(name)!=true)
            {
                var prior=p.RuleSnapshot!;
                var stamp=prior.Stamps![name];
                if((remaining-=stamp.Size)<0)throw EnginePlan.Unsupported("规则快照合计超过 8 MiB");
                stamps.Add(name,stamp);
                if(prior.Files?.GetValueOrDefault(name) is {} old)
                {
                    expanded-=MrsReader.Validate(old.Bytes,old.Behavior,ct,expanded);
                    files.Add(name,old);
                }
                else values.Add(name,prior.Values[name]);
                continue;
            }
            var request=new ProviderRequest(provider);
            if(!fetched.TryGetValue(request.Key,out var bytes))
            {
                bytes=await request.Capture(p,context,remaining,true,ct,transport);
                fetched.Add(request.Key,bytes);
            }
            if(bytes.Length>Math.Min(remaining,request.Limit))throw EnginePlan.Unsupported("规则快照超过大小限制");
            remaining-=bytes.Length;
            int.TryParse(provider.Text("interval"),out int interval);
            var now=DateTimeOffset.UtcNow;
            if(provider.Text("format")=="mrs")
            {
                var behavior=provider.Text("behavior");
                expanded-=MrsReader.Validate(bytes,behavior,ct,expanded);
                files.Add(name,new(behavior,bytes,Seal(revision,name,behavior,bytes),1));
                stamps.Add(name,new(now,interval,bytes.Length,files[name].Digest,request.Key));
                continue;
            }
            string body;
            try{body=new UTF8Encoding(false,true).GetString(bytes).Trim('\uFEFF',' ','\r','\t','\n');}
            catch(DecoderFallbackException){throw EnginePlan.Unsupported("规则源编码");}
            if(body.StartsWith('<')||body.Contains('\0'))throw EnginePlan.Unsupported("规则源不是文本列表");
            string[] entries;
            if(provider.Text("format")=="text")
                entries=body.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
                    .Where(x=>!x.StartsWith('#')).ToArray();
            else
            {
                var data=Read(body);
                if(data.Children.Count!=1||data.Seq("payload") is not Seq payload)
                    throw EnginePlan.Unsupported("规则源缺少 payload");
                entries=payload.Children.Select(item=>item.Str()).ToArray();
            }
            if(entries.Length==0||entries.Any(x=>string.IsNullOrWhiteSpace(x)||x.Length>4096||x.Any(char.IsControl)))
                throw EnginePlan.Unsupported("规则源内容不完整");
            values.Add(name,entries);
            stamps.Add(name,new(now,interval,bytes.Length,Seal(revision,name,provider.Text("behavior"),
                Encoding.UTF8.GetBytes(string.Join('\n',entries))),request.Key));
        }
        if(values.Count+files.Count==0)throw new UserError("当前订阅没有远程规则。");
        return new(revision,values){Files=files.Count==0?null:files,Stamps=stamps,Captured=DateTimeOffset.UtcNow};
    }
#endif
    internal static Profile Materialize(Profile p,CancellationToken ct=default)
    {
        if(p.RuleSnapshot==null||p.RuleSnapshot.Revision!=Fingerprint(p))return p;
        var source=ShareLinks.Parse(p.Body);
        var cache=p.RuleSnapshot;
        int expanded=MrsReader.MaxBytes,remaining=SubscriptionSource.Limit;
        int matched=0;
        foreach(var (name,provider) in Remote(source))
        {
            ct.ThrowIfCancellationRequested();
            Validate(provider);
            if(++matched>64)throw EnginePlan.Unsupported("规则源数量过多");
            string behavior=provider.Text("behavior");
            string[]? rows;
            if(provider.Text("format")=="mrs")
            {
                if(cache.Files==null||!cache.Files.TryGetValue(name,out var file)||file?.Bytes==null||
                   file.Version!=1||file.Behavior!=behavior||(remaining-=file.Bytes.Length)<0||
                   file.Digest!=Seal(cache.Revision,name,behavior,file.Bytes))
                    throw EnginePlan.Unsupported("MRS 规则快照缺失或已损坏，请更新快照");
                expanded-=MrsReader.Validate(file.Bytes,behavior,ct,expanded);
                rows=[];
            }
            else if(cache.Values==null||!cache.Values.TryGetValue(name,out rows)||rows==null||rows.Length==0||
                rows.Any(r=>string.IsNullOrWhiteSpace(r)||r.Length>4096||r.Any(char.IsControl)))
                throw EnginePlan.Unsupported("缺少已验证的规则快照。"+TunSafety.Refresh);
            if(cache.Stamps!=null)
            {
                int.TryParse(provider.Text("interval"),out int interval);
                var digest=cache.Files?.GetValueOrDefault(name)?.Digest??
                    Seal(cache.Revision,name,behavior,Encoding.UTF8.GetBytes(string.Join('\n',rows)));
                if(!cache.Stamps.TryGetValue(name,out var stamp)||stamp==null||stamp.Interval!=interval||
                    stamp.Size<1||stamp.Size>new ProviderRequest(provider).Limit||stamp.Digest!=digest||
                    cache.Files?.GetValueOrDefault(name) is {} stored&&stamp.Size!=stored.Bytes.Length)
                    throw EnginePlan.Unsupported("规则快照校验失败。"+TunSafety.Refresh);
            }
            if(provider.Text("format")=="mrs")continue;
            provider.Children.Clear();
            provider.Set("type",S("inline"));provider.Set("behavior",S(behavior));provider.Set("payload",Strings(rows));
        }
        if(cache.Values==null||cache.Values.Count+(cache.Files?.Count??0)!=matched||
            cache.Stamps!=null&&(cache.Stamps.Count!=matched||cache.Stamps.Values.Sum(s=>(long)s.Size)>SubscriptionSource.Limit))
            throw EnginePlan.Unsupported("规则快照代次不一致。"+TunSafety.Refresh);
        return p with{Body=source.ToYaml(),RuleSnapshot=null,BinaryRules=cache.Files};
    }
    internal static IReadOnlyDictionary<string,byte[]>? ApplyNative(Profile p,Map data)
    {
        if(p.BinaryRules==null)return null;
        Dictionary<string,byte[]> files=new(StringComparer.Ordinal);
        foreach(var (name,file) in p.BinaryRules)
        {
            if(data.Map("rule-providers")?.Map(name) is not {} provider)continue;
            if(provider.Text("type")!="http"||provider.Text("format")!="mrs"||provider.Text("behavior")!=file.Behavior)
                throw EnginePlan.Unsupported("本地规则依赖已变化");
            var path="set-"+file.Digest+".mrs";
            files.Add(path,file.Bytes);
            provider.Children.Clear();
            provider.Set("type",S("file"));provider.Set("behavior",S(file.Behavior));
            provider.Set("format",S("mrs"));provider.Set("path",S("./"+path));
        }
        return files;
    }
}
#if !ONECLASH_TUNNEL
internal sealed partial class Client
{
    internal Task CacheRules(Profile expected,CancellationToken ct)=>Exclusive(async token=>
    {
        if(Active!=expected||Testing||ProviderLoading)throw new UserError("当前订阅或测速状态已变化。");
        var candidate=expected;
        var document=ShareLinks.Parse(candidate.Body);
        bool Remote(string key)=>document.Map(key)?.Children.Values.OfType<Map>().Any(x=>x.Text("type")=="http")==true;
        var fetch=Fetch(candidate);
        if(Remote("proxy-providers"))candidate=candidate with{ProxySnapshot=await ProviderSnapshot.Capture(candidate,null,token,fetch)};
        if(Remote("rule-providers"))candidate=candidate with{RuleSnapshot=await EngineRules.Capture(candidate,null,token,context:fetch)};
        if(candidate==expected)throw new UserError("当前订阅没有远程规则或代理集合。");
        await CommitFrozen(expected,candidate,Runtime,EngineFor(expected),token);
    },ct);
}
#endif
