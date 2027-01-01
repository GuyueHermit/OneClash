using System.Security.Cryptography;
using static OneClash.Engine.YamlTools;
using static OneClash.Engine.EnginePlan;
using Map=YamlDotNet.RepresentationModel.YamlMappingNode;
using Seq=YamlDotNet.RepresentationModel.YamlSequenceNode;
using Scalar=YamlDotNet.RepresentationModel.YamlScalarNode;

namespace OneClash.Engine;

// Only a low-side, explicit capture can contact a provider. The privileged
// process validates the same options and consumes the sealed bytes offline.
internal sealed class ProviderRequest
{
    readonly Uri address;
    readonly string via;
    readonly SortedDictionary<string,string[]> headers=new(StringComparer.OrdinalIgnoreCase);
    internal int Limit {get;}
    internal string Key {get;}

    internal ProviderRequest(Map source)
    {
        address=SubscriptionSource.CheckUrl(source.Text("url"),"集合地址");
        via=source.Text("proxy");
        if(source.Get("proxy") is not (null or Scalar)||via.Length>512||via.Any(char.IsControl)||
           via.Length>0&&string.IsNullOrWhiteSpace(via))
            throw Unsupported("集合的下载代理");
        if(via=="DIRECT")via="";
        Limit=SubscriptionSource.Limit;
        if(source.Get("size-limit")!=null)
        {
            if(!long.TryParse(source.Text("size-limit"),NumberStyles.None,CultureInfo.InvariantCulture,out var max))
                throw Unsupported("集合的大小限制");
            if(max>0)Limit=(int)Math.Min(Limit,max);
        }
        if(source.Get("header")!=null)
        {
            var map=source.Map("header")??throw Unsupported("集合请求头应为名称到列表的映射");
            int budget=16384;
            using var validation=new HttpRequestMessage();
            foreach(var pair in map.Children)
            {
                var key=pair.Key.Str();
                if(headers.Count>=32||key.Length is <1 or >128||!Regex.IsMatch(key,@"\A[A-Za-z0-9!#$%&'*+.^_|~-]+\z")||
                   key.ToLowerInvariant() is "host" or "connection" or "keep-alive" or "transfer-encoding" or "trailer" or
                       "upgrade" or "te" or "expect" or "range" or "accept-encoding" or "http2-settings"||
                   key.StartsWith("proxy-",StringComparison.OrdinalIgnoreCase)||
                   key.StartsWith("if-",StringComparison.OrdinalIgnoreCase)||
                   key.StartsWith("content-",StringComparison.OrdinalIgnoreCase)||
                   pair.Value is not Seq values||values.Children.Count is <1 or >16||values.Children.Any(v=>v is not Scalar))
                    throw Unsupported("不安全或格式错误的集合请求头");
                var items=values.Children.Select(s=>s.Str()).ToArray();
                if(items.Any(v=>v.Length==0||v.Length>4096||v.Any(c=>c<' '||c>'~')||(budget-=key.Length+v.Length+4)<0)||
                   !headers.TryAdd(key,items)||!validation.Headers.TryAddWithoutValidation(key,items))
                    throw Unsupported("重复、过长或无效的集合请求头");
            }
        }
        // No control characters in URL, route, names or values. Preserve the
        // order of repeated fields, but ignore field-name case and map order.
        var material=new StringBuilder(source.Text("url")).Append('\n').Append(via);
        foreach(var (key,items) in headers)
            foreach(var value in items)material.Append('\n').Append(key.ToLowerInvariant()).Append(':').Append(value);
        Key=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(material.ToString())));
    }

