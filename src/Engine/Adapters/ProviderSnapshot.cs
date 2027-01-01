using System.Security.Cryptography;
using System.Text.Json.Serialization;
using static OneClash.Engine.YamlTools;
using Map=YamlDotNet.RepresentationModel.YamlMappingNode;
using Seq=YamlDotNet.RepresentationModel.YamlSequenceNode;

namespace OneClash.Engine;

internal sealed partial record Profile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ProviderSnapshot? ProxySnapshot {get;init;}
}

internal sealed partial record Catalog
{
    internal bool Frozen {get;init;}
    // A proof concerns the named member, not all its neighbours. A temporary
    // deletion therefore keeps the proof and the original selection intact.
    internal bool Replaced(Profile profile,string group,string? key)=>Frozen&&key!=null&&
        profile.ProxySnapshot?.Pins?.GetValueOrDefault(group) is {} accepted&&
        accepted.Name==key&&accepted.Proof!=Proof(key);
    internal Profile BindProofs(Profile p)
    {
        var old=p.ProxySnapshot;
        var pins=new Dictionary<string,ProviderSnapshot.Pin>(StringComparer.Ordinal);
        foreach(var (group,saved) in p.Selection)
        {
            string? key=Nodes.TryGetValue(group,out var n)?RestoreKey(saved,n):null;
            var prior=old?.Pins?.GetValueOrDefault(group);
            if(prior!=null&&(key==null||prior.Name==key))pins[group]=prior;
            else if(key!=null&&Proof(key) is {} proof)pins[group]=new(key,proof);
        }
        if((old?.Pins?.Count??0)==pins.Count&&pins.All(x=>old?.Pins?.GetValueOrDefault(x.Key)==x.Value))return p;
        old??=new(EngineRules.Fingerprint(p),new(StringComparer.Ordinal));
        return p with{ProxySnapshot=old with{Pins=pins}};
    }
}

// Kept inside the per-user encrypted vault only. A switch never invokes
// Capture: it can only consume the exact, already authorized input.
internal sealed record ProviderSnapshot(string Revision,Dictionary<string,ProviderSnapshot.Feed> Feeds)
{
    internal sealed record Feed(string Text,string Digest,DateTimeOffset At,int Interval,string? RequestKey=null);
    internal sealed record Pin(string Name,string Proof);
    public Dictionary<string,Pin> Pins {get;init;}=new(StringComparer.Ordinal);
    static string Digest(string text)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal static bool Needed(Profile p)=>p.Body.Contains("proxy-providers",StringComparison.Ordinal)&&
        (p.Body.Contains("http://",StringComparison.OrdinalIgnoreCase)||p.Body.Contains("https://",StringComparison.OrdinalIgnoreCase));
    internal static Profile Rebind(Profile prior,Profile next)
    {
        if(prior.ProxySnapshot is not {} cache||prior.Id!=next.Id)return next;
        if(prior.Url==next.Url&&prior.Body==next.Body)return next;
        // An editor or subscription refresh can change only rules and text.
        // Compare the entire expanded provider declaration, including its
        // fetch policy, filters, aliases and overrides. Never re-authorize a
        // changed source, even if a URL happens to return the same payload.
        var before=ShareLinks.Parse(prior.Body).Map("proxy-providers");
        var after=ShareLinks.Parse(next.Body).Map("proxy-providers");
        bool same=before!=null&&after!=null&&prior.Url==next.Url&&
            cache.Revision==EngineRules.Fingerprint(prior)&&before.ToYaml()==after.ToYaml();
        if(same)
        {
            // Reject damaged bytes before rebinding. The regular worker
            // preflight then checks membership against the new group tree.
            Freeze(prior,before!);
            return next with{ProxySnapshot=cache with{Revision=EngineRules.Fingerprint(next)}};
        }
        // Preserve previously confirmed proofs across disappearance,
        // but drop the downloads. The user must authorize the new source.
        return next with{ProxySnapshot=cache.Pins is {Count:>0}
            ?new(EngineRules.Fingerprint(next),new(StringComparer.Ordinal)){Pins=cache.Pins}:null};
    }
    static int CheckRemote(Map m)
    {
        if(m.Text("type")!="http"||
            m.Children.Keys.Any(k=>k.Str() is not ("type" or "url" or "proxy" or "path" or "interval" or
                "header" or "filter" or "exclude-filter" or "exclude-type" or "override" or "dialer-proxy" or "health-check" or "size-limit")))
            throw EnginePlan.Unsupported("代理集合含有无法保留的下载代理、认证或资源选项");
        _=new ProviderRequest(m);
        if(m.Get("interval")==null)return 0;
        if(!int.TryParse(m.Text("interval"),out int seconds)||seconds<0)
            throw EnginePlan.Unsupported("代理集合刷新间隔");
        return seconds;
    }

