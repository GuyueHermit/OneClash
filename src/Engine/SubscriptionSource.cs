using System.Net.Http.Headers;

namespace OneClash.Engine;

internal static class SubscriptionSource
{
    public const int Limit=8*1024*1024;
    private static readonly HttpClient Direct = NewClient(false);
    private static readonly HttpClient SystemClient = NewClient(true);
    private static HttpClient NewClient(bool useProxy) => new(new SocketsHttpHandler{
        ConnectCallback=ControlConnection.Open, UseProxy=useProxy, AllowAutoRedirect=true, MaxAutomaticRedirections=5, UseCookies=false,
        AutomaticDecompression=DecompressionMethods.All, ConnectTimeout=TimeSpan.FromSeconds(12),
        PooledConnectionLifetime=TimeSpan.FromMinutes(2)
    }) { Timeout=TimeSpan.FromSeconds(40),MaxResponseContentBufferSize=Limit };

    public static Uri CheckUrl(string input, string label="订阅地址")
    {
        if(input.Length>8192 || input.Any(char.IsControl) || !Uri.TryCreate(input,UriKind.Absolute,out var uri) ||
           uri.Scheme is not ("https" or "http") || string.IsNullOrEmpty(uri.Host) || uri.UserInfo.Length>0)
            throw new UserError(label+"格式错误，请使用不含账号密码的 HTTP(S) 链接。");
        return uri;
    }

    // A new URL may return identical YAML, or no quota/validators at all.
    // Never seed its download (including the rollback slot) with another feed.
    internal static Task<Profile> DownloadEdited(Profile source,string url,string agent,bool useProxy,CancellationToken token)
    {
        if(source.Url!=url)source=source with {Body="",Previous=""};
        return Download(source with {Url=url,UserAgent=agent,Quota=new(),ETag="",LastModified=null},useProxy,true,token);
    }

    public static async Task<Profile> Download(Profile source, bool useProxy,bool force,CancellationToken token,HttpClient? direct=null)
    {
        var uri=CheckUrl(source.Url);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(40));
        using var req=new HttpRequestMessage(HttpMethod.Get,uri);
        var ua=string.IsNullOrWhiteSpace(source.UserAgent) ? $"clash.meta/{ProductInfo.CoreVersion}" : source.UserAgent;
        if(ua.Length>180 || ua.Any(c=>c<' '||c>'~')) throw new UserError("User-Agent 必须使用可见英文字符。");
        req.Headers.TryAddWithoutValidation("User-Agent",ua);
        req.Headers.Accept.ParseAdd("application/yaml, text/yaml, text/plain, application/octet-stream, */*;q=0.5");
        if(!force && source.Body.Length>0)
        {
            if(EntityTagHeaderValue.TryParse(source.ETag,out var tag)) req.Headers.IfNoneMatch.Add(tag);
            req.Headers.IfModifiedSince=source.LastModified;
        }
        using var rsp=await (useProxy ? SystemClient : direct??Direct).SendAsync(req,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        string? Header(string key)=>rsp.Headers.TryGetValues(key,out var list)?list.FirstOrDefault():null;
        var now=DateTimeOffset.Now;
        var quota=ParseQuota(Header("subscription-userinfo"),now) ?? source.Quota;
        if(rsp.StatusCode==HttpStatusCode.NotModified && (req.Headers.IfNoneMatch.Count>0||req.Headers.IfModifiedSince.HasValue))
            return source with { Updated=now, LastAttempt=now, Quota=quota, Error="", ConsecutiveFailures=0 };
        if(rsp.StatusCode==HttpStatusCode.PartialContent)throw new UserError("订阅内容不完整，请稍后重试。");
        if(!rsp.IsSuccessStatusCode)
            throw new UserError($"订阅服务器返回 HTTP {(int)rsp.StatusCode}。"+(rsp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                ? "请确认订阅链接有效，必要时调整 User-Agent。" : "请稍后重试。"));
        // Generic subscription handlers sometimes inherit PHP's default text/html
        // even for YAML and Base64. Bound and inspect the actual response, then
        // let the usual parser and Mihomo validation decide whether to commit it.
        if(rsp.Content.Headers.ContentLength>Limit) throw new UserError("订阅文件超过 8 MiB。");
        await using var stream=await rsp.Content.ReadAsStreamAsync(timeout.Token);
        var content=await ReadBounded(stream,timeout.Token,rsp.RequestMessage?.RequestUri!=uri);
        var title=source.Title.Trim();
        if(title.Length==0)
        {
            var name=Header("profile-title");
            if(name?.StartsWith("base64:",StringComparison.OrdinalIgnoreCase)==true)
            {
                try { name=Encoding.UTF8.GetString(Convert.FromBase64String(name[7..])); } catch { name=null; }
            }
            name ??= rsp.Content.Headers.ContentDisposition?.FileNameStar ?? rsp.Content.Headers.ContentDisposition?.FileName;
            if(!string.IsNullOrWhiteSpace(name)) name=Regex.Replace(name.Trim('"',' '),@"(?i)\.ya?ml$","");
            title=string.IsNullOrWhiteSpace(name)||name.Length>96||name.Contains("://")||name.Any(char.IsControl)?uri.IdnHost:name;
        }
        return source with { Title=title, Body=content, Previous=content==source.Body ? source.Previous : source.Body,
            Updated=now,LastAttempt=now,ETag=rsp.Headers.ETag?.ToString()??"",LastModified=rsp.Content.Headers.LastModified,
            Quota=quota, Error="", ConsecutiveFailures=0 };
    }