#if !ONECLASH_TUNNEL
    static HttpClient Direct(bool plain)=>new(new SocketsHttpHandler{
        ConnectCallback=ControlConnection.Open,UseCookies=false,UseProxy=false,AllowAutoRedirect=false,
        MaxResponseDrainSize=0,ConnectTimeout=TimeSpan.FromSeconds(12),
        AutomaticDecompression=plain?DecompressionMethods.None:DecompressionMethods.All});
    static readonly HttpClient binary=Direct(true),text=Direct(false);

    internal async Task<byte[]> Capture(Profile p,SourceFetch? context,int remaining,bool rules,CancellationToken ct,HttpClient? transport=null)
    {
        int cap=Math.Min(Limit,remaining);
        if(cap<=0)throw Unsupported("集合快照超过大小限制");
        using var timer=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(TimeSpan.FromSeconds(40));
        if(via.Length>0&&(context==null||transport!=null))throw Unsupported("缺少可核验的集合下载代理");
        await using var worker=via.Length==0?null:await context!.Start(p,via,timer.Token);
        using var bound=worker==null?null:EngineProbe.Client(worker);
        var client=bound??transport??(rules?binary:text);
        var uri=address;
        for(int redirects=0;;redirects++)
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,uri);
            foreach(var (key,items) in headers)
                if(!request.Headers.TryAddWithoutValidation(key,items))throw Unsupported("集合请求头");
            if(!headers.ContainsKey("User-Agent"))
                request.Headers.TryAddWithoutValidation("User-Agent","clash.meta/"+(context?.Version??ProductInfo.CoreVersion));
            if(!rules&&!headers.ContainsKey("Accept"))
                request.Headers.Accept.ParseAdd("application/yaml, text/yaml, text/plain, application/octet-stream, */*;q=0.5");
            using var reply=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timer.Token);
            // Preserve ordinary subscription mirror redirects only for a plain
            // GET. Never replay a credential or silently change a download path.
            if(!rules&&worker==null&&transport==null&&headers.Count==0&&redirects<5&&
                (int)reply.StatusCode is 301 or 302 or 303 or 307 or 308&&reply.Headers.Location is {} location&&
                Uri.TryCreate(uri,location,out var next)&&(uri.Scheme=="http"||next.Scheme=="https"))
            {
                uri=SubscriptionSource.CheckUrl(next.AbsoluteUri,"集合跳转地址");
                continue;
            }
            if(reply.StatusCode!=HttpStatusCode.OK||reply.Content.Headers.ContentLength>cap||
               reply.Content.Headers.ContentRange!=null||reply.Content.Headers.ContentEncoding.Any(c=>!c.Equals("identity",StringComparison.OrdinalIgnoreCase)))
                throw new UserError($"集合镜像返回 HTTP {(int)reply.StatusCode}，无法确认内容完整。已保留旧快照。");
            await using var stream=await reply.Content.ReadAsStreamAsync(timer.Token);
            using var output=new MemoryStream();
            var buffer=new byte[65536];
            while(true)
            {
                int n=await stream.ReadAsync(buffer.AsMemory(0,Math.Min(buffer.Length,cap-(int)output.Length+1)),timer.Token);
                if(n==0)break;
                if(output.Length+n>cap)throw Unsupported("集合快照超过大小限制");
                output.Write(buffer,0,n);
            }
            if(output.Length==0||reply.Content.Headers.ContentLength is {} length&&length!=output.Length)
                throw Unsupported("集合快照为空或不完整");
            return output.ToArray();
        }
    }
#endif
}

#if !ONECLASH_TUNNEL
internal sealed class SourceFetch(EngineStore store,EnginePackage package,Preferences settings)
{
    internal string Version=>package.Release.Tag;

