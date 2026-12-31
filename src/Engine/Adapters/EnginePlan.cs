using System.Text.Json.Nodes;
using YamlDotNet.RepresentationModel;
using static OneClash.Engine.YamlTools;
using Map=YamlDotNet.RepresentationModel.YamlMappingNode;
using Seq=YamlDotNet.RepresentationModel.YamlSequenceNode;

namespace OneClash.Engine;

// Translate only constructs for which there is a lossless mapping. Use the original
// YAML for retention and the generated tree exclusively for the current process.
internal sealed record EnginePlan(Catalog Catalog,string Text,string FileName,int Port,int Api,string Secret)
{
    internal static UserError Unsupported(string where)=>new($"此内核不能安全应用「{where}」，已保留原配置。");
    static void Only(Map map,params string[] allowed)
    {
        foreach(var key in map.Children.Keys)
            if(!allowed.Contains(key.Str()))throw Unsupported(key.Str().Length>48?"其他字段":key.Str());
    }
    internal static EnginePlan Build(EnginePackage package,Profile profile,Preferences prefs,int port,int api,string secret)
    {
        var id=package.Release.Id;
        profile=EngineRules.Materialize(profile);
        if(prefs.Transport==Transport.Tun)throw Unsupported("虚拟网卡，请先选回随附内核");
        if(prefs.AllowLan)throw Unsupported("允许局域网连接");
        var local=prefs with{Port=port,Transport=Transport.Local};
        var cfg=Configuration.Build(profile,local,api,secret);
        var cat=cfg.Catalog;
        var src=ShareLinks.Parse(profile.Body);
        var data=Read(cfg.Yaml);
        EngineCompatibility.Assess(id,src,cat,profile);
        EngineCompatibility.Filter(data,cat,profile,package.Release.Name);
        if(cat.Providers.Count!=0)throw Unsupported("未固定的代理集合");
        if(data.Map("rule-providers")?.Children.Values.Any(v=>v is not Map provider||provider.Text("type")!="inline")==true)
            throw Unsupported("缺少本地规则快照");
        var json=id is "singbox" or "xray"||package.Release.Extension!=null;
        if(json)
        {
            if(src.Get("dns")!=null||src.Get("rule-providers")!=null)
                throw Unsupported("订阅 DNS 或规则集缺少等效映射");
            Only(src,"proxies","proxy-groups","rules","mixed-port","port","socks-port","allow-lan","mode","log-level");
            if(prefs.Sniff||prefs.DnsServers.Length>0)throw Unsupported("嗅探或自定义 DNS");
        }
        foreach(var item in data.Seq("proxies")!.Children.Cast<Map>())
        {
            // No imported key may augment the configuration with an external module, process or listener.
            if(item.Text("type") is "direct" or "compatible" or "pass" or "script" or "module" or "tailscale" or "easytier")
                throw Unsupported("特殊出站");
        }
        var groups=data.Seq("proxy-groups")!;
        var fixedGroups=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var map in groups.Children.Cast<Map>())
        {
            var name=map.Text("name");
            var node=cat.Nodes[name];
            bool pinned=profile.Selection.TryGetValue(name,out var saved);
            if(name=="GLOBAL"&&prefs.Mode==Routing.Global&&!pinned)saved=cat.GlobalChoice(profile,true);
            if(json&&!node.Automatic)Only(map,"name","type","proxies","hidden");
            if(!node.Selectable||node.Automatic&&!pinned)
            {
                if(pinned||json)throw Unsupported("自动或负载均衡策略");
                continue;
            }
            if(map.Get("use")!=null||map.Get("filter")!=null||map.Get("include-all")!=null||
                map.Get("include-all-proxies")!=null||map.Get("include-all-providers")!=null)
                throw Unsupported("动态策略组");
            var key=saved==null?node.Now:cat.RestoreKey(saved,node);
            if(string.IsNullOrEmpty(key)||!node.Members.Contains(key)||cat.Nodes.GetValueOrDefault(key)?.Restriction!=null||cat.ChangedType(saved,key)||
               key=="DIRECT"&&saved==null)throw Unsupported("手选节点已失效，请先重新选择");
            fixedGroups.Add(name,key);
            cat.Nodes[name]=node with{Now=key};
            // No brief first-member default or automatic fallback, including before the API is ready.
            map.Children.Clear();map.Set("name",S(name));map.Set("type",S("select"));map.Set("proxies",Strings([key]));
        }
        foreach(string name in profile.Selection.Keys)
            if(name!="GLOBAL"&&!fixedGroups.ContainsKey(name))throw Unsupported("已删除的手选策略组");
        string Resolve(string name)
        {
            var visited=new HashSet<string>();
            while(fixedGroups.TryGetValue(name,out var child))
            {
                if(!visited.Add(name)||visited.Count>32)throw Unsupported("循环策略");
                name=child;
            }
            if(name is "DIRECT" or "REJECT")return name;
            if(!cat.Nodes.TryGetValue(name,out var n)||n.BuiltIn||n.Group)throw Unsupported("未知路由目标");
            return name;
        }
        if(package.Release.Extension!=null)
        {
            var lines=data.Seq("rules")!.Children.Select(r=>r.Str()).ToArray();
            if(prefs.Transport!=Transport.Local||prefs.Mode!=Routing.Rule||lines.Length!=1||
               !lines[0].StartsWith("MATCH,",StringComparison.Ordinal))
                throw Unsupported("外部适配器 v1 仅支持本地端口及单条 MATCH");
            var key=Resolve(lines[0][6..]);
            var x=data.Seq("proxies")!.Children.Cast<Map>().SingleOrDefault(m=>m.Text("name")==key);
            if(x==null||x.Text("type")!="http"||x.Text("server")!="127.0.0.1"||
               !int.TryParse(x.Text("port"),out int target)||target is <1024 or >65535||target==port||target==prefs.Port)
                throw Unsupported("外部适配器的本机出口");
            return new(cat,target.ToString(System.Globalization.CultureInfo.InvariantCulture),"input.cfg",port,0,secret);
        }
        if(!json)
        {
            if(id=="concord")
            {
                Only(src,"proxies","proxy-groups","rules","rule-providers","dns","hosts","ipv6","mode","mixed-port","port","socks-port",
                    "allow-lan","log-level","tun","external-controller","secret","profile","find-process-mode");
                data.Children.Remove("tun");data.Children.Remove("profile");
            }
            return new(cat,data.ToYaml(),"input.yaml",port,api,secret);
        }
        bool sing=id=="singbox";
        var outbounds=new JsonArray();
        var routes=new JsonArray();
        var labels=new Dictionary<string,string>(StringComparer.Ordinal){{"DIRECT","d"},{"REJECT","r"}};
        foreach(var x in data.Seq("proxies")!.Children.Cast<Map>())
        {
            var type=x.Text("type");
            if(!int.TryParse(x.Text("port"),out int serverPort)||serverPort is <1 or >65535||
                string.IsNullOrWhiteSpace(x.Text("server")))throw Unsupported("节点地址或端口");
            var tag="oc"+outbounds.Count;
            labels.Add(x.Text("name"),tag);
            if(type is "vless" or "ss")
            {
                outbounds.Add(NativeOutbound(x,tag,serverPort,sing));
                continue;
            }
            Only(x,"name","type","server","port","username","password","udp","ip-version");
            var proto=type=="http"?"http":"socks";
            var user=x.Text("username");var pass=x.Text("password");
            if((user.Length==0)!=(pass.Length==0))throw Unsupported("节点认证");
            if(sing)
            {
                var entry=new JsonObject{["tag"]=tag,["type"]=proto,["server"]=x.Text("server"),["server_port"]=serverPort};
                if(proto=="socks")entry["version"]="5";
                if(user.Length>0){entry["username"]=user;entry["password"]=pass;}
                outbounds.Add(entry);
            }
            else
            {
                var server=new JsonObject{["address"]=x.Text("server"),["port"]=serverPort};
                if(user.Length>0){server["user"]=user;server["pass"]=pass;}
                outbounds.Add(new JsonObject{["protocol"]=proto,["tag"]=tag,
                    ["settings"]=server});
            }
        }
        string Leaf(string key)=>labels.TryGetValue(Resolve(key),out string? tag)?tag:throw Unsupported("缺少出站");
        var selectors=new Dictionary<string,string>(StringComparer.Ordinal);
        if(sing)
        {
            outbounds.Add(new JsonObject{["type"]="direct",["tag"]="d"});
            foreach(var (name,child) in fixedGroups)
            {
                string selected=Leaf(child);
                if(selected=="r")continue;
                var label="g"+outbounds.Count;
                selectors.Add(name,label);
                outbounds.Add(new JsonObject{["type"]="selector",["tag"]=label,
                    ["outbounds"]=new JsonArray(selected),["default"]=selected});
            }
        }
        string Target(string key)=>selectors.TryGetValue(key,out var group)?group:Leaf(key);
        var global=prefs.Mode==Routing.Global?Target("GLOBAL"):"d";
        var rules=prefs.Mode==Routing.Rule?data.Seq("rules")!.Children.Select(x=>x.Str()).ToArray():[];
        bool final=false;
        string last=global;
        foreach(string rule in rules)
        {
            var f=rule.Split(',',StringSplitOptions.TrimEntries);
            if(final)throw Unsupported("MATCH 之后的规则");
            if(f.Length==2&&f[0]=="MATCH"){last=Target(f[1]);final=true;continue;}
            if(f.Length!=3&&!(f.Length==4&&f[3]=="no-resolve"&&f[0] is "IP-CIDR" or "IP-CIDR6"))throw Unsupported("复杂规则");
            string tag=Target(f[2]);var row=new JsonObject();
            if(!sing)row["type"]="field";
            switch(f[0])
            {
                case "DST-PORT" when int.TryParse(f[1],out int n)&&n is >0 and <=65535:row["port"]=n;break;
                case "DOMAIN":case "DOMAIN-SUFFIX":
                    if(sing)row[f[0]=="DOMAIN"?"domain":"domain_suffix"]=new JsonArray(f[1]);
                    else row["domain"]=new JsonArray((f[0]=="DOMAIN"?"full:":"domain:")+f[1]);
                    break;
                case "IP-CIDR":case "IP-CIDR6":
                    if(f.Length!=4)throw Unsupported("IP 规则需要 no-resolve");
                    row[sing?"ip_cidr":"ip"]=new JsonArray(f[1]);break;
                default:throw Unsupported("无法无损映射的规则类型");
            }
            if(sing&&tag=="r")row["action"]="reject";
            else row[sing?"outbound":"outboundTag"]=tag;
            routes.Add(row);
        }
        if(prefs.Mode==Routing.Rule&&!final)throw Unsupported("缺少 MATCH 规则");
        if(sing)
        {
            if(last=="r")throw Unsupported("最终拒绝策略");
        }
        else
        {
            outbounds.Add(new JsonObject{["protocol"]="freedom",["tag"]="d"});
            outbounds.Add(new JsonObject{["protocol"]="blackhole",["tag"]="r"});
            routes.Add(new JsonObject{["type"]="field",["network"]="tcp,udp",["outboundTag"]=last});
        }
        var cfgJson=sing?new JsonObject{
            ["inbounds"]=new JsonArray(new JsonObject{["type"]="mixed",["listen"]="127.0.0.1",["listen_port"]=port}),
            ["route"]=new JsonObject{["rules"]=routes,["final"]=last},
            ["experimental"]=new JsonObject{["clash_api"]=new JsonObject{["external_controller"]="127.0.0.1:"+api,["secret"]=secret}}
        }:new JsonObject{
            ["inbounds"]=new JsonArray(new JsonObject{["protocol"]="socks",["listen"]="127.0.0.1",["port"]=port,
                ["settings"]=new JsonObject{["auth"]="noauth",["udp"]=false}}),
            ["routing"]=new JsonObject{["domainStrategy"]="AsIs",["rules"]=routes}
        };
        cfgJson["outbounds"]=outbounds;
        return new(cat,cfgJson.ToJsonString(),"input.json",port,sing?api:0,secret);
    }
    static JsonObject NativeOutbound(Map x,string tag,int port,bool sing)
    {
        var kind=x.Text("type")=="ss"?"shadowsocks":"vless";
        var entry=new JsonObject{["tag"]=tag,[sing?"type":"protocol"]=kind};
        var server=new JsonObject{[sing?"server":"address"]=x.Text("server"),[sing?"server_port":"port"]=port};
        if(kind=="shadowsocks")
        {
            server["method"]=x.Text("cipher");
            server["password"]=x.Text("password");
        }
        else
        {
            var reality=x.Map("reality-opts")??throw Unsupported("缺少 REALITY 身份验证参数");
            server[sing?"uuid":"id"]=x.Text("uuid");
            server["flow"]=x.Text("flow");
            if(sing)
            {
                server["packet_encoding"]="xudp";
                server["tls"]=new JsonObject{["enabled"]=true,["server_name"]=x.Text("servername"),
                    ["utls"]=new JsonObject{["enabled"]=true,["fingerprint"]=x.Text("client-fingerprint")},
                    ["reality"]=new JsonObject{["enabled"]=true,["public_key"]=reality.Text("public-key"),["short_id"]=reality.Text("short-id")}};
            }
            else
            {
                server["encryption"]="none";
                entry["streamSettings"]=new JsonObject{["network"]="raw",["security"]="reality",
                    ["realitySettings"]=new JsonObject{["serverName"]=x.Text("servername"),["fingerprint"]=x.Text("client-fingerprint"),
                        ["password"]=reality.Text("public-key"),["shortId"]=reality.Text("short-id")}};
            }
        }
        if(sing)foreach(var (key,value) in server)entry[key]=value?.DeepClone();
        else entry["settings"]=server;
        return entry;
    }
}