    internal static Seq ReadPayload(string text,Map provider)
    {
        long size=Encoding.UTF8.GetByteCount(text);
        if(size>SubscriptionSource.Limit||provider.Get("size-limit")!=null&&
           (!long.TryParse(provider.Text("size-limit"),out long max)||max<0||max>0&&size>max))
            throw EnginePlan.Unsupported("代理集合超过大小限制");
        var root=Read(text);
        if(root.Children.Count!=1||root.Seq("proxies") is not {} payload)
            throw EnginePlan.Unsupported("代理集合需要 YAML proxies 列表");
        Validate(payload);
        return payload;
    }

    // Validate names before the upstream parser can collapse duplicates.
    // Do not strip unknown protocol parameters or reimplement its decoder.
    internal static void Validate(Seq payload)
    {
        if(payload.Children.Count is <1 or >30000)throw EnginePlan.Unsupported("代理集合为空或过大");
        var names=new HashSet<string>(StringComparer.Ordinal);
        foreach(var row in payload.Children)
        {
            if(row is not Map m||m.Text("name") is not {Length:>0 and <=512} name||string.IsNullOrWhiteSpace(name)||
                name.Any(char.IsControl)||!names.Add(name)||m.Text("type").Length==0)
                throw EnginePlan.Unsupported("同一集合中的节点重名或缺少名称、类型");
            if(m.Text("type").ToLowerInvariant() is "module" or "script" or "tailscale" or "easytier")
                throw EnginePlan.Unsupported("代理集合包含特殊出站");
        }
    }

#if !ONECLASH_TUNNEL
    internal static async Task<ProviderSnapshot> Capture(Profile p,string? only,CancellationToken ct,SourceFetch? context=null,IReadOnlySet<string>? also=null)
    {
        var map=ShareLinks.Parse(p.Body).Map("proxy-providers")??throw EnginePlan.Unsupported("未找到代理集合");
        if(map.Children.Count>64)throw EnginePlan.Unsupported("代理集合数量超过 64 个");
        var revision=EngineRules.Fingerprint(p);
        var prior=p.ProxySnapshot;
        var feeds=new Dictionary<string,Feed>(StringComparer.Ordinal);
        var work=new List<(string Name,Map Provider,int Interval)>();
        foreach(var (key,value) in map.Children)
        {
            ct.ThrowIfCancellationRequested();
            if(value is not Map provider)throw EnginePlan.Unsupported("代理集合格式");
            if(provider.Text("type")=="inline")
            {
                _=Payload(p,key.Str(),provider);
                continue;
            }
            work.Add((key.Str(),provider,CheckRemote(provider)));
        }
        if(only!=null&&!work.Any(x=>x.Name==only))throw EnginePlan.Unsupported("不是可更新的远程代理集合");
        var fetched=new Dictionary<string,(Feed Feed,int Size)>(StringComparer.Ordinal);
        long total=0;
        foreach(var (source,provider,interval) in work)
        {
            ct.ThrowIfCancellationRequested();
            Feed current;
            if(only!=null&&only!=source&&also?.Contains(source)!=true)
                current=ReadFeed(p,source,interval,revision);
            else
            {
                var request=new ProviderRequest(provider);
                if(!fetched.TryGetValue(request.Key,out var saved))
                {
                    var bytes=await request.Capture(p,context,(int)(16*1024*1024-total),false,ct);
                    using var stream=new MemoryStream(bytes,false);
                    var text=await SubscriptionSource.ReadBounded(stream,ct);
                    saved=(new(text,Digest(text),DateTimeOffset.UtcNow,interval,request.Key),bytes.Length);
                    fetched.Add(request.Key,saved);
                }
                ct.ThrowIfCancellationRequested();
                if(saved.Size>request.Limit)throw EnginePlan.Unsupported("代理集合超过大小限制");
                _=ReadPayload(saved.Feed.Text,provider);
                current=interval==saved.Feed.Interval?saved.Feed:saved.Feed with{Interval=interval};
            }
            total+=Encoding.UTF8.GetByteCount(current.Text);
            if(total>16*1024*1024)throw EnginePlan.Unsupported("代理集合快照合计超过 16 MiB");
            feeds.Add(source,current);
        }
        return new(revision,feeds){Pins=prior?.Pins??new(StringComparer.Ordinal)};
    }

#endif