    // The very first provider cannot bootstrap itself. Keep DNS dependencies,
    // static outbounds and independent groups. Never invent a substitute for
    // an absent provider, a rules-based resolver or a stale pin.
    static Profile Bootstrap(Profile p)
    {
        if(!ExternalInputs.Missing(p))return p;
        var map=ShareLinks.Parse(p.Body);
        if(!Configuration.CanSkipRoutes(map))throw Unsupported("集合下载代理依赖尚未就绪的路由规则");
        Configuration.PruneRoutes(map);
        map.Set("rules",Strings(["MATCH,REJECT"]));
        var pins=new Dictionary<string,string>(p.Selection,StringComparer.Ordinal);
        if(map.Map("proxy-providers") is {} feeds)
        {
            if(p.ProxySnapshot?.Feeds.Count>0)ProviderSnapshot.Freeze(p,feeds);
            else
            {
                var missing=feeds.Children.Where(pair=>pair.Value is Map m&&m.Text("type")=="http").Select(pair=>pair.Key.Str()).ToHashSet();
                foreach(string name in missing)feeds.Children.Remove(name);
                if(missing.Count>0&&map.Seq("proxy-groups") is {} groups)
                {
                    var omitted=new HashSet<string>(StringComparer.Ordinal);
                    var pending=new Queue<string>();
                    var parents=new Dictionary<string,List<string>>(StringComparer.Ordinal);
                    var all=groups.Children.OfType<Map>().ToArray();
                    foreach(var g in all)
                    {
                        string group=g.Text("name");
                        if(g.Get("include-all")!=null||g.Get("include-all-providers")!=null||
                           g.Seq("use")?.Children.Any(item=>missing.Contains(item.Str()))==true)
                            pending.Enqueue(group);
                        foreach(var member in g.Seq("proxies")?.Children??[])
                        {
                            string child=member.Str();
                            if(!parents.TryGetValue(child,out var list))parents.Add(child,list=[]);
                            list.Add(group);
                        }
                    }
                    while(pending.TryDequeue(out var name))
                    {
                        if(!omitted.Add(name))continue;
                        pins.Remove(name);
                        if(parents.TryGetValue(name,out var list))
                            foreach(var parent in list)pending.Enqueue(parent);
                    }
                    if(omitted.Count>0)
                        map.Set("proxy-groups",new Seq(all.Where(g=>!omitted.Contains(g.Text("name")))));
                    // Never let a named DNS path fall through after pruning a group.
                    if(omitted.Count!=0&&map.Map("dns") is {} dns&&dns.ToYaml().Contains('#'))
                        throw Unsupported("集合下载需要已核验的 DNS 出口");
                }
            }
        }
        var bootstrap=p with{Body=map.ToYaml(),Selection=pins,Overrides=[]};
        if(ExternalInputs.Missing(bootstrap))
            throw Unsupported("集合下载代理依赖尚未就绪的集合");
        return bootstrap;
    }

    internal async Task<EngineWorker> Start(Profile original,string via,CancellationToken ct)
    {
        if(store.Trusted)throw Unsupported("受保护服务不能下载集合");
        var p=Bootstrap(original);
        var local=settings with{Transport=Transport.Local,Mode=Routing.Rule,AllowLan=false,AutoGeo=false};
        var worker=await EngineWorker.Prepare(store,package,p,local,ct,via);
        try
        {
            var plan=worker.Plan;
            var cat=plan.Catalog;
            var next=via;
            var visited=new HashSet<string>(StringComparer.Ordinal);
            while(true)
            {
                if(!visited.Add(next)||!cat.Nodes.TryGetValue(next,out var n)||n.BuiltIn||cat.DirectAlias(next)||
                   n.Restriction!=null||n.Type.ToLowerInvariant() is "reject" or "reject-drop")
                    throw Unsupported("集合下载代理不可用");
                if(!n.Group)break;
                if(plan.FixedRoutes?.GetValueOrDefault(next) is not {} fixedName||
                   (p.Selection.TryGetValue(next,out var pin)?cat.RestoreKey(pin,n)!=fixedName:n.Members.Length!=1))
                    throw Unsupported("请先为集合下载代理明确选择可用节点");
                next=fixedName;
            }
            await worker.Start(ct);
            return worker;
        }
        catch{await worker.DisposeAsync();throw;}
    }
}

internal sealed partial class Client
{
    SourceFetch Fetch(Profile p,Preferences? settings=null)
    {
        var prefs=settings??Prefs;
        if(Active?.Id==p.Id&&Runtime is TunSession {VerifiedPackage:null})
            throw new UserError("无法确认正在使用的服务内核，请先断开再更新集合。");
        var package=settings!=null
            ?(prefs.Transport==Transport.Tun?Engines.Tunnel:Engines.For(p)).Artifact
            :EngineFor(p);
        return new(new EngineStore(Vault),package,prefs);
    }
}
#endif
