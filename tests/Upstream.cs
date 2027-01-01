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
        using var first=new LocalServer();
        using var other=new LocalServer();
        var settings=new Preferences{Transport=Transport.SystemProxy,Port=WindowsIntegration.FreePort()};
        vault.Save(new ClientState{Settings=settings});
        var proxy=new FakeInternet();
        var before=proxy.Read();
        await using var app=new Client(vault,proxy);
        await app.Initialize();
        var simple=Single($$"""
            proxies:
              - {name: A, type: http, server: 127.0.0.1, port: {{first.Port}}}
              - {name: B, type: http, server: 127.0.0.1, port: {{other.Port}}}
            proxy-groups:
              - {name: Main, type: select, proxies: [A,B]}
            rules: ['MATCH,Main']
            """);
        await app.Import(simple,true,timeout.Token);
        var exact=await CorePackage.Latest(timeout.Token,release.Version);
        Expect(exact==release,"official tag and latest agree");
        var installed=await app.Package.Fetch(exact,null,timeout.Token);
        await app.Choose("Main","B",timeout.Token);
        await Reject(()=>app.SwitchCore(installed,timeout.Token),"upstream cannot replace guarded startup with a non-default pin");
        Expect(app.Package.Factory&&app.Active?.Selection["Main"]=="B","rejected switch preserves working core and selection");
        await app.Choose("Main","A",timeout.Token);
        await app.SwitchCore(installed,timeout.Token);
        await app.Connect(timeout.Token);
        await VerifySocks(app.Prefs.Port);
        Expect(await ((CoreSession)app.Runtime!).ReportedVersion(timeout.Token)==release.Version&&
            first.ProxyRequests>0&&other.ProxyRequests==0,"downloaded upstream executable relays through expected static peer");
        await app.Disconnect();
        await app.SwitchCore(null,timeout.Token);
        Expect(proxy.Read()==before&&app.Package.Factory,"official core rollback restores factory and network lease");
        var config=await CoreSession.Validate(new(vault),vault,Single(yaml),new Preferences(),timeout.Token);
        Expect(config.Rules.Count==3,"official GeoSite and GeoIP configuration parses on a fresh installation");
    }
}
