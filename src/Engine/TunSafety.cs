using YamlDotNet.RepresentationModel;
using static OneClash.Engine.YamlTools;
using Map=YamlDotNet.RepresentationModel.YamlMappingNode;

namespace OneClash.Engine;

internal static class TunSafety
{
    internal const string Lost="无法确认虚拟网卡内核身份、端口和网卡状态。";
    internal const string RuleRisk="同一 UDP 源端口访问不同目标时，SOCKS5 或虚拟网卡可能沿用第一个出口。要求严格分流时请勿使用这两种方式。";
    internal const string UdpRisk="为避免多个域名共用 IP 时 UDP 回包错配，已阻止 Fake-IP 接管。可在「设置 → 网络与恢复 → 网卡选项」选择真实解析。";
    internal static void CheckPins(Profile p,Catalog catalog)
    {
        foreach(var (group,pin) in p.Selection)
            if(!catalog.Nodes.TryGetValue(group,out var node)||catalog.RestoreKey(pin,node) is not {} name||
                catalog.ChangedType(pin,name)||catalog.Replaced(p,group,name))
                throw EnginePlan.Unsupported("虚拟网卡手选节点已失效，请先重选");
    }
    internal static void Check(string input)
    {
        var dns=Read(input).Map("dns");
        if(dns?.Text("enhanced-mode").Equals("fake-ip",StringComparison.OrdinalIgnoreCase)==true)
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
            if(settings.Port<1024||settings.AutoGeo||cfg.Map("proxy-providers")?.Children.Values.OfType<Map>()
                .Any(m=>m.Text("type")!="inline")==true)throw EnginePlan.Unsupported("服务端口或远程依赖");
            if(cfg.Map("rule-providers")?.Children.Values.OfType<Map>().Any(m=>m.Text("type") is not ("inline" or "file"))==true)
                throw EnginePlan.Unsupported("服务需要完整规则快照");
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
