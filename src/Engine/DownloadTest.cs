using System.Net.Http.Headers;
using static OneClash.Engine.YamlTools;
using Mapping=YamlDotNet.RepresentationModel.YamlMappingNode;
using Sequence=YamlDotNet.RepresentationModel.YamlSequenceNode;

namespace OneClash.Engine;

internal sealed record Transfer(long Bytes,TimeSpan Elapsed)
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
        var target=new Mapping();
        // Do not touch any running listener or the user's selected routing mode.
        string id="OneClash-"+Guid.NewGuid().ToString("N");
        var group=new Mapping{{"name",S(id)},{"type",S("select")}};
        if(node.Provider is {} provider)
        {
            var definition=source.Map("proxy-providers")?.Map(provider)??throw new UserError("此节点的来源已更改，请刷新代理集合。");
            definition.Children.Remove("health-check");
            target.Set("proxy-providers",new Mapping{{provider,definition}});
            group.Set("use",Strings([provider]));
        }
        else
        {
            var entries=source.Seq("proxies")??throw new UserError("请先加载代理集合。");
            if(!entries.Children.OfType<Mapping>().Any(x=>x.Text("name")==node.Name))
                throw new UserError("节点信息已变更，请刷新后重试。");
            group.Set("proxies",Strings([node.Name]));
        }
        foreach(string key in new[]{"proxies","hosts","global-client-fingerprint"})
            if(source.Get(key) is {} obj)target.Set(key,obj);
        target.Set("proxy-groups",new Sequence(group));
        target.Set("rules",Strings(["MATCH,"+id]));
        return (new Profile{Title="下载测速",Body=target.ToYaml(),Selection=new(){{id,node.Name}}},id);
    }

    public static async Task<Transfer> Run(CorePackage package,Preferences settings,Profile profile,Node node,string address,CancellationToken token)
    {
        var uri=SubscriptionSource.CheckUrl(address,"测速文件地址");
        var plan=await Task.Run(()=>Route(profile,node),token);
        var isolated=settings with {AllowLan=false,Transport=Transport.Local,Mode=Routing.Rule,AutoGeo=false,Port=WindowsIntegration.FreePort(),Level="warning"};
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var ct=timeout.Token;
        string dir=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"OneClash-check-"+Guid.NewGuid().ToString("N")));
        try
        {
            var vault=new Vault(dir);
            await using var runner=await CoreSession.Start(package,vault,new Journal(),plan.Profile,isolated,false,ct);
            if(!runner.Catalog.Nodes.TryGetValue(plan.Group,out var selected)||selected.Now!=node.Name)
                throw new UserError("未能锁定所选节点，已停止测速。");
            using var http=new HttpClient(new SocketsHttpHandler{
                UseProxy=true,Proxy=new WebProxy(new Uri("http://127.0.0.1:"+isolated.Port),false),
                UseCookies=false,AllowAutoRedirect=false,AutomaticDecompression=DecompressionMethods.None,
                ConnectTimeout=TimeSpan.FromSeconds(12),MaxResponseDrainSize=0
            });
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
            var watch=Stopwatch.StartNew();
            while(transferred<Limit)
            {
                var n=await input.ReadAsync(buffer.AsMemory(0,Math.Min(Limit-transferred,buffer.Length)),ct);
                if(n==0)break;
                transferred+=n;
            }
            watch.Stop();
            if(transferred<128*1024)throw new UserError("下载内容不足 128 KB，无法可靠测速。");
            return new(transferred,watch.Elapsed);
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested){throw new UserError("下载测速超时，请检查节点或测试地址。");}
        finally { await Task.Run(()=>Bootstrap.CleanupTemp(dir)); }
    }
}
