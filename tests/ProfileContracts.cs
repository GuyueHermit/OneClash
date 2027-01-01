using System.IO;
using System.Text;
using System.Text.Json;
using OneClash.Engine;
using static OneClash.Engine.YamlTools;

namespace OneClash.Tests;

internal static partial class Program
{
    // Generated with the unmodified upstream convert-ruleset command. Each input
    // is independent of the local decoder. Keep the binary transport intact.
    internal static readonly Dictionary<string,string> RuleMirrors=new()
    {
        ["onevpn-geosite-cn"]="KLUv/QQA7QEAtAJNUlMBAAIBEQABAAGrVVVVUqoYdHNldC5lbGRhaWNzb25saS4udCtjYXhlBgAzM9JJuHKjJgEWcsmcFu/WXic=",
        ["onevpn-geoip-cn"]="KLUv/QQAjQEA8oEGDuAJgFUVwLmYPNMI+v8+/4sZQOF522pEhYwIAGCAzwEg2EwChto0zYkqmDE4OGbujDw=",
        ["onevpn-proxy-web"]="KLUv/QQAfQIAxANNUlMBAAMBAAAADNAAAlaqqqVVVVVUdQAjZHRpc2xlYXR2Lm5zaXMuZWVuYmxpb2JzcnV1cG9iZC4uKysHADqHAHmgL1hV8wHLu7hOC7Bfc3c=",
        ["onevpn-ads"]="KLUv/QQAdQIAtANNUlMBAAMBAAAABcMAAuqqqqpVVVVUGgAiZHRpc2xlYXR2Lm5kaWUuaWVzbmxkZWJhZHUuLm8rK2QuKwcAOocAeaAvWFXzAcu7uE4LflX4zg=="
    };

