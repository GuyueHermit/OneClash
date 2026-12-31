using static OneClash.Engine.YamlTools;
using Map=YamlDotNet.RepresentationModel.YamlMappingNode;

namespace OneClash.Engine;

// Keep source order and membership for display. Only the disposable execution
// tree loses ineligible members. A missing explicit path never becomes DIRECT.
internal static class EngineCompatibility
{
    static readonly HashSet<string> Basic=["name","server","type","port","username","password","udp"];
    static string? Check(string id,Map m)
    {
        string type=m.Text("type");
        if(type is "direct" or "compatible" or "pass" or "script" or "module" or "tailscale" or "easytier")
            return "特殊出站需要单独授权";
        if(id=="mihomo")return null;
        if(id.StartsWith("ext.",StringComparison.Ordinal))
            return type=="http"&&m.Text("server")=="127.0.0.1"&&m.Children.Keys.All(k=>k.Str() is "name" or "server" or "type" or "port")
                ?null:"此适配器仅获准转发至本机 HTTP 端点";
        if(id=="concord")
        {
            if(m.Children.Keys.Select(k=>k.Str()).Any(k=>!ConcordKeys.Contains(k)))
                return "当前适配器尚未验证这些参数";
            return null;
        }
        if(type=="vless"&&m.Map("reality-opts") is {} reality)
        {
            if(m.Text("flow")!="xtls-rprx-vision"||m.Text("network")!="tcp"||m.Text("tls")!="true"||
               m.Text("client-fingerprint")!="chrome"||m.Text("packet-encoding")!="xudp"||m.Text("servername").Length==0||
               !Guid.TryParseExact(m.Text("uuid"),"D",out _)||reality.Text("public-key").Length==0||
               reality.Text("short-id").Length==0||reality.Children.Count!=2||m.Children.Keys.Any(k=>k.Str() is not
               ("name" or "type" or "server" or "port" or "udp" or "uuid" or "network" or "flow" or "tls" or
                "servername" or "reality-opts" or "client-fingerprint" or "packet-encoding")))
                return "REALITY 的认证或传输参数无法等价转换";
            return null;
        }
        if(type=="ss"&&m.Text("cipher")=="2022-blake3-aes-256-gcm"&&m.Text("password").Length!=0&&
           m.Children.Keys.All(k=>k.Str() is "name" or "type" or "server" or "port" or "cipher" or "password" or "udp"))
            return null;
        if(type is not ("http" or "socks5"))return "协议暂未适配";
        if(m.Get("dialer-proxy")!=null)return "前置代理依赖尚未适配";
        if(m.Children.Keys.Any(k=>!Basic.Contains(k.Str())))return "参数无法等价转换";
        if((m.Text("username").Length==0)!=(m.Text("password").Length==0))return "无法保留节点认证";
        return null;
    }
    static readonly HashSet<string> ConcordKeys=[..Basic,"tls","sni","skip-cert-verify","cipher","uuid","network","alterId","servername",
        "client-fingerprint","flow","reality-opts","ws-opts","grpc-opts","alpn","packet-encoding","protocol","quic","udp-over-tcp",
        "udp-over-tcp-version","congestion-controller","udp-relay-mode","reduce-rtt","version","psk"];
    internal static void Assess(string id,Map src,Catalog cat,Profile profile)
    {
        if(src.Seq("proxies") is {} list)
            foreach(var m in list.Children.OfType<Map>())
            {
                var name=m.Text("name");
                if(cat.Nodes.TryGetValue(name,out var node)&&Check(id,m) is {} reason)
                    cat.Nodes[name]=node with{Restriction=reason};
            }
        var groups=cat.Nodes.Values.Where(n=>n.Group).ToList();
        var solving=new HashSet<string>();var visited=new HashSet<string>();
        bool Eligible(string name,int depth)
        {
            if(!cat.Nodes.TryGetValue(name,out var n)||n.Restriction!=null)return false;
            if(n.BuiltIn)return false;
            if(!n.Group||visited.Contains(name))return true;
            if(depth>32||!solving.Add(name))throw EnginePlan.Unsupported("循环策略组");
            bool any=false;
            foreach(var member in n.Members)any|=Eligible(member,depth+1);
            solving.Remove(name);visited.Add(name);
            if(!any&&cat.Providers.Count==0&&!(n.Now=="DIRECT"&&profile.Selection.ContainsKey(name)))
                cat.Nodes[name]=n with{Restriction="没有可用的代理成员"};
            else if(n.Automatic&&id is "xray" or "singbox"&&!profile.Selection.ContainsKey(name))
                cat.Nodes[name]=n with{Restriction="此自动策略尚无等效实现，请手选可用节点"};
            return cat.Nodes[name].Restriction==null;
        }
        foreach(var n in groups)Eligible(n.Name,0);
    }
    internal static void Filter(Map data,Catalog cat,Profile profile,string engine)
    {
        if(cat.Usable==0&&cat.Providers.Count==0)throw EnginePlan.Unsupported(engine+" · 0/"+cat.Count+" 个可用节点");
        bool Blocked(string name)=>cat.Nodes.GetValueOrDefault(name)?.Restriction!=null;
        foreach(var (name,saved) in profile.Selection)
            if(cat.Nodes.TryGetValue(name,out var g)&&(Blocked(name)||Blocked(cat.RestoreKey(saved,g)??saved)))
                throw EnginePlan.Unsupported("手选节点不可用，请重选");
        var nodes=data.Seq("proxies");
        if(nodes!=null)foreach(var m in nodes.Children.OfType<Map>().ToList())
        {
            if(Blocked(m.Text("name")))nodes.Children.Remove(m);
            else if(Blocked(m.Text("dialer-proxy")))throw EnginePlan.Unsupported("前置代理不可用");
        }
        var groups=data.Seq("proxy-groups")!;
        foreach(var m in groups.Children.OfType<Map>().ToList())
        {
            var name=m.Text("name");
            if(Blocked(name)){groups.Children.Remove(m);continue;}
            if(m.Seq("proxies") is not {} seq)continue;
            var group=cat.Nodes[name];
            var allowed=seq.Children.Select(x=>x.Str()).Where(s=>!Blocked(s)&&(!group.Automatic||
                cat.Nodes.TryGetValue(s,out var n)&&!n.BuiltIn)).ToArray();
            if(group.Automatic&&allowed.Length==0)throw EnginePlan.Unsupported("自动组没有候选节点");
            m.Set("proxies",Strings(allowed));
            if(!group.Automatic&&Blocked(group.Now))
                throw EnginePlan.Unsupported("默认组成员不可用，请明确选择可用节点");
        }
        foreach(var rule in data.Seq("rules")!.Children)
        {
            var parts=rule.Str().Split(',',StringSplitOptions.TrimEntries);
            if(parts.Length>=2&&Blocked(parts[^1]=="no-resolve"?parts[^2]:parts[^1]))throw EnginePlan.Unsupported("规则引用不可用节点");
        }
    }
}
