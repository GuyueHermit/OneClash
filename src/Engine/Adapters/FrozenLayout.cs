using static OneClash.Engine.YamlTools;
using static OneClash.Engine.EnginePlan;
using Map=YamlDotNet.RepresentationModel.YamlMappingNode;
using Seq=YamlDotNet.RepresentationModel.YamlSequenceNode;

namespace OneClash.Engine;

internal sealed partial class EngineWorker
{
    sealed class FrozenLayout(Catalog catalog,Map sources,Dictionary<string,string> aliases,
        Dictionary<string,string[]> uses,Dictionary<string,string> urls,string prefix)
    {
        readonly Dictionary<(string Group,string? Source),string> _parts=new();
        readonly Dictionary<string,string> _originals=new(StringComparer.Ordinal);
        readonly string _empty=prefix+"empty";
        internal EnginePlan Discovery(Map data,int port,int api)
        {
            var local=new Map();
            foreach(string key in new[]{"mixed-port","allow-lan","bind-address","profile","external-controller","ipv6"})
                if(data.Get(key) is {} value)local.Set(key,value);
            // A legal user member can itself be named REJECT. Use a fresh
            // marker for this read only, then discard it from every view.
            var proxies=new Seq();
            if(data.Seq("proxies") is {} statics)
                foreach(var entry in statics.Children)proxies.Add(entry);
            proxies.Add(new Map{{"name",S(_empty)},{"type",S("reject")}});
            local.Set("proxies",proxies);
            local.Set("mixed-port",N(0));
            string secret=Nonce();
            local.Set("secret",S(secret));
            local.Set("mode",S("rule"));
            local.Set("rules",Strings(["MATCH,REJECT"]));
            local.Set("log-level",S("silent"));
            local.Set("find-process-mode",S("off"));
            local.Set("geo-auto-update",B(false));
            var feeds=new Map();
            foreach(var (name,alias) in aliases)
            {
                var provider=Copy(sources.Map(name)!,"health-check");
                feeds.Add(alias,provider);
                // Pair the engine's own pre- and post-rename names in parser
                // order. There is no second host-side regexp dialect.
                if(provider.Map("override")?.Get("proxy-name")!=null)
                {
                    string original=alias+"-original";
                    _originals.Add(name,original);
                    feeds.Add(original,Copy(provider,"override"));
                }
            }
            local.Set("proxy-providers",feeds);
            var groups=new Seq();
            foreach(var input in data.Seq("proxy-groups")!.Children.Cast<Map>())
            {
                string name=input.Text("name");
                var group=Copy(input,"url","interval","timeout","expected-status","lazy");
                group.Set("type",S("select"));
                group.Set("empty-fallback",S(_empty));
                if(Yes(group,"include-all"))
                {
                    group.Set("include-all-proxies",B(true));
                    group.Children.Remove("include-all");
                }
                group.Children.Remove("include-all-providers");
                groups.Add(group);
                // With one origin the native all[] already gives the exact
                // set. Only decompose ambiguous joins to bound the added work.
                bool includesStatic=group.Seq("proxies")?.Children.Count>0||Yes(group,"include-all-proxies");
                var feedsUsed=uses[name];
                if(feedsUsed.Length+(includesStatic?1:0)<=1)continue;
                void Part(string? source)
                {
                    if(_parts.Count>=4096)throw Unsupported("集合与策略组的组合超过限制");
                    string part=prefix+"part-"+_parts.Count;
                    _parts.Add((name,source),part);
                    var hidden=Copy(group,"use","include-all-proxies","proxies");
                    hidden.Set("name",S(part));hidden.Set("hidden",B(true));
                    if(source!=null)hidden.Set("use",Strings([aliases[source]]));
                    else
                    {
                        if(group.Seq("proxies") is {} members)hidden.Set("proxies",members);
                        if(Yes(group,"include-all-proxies"))hidden.Set("include-all-proxies",B(true));
                    }
                    groups.Add(hidden);
                }
                if(includesStatic)Part(null);
                foreach(string source in feedsUsed)Part(source);
            }
            local.Set("proxy-groups",groups);
            return new(Catalog.Empty,local.ToYaml(),port,api,secret);
        }

        internal static async Task<(string Name,string Type)[]> Members(EngineWorker worker,string alias,CancellationToken ct)
        {
            var clock=Stopwatch.StartNew();
            int pause=5;
            while(true)
            {
                using(var reply=await worker.ReadDirectoryJson("providers/proxies/"+alias,ct))
                    if(ParseMembers(reply.RootElement,alias,ct) is {} values)return values;
                if(clock.ElapsedMilliseconds>=5000)throw Unsupported("代理集合没有可用成员");
                await Task.Delay(pause,ct);
                pause=Math.Min(150,pause*2);
            }
        }
        internal static (string Name,string Type)[]? ParseMembers(JsonElement provider,string alias,CancellationToken ct)
        {
            if(provider.Get("name").ValueKind!=JsonValueKind.String||provider.Str("name")!=alias)
                throw Unsupported("集合来源回读不符");
            var rows=provider.Get("proxies");
            if(rows.ValueKind==JsonValueKind.Null)return null;
            if(rows.ValueKind!=JsonValueKind.Array)throw Unsupported("代理集合成员格式");
            if(rows.GetArrayLength()==0)return null;
            var names=new HashSet<string>(StringComparer.Ordinal);
            var values=new List<(string,string)>(rows.GetArrayLength());
            foreach(var node in rows.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                if(node.Get("name").ValueKind!=JsonValueKind.String||node.Get("type").ValueKind!=JsonValueKind.String)
                    throw Unsupported("代理集合成员标识");
                string raw=node.Str("name"),type=node.Str("type");
                if(string.IsNullOrWhiteSpace(raw)||raw.Length>512||raw.Any(char.IsControl)||string.IsNullOrWhiteSpace(type)||!names.Add(raw))
                    throw Unsupported("集合覆盖后名称缺失或同一来源内重名");
                values.Add((raw,type));
            }
            return values.ToArray();
        }
        internal async Task<Catalog> ReadDirectory(EngineWorker worker,Profile p,CancellationToken ct)
        {
            var proofs=new Dictionary<string,string>(StringComparer.Ordinal);
            var revisions=new Dictionary<string,string>(StringComparer.Ordinal);
            var nodes=new Dictionary<string,Node>(catalog.Nodes,StringComparer.Ordinal);
            foreach(var (source,alias) in aliases)
            {
                ct.ThrowIfCancellationRequested();
                var provider=sources.Map(source)!;
                var rows=provider.Seq("payload")!.Children.Cast<Map>();
                var options=provider.Map("override");
                string prefix=options?.Text("additional-prefix")??"",suffix=options?.Text("additional-suffix")??"";
                var before=_originals.TryGetValue(source,out var helper)?await Members(worker,helper,ct):null;
                var after=await Members(worker,alias,ct);
                if(before!=null&&before.Length!=after.Length)throw Unsupported("无法核对重命名成员");
                var lookup=rows.ToDictionary(n=>before==null?prefix+n.Text("name")+suffix:n.Text("name"),StringComparer.Ordinal);
                string origin=Seal("source/1\n"+p.Id+"\n"+p.SourceOrigin+"\n"+source+"\n"+urls[source]+"\n"+provider.Text("dialer-proxy")+"\n"+options?.ToYaml());
                var generation=new StringBuilder(origin);
                for(int i=0;i<after.Length;i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var (raw,type)=after[i];
                    string original=before==null?raw:before[i].Name;
                    if(!lookup.TryGetValue(original,out var row))throw Unsupported("覆盖后的节点无法绑定原始成员");
                    string key=Node.SourceKey(source,raw);
                    if(!nodes.TryAdd(key,new(key,type,[],"",Provider:source)))throw Unsupported("集合节点标识冲突");
                    var proof=Seal("member/1\n"+origin+"\n"+raw+"\n"+type+"\n"+row.ToYaml());
                    proofs.Add(key,proof);
                    generation.Append(proof);
                }
                revisions.Add(source,Seal(generation.ToString()));
            }
            using var json=await worker.ReadDirectoryJson("proxies",ct);
            var live=json.RootElement.Get("proxies");
            if(live.ValueKind!=JsonValueKind.Object)throw Unsupported("控制器节点");
            string[] All(string name)
            {
                var members=live.Get(name).Get("all");
                if(members.ValueKind!=JsonValueKind.Array)throw Unsupported("集合策略组回读不完整");
                return members.EnumerateArray().Select(m=>m.RequiredName()).Where(raw=>raw!=_empty).ToArray();
            }
            foreach(var (name,feeds) in uses)
            {
                var group=nodes[name];
                var all=All(name);
                var combined=all.ToHashSet(StringComparer.Ordinal);
                var byRaw=new Dictionary<string,Queue<string>>(StringComparer.Ordinal);
                void Add(IEnumerable<string> members,string? source)
                {
                    foreach(var raw in members.Distinct(StringComparer.Ordinal))
                    {
                        if(!combined.Contains(raw))continue;
                        string key=source==null?raw:Node.SourceKey(source,raw);
                        if(!nodes.ContainsKey(key))throw Unsupported("策略组成员来源不可核对");
                        if(!byRaw.TryGetValue(raw,out var queue))byRaw.Add(raw,queue=new());
                        queue.Enqueue(key);
                    }
                }
                bool mixed=_parts.TryGetValue((name,null),out var statics);
                if(mixed)Add(All(statics!),null);
                if(feeds.Length==0)Add(all,null);
                foreach(string source in feeds)Add(_parts.TryGetValue((name,source),out string? part)?All(part):all,source);
                var ordered=new List<string>();
                foreach(string raw in all)
                    if(byRaw.TryGetValue(raw,out var keys)&&keys.TryDequeue(out var key))ordered.Add(key);
                // Mihomo can remove duplicated display names across filters.
                // Each separately witnessed member remains explicitly usable.
                foreach(var remaining in byRaw.Values)ordered.AddRange(remaining);
                if(ordered.Count==0)
                {
                    // A disappearing manual pin needs a visible, fail-closed
                    // choice until the user resolves it. An empty unpinned
                    // group cannot bootstrap a route through its parent.
                    if(!p.Selection.ContainsKey(name))throw Unsupported("策略组筛选后没有可用成员");
                    ordered.Add("REJECT");
                }
                nodes[name]=group with{Members=ordered.ToArray(),Now=ordered[0]};
            }
            return catalog with{Nodes=nodes,MemberProofs=proofs,ProviderRevisions=revisions,Frozen=true};
        }
    }
}