    static async Task<int> ProfileContracts(Vault vault)
    {
        using var source=new LocalServer();
        var limits=new Preferences{Transport=Transport.Local};
        var good=Convert.FromBase64String(RuleMirrors["onevpn-geosite-cn"]);
        var ip=Convert.FromBase64String(RuleMirrors["onevpn-geoip-cn"]);
        Profile Fixture(string behavior="domain",string proxy="DIRECT")=>Single($$"""
            proxies:
              - {name: A, type: http, server: 127.0.0.1, port: 12080}
            proxy-groups:
              - {name: Main, type: select, proxies: [A]}
            rule-providers:
              list:
                type: http
                format: mrs
                behavior: {{behavior}}
                url: '{{source.Url}}/subscription'
                interval: 86400
                path: ./ruleset/source.mrs
                proxy: {{proxy}}
            rules: ['RULE-SET,list,DIRECT','MATCH,Main']
            """);
        int failed=0;
        async Task Run(string name,Func<Task> test)
        {
            try{await test();Console.WriteLine("PASS "+name);}
            catch(Exception ex){Console.Error.WriteLine($"FAIL {name} · {ex.GetType().Name} · {(ex is UserError?Journal.Clean(ex.Message):"unexpected failure")}");failed++;}
        }
        await Run("rule directory readiness",async ()=>
        {
            bool Ready(object rules)=>EngineWorker.RulesLoaded(JsonSerializer.SerializeToElement(rules),["Domain"]);
            Expect(!Ready(new{})&&!Ready(new{Domain=new{name="Domain",ruleCount=0}})&&
                Ready(new{Domain=new{name="Domain",ruleCount=1,future=true}}),"unloaded, ready and optional fields");
            foreach(var broken in new object[]{new{Domain=new{name="Domain"}},new{Domain=new{name="Other",ruleCount=1}},
                new{Domain=new{name="Domain",ruleCount=-1}},new{Domain=new{name="Domain",ruleCount="1"}}})
                await Reject(()=>Task.FromResult(Ready(broken)),"missing, negative or malformed rule identity rejected");
        });
        foreach(var kind in new[]{"domain","ipcidr"})
            await Run("S05 binary capture "+kind,async ()=>
            {
                source.Binary=kind=="domain"?good:ip;
                var before=source.Requests;
                var p=Fixture(kind);
                var cached=p with{RuleSnapshot=await EngineRules.Capture(p,Ct)};
                vault.Save(new ClientState().Put(cached));
                var after=vault.Load().Profiles.Single();
                Expect(before+1==source.Requests&&after.Body==p.Body,"one binary response, encrypted source preserved");
                var materialized=EngineRules.Materialize(after);
                Expect(materialized.BinaryRules?["list"].Bytes.SequenceEqual(source.Binary!)==true,
                    "no lossy decoding or transport conversion");
                var map=after.RuleSnapshot!.Files!;
                var file=map["list"];
                var different=file.Bytes.ToArray();different[^1]^=1;
                foreach(var invalid in new[]{file with{Bytes=different},file with{Version=2},file with{Behavior="classical"},
                    file with{Digest=new string('0',64)}})
                {
                    var modified=after with{RuleSnapshot=after.RuleSnapshot with{Files=new(){{"list",invalid}}}};
                    await Reject(()=>Task.FromResult(EngineRules.Materialize(modified)),"do not trust damaged or incompatible local resources");
                }
                var fork=p with{Id=Guid.NewGuid().ToString("N"),RuleSnapshot=after.RuleSnapshot};
                Expect(EngineRules.Materialize(fork).Body==p.Body,"same names must not share resources across subscriptions");
                await using var verified=await EngineWorker.Prepare(new(vault),MihomoLock.Factory,after,limits,Ct);
                await verified.Start(Ct);
                var plan=verified.Plan;
                var rules=(await verified.Get("providers/rules",Ct)).Get("providers").Get("list");
                Expect(rules.Num("ruleCount")>0,"official parser loaded native binary");
                var resource=plan.Resources!.Single();
                Expect(resource.Value.SequenceEqual(file.Bytes)&&resource.Key=="set-"+file.Digest+".mrs"&&
                    plan.Text.Contains(resource.Key)&&!plan.Text.Contains(source.Url)&&!plan.Text.Contains("ruleset/source"),
                    "controlled file name and unchanged MRS bytes for native readers");
                Expect(EngineRules.Materialize(after with{Url=source.Url}).Body==p.Body,"different identity never borrows old rules");
                Expect(EngineRules.Materialize(after with{Body=p.Body+"\n# changed"}).Body.EndsWith("# changed"),"different revision invalidates rules");
                source.Unavailable=true;
                try
                {
                    await Reject(async()=>await EngineRules.Capture(after,Ct),"offline refresh does not replace rules");
                    Expect(EngineRules.Materialize(after).Body==materialized.Body,"old rules survive failed refresh");
                }
                finally{source.Unavailable=false;}
            });
        foreach(var payload in new[]{good[..^1],good[..12],good.Concat(new byte[]{42}).ToArray(),ip,Encoding.UTF8.GetBytes("payload: [unrelated]")})
        {
            source.Binary=payload;
            await Reject(async()=>await EngineRules.Capture(Fixture(),Ct),"reject truncated, invalid or mismatched binary");
        }
        source.Binary=good;
        var original=Fixture();
        var cts=new CancellationTokenSource();cts.Cancel();
        try{await EngineRules.Capture(original,cts.Token);throw new Exception("cancellation ignored");}
        catch(OperationCanceledException){Expect(true,"cancelled capture");}
        finally{cts.Dispose();}
        await Reject(()=>Task.FromResult(MrsReader.Validate(good,"domain",Ct,24 )),"expanded bytes bound");
        await Reject(()=>Task.FromResult(MrsReader.Validate(new byte[SubscriptionSource.Limit+1],"domain",Ct,MrsReader.MaxBytes )),
            "compressed bytes bound");
        var redirected=original with{Body=original.Body.Replace("/subscription","/subscription/redirect-page")};
        var hits=source.Requests;
        await Reject(()=>EngineRules.Capture(redirected,Ct),"mirror redirect is not followed");
        Expect(source.Requests==hits+1,"no second request through redirect");
        var requests=source.Requests;
        await Reject(async()=>await EngineRules.Capture(Fixture(proxy:"Main"),Ct),"never download proxy-bound rules directly");
        foreach(string option in new[]{"header: {X-Required: example}","header: {X-Required: []}",
            "header: {Authorization: [one], authorization: [two]}","header: {Host: [other]}",
            "header: {If-None-Match: [other]}","header: {Connection: [close]}","header: {Proxy-Authorization: [invalid]}",
            "header: {Range: [partial]}","header: {X-Unsafe: [\"one\\r\\ntwo\"]}","size-limit: -1"})
        {
            var invalid=original with{Body=original.Body.Replace("proxy: DIRECT",option)};
            await Reject(()=>EngineRules.Capture(invalid,Ct),"unsafe option blocked before download");
        }
        Expect(requests==source.Requests,"unrepresentable source made no network request");
        await Run("S05 credentials and source identity",()=>ProviderCredentials(vault));
        await Run("S05 explicit download proxy",()=>DownloadPath(vault));
        await Run("S05 scheduled coalescing",()=>ProviderTimers(vault));
        Console.WriteLine($"Contracts failed={failed}");
        return failed==0?0:1;
    }
}
