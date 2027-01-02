using YamlDotNet.RepresentationModel;
using static OneClash.Engine.YamlTools;
using Mapping=YamlDotNet.RepresentationModel.YamlMappingNode;
using Sequence=YamlDotNet.RepresentationModel.YamlSequenceNode;

namespace OneClash.Engine;

internal sealed partial record Catalog(Dictionary<string,Node> Nodes, List<Policy> Rules, List<string> Providers, List<string> RuleSets, int Skipped)
{
    // Null on the legacy service wire. New services opt in per connection.
    public Dictionary<string,string>? MemberProofs {get;init;}
    internal string? Proof(string name)=>MemberProofs?.GetValueOrDefault(name);
    // Per-process counters must never be compared between cores.
    internal IReadOnlyDictionary<string,string> ProviderRevisions { get; init; }=new Dictionary<string,string>();
    internal AddressPolicy Addresses { get; init; }
    internal string AddressSummary { get; init; }="";
    internal string? GlobalDefault { get; init; }
    internal bool HideInitialReject { get; init; }
    public static Catalog Empty=>new([],[],[],[],0);
    public int Count=>Nodes.Values.Count(n=>!n.Group&&!n.BuiltIn);
    internal int Usable=>Nodes.Values.Count(n=>!n.Group&&!n.BuiltIn&&n.Restriction==null&&!DirectAlias(n.Name)&&
        n.Type.ToLowerInvariant() is not ("reject" or "reject-drop"));
    public string? Primary => Nodes.Values.FirstOrDefault(n=>n.Group && n.Selectable && !n.Hidden && n.Name!="GLOBAL")?.Name
        ?? Nodes.Values.FirstOrDefault(n=>n.Group && n.Name!="GLOBAL")?.Name
        ?? (Nodes.ContainsKey("GLOBAL")?"GLOBAL":null);
    // Ordinary nodes no subscription group points at. Built-in groups such as
    // GLOBAL mirror every node and must not hide an omission; hidden groups
    // still count as references so explicitly hidden content stays hidden.
    internal IReadOnlyList<Node> UnreferencedNodes()
    {
        var referenced=new HashSet<string>(StringComparer.Ordinal);
        foreach(var group in Nodes.Values)
            if(group.Group&&!group.BuiltIn)
                foreach(var member in group.Members)referenced.Add(member);
        return Nodes.Values.Where(n=>!n.Group&&!n.BuiltIn&&!n.Hidden&&!referenced.Contains(n.Name)).ToList();
    }

    public string? PreferredGroup(Routing mode)=>mode==Routing.Global && Nodes.ContainsKey("GLOBAL") ? "GLOBAL" : Primary;
    // A removed pin must never turn into the core's implicit DIRECT. Check
    // the actual child selections after restoring them, including nested groups.
    public string? GlobalChoice(Profile profile,bool required)
    {
        if(!Nodes.TryGetValue("GLOBAL",out var global)||!global.Selectable||global.Automatic)return null;
        var saved=profile.Selection.GetValueOrDefault("GLOBAL");
        if(saved!=null&&RestoreKey(saved,global)==null&&(LocalKey(saved)||Providers.Count>0||Qualified(saved)))return null;
        if(saved!=null)saved=RestoreKey(saved,global)??saved;
        // The synthetic GLOBAL starts on REJECT before an old static
        // choice is resolved. Preserve guarded provider and type changes.
        if(saved!=null&&IsHeld(global,profile)&&(Providers.Count>0||Qualified(saved)||DirectAlias(saved)))return null;
        var primary=Primary;
        if(primary=="GLOBAL"||primary==null||!global.Members.Contains(primary))primary=null;
        bool stale=saved!=null&&!global.Members.Contains(saved);
        bool Usable(string key,out bool removed)
        {
            removed=false;
            for(int i=0;i<16&&Nodes.TryGetValue(key,out var node);i++)
            {
                if(node.BuiltIn)return false;
                if(!node.Group)return !DirectAlias(key)&&node.Type.ToLowerInvariant() is not ("reject" or "reject-drop");
                // An instantaneous winner is not a stable replacement. It can
                // become DIRECT after a health check, even behind a selector.
                if(stale&&(!node.Selectable||node.Automatic))return false;
                if(IsHeld(node,profile))return true; // keep the guarded group in place until reselected
                if(node.Selectable&&profile.Selection.TryGetValue(key,out var pin)&&RestoreKey(pin,node)==null)removed=true;
                if(node.Now.Length==0)return false;
                key=node.Now;
            }
            return false;
        }
        string? preferred=stale?primary:saved??primary??GlobalDefault??global.Now;
        if(preferred!=null&&global.Members.Contains(preferred)&&
            (Usable(preferred,out bool removed)||(!stale&&!removed)))return preferred;
        if(primary!=null&&Usable(primary,out _))return primary;
        if(global.Members.FirstOrDefault(name=>Usable(name,out _)) is {} next)return next;
        if(required)throw new UserError("原全局节点已失效。请先在 GLOBAL 或下级策略组中重新选择节点。");
        return null;
    }
    public string? CurrentNode(Routing mode)
    {
        if(mode==Routing.Direct) return "DIRECT";
        string? key=PreferredGroup(mode);
        for(int i=0;i<16 && key!=null && Nodes.TryGetValue(key,out var item) && item.Group;i++)
        {
            if(item.Now.Length==0) return item.Name;
            key=item.Now;
        }
        return key;
    }
}

