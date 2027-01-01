namespace OneClash.Engine;

internal sealed partial class EngineStore
{
    // The handler owns TLS, OS proxy policy and dual-stack dialing. Never let
    // it follow a redirect or decompress unbounded response bytes for us.
    static HttpClient Web()
    {
        var client=new HttpClient(new SocketsHttpHandler{ConnectCallback=ControlConnection.Open,UseCookies=false,
            ConnectTimeout=TimeSpan.FromSeconds(20),AllowAutoRedirect=false,AutomaticDecompression=DecompressionMethods.None})
            {Timeout=TimeSpan.FromSeconds(45),MaxResponseContentBufferSize=4_000_000};
        client.DefaultRequestHeaders.UserAgent.ParseAdd("OneClash/"+ProductInfo.Version);
        return client;
    }

    static async Task<HttpResponseMessage> Open(HttpClient client,Uri original,bool archive,CancellationToken ct)
    {
        var uri=original;
        for(int i=0;;i++)
        {
            ct.ThrowIfCancellationRequested();
            if(!uri.IsAbsoluteUri||uri.Scheme!="https"||!uri.IsDefaultPort||uri.UserInfo.Length!=0||uri.Fragment.Length!=0||
                (i!=0&&uri.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com")))
                throw new UserError("内核下载源不受信任。");
            var response=await client.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,ct);
            try
            {
                var status=response.StatusCode;
                if(status==HttpStatusCode.OK)
                {
                    if(response.Content.Headers.ContentRange!=null||response.Content.Headers.ContentEncoding.Any(e=>
                        !e.Equals("identity",StringComparison.OrdinalIgnoreCase)))throw new UserError("内核下载内容格式异常。");
                    return response;
                }
                if(archive&&status is HttpStatusCode.Moved or HttpStatusCode.Redirect or HttpStatusCode.SeeOther
                    or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                {
                    if(i>=3||response.Headers.Location is not {IsAbsoluteUri:true} next)
                        throw new UserError("内核下载重定向无效。");
                    uri=next;
                }
                else if(status is HttpStatusCode.TooManyRequests||status==HttpStatusCode.Forbidden&&
                    (response.Headers.RetryAfter!=null||response.Headers.TryGetValues("X-RateLimit-Remaining",out var remaining)&&remaining.Contains("0")))
                    throw new UserError("GitHub 暂时限制了检查次数，请稍后重试。已安装的版本可离线使用。");
                else if(status is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                    throw new UserError("指定的官方版本或附件已不可用，保留原有版本。");
                else if(status is HttpStatusCode.RequestTimeout or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout or
                    HttpStatusCode.ServiceUnavailable&&response.Headers.RetryAfter==null)
                    throw new HttpRequestException("上游暂时不可用。");
                else throw new UserError($"检查官方内核失败，服务器返回 HTTP {(int)status}。");
            }
            catch{response.Dispose();throw;}
            response.Dispose();
        }
    }
    static bool Temporary(Exception error)=>error switch
    {
        OperationCanceledException or EndOfStreamException or HttpIOException=>true,
        HttpRequestException request=>request.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError
            or HttpRequestError.ResponseEnded or HttpRequestError.Unknown&&
                request.InnerException is not System.Security.Authentication.AuthenticationException,
        _=>false
    };
    // One deadline includes the streamed body and retries. Only the private
    // output stream is rewound. No range append across redirects or attempts.
    static async Task Receive(HttpClient client,Uri uri,Stream output,long limit,bool archive,
        IProgress<double>? progress,CancellationToken ct)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(archive?TimeSpan.FromMinutes(6):TimeSpan.FromSeconds(60));
        var deadline=budget.Token;
        try
        {
            for(int attempt=0;;attempt++)
            {
                deadline.ThrowIfCancellationRequested();
                try
                {
                    using var response=await Open(client,uri,archive,deadline);
                    var expected=response.Content.Headers.ContentLength;
                    Digest(expected is null||expected>0&&(archive?expected==limit:expected<=limit));
                    await using var input=await response.Content.ReadAsStreamAsync(deadline);
                    if(attempt>0){output.Position=0;output.SetLength(0);progress?.Report(0);}
                    byte[] buffer=new byte[archive?131072:16384];
                    using var idle=CancellationTokenSource.CreateLinkedTokenSource(deadline);
                    while(true)
                    {
                        idle.CancelAfter(TimeSpan.FromSeconds(35));
                        int n=await input.ReadAsync(buffer,idle.Token);
                        idle.CancelAfter(Timeout.InfiniteTimeSpan);
                        if(n==0)break;
                        Digest(output.Length+n<=limit);
                        await output.WriteAsync(buffer.AsMemory(0,n),deadline);
                        progress?.Report((double)output.Length/limit);
                    }
                    deadline.ThrowIfCancellationRequested();
                    if(output.Length==0||output.Length<(expected??(archive?limit:0)))throw new EndOfStreamException();
                    Digest(archive?output.Length==limit:expected==null||output.Length==expected);
                    return;
                }
                catch(Exception error)when(Temporary(error))
                {
                    deadline.ThrowIfCancellationRequested();
                    if(attempt>=2)throw new UserError("未能完整接收官方内核或发布信息，请检查网络后重试。",error);
                }
                await Task.Delay(300<<attempt,deadline);
            }
        }
        catch(OperationCanceledException error)when(!ct.IsCancellationRequested)
        {throw new UserError("接收官方内核或发布信息超时，请稍后重试。",error);}
    }

    static async Task<JsonDocument> ReadMetadata(HttpClient client,string path,CancellationToken ct)
    {
        using var buffer=new MemoryStream();
        await Receive(client,new Uri(EngineRelease.Api+path),buffer,4_000_000,false,null,ct);
        try{return JsonDocument.Parse(buffer.GetBuffer().AsMemory(0,(int)buffer.Length),new(){AllowDuplicateProperties=false,MaxDepth=32});}
        catch(JsonException error){throw new UserError("官方发布信息格式异常，已保留原有版本。",error);}
    }

    internal static Task ReadArchive(HttpClient client,EngineRelease release,Stream output,IProgress<double>? progress,CancellationToken ct)
    {
        release.Check();
        return Receive(client,new Uri(release.Link(release.Asset)),output,release.Size,true,progress,ct);
    }

    internal static void CheckCapacity(long free,long required)
    {
        if(required<1||free<required||free-required<8L*1024*1024)throw new UserError("磁盘空间不足，请腾出空间再重试。已安装版本保持不变。");
    }
    void ReserveSpace(long required)=>CheckCapacity(new DriveInfo(Path.GetPathRoot(Root)!).AvailableFreeSpace,required);
}
