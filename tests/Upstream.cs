using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task Upstream(Vault vault)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var release=await CorePackage.Latest(timeout.Token);
        Console.WriteLine($"{release.Version} / {release.Size} / {release.Sha256}");
        Expect(release.Version==ProductInfo.CoreVersion,"latest stable release matches bundled core at build time");
        var yaml="""
            proxies:
              - {name: Local, type: http, server: 127.0.0.1, port: 1080}
            proxy-groups:
              - {name: Selector, type: select, proxies: [Local,DIRECT]}
            rules:
              - GEOSITE,cn,DIRECT
              - GEOIP,CN,DIRECT,no-resolve
              - MATCH,Selector
            """;
        var config=await CoreSession.Validate(new(vault),vault,Single(yaml),new Preferences(),timeout.Token);
        Expect(config.Rules.Count==3,"official GeoSite and GeoIP configuration parses on a fresh installation");
    }
}
