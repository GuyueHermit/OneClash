using System.Net.Http.Headers;
using static OneClash.Engine.YamlTools;
using Mapping=YamlDotNet.RepresentationModel.YamlMappingNode;
using Sequence=YamlDotNet.RepresentationModel.YamlSequenceNode;

namespace OneClash.Engine;

internal sealed record ResponseComparison(int? Before,int? During,int Samples,int Attempts);
internal sealed record Transfer(long Bytes,TimeSpan Elapsed,ResponseComparison? Responses=null)
{
    public double BytesPerSecond=>Bytes/Math.Max(.001,Elapsed.TotalSeconds);
}
internal static class DownloadTest
{
    public const string DefaultAddress="https://speed.cloudflare.com/__down?bytes=5242880";
    const int Limit=5*1024*1024;
    static (Profile Profile,string Group) Route(Profile original,Node node)
    {
        if(node.Group||node.BuiltIn)throw new UserError("请选择一个独立节点测速。");
        var source=ShareLinks.Parse(original.Body);
        var providers=source.Map("proxy-providers");
        var entries=source.Seq("proxies");
        // A dialer-proxy can name a group, which can itself use other groups
        // or providers. Keep that graph and its pins inside the isolated core.
        bool chained=entries?.Children.OfType<Mapping>().Any(p=>p.Text("dialer-proxy").Length>0)==true ||
            providers?.Children.Values.OfType<Mapping>().Any(p=>p.Text("proxy").Length>0 ||
                p.Map("override")?.Text("dialer-proxy").Length>0 ||
                p.Seq("payload")?.Children.OfType<Mapping>().Any(n=>n.Text("dialer-proxy").Length>0)==true)==true;
        var groups=chained?source.Seq("proxy-groups")??new Sequence():new Sequence();
        var used=chained?providers??new Mapping():new Mapping();
        var selection=chained?new Dictionary<string,string>(original.Selection):new();
        // Do not touch any running listener or the user's selected routing mode.
        string id="OneClash-"+Guid.NewGuid().ToString("N");
        var group=new Mapping{{"name",S(id)},{"type",S("select")}};
        if(node.Provider is {} provider)
        {
            var definition=providers?.Map(provider)??throw new UserError("此节点的来源已更改，请刷新代理集合。");
            used.Set(provider,definition);
            group.Set("use",Strings([provider]));
        }
        else
        {
            if(entries==null)throw new UserError("请先加载代理集合。");
            if(!entries.Children.OfType<Mapping>().Any(x=>x.Text("name")==node.Name))
                throw new UserError("节点信息已变更，请刷新后重试。");
            group.Set("proxies",Strings([node.Name]));
        }
        var target=new Mapping();
        foreach(string key in new[]{"proxies","hosts","global-client-fingerprint","ipv6","dns","rule-providers","geodata-mode"})
            if(source.Get(key) is {} obj)target.Set(key,obj);
        if(used.Children.Count>0)
        {
            foreach(var definition in used.Children.Values.OfType<Mapping>())definition.Children.Remove("health-check");
            target.Set("proxy-providers",used);
        }
        if(Configuration.CanSkipRoutes(target))Configuration.PruneRoutes(target);
        groups.Add(group);
        target.Set("proxy-groups",groups);
        target.Set("rules",Strings(["MATCH,"+id]));
        selection[id]=node.Provider==null&&used.Children.Count>0?Node.SourceKey("",node.Name):node.RouteKey;
        return (new Profile{Title="下载测速",Body=target.ToYaml(),Selection=selection},id);
    }

