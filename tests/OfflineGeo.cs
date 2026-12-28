using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task CheckOfflineGeo(Vault root)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct=timeout.Token;
        var vault=new Vault(Path.Combine(root.Root,"GEO 离线"));
        var pkg=new CorePackage(vault);
        using var proxy=new LocalServer();
        var prefs=new Preferences{Transport=Transport.Local,Port=WindowsIntegration.FreePort(),Mode=Routing.Rule};
        string path(string name)=>Path.Combine(vault.EngineFolder,name);
        string mmdb=path("geoip.metadb"),site=path("GeoSite.dat"),dat=path("GeoIP.dat"),asn=path("ASN.mmdb");
        var profile=Single("proxies:\n  - {name: Local, type: http, server: 127.0.0.1, port: "+proxy.Port+"}\n"+
            "proxy-groups:\n  - {name: Telegram, type: select, proxies: [Local]}\nrules:\n"+
            string.Concat(Enumerable.Range(0,3872).Select(i=>"  - DOMAIN,test"+i+".invalid,REJECT\n"))+
            "  - GEOIP,telegram,Telegram,no-resolve\n  - GEOSITE,telegram,Telegram\n  - IP-ASN,13335,Telegram,no-resolve\n  - GEOIP,CN,REJECT,no-resolve\n  - MATCH,REJECT\n");
        var config=Configuration.Build(profile,prefs);
        await pkg.Verify(ct);
        // Test the actual release core with every GEO source directed at an
        // unreachable loopback endpoint. Never forward a subscription's geox-url.
        async Task<(int Status,string Logs)> Offline(string yaml)
        {
            var start=new ProcessStartInfo(pkg.PathToExe){
                WorkingDirectory=vault.EngineFolder,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8,
                ArgumentList={"-t","-d",vault.EngineFolder,"-f","-"}
            };
            using var child=Process.Start(start)!;
            try
            {
                var read=child.StandardOutput.ReadToEndAsync(ct);
                var err=child.StandardError.ReadToEndAsync(ct);
                string blocked=string.Join('\n',new[]{"mmdb","geoip","geosite","asn"}.Select(k=>"  "+k+": http://127.0.0.1:1/disabled"));
                await child.StandardInput.WriteAsync(("geox-url:\n"+blocked+"\n"+yaml).AsMemory(),ct);
                child.StandardInput.Close();
                await child.WaitForExitAsync(ct);
                return (child.ExitCode,await read+await err);
            }
            finally{if(!child.HasExited)child.Kill(true);}
        }

        var negative=await Offline(config.Yaml);
        Expect(negative.Status!=0&&negative.Logs.Contains("rules[3872]")&&OfflineGeo.DownloadFailed(negative.Logs),
            "empty GEO home reproduces rules[3872] MMDB error with offline origin");
        var imported=await CoreSession.Validate(pkg,vault,profile,prefs,ct);
        Expect(imported.Rules[3872] is {Kind:"GEOIP",Match:"telegram",Target:"Telegram"}&&imported.Rules.Count==3877,
            "fresh import retains Telegram policy, rule index and all other rules");
        Expect(new[]{mmdb,site,dat,asn}.All(f=>new FileInfo(f).Length>1000000),"full GEO snapshots provisioned on first import");
        var fresh=await Offline(config.Yaml);
        Expect(fresh.Status==0&&!fresh.Logs.Contains("start download"),"offline MMDB and GeoSite accepted by real Mihomo");
        var withDat=profile with{Body="geodata-mode: true\n"+profile.Body};
        var geoDat=await Offline(Configuration.Build(withDat,prefs).Yaml);
        Expect(geoDat.Status==0&&!geoDat.Logs.Contains("start download"),"explicit DAT mode also works with no download");
        string stamp(string file)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
        var original=new[]{mmdb,site,dat,asn}.Select(stamp).ToArray();
        var updated=DateTime.UtcNow.AddDays(2);
        File.SetLastWriteTimeUtc(site,updated);
        var saved=File.GetLastWriteTimeUtc(site);
        await OfflineGeo.Ensure(vault.EngineFolder,config.Yaml,ct);
        Expect(File.GetLastWriteTimeUtc(site)==saved,"preserve an existing updated rule database");
        foreach(var file in new[]{mmdb,site,dat,asn})
        {
            using var temp=new FileStream(file,FileMode.Open,FileAccess.Write);
            temp.SetLength(8001);
        }
        await Task.WhenAll(Enumerable.Range(0,4).Select(_=>OfflineGeo.Ensure(vault.EngineFolder,config.Yaml,ct)));
        Expect(new[]{mmdb,site,dat,asn}.Select(stamp).SequenceEqual(original)&&!Directory.EnumerateFiles(vault.EngineFolder,"*.part").Any(),
            "repair interrupted downloads atomically during simultaneous checks");

        // Only a local HTTP fixture or REJECT is reachable in the rule table.
        // Use a Telegram range as the destination metadata, never as an upstream.
        File.Delete(mmdb);
        await using(var session=await CoreSession.Start(pkg,vault,new Journal(),profile,prefs,false,ct))
        {
            Expect(File.Exists(mmdb),"a saved profile gets its GEO library before connecting");
            using var client=new HttpClient(new HttpClientHandler{Proxy=new WebProxy("http://127.0.0.1:"+prefs.Port,false),UseProxy=true});
            async Task CheckRoute(string mode)
            {
                int count=proxy.ProxyRequests;
                string reply=await client.GetStringAsync("http://149.154.167.51/telegram-geo-check",ct);
                Expect(reply=="verified via OneClash"&&proxy.ProxyRequests>count&&proxy.LastRequest!.Contains("/telegram-geo-check"),
                    mode+" actually routes the Telegram range to the selected loopback node");
            }
            await CheckRoute("MMDB");
            async Task RuleCheck(string address,string label)
            {
                int before=proxy.ProxyRequests;
                var response=await client.GetStringAsync("http://"+address+"/local-geo-match",ct);
                Expect(response=="verified via OneClash"&&proxy.ProxyRequests>before&&proxy.LastRequest!.Contains("/local-geo-match"),
                    label+" matches the expected traffic in a real local proxy");
            }
            await RuleCheck("1.1.1.1","IP-ASN 13335");
            await RuleCheck("telegram.org","GEOSITE telegram");
            File.Delete(dat);
            await session.Reload(withDat,prefs,ct);
            await CheckRoute("DAT reload");
        }
        const string node="proxies:\n  - {name: Local, type: http, server: 127.0.0.1, port: 1080}\n";
        File.Delete(asn);
        var asnOnly=Single(node+"rules:\n  - IP-ASN,13335,Local,no-resolve\n  - SRC-IP-ASN,13335,Local\n  - MATCH,REJECT\n");
        var asnRaw=Configuration.Build(asnOnly,prefs).Yaml;
        var missing=await Offline(asnRaw);
        Expect(missing.Status!=0&&missing.Logs.Contains("can't download ASN"),"missing ASN in an isolated ASN-only profile is reproducible");
        await OfflineGeo.Ensure(vault.EngineFolder,asnRaw,ct);
        Expect(File.Exists(asn)&&(await Offline(asnRaw)).Status==0,"IP-ASN and SRC-IP-ASN use the offline ASN database");
        File.Delete(mmdb);
        var dnsOnly=Single(node+"dns:\n  enable: true\n  nameserver: [127.0.0.1]\n  fallback: [127.0.0.2]\nrules:\n  - MATCH,REJECT\n");
        string dnsYaml=Configuration.Build(dnsOnly,prefs).Yaml;
        var implicitDependency=await Offline(dnsYaml);
        Expect(implicitDependency.Status!=0&&implicitDependency.Logs.Contains("can't download MMDB"),"DNS fallback implicitly needs GeoIP without an explicit GEOIP rule");
        await OfflineGeo.Ensure(vault.EngineFolder,dnsYaml,ct);
        Expect(File.Exists(mmdb)&&(await Offline(dnsYaml)).Status==0,"DNS fallback loads offline");
        using var provider=new LocalServer { Body="payload:\n  - cache-check.invalid\n" };
        var fromHttp=Single($$"""
            proxies:
              - {name: Local, type: http, server: 127.0.0.1, port: {{proxy.Port}}}
            rule-providers:
              domains:
                type: http
                behavior: domain
                url: {{provider.Url}}/subscription
                interval: 3600
            rules:
              - IP-CIDR,127.0.0.1/32,DIRECT,no-resolve
              - RULE-SET,domains,Local
              - MATCH,REJECT
            """);
        // Configuration validation can succeed before the remote set is loaded.
        // Even a fresh home with an unavailable provider accepts its definition.
        provider.Unavailable=true;
        var onlyDefinition=await CoreSession.Validate(pkg,vault,fromHttp,prefs,ct);
        Expect(onlyDefinition.Rules[1].Kind=="RULE-SET" && provider.LastRequest==null,
            "validation of an HTTP rule-set definition does not establish provider reachability");
        foreach(bool unavailable in new[]{false,true})
        {
            provider.Unavailable=unavailable;
            var report=new Journal();
            await using var runtime=await CoreSession.Start(pkg,vault,report,fromHttp,prefs,false,ct);
            using var client=new HttpClient(new HttpClientHandler{Proxy=new WebProxy("http://127.0.0.1:"+prefs.Port,false),UseProxy=true});
            // The mixed port opens before the async provider load. Until it
            // finishes, the test's final REJECT rule returns a transient 502.
            string response;
            var wait=Stopwatch.StartNew();
            while(true)
            {
                using var result=await client.GetAsync("http://cache-check.invalid/rule-provider",ct);
                if(result.IsSuccessStatusCode){response=await result.Content.ReadAsStringAsync(ct);break;}
                if(result.StatusCode!=HttpStatusCode.BadGateway || wait.Elapsed>TimeSpan.FromSeconds(3))
                    throw new InvalidOperationException($"HTTP provider test {unavailable}: {provider.LastRequest}, {result.StatusCode} "
                        +string.Join(" | ",report.Read().Select(e=>e.Message)));
                await Task.Delay(40,ct);
            }
            Expect(response=="verified via OneClash"&&proxy.LastRequest!.Contains("/rule-provider"),
                unavailable?"cached HTTP rule provider routes traffic after source outage":"downloaded rule provider actually routes traffic");
        }
        File.Move(mmdb,path("Country.mmdb"));
        await OfflineGeo.Ensure(vault.EngineFolder,config.Yaml,ct);
        Expect(!File.Exists(mmdb)&&stamp(path("Country.mmdb"))==original[0],"recognize legacy Mihomo MMDB filename");
        Expect(CorePackage.License("GeoNotices").Contains("MetaCubeX"),"embedded GEO data credits");
    }
}
