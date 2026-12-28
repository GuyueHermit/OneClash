namespace OneClash.Engine;

internal static partial class ClientUpdate
{
    // Only append when the server confirms the exact tail of this signed
    // artifact. A server ignoring Range restarts from zero, never concatenates.
    static void CheckRange(HttpResponseMessage response,long offset,long size,FileStream output)
    {
        var headers=response.Content.Headers;
        var range=headers.ContentRange;
        if(response.StatusCode==HttpStatusCode.OK && range==null)
        {
            if(offset>0){output.SetLength(0);output.Position=0;}
        }
        else if(response.StatusCode!=HttpStatusCode.PartialContent || offset==0 ||
            range?.Unit!="bytes" || range.From!=offset || range.To!=size-1 || range.Length!=size)
            throw new UserError("更新服务器返回的续传范围不符，已停止下载。");
        if(headers.ContentLength is long length && length!=size-output.Length)
            throw new UserError("更新包大小不符，已停止下载。");
    }

    internal static async Task Transfer(Func<long,CancellationToken,Task<HttpResponseMessage>> open,
        string file,UpdateFile expected,IProgress<double>? progress,CancellationToken ct)
    {
        var temp=file+"."+Guid.NewGuid().ToString("N")+".part";
        try
        {
            await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,true))
            {
                byte[] bytes=new byte[131072];
                int percent=-1;
                void Report()
                {
                    int p=(int)Math.Min(99,output.Length*100/expected.Size);
                    if(p!=percent){percent=p;progress?.Report(p);}
                }
                for(int attempt=0;;attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    using var idle=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    try
                    {
                        long offset=output.Length;
                        using var response=await open(offset,idle.Token).ConfigureAwait(false);
                        CheckRange(response,offset,expected.Size,output);
                        Report();
                        using var input=await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
                        while(true)
                        {
                            int count;
                            idle.CancelAfter(TimeSpan.FromSeconds(35));
                            try { count=await input.ReadAsync(bytes,idle.Token).ConfigureAwait(false); }
                            catch(IOException e){throw new HttpRequestException("下载中断。",e);}
                            if(count==0)break;
                            if(output.Length+count>expected.Size)throw new UserError("更新包超出预期大小。");
                            await output.WriteAsync(bytes.AsMemory(0,count),ct).ConfigureAwait(false);
                            Report();
                        }
                        if(output.Length!=expected.Size)throw new HttpRequestException("下载未完成。");
                        break;
                    }
                    catch(Exception e) when(e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
                    {
                        if(attempt>=3||output.Length>=expected.Size)throw new UserError("更新下载中断，请检查网络后重试。",e);
                        await Task.Delay(500<<attempt,ct).ConfigureAwait(false);
                    }
                }
                output.Position=0;
                await Verify(output,expected,ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp,file,true);
            progress?.Report(100);
        }
        finally {if(File.Exists(temp))File.Delete(temp);}
    }

    internal static async Task<string> Download(ClientRelease release,Vault vault,IProgress<double> progress,CancellationToken ct)
    {
        release=Parse(release.Envelope);
        if(!release.Newer)throw new UserError("已安装相同或更高版本。");
        string root=Path.Combine(vault.Root,"updates",release.Version);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(45));
        if(await FindVerified(root,release,timeout.Token).ConfigureAwait(false) is {} cached)
        {
            progress.Report(100);return cached;
        }
        string dir=Path.Combine(root,Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path=Path.Combine(dir,release.Asset.Name);
        var manifest=Path.Combine(dir,Manifest);
        try
        {
            await Transfer((offset,t)=>Open(release.Url,t,offset),path,release.Asset,progress,timeout.Token).ConfigureAwait(false);
            await File.WriteAllBytesAsync(manifest,release.Envelope,timeout.Token).ConfigureAwait(false);
            return path;
        }
        catch
        {
            try { File.Delete(manifest);File.Delete(path);Directory.Delete(dir); }catch(IOException){}catch(UnauthorizedAccessException){}
            throw;
        }
    }

    internal static async Task<string?> FindVerified(string root,ClientRelease release,CancellationToken ct)
    {
        if(!Directory.Exists(root)||File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))return null;
        foreach(var folder in new DirectoryInfo(root).EnumerateDirectories())
        {
            if(!Guid.TryParseExact(folder.Name,"N",out _)||folder.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
            var manifest=new FileInfo(Path.Combine(folder.FullName,Manifest));
            var installer=new FileInfo(Path.Combine(folder.FullName,release.Asset.Name));
            try
            {
                if(!installer.Exists||!manifest.Exists||installer.Attributes.HasFlag(FileAttributes.ReparsePoint)||
                    manifest.Attributes.HasFlag(FileAttributes.ReparsePoint)||manifest.Length!=release.Envelope.Length||
                    !(await File.ReadAllBytesAsync(manifest.FullName,ct).ConfigureAwait(false)).SequenceEqual(release.Envelope))continue;
                await using var input=installer.OpenRead();
                await Verify(input,release.Asset,ct).ConfigureAwait(false);
                return installer.FullName;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or UserError) { }
        }
        return null;
    }
}