    static Feed ReadFeed(Profile p,string name,int interval,string? revision=null)
    {
        if(p.ProxySnapshot is not {} cache||cache.Revision!=(revision??EngineRules.Fingerprint(p))||
            cache.Feeds==null||!cache.Feeds.TryGetValue(name,out var feed)||feed?.Text==null||
            feed.Interval!=interval||feed.Digest!=Digest(feed.Text))
            throw EnginePlan.Unsupported("代理快照缺失、已损坏或订阅已更新，请先在「内核更新」中更新本地快照");
        return feed;
    }

    internal static Seq Payload(Profile p,string name,Map source,string? revision=null)
    {
        if(source.Text("type")=="inline"&&source.Seq("payload") is {} inline)
        {
            Validate(inline);
            return inline;
        }
        var feed=ReadFeed(p,name,CheckRemote(source),revision);
        return ReadPayload(feed.Text,source);
    }
    internal static void Freeze(Profile p,Map providers)
    {
        if(providers.Children.Count>64)throw EnginePlan.Unsupported("代理集合数量超过 64 个");
        string? revision=null;
        long total=0;
        foreach(var (key,value) in providers.Children)
        {
            if(value is not Map source)throw EnginePlan.Unsupported("代理集合格式");
            string name=key.Str();
            if(source.Text("type")=="http")revision??=EngineRules.Fingerprint(p);
            var payload=Payload(p,name,source,revision);
            if(source.Text("type")=="inline")continue;
            total+=Encoding.UTF8.GetByteCount(p.ProxySnapshot!.Feeds[name].Text);
            if(total>16*1024*1024)throw EnginePlan.Unsupported("代理集合快照合计超过 16 MiB");
            foreach(string transient in new[]{"url","path","interval","size-limit","proxy","header"})
                source.Children.Remove(transient);
            source.Set("type",S("inline"));
            source.Set("payload",payload);
        }
    }
    internal static Profile ForValidation(Profile p)
    {
        var local=EngineRules.Materialize(p);
        if(!local.Body.Contains("proxy-providers",StringComparison.Ordinal))return local;
        var data=ShareLinks.Parse(local.Body);
        if(data.Map("proxy-providers") is not {} providers)return local;
        Freeze(p,providers);
        return local with{Body=data.ToYaml()};
    }
    internal ProviderSnapshot Forget(string group)
    {
        if(Pins?.ContainsKey(group)!=true)return this;
        var changed=new Dictionary<string,Pin>(Pins,StringComparer.Ordinal);
        changed.Remove(group);
        return this with{Pins=changed};
    }
}
