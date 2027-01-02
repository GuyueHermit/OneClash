using YamlDotNet.RepresentationModel;
using static OneClash.Engine.YamlTools;
using Map=YamlDotNet.RepresentationModel.YamlMappingNode;

namespace OneClash.Engine;

internal static class TunSafety
{
    internal const string Lost="无法确认虚拟网卡内核身份、端口和网卡状态。";
    internal const string RuleRisk="SOCKS5 和 TUN 可能复用同一 UDP 源端口的出口，不适合严格分流。";
    internal const string LegacyUdpRisk="已阻止 Fake-IP 接管。请在「网卡选项」开启真实解析，保存后重试。";
    internal const string UdpRisk="当前网卡内核未通过 UDP 回包检查。请在「网卡选项」关闭 Fake-IP。";
    internal const string GeoRisk="虚拟网卡服务不允许内核自动更新 GEO 数据。请在「设置 → 维护与关于」关闭自动更新 GEO 数据后重试。";
    internal const string Refresh="请在「设置 → 维护与关于 → 内核更新」缓存或更新本地快照。";

    // Only the desktop derives a runtime copy. Never repair untrusted pipe input here.
    internal static Preferences Runtime(Preferences prefs)=>
        prefs.Transport==Transport.Tun&&prefs.AutoGeo?prefs with{AutoGeo=false}:prefs;
    internal static void CheckPins(Profile p,Catalog catalog)
    {
        foreach(var (group,pin) in p.Selection)
            if(!catalog.Nodes.TryGetValue(group,out var node)||catalog.RestoreKey(pin,node) is not {} name||
                catalog.ChangedType(pin,name)||catalog.Replaced(p,group,name))
                throw EnginePlan.Unsupported("虚拟网卡手选节点已失效，请先重选");
    }
    // A newer tag permits a local check, never capture by version alone.
    internal static bool CanTestFakeIp(EnginePackage package)=>
        EngineRelease.ValidTag(package.Release.Tag)&&Version.Parse(package.Release.Tag[1..])>new Version(1,19,36);
    internal static bool UsesFakeIp(string input)=>Read(input).Map("dns")?.Text("enhanced-mode")
        .Equals("fake-ip",StringComparison.OrdinalIgnoreCase)==true;
    internal static void Check(string input,EnginePackage? package=null)
    {
        if(UsesFakeIp(input)&&(package==null||!EngineWorker.VerifiedFakeIp(package)))
            throw new UserError(UdpRisk){Incompatible=true};
    }

    // Invoked on the privileged side as well as in the desktop preview.
    // A pipe carries data, never a path to a file, DLL or runnable module.
    internal static void CheckInput(Map cfg,Preferences settings,bool elevated)
    {
        if(elevated&&settings.Transport!=Transport.Tun)throw new UserError(TunHealth.Permission);
        static void Walk(YamlNode n,int depth)
        {
            if(depth>48)throw EnginePlan.Unsupported("配置嵌套过深");
            if(n is YamlSequenceNode list)
                foreach(var child in list.Children)Walk(child,depth+1);
            if(n is not Map map)return;
            foreach(var (k,v) in map.Children)
            {
                string key=k.Str().ToLowerInvariant();
                // A WebSocket path or HTTP request path is a protocol field.
                // Certificate filenames and runtime hooks are local resources.
                if(key is "ca-file" or "cert-file" or "key-file" or "private-key-file" or "client-key-file" or
                    "client-cert-file" or "ech-key-file" or "plugin-path" or "executable" or "command" or "script" or
                    "override-expr" or "external-controller" or "external-controller-pipe" or "external-controller-unix" or
                    "external-controller-tls" or "external-ui" or "listeners" or "interface-name" or "routing-mark" or
                    "ip-tables" or "iptables" or "tun" or "file-descriptor" or "listen" or "bind-address")
                    throw EnginePlan.Unsupported("配置包含本地资源、额外监听或可执行指令");
                if(key is "ca" or "certificate" or "client-cert" or "client-key"&&
                    v is YamlScalarNode&&v.Str().Length>0&&!v.Str().StartsWith("-----BEGIN ",StringComparison.Ordinal))
                    throw EnginePlan.Unsupported("仅允许内联证书");
                Walk(v,depth+1);
            }
        }
        foreach(var key in new[]{"proxies","proxy-groups","dns","sniffer","proxy-providers","rule-providers"})
            if(cfg.Get(key) is {} node)Walk(node,0);
        if(elevated)
        {
            settings.ValidatePort();
            if(settings.AutoGeo||cfg.Get("geo-auto-update") is {} geo&&!geo.Str().Equals("false",StringComparison.OrdinalIgnoreCase))
                throw new UserError(GeoRisk);
            if(cfg.Get("proxy-providers") is {} proxies&&(proxies is not Map feeds||
                feeds.Children.Values.Any(v=>v is not Map provider||provider.Text("type")!="inline")))
                throw new UserError("代理集合未转换为本地节点。"+Refresh);
            if(cfg.Get("rule-providers") is {} rules&&(rules is not Map sets||
                sets.Children.Values.Any(v=>v is not Map provider||provider.Text("type") is not ("inline" or "file"))))
                throw new UserError("规则集合缺少可用的本地快照。"+Refresh);
        }
    }

    internal static async Task VerifyInstallation(EngineStore store,EnginePackage package,CancellationToken ct)
    {
        var profile=new Profile{Title="验证",Body="""
            proxies:
              - {name: check, type: socks5, server: 127.0.0.1, port: 9, udp: true}
            rules: ["MATCH,REJECT"]
            """};
        var prefs=new Preferences{Transport=Transport.Local,Port=WindowsIntegration.FreePort(),IdentifyProcesses=false};
        await using var worker=await EngineWorker.Prepare(store,package,profile,prefs,ct,probe:true);
        await worker.Start(ct);
        await worker.Rate(ct);
    }
}
