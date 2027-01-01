using System.Security.Cryptography;
using static OneClash.Engine.YamlTools;
using static OneClash.Engine.EnginePlan;
using Map=YamlDotNet.RepresentationModel.YamlMappingNode;
using Seq=YamlDotNet.RepresentationModel.YamlSequenceNode;

namespace OneClash.Engine;

internal sealed partial record EnginePlan
{
    // These names exist only inside one private worker. The user directory
    // always uses the original source names, never the transport aliases.
    internal IReadOnlyDictionary<string,string>? SourceAliases {get;init;}
    internal IReadOnlyDictionary<string,string>? FixedRoutes {get;init;}
}

internal sealed partial class EngineWorker
{
    static string Seal(string input)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    static Map Copy(Map input,params string[] except)
    {
        var copy=new Map();
        foreach(var pair in input.Children)
            if(!except.Contains(pair.Key.Str(),StringComparer.Ordinal))copy.Add(pair.Key,pair.Value);
        return copy;
    }
    static bool Yes(Map group,string field)=>group.Text(field).Equals("true",StringComparison.OrdinalIgnoreCase);

    // Let the locked upstream build evaluate provider filters and overrides.
    // A private, throw-away directory worker has no business listener, remote
    // feeds, periodic health checks or usable rules. Its API reports raw names
    // only, so we ask for each contributing source separately as well.
    static async Task<EnginePlan> FrozenPlan(EngineStore store,EnginePackage package,Profile p,Preferences prefs,
        int port,int api,string? target,CancellationToken ct,bool probe,IReadOnlySet<string> excluded)
    {
        var materialized=EngineRules.Materialize(p,ct);
        var source=ShareLinks.Parse(materialized.Body);
        string secret=Nonce();
        var isolated=probe||target!=null;
        var local=isolated?prefs with{Transport=Transport.Local,AllowLan=false,AutoGeo=false}:prefs;
        var cfg=Configuration.Build(materialized,local,api,secret);
        var data=YamlTools.Read(cfg.Yaml);
        var cat=cfg.Catalog;
        var files=EngineRules.ApplyNative(materialized,data);
        if(data.Map("rule-providers")?.Children.Values.Any(v=>v is not Map provider||provider.Text("type") is not ("inline" or "file"))==true)
            throw Unsupported("缺少本地规则快照，请先更新集合");
        // The only initial public interface is the authenticated loopback API.
        // Keep the complete user authentication and TUN parameters for PATCH.
        data.Set("mixed-port",N(isolated?port:0));
        data.Set("allow-lan",B(false));
        data.Set("bind-address",S("127.0.0.1"));
        data.Map("tun")!.Set("enable",B(false));
        if(isolated)data.Set("geo-auto-update",B(false));
        var providers=source.Map("proxy-providers")??new Map();
        ExcludeUnavailable(data,cat,excluded,p,package.Release.Tag);
        static string Endpoint(Map? input)
        {
            if(input==null)return "";
            string url=input.Text("url");
            return input.Text("type")!="http"||input.Get("header")==null&&input.Text("proxy") is "" or "DIRECT"?
                url:url+"\nrequest/"+new ProviderRequest(input).Key;
        }
        var addresses=providers.Children.ToDictionary(pair=>pair.Key.Str(),pair=>Endpoint(pair.Value as Map),StringComparer.Ordinal);
        ProviderSnapshot.Freeze(p,providers);
        string prefix="oc-"+Nonce()[..16]+"-";
        var references=new Dictionary<string,string>(StringComparer.Ordinal);
        var inputs=new Map();
        foreach(string sourceName in cat.Providers.Order(StringComparer.Ordinal))
        {
            var alias=prefix+references.Count.ToString("D3");
            references.Add(sourceName,alias);
            var entry=providers.Map(sourceName)!;
            if(entry.Map("override")?.Get("override-expr")!=null)
                throw Unsupported("代理集合含有动态表达式");
            inputs.Add(alias,entry);
        }
        if(inputs.Children.Count>0)data.Set("proxy-providers",inputs);
        TunSafety.CheckInput(data,local,store.Trusted&&!isolated);
        var groups=data.Seq("proxy-groups")!;
        if(!groups.Children.OfType<Map>().Any(g=>g.Text("name")=="GLOBAL"))
            groups.Add(new Map{{"name",S("GLOBAL")},{"type",S("select")},{"proxies",Strings(cat.Nodes["GLOBAL"].Members)}});
        var uses=new Dictionary<string,string[]>(StringComparer.Ordinal);
        foreach(var group in groups.Children.Cast<Map>())
        {
            string name=group.Text("name");
            if(name=="GLOBAL"&&cat.GlobalDefault!=null)group.Set("proxies",Strings(cat.Nodes[name].Members));
            string[] names=Yes(group,"include-all")||Yes(group,"include-all-providers")
                ? references.Keys.ToArray()
                : group.Seq("use")?.Children.Select(x=>x.Str()).ToArray()??[];
            if(names.Distinct(StringComparer.Ordinal).Count()!=names.Length||names.Any(n=>!references.ContainsKey(n)))
                throw Unsupported("集合来源重复或缺失");
            if(names.Length==0&&(group.Seq("proxies")?.Children.Count??0)==0&&
               !Yes(group,"include-all")&&!Yes(group,"include-all-proxies"))
                throw Unsupported("策略组没有节点或集合来源");
            uses.Add(name,names);
            if(names.Length!=0)group.Set("use",Strings(names.Select(n=>references[n])));
            // Never allow an empty filtered provider to acquire COMPATIBLE.
            group.Set("empty-fallback",S("REJECT"));
        }
        if(references.Count!=0||groups.Children.Cast<Map>().Any(g=>g.Children.Keys.Any(k=>k.Str() is
            "include-all" or "include-all-proxies" or "include-all-providers" or "filter" or "exclude-filter" or "exclude-type")))
        {
            var layout=new FrozenLayout(cat,providers,references,uses,addresses,prefix);
            var inspect=layout.Discovery(data,port,api);
            await using var worker=await PreparePlan(store,package,inspect,ct);
            await worker.Start(ct);
            cat=await layout.ReadDirectory(worker,p,ct);
        }
        ct.ThrowIfCancellationRequested();
        if(store.Trusted)TunSafety.CheckPins(p,cat);
        if(cat.Usable==0)throw Unsupported("没有可用代理节点",incompatible:true);
        var fixedRoutes=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var group in groups.Children.Cast<Map>().OrderBy(g=>g.Text("name")=="GLOBAL"))
        {
            string name=group.Text("name");
            var node=cat.Nodes[name];
            bool pinned=p.Selection.TryGetValue(name,out var saved);
            if(node.Members.Any(m=>!cat.Nodes.ContainsKey(m)))throw Unsupported("策略组包含缺失的节点");
            if(!node.Selectable||node.Automatic&&!pinned)
            {
                if(pinned)throw Unsupported("不能固定该策略组");
                // Only a literal, trailing static fallback preserves DIRECT.
                // A collection's manual DIRECT option must not become the
                // first automatic exit when a pin is cleared or a feed empties.
                if(node.Members.GroupBy(n=>cat.Nodes[n].RawName).Any(g=>g.Count()>1))
                    throw Unsupported("自动组内同名成员不能唯一回读，请先固定来源");
                bool explicitFallback=uses[name].Length==0&&group.Text("type")=="fallback"&&
                    group.Seq("proxies") is {Children.Count:>1} members&&members.Children[^1].Str()=="DIRECT";
                bool Unsafe(string key)=>cat.Nodes[key].Restriction!=null||key=="DIRECT"&&!explicitFallback||
                    key is "COMPATIBLE" or "PASS" or "PASS-RULE"||cat.DirectAlias(key);
                if(node.Members.All(Unsafe))
                {
                    Fix(group,cat.Nodes["REJECT"],references);
                    fixedRoutes.Add(name,"REJECT");
                    cat.Nodes[name]=node with{Now="REJECT"};
                    continue;
                }
                if(group.Seq("proxies") is {} list)
                    group.Set("proxies",Strings(list.Children.Select(x=>x.Str()).Where(n=>!Unsafe(n))));
                var reject=node.Members.Where(n=>cat.DirectAlias(n)&&cat.Nodes[n].Provider!=null)
                    .Select(n=>Exact(cat.Nodes[n].RawName)).ToList();
                if(reject.Count!=0)
                {
                    if(group.Text("exclude-filter") is {Length:>0} old)reject.Insert(0,old);
                    group.Set("exclude-filter",S(string.Join('\u0060',reject)));
                }
                continue;
            }
            string? key=name=="GLOBAL"&&!node.Automatic?cat.GlobalChoice(p,false)
                :pinned?cat.RestoreKey(saved!,node)
                :node.Members.FirstOrDefault(m=>cat.Nodes[m].Restriction==null);
            if(store.Trusted&&pinned&&(key==null||cat.Replaced(p,name,key)||cat.ChangedType(saved,key)))
                throw Unsupported("虚拟网卡手选节点已失效，请先重选");
            if(key==null||!node.Members.Contains(key)||cat.Nodes[key].Restriction!=null||cat.ChangedType(saved,key)||cat.Replaced(p,name,key)||
               !pinned&&(key is "COMPATIBLE" or "PASS" or "PASS-RULE"||cat.DirectAlias(key)||
                   key=="DIRECT"&&(name!="GLOBAL"||cat.GlobalDefault!="DIRECT")))
                key="REJECT";
            fixedRoutes.Add(name,key);
            cat.Nodes[name]=node with{Now=key};
            Fix(group,cat.Nodes[key],references);
        }
        foreach(string name in p.Selection.Keys)
            if(!fixedRoutes.ContainsKey(name))throw Unsupported("已删除的手选策略组");
        if(isolated)SilenceChecks(data);
        var plan=new EnginePlan(cat,data.ToYaml(),port,api,secret)
        {
            Resources=files,SourceAliases=references,FixedRoutes=fixedRoutes,
            Probe=isolated,Mode=data.Text("mode"),Identify=local.IdentifyProcesses,
            Capture=local.Transport==Transport.Tun
        };
        return target==null?plan:Target(plan,target,data);
    }

    static string Exact(string raw)=>@"\A"+Regex.Escape(raw).Replace("\u0060",@"\x60",StringComparison.Ordinal)+@"\z";
    static void Fix(Map group,Node selected,IReadOnlyDictionary<string,string> aliases)
    {
        foreach(var key in group.Children.Keys.Where(k=>k.Str() is not ("name" or "hidden" or "disable-udp" or "icon")).ToArray())
            group.Children.Remove(key);
        group.Set("type",S("select"));
        if(selected.Provider is {} source)
        {
            // A new provider per source, never one per raw name. Quoting
            // protects both regexp2 metacharacters and Mihomo's list separator.
            group.Set("use",Strings([aliases[source]]));
            group.Set("filter",S(Exact(selected.RawName)));
            group.Set("empty-fallback",S("REJECT"));
        }
        else group.Set("proxies",Strings([selected.Name]));
    }

    static EnginePlan Target(EnginePlan plan,string name,Map? data=null)
    {
        var cat=plan.Catalog;
        if(!cat.Nodes.TryGetValue(name,out var node)||node.Restriction!=null||node.BuiltIn||cat.DirectAlias(name))
            throw Unsupported("测速目标不可用");
        data??=YamlTools.Read(plan.Text);
        string alias="oc-probe-"+Nonce()[..16];
        var group=new Map{{"name",S(alias)},{"hidden",B(true)}};
        Fix(group,node,plan.SourceAliases??new Dictionary<string,string>());
        data.Seq("proxy-groups")!.Add(group);
        var routes=plan.FixedRoutes?.ToDictionary(StringComparer.Ordinal)??new(StringComparer.Ordinal);
        routes.Add(alias,name);
        // Explicit proxy on the isolated listener bypasses routing rules for
        // this one request without rewriting DNS, rule providers or policies.
        data.Set("mixed-port",N(0));
        data.Set("listeners",new Seq(new Map{{"name",S(alias+"-in")},{"type",S("mixed")},
            {"listen",S("127.0.0.1")},{"port",N(plan.Port)},{"udp",B(false)},{"proxy",S(alias)}}));
        return plan with {Text=data.ToYaml(),FixedRoutes=routes,Targeted=true};
    }

    static void SilenceChecks(Map data)
    {
        foreach(var input in data.Map("proxy-providers")?.Children.Values.OfType<Map>()??[])
            input.Children.Remove("health-check");
        foreach(var g in data.Seq("proxy-groups")!.Children.Cast<Map>())
        {
            // An isolated measurement never schedules other remote probes.
            g.Children.Remove("url");g.Children.Remove("interval");
            if(g.Text("type") is "url-test" or "fallback" or "load-balance")g.Set("type",S("select"));
        }
    }

    async Task VerifySources(CancellationToken ct)
    {
        // Discovery used the per-provider endpoint. Recheck the entire set
        // (including ordered names and types) in one business PID snapshot.
        // No individual "now" string can prove origin across duplicate names.
        var expected=Plan.Catalog.Nodes.Values.Where(n=>n.Provider!=null)
            .ToLookup(n=>n.Provider!,n=>(n.RawName,n.Type),StringComparer.Ordinal);
        var clock=Stopwatch.StartNew();
        int pause=5;
        while(true)
        {
            bool ready=true;
            using(var reply=await ReadDirectoryJson("providers/proxies",ct))
            {
                var feeds=reply.RootElement.Get("providers");
                foreach(var (source,alias) in Plan.SourceAliases!)
                {
                    var actual=FrozenLayout.ParseMembers(feeds.Get(alias),alias,ct);
                    if(actual==null){ready=false;continue;}
                    if(!actual.SequenceEqual(expected[source]))throw Unsupported("业务实例的集合来源与暂存目录不一致");
                }
            }
            if(ready)return;
            if(clock.ElapsedMilliseconds>=5000)throw Unsupported("代理集合没有可用成员");
            await Task.Delay(pause,ct);
            pause=Math.Min(150,pause*2);
        }
    }

    internal static void CheckSelection(JsonElement selection,string expected)
    {
        var members=selection.Get("all");
        if(selection.Get("now").RequiredName()!=expected||members.ValueKind!=JsonValueKind.Array||
           members.GetArrayLength()!=1||members[0].RequiredName()!=expected)throw Unsupported("固定来源回读不符");
    }

    void VerifyFrozen(JsonElement live)
    {
        var cat=Plan.Catalog;
        foreach(var (group,key) in Plan.FixedRoutes!)
        {
            var selection=live.Get(group);
            var raw=cat.Nodes[key].RawName;
            CheckSelection(selection,raw);
        }
        Dictionary<string,Node>? current=null;
        foreach(var n in cat.Nodes.Values)
        {
            if(n.Provider!=null||n.BuiltIn&&n.Name!="GLOBAL"||n.Restriction!=null)continue;
            var found=live.Get(n.Name);
            if(found.ValueKind!=JsonValueKind.Object)throw Unsupported("控制器缺少预计节点");
            if(!n.Automatic||Plan.FixedRoutes!.ContainsKey(n.Name))continue;
            string now=found.Get("now").RequiredName();
            var key=n.Members.SingleOrDefault(k=>cat.Nodes[k].RawName==now);
            if(key==null)throw Unsupported("自动策略回读不符");
            if(n.Now!=key)(current??=new(cat.Nodes,StringComparer.Ordinal))[n.Name]=n with{Now=key};
        }
        if(current!=null)Plan=Plan with{Catalog=cat with{Nodes=current}};
    }
}