internal sealed record RuleBook(IReadOnlyList<Policy> Rules,IReadOnlyList<string> Sets,IReadOnlyList<string> Targets)
{
    public static RuleBook Empty=>new([],[],[]);
    public static RuleBook From(Catalog c)=>new(c.Rules,c.RuleSets,
        c.Nodes.Values.Where(n=>n.Group&&n.Name!="GLOBAL").Select(n=>n.Name)
        .Concat(c.Nodes.Values.Where(n=>!n.Group&&!n.BuiltIn&&n.Provider==null).Select(n=>n.Name)).ToArray());
}
internal sealed record BuiltConfig(string Yaml,Catalog Catalog);

internal static partial class Configuration
{
    private static readonly string[] PermittedKeys = ["proxies","proxy-groups","proxy-providers","rules","rule-providers",
        "sub-rules","hosts","dns","sniffer","geodata-mode","geodata-loader","geosite-matcher","global-client-fingerprint",
        "keep-alive-interval","keep-alive-idle","disable-keep-alive","find-process-mode"];
    private static readonly string[] Reserved = ["DIRECT","REJECT","REJECT-DROP","PASS","PASS-RULE","COMPATIBLE"];

    public static BuiltConfig Build(Profile p, Preferences prefs, int apiPort=0, string secret="", bool probe=false, bool measurement=false,AddressPolicy? network=null)
    {
        p.Check(); prefs.Validate();
        var source=ShareLinks.Parse(p.Body);
        var addresses=network??AddressPolicy.Inspect();
        bool tun=!probe && prefs.Transport==Transport.Tun;
        var policy=AddressRules.Read(source).Effective(tun&&prefs.TunRealDns).Plan(addresses,tun,p.Family);
        policy.Validate(addresses,network==null);
        var result=new Mapping();
        // Imports cannot set listeners, management/tunnel ports, file paths, scripts or UI updates.
        foreach(string key in PermittedKeys)
            if(source.Get(key) is { } n && (n is not YamlScalarNode || n.Str().Length>0)) result.Set(key,n);
        if(measurement&&probe&&CanSkipRoutes(result))
        {
            // Probing an outbound does not require inbound routing. DNS and the
            // sniffer still resolve rule-set references while Mihomo parses the file.
            PruneRoutes(result);
            result.Set("rules",Strings(["MATCH,REJECT"]));
            p=p with {Overrides=[]};
        }
        var proxies=result.Seq("proxies") ?? new();
        var groups=result.Seq("proxy-groups") ?? new();
        var rules=result.Seq("rules") ?? new();
        var providers=result.Map("proxy-providers") ?? new();
        var ruleSets=result.Map("rule-providers") ?? new();
        if(result.Get("proxies")!=null && result.Seq("proxies")==null ||
           result.Get("proxy-groups")!=null && result.Seq("proxy-groups")==null ||
           result.Get("rules")!=null && result.Seq("rules")==null) throw new UserError("proxies、proxy-groups 与 rules 必须是列表。");
        if(proxies.Children.Count==0 && providers.Children.Count==0)
            throw new UserError("配置里没有可用节点或代理集合。请确认订阅返回的是 Clash / Mihomo 格式。");
        if(proxies.Children.Count>15000||groups.Children.Count>2000) throw new UserError("配置的节点或策略组过多。");
        PrepareProviders(providers,true); PrepareProviders(ruleSets,false);
        var raw=new Dictionary<string,Node>(StringComparer.Ordinal);
        foreach(var item in proxies.Children)
        {
            if(item is not Mapping proxy) throw new UserError("节点配置必须是包含 name 和 type 的映射。");
            // A virtual IPv6 pool says nothing about the proxy server's reachability.
            // Let the core fall back for AAAA-only names and preserve explicit pins.
            if(policy.Prefer4&&proxy.Get("ip-version")==null&&Uri.CheckHostName(proxy.Text("server"))==UriHostNameType.Dns&&
                proxy.Text("type") is "http" or "socks5" or "ss" or "trojan" or "vmess" or "vless" or "naive")
                proxy.Set("ip-version",S("ipv4-prefer"));
            string name=CheckName(proxy);
            if(!raw.TryAdd(name,new(name,proxy.Text("type"),[],""))) throw new UserError("发现重复节点名称。");
        }
        var names=raw.Keys.ToList();
        var sources=providers.Children.Keys.Select(n=>n.Str()).ToList();
        if(groups.Children.Count==0)
        {
            var manual=Unique("节点选择",names);
            var select=new Mapping{{"name",S(manual)},{"type",S("select")}};
            if(names.Count>0)select.Add("proxies",Strings(names.Append("DIRECT")));
            if(sources.Count>0)select.Add("use",Strings(sources));
            groups.Add(select);
            result.Set("proxy-groups",groups);
        }
        var nodes=new Dictionary<string,Node>(StringComparer.Ordinal);
        bool guardGlobal=!probe&&prefs.Mode==Routing.Global&&!sources.Contains("GLOBAL");
        string? globalDefault=null;
        bool hideInitialReject=false;
        foreach(var item in groups.Children)
        {
            if(item is not Mapping g) throw new UserError("策略组格式错误。");
            var name=CheckName(g,true);
            string[] members=g.Seq("proxies")?.Children.Select(x=>x.Str()).ToArray()??[];
            var group=new Node(name,g.Text("type"),members,"",Hidden:g.Text("hidden").Equals("true",StringComparison.OrdinalIgnoreCase));
            if(group.Selectable)
            {
                string selection=Catalog.Unwrap(p.Selection.GetValueOrDefault(name,""));
                if(selection.StartsWith("⟦⟧ ",StringComparison.Ordinal))selection=selection["⟦⟧ ".Length..];
                group=group with {Now=members.Contains(selection)?selection:group.Automatic?"":members.FirstOrDefault()??""};
                if(guardGlobal&&name=="GLOBAL"&&!group.Automatic&&members.Length>0&&members[0]!="REJECT")
                {
                    // Preserve the subscription's original default. The temporary
                    // guard must not become a new choice in a custom group.
                    globalDefault=members[0];
                    hideInitialReject=!members.Contains("REJECT");
                    g.Set("proxies",Strings(members.Where(member=>member!="REJECT").Prepend("REJECT")));
                }
            }
            if(!nodes.TryAdd(name,group) || raw.ContainsKey(name)) throw new UserError("策略组名称不能重复或与节点重名。");
        }
        string first=nodes.Keys.First();
        if(!nodes.ContainsKey("GLOBAL"))
        {
            string[] members=["REJECT","DIRECT",..names,..nodes.Keys];
            nodes.Add("GLOBAL",new("GLOBAL","Selector",members,"REJECT"));
            // Block the brief window before the controller restores selections.
            // Mihomo creates a provider named after each explicit group.
            if(guardGlobal)
                groups.Add(new Mapping{{"name",S("GLOBAL")},{"type",S("select")},{"proxies",Strings(members)}});
        }
        foreach(var entry in raw) nodes.Add(entry.Key,entry.Value);
        foreach(var key in Reserved) nodes[key]=new(key,key,[],"");
        if(rules.Children.Count==0)
        {
            rules=Strings(["DOMAIN,localhost,DIRECT","IP-CIDR,127.0.0.0/8,DIRECT,no-resolve",
                "IP-CIDR,10.0.0.0/8,DIRECT,no-resolve","IP-CIDR,172.16.0.0/12,DIRECT,no-resolve",
                "IP-CIDR,192.168.0.0/16,DIRECT,no-resolve","IP-CIDR6,::1/128,DIRECT,no-resolve",
                "IP-CIDR6,fc00::/7,DIRECT,no-resolve","MATCH,"+first]);
        }
        var policies=rules.Children.Select((r,i)=>ParseRule(r.Str(),i)).ToList();
        var merged=Strings(p.Overrides.Where(r=>r.Enabled).Select(r=>r.Text));
        foreach(var rule in rules.Children) merged.Add(rule);
        result.Set("rules",merged);
        result.Set("mode",S(prefs.Mode.ToString().ToLowerInvariant()));
        result.Set("log-level",S(prefs.Level));
        result.Set("ipv6",B(policy.Outbound));
        result.Set("tcp-concurrent",B(prefs.TcpConcurrent));
        result.Set("find-process-mode",S(prefs.IdentifyProcesses&&!probe?"always":"strict"));
        result.Set("unified-delay",B(prefs.UnifiedDelay));
        result.Set("geo-auto-update",B(!probe && !tun && prefs.AutoGeo));
        result.Set("profile",new Mapping{{"store-selected",B(false)},{"store-fake-ip",B(false)}});
        if(apiPort!=0)
        {
            if(secret.Length<24) throw new UserError("控制器凭据无效。");
            result.Set("external-controller",S("127.0.0.1:"+apiPort));
            result.Set("secret",S(secret));
        }
        bool lan=!probe && prefs.AllowLan;
        result.Set("mixed-port",N(probe?0:prefs.Port));
        result.Set("allow-lan",B(lan));
        result.Set("bind-address",S(lan?"*":"127.0.0.1"));
        if(lan)
        {
            result.Set("authentication",Strings([prefs.LanUser+":"+prefs.LanPassword]));
            result.Set("skip-auth-prefixes",Strings(["127.0.0.1/32","::1/128"]));
            result.Set("lan-allowed-ips",Strings(["127.0.0.0/8","10.0.0.0/8","172.16.0.0/12","192.168.0.0/16","::1/128","fc00::/7"]));
        }
        result.Set("tun",new Mapping{{"enable",B(tun)},{"stack",S(prefs.TunStack)},{"device",S(TunHealth.Device)},
            {"auto-route",B(true)},{"auto-detect-interface",B(true)},{"strict-route",B(prefs.StrictRoute)},
            {"dns-hijack",Strings(["any:53","tcp://any:53"])},{"mtu",N(prefs.Mtu)}});
        policy.Apply(result);
        var dns=result.Map("dns")??new Mapping();
        RemoveKeys(dns,"listen","ipv6");
        dns.Set("ipv6",B(policy.Dns));
        var custom=prefs.DnsServers.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        if(custom.Length>0)
        {
            dns.Set("enable",B(true));
            dns.Set("nameserver",Strings(custom));
            foreach(string k in new[]{"fallback","fallback-filter","nameserver-policy","proxy-server-nameserver","proxy-server-nameserver-policy","direct-nameserver","direct-nameserver-follow-policy","respect-rules"}) dns.Children.Remove(k);
        }
        if(tun)
        {
            dns.Set("enable",B(true));
            if(prefs.TunRealDns)
            {
                RemoveKeys(dns,"enhanced-mode","fake-ip-range","fake-ip-range6","fake-ip-filter","fake-ip-filter-mode","fake-ip-ttl");
                dns.Set("enhanced-mode",S("redir-host"));
            }
            else if(dns.Get("enhanced-mode")==null)dns.Set("enhanced-mode",S("fake-ip"));
            if(dns.Get("nameserver")==null)dns.Set("nameserver",Strings(["https://dns.alidns.com/dns-query","https://doh.pub/dns-query"]));
        }
        if(policy.Family==TunFamily.Dual)
        {
            var range=AddressPlan.Range(policy.Pool??AddressPlan.DefaultPool);
            // Include configured resolvers and literal proxy endpoints, even
            // when no OS adapter has been assigned the conflicting address.
            var endpoints=dns.Children.Where(pair=>pair.Key.Str()!="fake-ip-range6").SelectMany(pair=>Tokens(pair.Value))
                .Concat(proxies.Children.OfType<Mapping>().Select(m=>m.Text("server")));
            foreach(var value in endpoints)
            {
                if(!value.Contains(':'))continue;
                var host=value.Split('#',2)[0];
                if(host.Contains("://")&&Uri.TryCreate(host,UriKind.Absolute,out var uri))host=uri.Host;
                if(IPAddress.TryParse(host,out var address)&&range.Contains(address))throw new UserError(AddressPlan.Conflict);
            }
        }
        result.Set("dns",dns);
        if(prefs.Sniff)
        {
            var sniff=result.Map("sniffer")??new Mapping();
            sniff.Set("enable",B(true));
            if(sniff.Get("sniff")==null)
                sniff.Set("sniff",new Mapping {
                    {"HTTP",new Mapping{{"ports",Strings(["80","8080-8880"])}}},
                    {"TLS",new Mapping{{"ports",Strings(["443","8443"])}}},
                    {"QUIC",new Mapping{{"ports",Strings(["443","8443"])}}}
                });
            result.Set("sniffer",sniff);
        }
        int.TryParse(source.Text("x-oneclash-skipped"),out int skipped);
        string summary=policy.Family==TunFamily.Dual?"强制双栈 · 出口能力未验证":
            policy.Family==TunFamily.V4?"仅 IPv4 · 已关闭虚拟 IPv6":
            addresses.AllowV6&&!policy.Outbound?"自动 · 订阅使用 IPv4 出口":
            policy.Outbound&&!policy.Dns?"自动 · 订阅仅返回 IPv4 解析结果":addresses.Description;
        var catalog=new Catalog(nodes,policies,sources,ruleSets.Children.Keys.Select(x=>x.Str()).ToList(),skipped)
            {Addresses=addresses,AddressSummary=summary,GlobalDefault=globalDefault,HideInitialReject=hideInitialReject};
        // A missing static pin can be resolved without a provider fetch.
        // Keep the offline state consistent with the live blocked group.
        foreach(var (name,saved) in p.Selection)
        {
            if(sources.Count!=0&&!Catalog.LocalKey(saved))continue;
            if(name=="GLOBAL"||!nodes.TryGetValue(name,out var group)||!group.Selectable)continue;
            var key=catalog.RestoreKey(saved,group);
            if(key==null||catalog.ChangedType(saved,key))nodes[name]=group with {Now="REJECT"};
        }
        if(catalog.GlobalChoice(p,false) is {} chosen)nodes["GLOBAL"]=nodes["GLOBAL"] with {Now=chosen};
        else if(p.Selection.TryGetValue("GLOBAL",out var pin)&&(sources.Count==0||Catalog.LocalKey(pin))&&
            nodes["GLOBAL"].Selectable&&!nodes["GLOBAL"].Automatic)
            nodes["GLOBAL"]=nodes["GLOBAL"] with {Now="REJECT"};
        return new(result.ToYaml(),catalog);
    }
    // A nameserver-policy may reference a provider in a *mapping key*.
    // fake-ip-filter and sniffer lists use scalar values instead.
    static IEnumerable<string> Tokens(YamlNode? root)
    {
        if(root is YamlScalarNode scalar)yield return scalar.Str();
        else if(root!=null)
        {
            IEnumerable<YamlNode> children=root switch
            {
                Mapping map=>map.Children.SelectMany(pair=>new[]{pair.Key,pair.Value}),
                Sequence seq=>seq.Children,
                _=>[]
            };
            foreach(var child in children)
                foreach(string value in Tokens(child))yield return value;
        }
    }
    internal static bool CanSkipRoutes(Mapping config)
    {
        var dns=config.Map("dns");
        // respect-rules, a #RULES resolver or a rules-routed provider needs
        // the original rules, sub-rules and user overrides as well.
        if(dns!=null&&dns.Text("respect-rules") is {Length:>0} enabled&&
            !enabled.Equals("false",StringComparison.OrdinalIgnoreCase))return false;
        if(Tokens(dns).Any(s=>s.Contains("#RULES",StringComparison.OrdinalIgnoreCase)||
            s.Contains("&RULES",StringComparison.OrdinalIgnoreCase)))return false;
        foreach(var section in new[]{"rule-providers","proxy-providers"})
            if(config.Map(section)?.Children.Values.OfType<Mapping>().Any(p=>
                p.Text("proxy").Equals("RULES",StringComparison.OrdinalIgnoreCase))==true)return false;
        return true;
    }
    internal static void PruneRoutes(Mapping config)
    {
        config.Children.Remove("sub-rules");
        if(config.Map("rule-providers") is not {} providers)return;
        var needed=new HashSet<string>(StringComparer.Ordinal);
        foreach(var token in Tokens(config.Get("dns")).Concat(Tokens(config.Get("sniffer"))))
        {
            var raw=token.Trim();
            if(raw.StartsWith("rule-set:",StringComparison.OrdinalIgnoreCase))
            {
                foreach(string name in raw[9..].Split(',',StringSplitOptions.TrimEntries))
                    needed.Add(name);
            }
            else if(raw.Contains("rule-set",StringComparison.OrdinalIgnoreCase))
            {
                // Rule-mode fake-ip-filter can hold RULE-SET,name,real-ip
                // or compound expressions. Preserve all definitions if in doubt.
                return;
            }
        }
        foreach(var key in providers.Children.Keys.Where(k=>!needed.Contains(k.Str())).ToArray())
            providers.Children.Remove(key);
        if(providers.Children.Count==0)config.Children.Remove("rule-providers");
    }
    static string Unique(string name,List<string> names)
    {
        string s=name;
        for(int i=2;names.Contains(s);i++) s=name+" "+i;
        return s;
    }
    static string CheckName(Mapping m,bool group=false)
    {
        var name=m.Text("name");
        if(name.StartsWith("⟦",StringComparison.Ordinal))throw new UserError("节点名和组名开头的 ⟦ 保留给代理集合，请更换名称。");
        if(string.IsNullOrWhiteSpace(name) || name.Length>512 || name.Any(char.IsControl) || name is "." or ".." or "" ||
           Reserved.Contains(name) || (!group && name=="GLOBAL") || string.IsNullOrWhiteSpace(m.Text("type")))
            throw new UserError("节点或策略组名称为空、使用保留名，或缺少 type。");
        return name;
    }
    static void RemoveKeys(Mapping map,params string[] names)
    {
        foreach(var k in map.Children.Keys.Where(k=>names.Contains(k.Str(),StringComparer.OrdinalIgnoreCase)).ToArray())
            map.Children.Remove(k);
    }
    static void PrepareProviders(Mapping providers,bool proxies)
    {
        foreach(var pair in providers.Children)
        {
            if(string.IsNullOrWhiteSpace(pair.Key.Str())||pair.Key.Str().Length>512||pair.Key.Str().Any(char.IsControl))
                throw new UserError("集合名称为空、过长或含控制符。");
            if(pair.Value is not Mapping prov) throw new UserError("集合配置格式错误。");
            var type=prov.Text("type");
            // Keep managed fields unambiguous even when a decoder accepts case aliases.
            var address=prov.Text("url");
            RemoveKeys(prov,"path","size-limit","type","url");
            prov.Set("type",S(type));
            if(type=="file") throw new UserError("此配置依赖外部文件。请将本地集合改为 inline 或 HTTP(S) 集合再导入。");
            if(type=="http")
            {
                var feed=SubscriptionSource.CheckUrl(address,"集合地址");
                if(feed.Host=="127.0.0.1"&&prov.Get("proxy")==null)prov.Set("proxy",S("DIRECT"));
                prov.Set("url",S(address));
                prov.Set("size-limit",N(proxies?8*1024*1024:32*1024*1024));
            }
            else if(type!="inline") throw new UserError("集合仅支持 http 和 inline 类型。");
        }
    }
    static Policy ParseRule(string text,int index)
    {
        if(string.IsNullOrWhiteSpace(text)) throw new UserError("第 "+(index+1)+" 条规则为空。");
        var parts=text.Split(',',StringSplitOptions.TrimEntries);
        if(parts.Length<2) throw new UserError("第 "+(index+1)+" 条规则格式有误。");
        int end=parts.Length-1;
        while(end>1 && parts[end] is "no-resolve" or "src" or "dst") end--;
        return new(parts[0],end==1?"":string.Join(",",parts,1,end-1),parts[end],index);
    }
}