    internal static Quota? ParseQuota(string? input,DateTimeOffset? received=null)
    {
        if(string.IsNullOrWhiteSpace(input)) return null;
        var fields=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        foreach(var pair in input.Split(';',StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var kv=pair.Split('=',2,StringSplitOptions.TrimEntries);
            if(kv.Length==2 && long.TryParse(kv[1],NumberStyles.Integer,CultureInfo.InvariantCulture,out var num) && num>=0)
                fields[kv[0]]=num;
        }
        var parts=QuotaPart.None;
        if(fields.ContainsKey("upload"))parts|=QuotaPart.Upload;
        if(fields.ContainsKey("download"))parts|=QuotaPart.Download;
        if(fields.ContainsKey("total"))parts|=QuotaPart.Total;
        if(fields.TryGetValue("expire",out var expires)&&expires<=253402300799)parts|=QuotaPart.Expiry;
        else expires=0;
        if(parts==QuotaPart.None)return null;
        return new(fields.GetValueOrDefault("upload"),fields.GetValueOrDefault("download"),fields.GetValueOrDefault("total"),expires)
            {Parts=parts,Reported=received??DateTimeOffset.Now};
    }

    public static async Task<string> ReadLocal(string file,CancellationToken token=default)
    {
        await using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,65536,true);
        return await ReadBounded(stream,token);
    }
    internal static string PageError(string body,bool redirected)
    {
        // Never echo markup, query strings or login/verification URLs in errors.
        var head=body[..Math.Min(body.Length,16384)].ToLowerInvariant();
        if(head.Contains("cf-chl-")||head.Contains("challenge-platform")||head.Contains("captcha")||
           head.Contains("just a moment")||head.Contains("人机验证")||head.Contains("安全验证"))
            return "订阅服务器返回了安全验证页。请在服务商网站完成验证，或获取可用于客户端的订阅地址。";
        if(head.Contains("password")||head.Contains("sign in")||head.Contains("登录")||head.Contains("login"))
            return "订阅请求返回了登录页。请在服务商网站确认订阅有效，并重新复制通用或 Clash 订阅链接。";
        return (redirected?"订阅链接跳转到了网页。":"订阅服务器返回了网页。")+"请确认订阅有效，或尝试复制 Clash / Mihomo 格式的链接。";
    }
    internal static async Task<string> ReadBounded(Stream stream,CancellationToken token,bool redirected=false)
    {
        using var result=new MemoryStream();
        var buffer=new byte[65536];
        int n;
        while((n=await stream.ReadAsync(buffer,token))>0)
        {
            if(result.Length+n>Limit) throw new UserError("配置超过 8 MiB，请精简后再试。");
            result.Write(buffer,0,n);
        }
        try
        {
            using var reader=new StreamReader(new MemoryStream(result.GetBuffer(),0,(int)result.Length,false),new UTF8Encoding(false,true),true);
            var body=(await reader.ReadToEndAsync(token)).Trim('\uFEFF',' ','\r','\t','\n');
            if(body.StartsWith('<'))throw new UserError(PageError(body,redirected));
            if(body.Length==0 || body.Contains('\0')) throw new UserError("收到的内容为空或格式错误，请确认提供的是有效订阅。");
            return body;
        }
        catch(DecoderFallbackException){ throw new UserError("配置文件编码无效，请将其另存为 UTF-8 后导入。"); }
    }
}