    // Time HTTP response headers over a separate connection on the same tested
    // node. A failing probe must never discard a valid throughput result.
    static async Task<int?> Response(HttpClient http,Uri url,CancellationToken ct)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,url);
            request.Headers.ConnectionClose=true;
            request.Headers.CacheControl=new CacheControlHeaderValue{NoStore=true,NoCache=true};
            request.Headers.UserAgent.ParseAdd("OneClash/"+ProductInfo.Version);
            var watch=Stopwatch.StartNew();
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode?Math.Max(1,(int)watch.ElapsedMilliseconds):null;
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){return null;}
        catch(HttpRequestException){return null;}
    }
    static async Task<ResponseComparison> During(HttpClient http,Uri url,int baseline,Task finished,CancellationToken ct)
    {
        int attempts=0;
        var readings=new List<int>();
        for(int index=0;index<3;index++)
        {
            // No samples for transfers which finish before the first interval.
            await Task.WhenAny(finished,Task.Delay(index==0?100:250,ct)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if(finished.IsCompleted)break;
            attempts++;
            if(await Response(http,url,ct).ConfigureAwait(false) is int ms)readings.Add(ms);
        }
        readings.Sort();
        int? median=readings.Count switch{0=>null,2=>(readings[0]+readings[1]+1)/2,_=>readings[readings.Count/2]};
        return new(baseline,median,readings.Count,attempts);
    }
    public static async Task<Transfer> Run(CorePackage package,Preferences settings,Profile profile,Node node,string address,CancellationToken token,bool compare=false)
    {
        var uri=SubscriptionSource.CheckUrl(address,"测速文件地址");
        var plan=await Task.Run(()=>Route(profile,node),token);
        var isolated=settings with {AllowLan=false,Transport=Transport.Local,Mode=Routing.Rule,AutoGeo=false,Port=WindowsIntegration.FreePort(),Level="warning"};
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var ct=timeout.Token;
        string dir=Bootstrap.CheckDirectory();
        try
        {
            var vault=new Vault(dir);
            await using var runner=await CoreSession.Start(package,vault,new Journal(),plan.Profile,isolated,false,ct);
            if(!runner.Catalog.Nodes.TryGetValue(plan.Group,out var selected)||selected.Now!=node.RouteKey)
                throw new UserError("未能锁定所选节点，已停止测速。");
            using var http=new HttpClient(new SocketsHttpHandler{
                UseProxy=true,Proxy=new WebProxy(new Uri("http://127.0.0.1:"+isolated.Port),false),
                UseCookies=false,AllowAutoRedirect=false,AutomaticDecompression=DecompressionMethods.None,
                ConnectTimeout=TimeSpan.FromSeconds(12),MaxResponseDrainSize=0
            });
            var check=compare?SubscriptionSource.CheckUrl(settings.TestUrl,"测速地址"):null;
            int? baseline=null;
            if(check!=null)
            {
                // Warm up the node's outer connection so the first handshake
                // does not bias the pre-download reading.
                if(await Response(http,check,ct) is int first)
                    baseline=await Response(http,check,ct)??first;
            }
            using var get=new HttpRequestMessage(HttpMethod.Get,uri);
            get.Headers.CacheControl=new CacheControlHeaderValue{NoStore=true,NoCache=true};
            get.Headers.UserAgent.ParseAdd("OneClash/"+ProductInfo.Version);
            using var response=await http.SendAsync(get,HttpCompletionOption.ResponseHeadersRead,ct);
            if(!response.IsSuccessStatusCode)throw new UserError($"测速服务器返回 HTTP {(int)response.StatusCode}，请更换测速地址。");
            if(response.Content.Headers.ContentType?.MediaType?.Contains("html",StringComparison.OrdinalIgnoreCase)==true)
                throw new UserError("测速地址返回网页，请改用文件直链。");
            await using var input=await response.Content.ReadAsStreamAsync(ct);
            var buffer=new byte[65536];
            int transferred=0;
            var finished=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<ResponseComparison>? sample=null;
            var watch=Stopwatch.StartNew();
            ResponseComparison? comparison=compare?new(baseline,null,0,0):null;
            try
            {
                while(transferred<Limit)
                {
                    var n=await input.ReadAsync(buffer.AsMemory(0,Math.Min(Limit-transferred,buffer.Length)),ct).ConfigureAwait(false);
                    if(n==0)break;
                    transferred+=n;
                    if(sample==null&&baseline.HasValue&&check!=null)
                        sample=During(http,check,baseline.Value,finished.Task,ct);
                }
            }
            finally
            {
                watch.Stop();
                finished.TrySetResult();
                if(sample!=null)comparison=await sample.ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            if(transferred<128*1024)throw new UserError("下载内容不足 128 KB，无法可靠测速。");
            return new(transferred,watch.Elapsed,comparison);
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested){throw new UserError("下载测速超时，请检查节点或测试地址。");}
        finally { await Task.Run(()=>Bootstrap.CleanupTemp(dir)); }
    }
}
