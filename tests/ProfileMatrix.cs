using System.IO;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using OneClash.Engine;
using static OneClash.Engine.YamlTools;
using Map=YamlDotNet.RepresentationModel.YamlMappingNode;
using Seq=YamlDotNet.RepresentationModel.YamlSequenceNode;

namespace OneClash.Tests;

internal static partial class Program
{
    // Format reference only: GuyueHermit/OneVPN v2.7.1 profiles.py
    // blob d9b44deb5387eda5b1f7abb78c6d3db36b83614f. No deployment code.
    static Map MatrixFixture(bool full)
    {
        var doc=Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"OneVPN.example.yaml")));
        var old=doc.Seq("proxies")!.Children.Cast<Map>().ToDictionary(x=>x.Text("name"));
        var nodes=new Seq();doc.Set("proxies",nodes);
        static Map Extra(string fields)=>Read("{server: 127.0.0.1, port: 1, udp: true, "+fields+"}");
        string test="12345678-1234-4321-8abc-000000000017";
        var hy=old["Hysteria 2"];hy.Children.Remove("ports");hy.Children.Remove("hop-interval");
        nodes.Add(old["VLESS REALITY Vision"]);
        nodes.Add(Extra("name: AnyTLS, type: anytls, password: example, sni: local.invalid, skip-cert-verify: false"));
        nodes.Add(hy);
        if(full)
        {
            nodes.Add(Extra("name: TUIC v5, type: tuic, uuid: "+test+", password: example, congestion-controller: bbr, udp-relay-mode: native, reduce-rtt: false, sni: local.invalid, alpn: [h3], skip-cert-verify: false"));
            nodes.Add(old["Trojan TLS"]);
            nodes.Add(Extra("name: Shadowsocks 2022, type: ss, cipher: 2022-blake3-aes-256-gcm, password: "+Convert.ToBase64String(new byte[32])));
            foreach(string proto in new[]{"vmess","vless"})
                nodes.Add(Extra("name: "+(proto=="vmess"?"VMess":"VLESS")+" WS TLS, type: "+proto+", uuid: "+test+", tls: true, servername: local.invalid, network: ws, ws-opts: {path: /ws/"+proto+"}, skip-cert-verify: false, "+(proto=="vmess"?"alterId: 0, cipher: auto":"packet-encoding: xudp")));
            var snell=Extra("name: Snell v6, type: snell, version: 6");
            snell.Set("psk",S(Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+','-').Replace('/','_')));
            nodes.Add(snell);
            var http=Extra("name: HTTPS CONNECT, type: http, tls: true, username: fixture, password: example, sni: local.invalid, skip-cert-verify: false");
            http.Set("udp",B(false));nodes.Add(http);
            // No real tunnel keys, certificates or dialable destinations are stored.
            var wg=Extra("name: WireGuard, type: wireguard, ip: 10.72.0.2, ipv6: 'fd33:72::2', mtu: 1380, allowed-ips: [0.0.0.0/0, '::/0'], remote-dns-resolve: true, dns: [127.0.0.1]");
            foreach(string key in new[]{"private-key","public-key","pre-shared-key"})
                wg.Set(key,S(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))));
            nodes.Add(wg);
            var ovpn=Extra("name: OpenVPN, type: openvpn, proto: udp, auth: SHA256, remote-dns-resolve: true, dns: [127.0.0.1]");
            using var ephemeral=RSA.Create(2048);
            var request=new CertificateRequest("CN=onevpn-client",ephemeral,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            using var cert=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddHours(1));
            ovpn.Set("ca",S(cert.ExportCertificatePem()));ovpn.Set("cert",S(cert.ExportCertificatePem()));
            ovpn.Set("key",S(ephemeral.ExportPkcs8PrivateKeyPem()));
            var wrap=string.Join("\n",Enumerable.Range(0,16).Select(i=>Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))));
            ovpn.Set("tls-crypt",S("-----BEGIN OpenVPN Static key V1-----\n"+wrap+"\n-----END OpenVPN Static key V1-----\n"));
            nodes.Add(ovpn);
        }
        nodes.Add(old["Naive HTTPS"]);nodes.Add(old["Naive QUIC"]);
        var groups=doc.Seq("proxy-groups")!.Children.Cast<Map>().ToArray();
        string[] allowed=["VLESS REALITY Vision","AnyTLS","Hysteria 2","Naive HTTPS","Naive QUIC"];
        groups[0].Set("proxies",Strings(new[]{"稳定优先","自动优选"}.Concat(nodes.Children.Cast<Map>().Select(n=>n.Text("name"))).Append("DIRECT")));
        groups[1].Set("proxies",Strings(allowed.Skip(3).Concat(allowed.Take(3))));
        groups[2].Set("proxies",Strings(allowed));
        var rules=doc.Seq("rules")!.Children.Select(x=>x.Str()).ToList();
        var sets=doc.Map("rule-providers")!;
        sets.Set("onevpn-web",Read("{type: inline, behavior: domain, payload: [probe.invalid]}"));
        rules.Insert(rules.FindIndex(x=>x.StartsWith("RULE-SET,onevpn-geoip-")),"RULE-SET,onevpn-web,OneVPN");
        doc.Set("rules",Strings(rules.SelectMany(r=>full&&r.EndsWith(",OneVPN",StringComparison.Ordinal)?
            new[]{r,r[..^6]+"REJECT"}:new[]{r})));
        return doc;
    }
    static async Task<int> ProfileMatrix(Vault vault,string folder,string output)
    {
        using var time=new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var ct=time.Token;
        var settings=new Preferences{Transport=Transport.Local,Port=WindowsIntegration.FreePort(),FixedPort=true};
        var store=new EngineStore(vault);
        List<object> results=[],runs=[],switches=[];
        var packages=new Dictionary<string,EnginePackage>();
        foreach(var kit in EngineStore.Pinned().DistinctBy(x=>x.Id))
            packages[kit.Id]=await store.Import(kit,Path.Combine(folder,kit.Id+"-"+kit.Tag,kit.Asset),ct);
        await using var endpoint=new LocalVision(store.Root);
        await endpoint.Start(store,packages["singbox"],ct);
        int transferred=0,verifiedLeaves=0,unverifiedLeaves=0,failedLeaves=0;
        List<string> pending=[];
        List<string> summary=["# Windows x64 · OneVPN v2.7.1 格式回归","",
            "本机计数源、远程规则回环镜像及内联规则。单节点预检和真实转发分开计数。","",
            "|源节点|引擎|单节点预检通过|整份配置|切换回源|","|---|---|---|---|---|"];
        foreach(bool full in new[]{false,true})
        {
            using var direct=new LocalServer();
            using var pass=new LocalServer();
            using var deny=new LocalServer();
            var fixture=MatrixFixture(full);
            endpoint.Assign(fixture);
            var dns=fixture.Map("dns")!;
            foreach(var k in new[]{"default-nameserver","proxy-server-nameserver","nameserver"})dns.Set(k,Strings(["127.0.0.1:1"]));
            var policy=dns.Map("nameserver-policy")!;
            foreach(var key in policy.Children.Keys.ToList())policy.Set(key.Str(),Strings(["127.0.0.1:1"]));
            using var source=new LocalServer{Body=fixture.ToYaml()};
            using var mirror=new LocalServer{Body="payload: ['probe.invalid']"};
            fixture.Map("rule-providers")!.Set("onevpn-web",Read("{type: http, behavior: domain, interval: 86400, url: '"+mirror.Url+"/subscription'}"));
            source.Body=fixture.ToYaml();
            var p=await SubscriptionSource.Download(new Profile{Title="Fixture",UpdateMinutes=0,Url=source.Url+"/subscription"},false,true,ct);
            p=p with{RuleSnapshot=await EngineRules.Capture(p,ct)};
            Expect(mirror.SubscriptionRequests==1,"rule mirror fetched once");
            mirror.SubscriptionRequests=0;mirror.Unavailable=true;
            p=p with{Selection=new(){{"OneVPN","VLESS REALITY Vision"}},Overrides=[
                new("DST-PORT",direct.Port.ToString(),"OneVPN"),new("DST-PORT",deny.Port.ToString(),"REJECT")]};
            var hash=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(p.Body)));
            var sourceMap=Read(p.Body);
            int count=sourceMap.Seq("proxies")!.Children.Count;
            Expect(count==(full?14:5)&&source.SubscriptionRequests==1,"fixture size and single import");
            source.SubscriptionRequests=0;source.Unavailable=true;
            var ids=new List<string>();
            var eligible=new HashSet<string>();
            foreach(var kit in EngineStore.Pinned().DistinctBy(x=>x.Id))
            {
                var pkg=packages[kit.Id];
                ids.Add(kit.Id);
                int accepted=0;
                foreach(var m in sourceMap.Seq("proxies")!.Children.Cast<Map>())
                {
                    var name=m.Text("name");
                    var subset=new Map{{"proxies",new Seq(m)},{"rules",Strings(["MATCH,"+name])}};
                    var one=p with{Body=subset.ToYaml(),Selection=[],Overrides=[]};
                    var cat=Configuration.Build(one,settings).Catalog;
                    EngineCompatibility.Assess(kit.Id,subset,cat,one);
                    string? reason=cat.Nodes[name].Restriction;
                    if(reason==null)
                    {
                        try
                        {
                            await using var check=await EngineWorker.Prepare(store,pkg,one,settings,ct);
                            accepted++;
                        }
                        catch(UserError ex){reason=ex.Message;}
                    }
                    bool forwarded=false;
                    bool attempted=reason==null&&name is "VLESS REALITY Vision" or "Shadowsocks 2022";
                    if(attempted)
                    {
                        string number="leaf-"+count+"-"+kit.Id+"-"+m.Text("type");
                        try
                        {
                            await using var test=await ManagedSession.Start(store,pkg,one,settings,ct);
                            forwarded=await RouteRequest(settings.Port,direct,number)&&endpoint.Received(number);
                            Expect(direct.Seen.IsEmpty,"no unintended direct delivery");
                        }
                        catch(UserError ex){reason=ex.Message;}
                        Console.WriteLine(number+" verified="+forwarded);
                    }
                    if(forwarded)verifiedLeaves++;
                    else if(attempted)failedLeaves++;
                    else if(reason==null)unverifiedLeaves++;
                    results.Add(new{count,hash,engine=kit.Id,tag=kit.Tag,binary=pkg.Digest,archive=kit.Sha256,name,attempted,forwarded,
                        status=forwarded?"回环转发通过":attempted?"转发失败":reason==null?"预检通过，转发未验证":"受限",
                        reason=reason??(forwarded?null:attempted?"接收端未核对到编号":"缺少对应协议的本地服务端")});
                }
                string state="预检通过";
                int usable=0;object? groups=null;
                try
                {
                    await using var check=await EngineWorker.Prepare(store,pkg,p,settings,ct);
                    await check.Start(ct);eligible.Add(kit.Id);
                    usable=check.Plan.Catalog.Usable;
                    if(check.Plan.FileName=="input.yaml")
                        groups=Read(check.Plan.Text).Seq("proxy-groups")!.Children.Cast<Map>()
                            .Where(g=>g.Text("type") is "url-test" or "fallback")
                            .ToDictionary(g=>g.Text("name"),g=>g.Seq("proxies")!.Children.Select(x=>x.Str()).ToArray());
                }
                catch(UserError ex){state=ex.Message;}
                runs.Add(new{count,hash,engine=kit.Id,kit.Tag,accepted,usable,groups,state,fetch=source.SubscriptionRequests});
                summary.Add($"|{count}|{kit.Name} {kit.Tag}|{accepted}/{count}|{state}|{source.SubscriptionRequests}|");
                Console.WriteLine(summary[^1]);
            }
            foreach(var from in ids)foreach(var to in ids.Where(x=>x!=from))
            {
                string status="未验证",reason="整份配置未通过预检";
                object? evidence=null;
                if(eligible.Contains(from)&&eligible.Contains(to))
                {
                    string number=count+"-"+from+"-"+to;
                    try
                    {
                        await using var test=await ManagedSession.Start(store,packages[from],p,settings,ct);
                        bool first=await RouteRequest(settings.Port,direct,number+"a")&&endpoint.Received(number+"a");
                        await test.Change(packages[to],p,settings,ct);
                        bool second=await RouteRequest(settings.Port,direct,number+"b")&&endpoint.Received(number+"b");
                        bool allowed=await RouteRequest(settings.Port,pass,number+"d")&&pass.Seen.TryDequeue(out var seen)&&seen==number+"d";
                        string rejectSignal="";
                        bool rejected=!await RouteRequest(settings.Port,deny,number+"r","",x=>rejectSignal=x)&&deny.Seen.IsEmpty&&
                            !rejectSignal.Contains("Canceled")&&!rejectSignal.Contains("Timeout");
                        int after=test.Catalog.Usable;
                        bool pinned=test.Catalog.Nodes["OneVPN"].Now=="VLESS REALITY Vision";
                        var process=test.ProcessId;
                        var digest=test.ConfigDigest;
                        try
                        {
                            await test.Change(packages[from],p with{RuleSnapshot=null},settings,ct);
                            throw new Exception("missing cache was accepted");
                        }
                        catch(UserError){Expect(test.ProcessId==process&&test.Package==packages[to],"missing snapshot preserved owner");}
                        bool retained=await RouteRequest(settings.Port,direct,number+"c")&&endpoint.Received(number+"c");
                        await test.Change(packages[from],p,settings,ct);
                        bool back=await RouteRequest(settings.Port,direct,number+"z")&&endpoint.Received(number+"z")&&
                            test.Catalog.Nodes["OneVPN"].Now=="VLESS REALITY Vision";
                        evidence=new{first,second,allowed,rejected,rejectSignal,retained,back,pinned,after,process,digest};
                        Expect(direct.Seen.IsEmpty,"no accidental direct on switch");
                        if(first&&second&&allowed&&rejected&&pinned&&back&&retained&&source.SubscriptionRequests==0&&test.Package==packages[from]&&
                           test.Catalog.Count==count&&test.Catalog.Nodes["OneVPN"].Now=="VLESS REALITY Vision")
                        {status="已转发";reason="本地规则覆盖，完整 DNS 与拒绝原因仍需独立验证";transferred++;}
                        else{status="失败";reason=$"prior={first},next={second},allow={allowed},reject={rejected}";}
                    }
                    catch(UserError ex){status="失败";reason=ex.Message;}
                    Console.WriteLine(number+" "+status+" "+reason);
                }
                switches.Add(new{count,hash,profile=p.Id,from,to,status,reason,evidence,fetch=source.SubscriptionRequests,
                    head=source.HeadRequests,ruleFetch=mirror.SubscriptionRequests,ruleHead=mirror.HeadRequests});
            }
            Expect(source.SubscriptionRequests==0&&source.HeadRequests==0&&mirror.SubscriptionRequests==0&&mirror.HeadRequests==0,
                "no subscription or rule requests during isolated checks");
            try{await EngineRules.Capture(p,ct);throw new Exception("accepted offline rule mirror");}
            catch(UserError){Expect(EngineRules.Materialize(p).Body.Contains("probe.invalid"),"failed refresh keeps usable local rules");}
            source.Unavailable=false;
            source.Body+="\n# next revision\n";
            var refreshed=await SubscriptionSource.Download(p,false,true,ct);
            Expect(refreshed.Id==p.Id&&refreshed.Body!=p.Body&&EngineRules.Materialize(refreshed).Body==refreshed.Body,
                "normal refresh retains identity and never reuses stale rules");
        }
        Expect(results.Count==76&&runs.Count==8&&switches.Count==24,"all profile matrix positions accounted for");
        Directory.CreateDirectory(output);
        var json=new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
        if(transferred!=switches.Count)pending.Add($"完整订阅仍有 {switches.Count-transferred} 条路径未通过转发。");
        if(unverifiedLeaves>0)pending.Add($"{unverifiedLeaves} 项只完成预检。");
        if(failedLeaves>0)pending.Add($"{failedLeaves} 项未收到预期编号。");
        if(transferred>0)pending.Add("需独立观测 DNS、进程分流、拒绝原因与自动组健康恢复。");
        await File.WriteAllTextAsync(Path.Combine(output,"profiles.json"),JsonSerializer.Serialize(new{
            status=pending.Count==0?"passed":failedLeaves>0?"failed":"incomplete",platform=ProductInfo.Rid,tag="v2.7.1",
            fixture="tests/ProfileMatrix.cs",verifiedLeaves,unverifiedLeaves,failedLeaves,transferred,pending,runs,results,switches},json),ct);
        summary.Add("");summary.Add($"24 条切换路径中，{transferred} 条实测转发。其余不能用公共 HTTP 夹具结果替代。");
        summary.Add($"76 个节点判定中，{verifiedLeaves} 项收到独立接收端编号。");
        summary.AddRange(pending);
        await File.WriteAllLinesAsync(Path.Combine(output,"profiles.md"),summary,ct);
        return pending.Count==0?0:failedLeaves>0?1:2;
    }
}
