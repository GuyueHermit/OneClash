using static OneClash.Engine.YamlTools;
using Map=YamlDotNet.RepresentationModel.YamlMappingNode;

namespace OneClash.Engine;

internal sealed partial class EngineStore
{
    internal EnginePlan ApplySessionTrust(EngineRelease release,EnginePlan plan)
    {
#if ONECLASH_TUNNEL
        return plan;
#else
        if(vault.SessionAuthority==null)return plan;
        var pem=vault.SessionAuthority.ExportCertificatePem();

        var doc=Read(plan.Text);
        if(doc.Get("tls")!=null)throw EnginePlan.Unsupported("重叠的 TLS 信任配置");
        // Both readers use the historic spelling in the upstream schema.
        doc.Set("tls",new Map{{"custom-certifactes",Strings([pem])}});
        if(doc.Seq("proxies") is {} proxies)
            foreach(var node in proxies.Children.OfType<Map>().Where(m=>m.Text("type")=="naive"))
            {
                if(node.Get("ca")!=null)throw EnginePlan.Unsupported("重叠的 Naive CA");
                node.Set("ca",S(pem));
            }
        return plan with{Text=doc.ToYaml(),ReparseTrust=true};
#endif
    }
}
