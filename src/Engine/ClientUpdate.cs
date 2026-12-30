using System.Security.Cryptography;

namespace OneClash.Engine;

internal sealed record UpdateFile(string Name,long Size,string Sha256);
internal sealed record ClientRelease(string Version,string Notes,UpdateFile Asset,byte[] Envelope)
{
    public bool Newer=>new Version(Version)>new Version(ProductInfo.Version);
    public string Url=>$"{ClientUpdate.Repository}/releases/download/v{Version}/{Asset.Name}";
}

// A release may be hosted on a CDN, but the file name, digest and build must
// belong to the signed manifest. No credentials or arbitrary URLs in the feed.
internal static partial class ClientUpdate
{
    internal const string Repository="https://github.com/GuyueHermit/OneClash";
    internal const string Manifest="OneClash-update.json";
    internal const string Variant=ProductInfo.Rid+"-setup";
    internal const string Label="安装版";
    internal const int Limit=65536;
    static readonly HttpClient Http=new(new SocketsHttpHandler{ConnectCallback=ControlConnection.Open,UseCookies=false,MaxAutomaticRedirections=5,
        ConnectTimeout=TimeSpan.FromSeconds(18),PooledConnectionLifetime=TimeSpan.FromMinutes(3)})
    {Timeout=TimeSpan.FromSeconds(40),DefaultRequestHeaders={ {"User-Agent","OneClash/"+ProductInfo.Version} }};
    internal static string PublicKey()
    {
        using var stream=typeof(ClientUpdate).Assembly.GetManifestResourceStream("OneClash.UpdateKey")!;
        using var reader=new StreamReader(stream);
        return reader.ReadToEnd().Trim();
    }
    internal static ClientRelease Parse(byte[] envelope,string? publicKey=null,string variant=Variant)
    {
        try
        {
            if(envelope.Length>Limit)throw new InvalidDataException();
            if(Encoding.UTF8.GetString(envelope.AsSpan(0,Math.Min(envelope.Length,256))).TrimStart('\uFEFF',' ','\r','\n','\t').StartsWith('<'))
                throw new UserError("更新服务器返回了网页，请检查网络或代理后重试。");
            using var header=JsonDocument.Parse(envelope);
            var payload=header.RootElement.GetProperty("payload").GetBytesFromBase64();
            var signature=header.RootElement.GetProperty("signature").GetBytesFromBase64();
            using var rsa=RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey??PublicKey()),out _);
            if(!rsa.VerifyData(payload,signature,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))
                throw new UserError("更新清单签名无效，已停止更新。");
            using var doc=JsonDocument.Parse(payload);
            var data=doc.RootElement;
            var version=data.GetProperty("version").GetString()!;
            if(!Version.TryParse(version,out var build)||build.Build<0||build.Revision>=0||build.ToString()!=version)
                throw new InvalidDataException();
            var notes=data.GetProperty("notes").GetString()!;
            if(notes.Length>4096)throw new InvalidDataException();
            string extension=variant is "win-x64-compat" or "win-arm64-compat"?"zip":"exe";
            var name=$"OneClash-{version}-{variant}.{extension}";
            var files=data.GetProperty("files").EnumerateArray();
            var file=files.SingleOrDefault(f=>f.GetProperty("name").GetString()==name);
            // A cached, older manifest may predate installers. It can report
            // "already current", but can never be used to install a portable build.
            if(file.ValueKind==JsonValueKind.Undefined&&variant==Variant&&build<new Version(ProductInfo.Version))
            {
                name=$"OneClash-{version}-{ProductInfo.Rid}-standalone.exe";
                file=files.SingleOrDefault(f=>f.GetProperty("name").GetString()==name);
            }
            if(file.ValueKind==JsonValueKind.Undefined)throw new UserError("发布页尚未提供对应架构的安装包，请稍后重试。");
            var asset=new UpdateFile(name,file.GetProperty("size").GetInt64(),file.GetProperty("sha256").GetString()!);
            if(asset.Size is <1 or >314572800||!Regex.IsMatch(asset.Sha256,@"\A[0-9a-fA-F]{64}\z"))throw new InvalidDataException();
            return new(version,notes,asset,envelope);
        }
        catch(Exception ex) when(ex.GetBaseException() is FileNotFoundException or FileLoadException or DllNotFoundException or BadImageFormatException)
        {throw new UserError("更新组件缺失或损坏，请重新运行 OneClash 安装包修复。",ex);}
        catch(Exception ex) when(ex is not UserError){throw new UserError("更新清单格式不正确或下载不完整，请稍后重试。",ex);}
    }
    static async Task<HttpResponseMessage> Open(string url,CancellationToken token,long offset=0)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        if(offset>0)request.Headers.Range=new System.Net.Http.Headers.RangeHeaderValue(offset,null);
        var response=await Http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        if(response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout or HttpStatusCode.ServiceUnavailable
            && response.Headers.RetryAfter==null)
        {
            response.Dispose();throw new HttpRequestException("发布页暂时不可用。");
        }
        if(!response.IsSuccessStatusCode||response.RequestMessage?.RequestUri?.Scheme!=Uri.UriSchemeHttps)
        {
            response.Dispose();
            throw new UserError("无法访问 OneClash 的 GitHub 发布页，请检查网络后重试。");
        }
        return response;
    }
    internal static async Task<ClientRelease> Latest(CancellationToken ct)
    {
        // Verify outside the retry loop. Malformed responses, a wrong publisher
        // or a refused connection policy must never trigger another attempt.
        var bytes=await FetchManifest(t=>Open($"{Repository}/releases/latest/download/{Manifest}",t),ct).ConfigureAwait(false);
        return Parse(bytes);
    }
    static bool RetryManifest(Exception e)=>e is IOException or OperationCanceledException ||
        e is HttpRequestException {HttpRequestError:HttpRequestError.Unknown or HttpRequestError.ConnectionError
            or HttpRequestError.NameResolutionError or HttpRequestError.ResponseEnded or HttpRequestError.HttpProtocolError};
    internal static async Task<byte[]> FetchManifest(Func<CancellationToken,Task<HttpResponseMessage>> open,CancellationToken ct)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            for(int attempt=0;;attempt++)
            {
                timeout.Token.ThrowIfCancellationRequested();
                using var window=CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                window.CancelAfter(TimeSpan.FromSeconds(16));
                try
                {
                    using var response=await open(window.Token).ConfigureAwait(false);
                    if(response.StatusCode!=HttpStatusCode.OK||response.Content.Headers.ContentRange!=null)
                        throw new UserError("更新清单不完整，请重试。");
                    var expected=response.Content.Headers.ContentLength;
                    if(expected>Limit)throw new UserError("更新清单大小异常。");
                    var buffer=new byte[Limit+1];
                    using var body=await response.Content.ReadAsStreamAsync(window.Token).ConfigureAwait(false);
                    var size=await body.ReadAtLeastAsync(buffer,buffer.Length,false,window.Token).ConfigureAwait(false);
                    window.Token.ThrowIfCancellationRequested();
                    if(size>Limit||size>expected)throw new UserError("更新清单大小异常。");
                    if(size==0||size<expected)throw new EndOfStreamException();
                    return buffer[..size];
                }
                catch(Exception e) when(RetryManifest(e))
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    if(attempt>=2)throw new UserError("下载更新清单中断，请检查网络或代理后重试。",e);
                }
                await Task.Delay(400<<attempt,timeout.Token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException e) when(!ct.IsCancellationRequested&&timeout.IsCancellationRequested)
        {throw new UserError("检查更新超时，请检查网络后重试。",e);}
    }
    internal static async Task Verify(Stream stream,UpdateFile file,CancellationToken ct)
    {
        if(stream.Length!=file.Size||!Convert.ToHexString(await SHA256.HashDataAsync(stream,ct).ConfigureAwait(false))
            .Equals(file.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new UserError("更新包大小或 SHA-256 校验不符，已停止更新。");
    }
    internal const string Prefix=@"Local\OneClash.Update.";
    internal static async Task Prepare(string file,ClientRelease release,bool resume,CancellationToken ct,Func<bool>? current=null)
    {
        var verified=Parse(release.Envelope);
        if(!verified.Newer||verified.Version!=release.Version||Path.GetFileName(file)!=verified.Asset.Name)
            throw new UserError("更新包版本不匹配。");
        var slot=new FileInfo(file).Directory;
        if(slot?.Parent?.Parent is not {} root||!Guid.TryParseExact(slot.Name,"N",out _)||
            slot.Parent.Name!=verified.Version||root.Name!="updates"||!PlainDirectory(root)||
            !PlainDirectory(slot.Parent)||!PlainDirectory(slot)||!PlainFile(new FileInfo(file)))
            throw new FileNotFoundException("更新包位置已更改。");
        await using var input=File.OpenRead(file);
        await Verify(input,verified.Asset,ct).ConfigureAwait(false);
        var nonce=Guid.NewGuid().ToString("N");
        using var ready=new EventWaitHandle(false,EventResetMode.ManualReset,Prefix+nonce);
        using var approval=new EventWaitHandle(false,EventResetMode.ManualReset,Prefix+nonce+".apply");
        var start=new ProcessStartInfo(file){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(file)!,
            ArgumentList={"--apply-update",Environment.ProcessId.ToString(),nonce,resume?"resume":"show"}};
        ct.ThrowIfCancellationRequested();
        if(current?.Invoke()==false)throw new OperationCanceledException();
        using var process=Process.Start(start)??throw new UserError("无法启动更新程序。");
        var watch=Stopwatch.StartNew();
        while(!ready.WaitOne(0))
        {
            if(process.HasExited||watch.Elapsed.TotalSeconds>150)
                throw new UserError("安装包未能完成自检，当前版本仍在运行。可以退出 OneClash 后手动运行安装包。");
            await Task.Delay(120,ct).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        if(current?.Invoke()==false)throw new OperationCanceledException();
        approval.Set();
    }
}
