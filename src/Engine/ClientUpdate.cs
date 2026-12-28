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
internal static class ClientUpdate
{
    internal const string Repository="https://github.com/GuyueHermit/OneClash";
    internal const string Manifest="OneClash-update.json";
#if ONECLASH_COMPAT
    internal const string Variant=ProductInfo.Rid+"-compat";
    internal const string Label="兼容版";
#elif ONECLASH_STANDALONE
    internal const string Variant=ProductInfo.Rid+"-standalone";
    internal const string Label="独立版";
#else
    internal const string Variant=ProductInfo.Rid;
    internal const string Label="轻量版";
#endif
    const int Limit=65536;
    static readonly HttpClient Http=new(new SocketsHttpHandler{UseCookies=false,MaxAutomaticRedirections=5,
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
            var file=data.GetProperty("files").EnumerateArray().Single(f=>f.GetProperty("name").GetString()==name);
            var asset=new UpdateFile(name,file.GetProperty("size").GetInt64(),file.GetProperty("sha256").GetString()!);
            if(asset.Size is <1 or >314572800||!Regex.IsMatch(asset.Sha256,@"\A[0-9a-fA-F]{64}\z"))throw new InvalidDataException();
            return new(version,notes,asset,envelope);
        }
        catch(Exception ex) when(ex is not UserError){throw new UserError("无法验证 OneClash 更新信息，请稍后重试。",ex);}
    }
    static async Task<HttpResponseMessage> Open(string url,CancellationToken token)
    {
        var response=await Http.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        if(!response.IsSuccessStatusCode||response.RequestMessage?.RequestUri?.Scheme!=Uri.UriSchemeHttps)
        {
            response.Dispose();
            throw new UserError("无法访问 OneClash 的 GitHub 发布页，请检查网络后重试。");
        }
        return response;
    }
    internal static async Task<ClientRelease> Latest(CancellationToken ct)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        using var response=await Open($"{Repository}/releases/latest/download/{Manifest}",timeout.Token).ConfigureAwait(false);
        if(response.Content.Headers.ContentLength>Limit)throw new UserError("更新清单大小异常。");
        var buffer=new byte[Limit+1];
        using var body=await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var size=await body.ReadAtLeastAsync(buffer,buffer.Length,false,timeout.Token).ConfigureAwait(false);
        return Parse(buffer[..size]);
    }
    internal static async Task Verify(Stream stream,UpdateFile file,CancellationToken ct)
    {
        if(stream.Length!=file.Size||!Convert.ToHexString(await SHA256.HashDataAsync(stream,ct).ConfigureAwait(false))
            .Equals(file.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new UserError("更新包大小或 SHA-256 校验不符，已停止更新。");
    }
    internal static async Task Save(Stream input,string file,UpdateFile expected,IProgress<double>? progress,CancellationToken ct)
    {
        var temp=file+"."+Guid.NewGuid().ToString("N")+".part";
        try
        {
            await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,true))
            {
                byte[] bytes=new byte[131072];
                int count,percent=0;
                while((count=await input.ReadAsync(bytes,ct).ConfigureAwait(false))>0)
                {
                    if(output.Length+count>expected.Size)throw new UserError("更新包超出预期大小。");
                    await output.WriteAsync(bytes.AsMemory(0,count),ct).ConfigureAwait(false);
                    int p=(int)(output.Length*100/expected.Size);
                    if(p>percent){percent=p;progress?.Report(p);}
                }
                output.Position=0;
                await Verify(output,expected,ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp,file,true);
        }
        finally {if(File.Exists(temp))File.Delete(temp);}
    }
    internal static async Task<string> Download(ClientRelease release,Vault vault,IProgress<double> progress,CancellationToken ct)
    {
        release=Parse(release.Envelope);
        if(!release.Newer)throw new UserError("已安装相同或更高版本。");
        string dir=Path.Combine(vault.Root,"updates",release.Version,Guid.NewGuid().ToString("N"));
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        using var response=await Open(release.Url,timeout.Token).ConfigureAwait(false);
        if(response.Content.Headers.ContentLength is long length&&length!=release.Asset.Size)throw new UserError("更新包大小不符。");
        Directory.CreateDirectory(dir);
        var path=Path.Combine(dir,release.Asset.Name);
        using var stream=await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        await Save(stream,path,release.Asset,progress,timeout.Token).ConfigureAwait(false);
        await File.WriteAllBytesAsync(Path.Combine(dir,Manifest),release.Envelope,timeout.Token).ConfigureAwait(false);
        return path;
    }
    const string Prefix=@"Local\OneClash.Update.";
    internal static async Task Prepare(string file,ClientRelease release,bool resume,CancellationToken ct)
    {
        var verified=Parse(release.Envelope);
        if(!verified.Newer||Path.GetFileName(file)!=verified.Asset.Name)throw new UserError("更新包版本不匹配。");
        await using var input=File.OpenRead(file);
        await Verify(input,verified.Asset,ct).ConfigureAwait(false);
        var nonce=Guid.NewGuid().ToString("N");
        using var ready=new EventWaitHandle(false,EventResetMode.ManualReset,Prefix+nonce);
        using var approval=new EventWaitHandle(false,EventResetMode.ManualReset,Prefix+nonce+".apply");
        string executable=file;
        if(FolderBundle.Enabled)
        {
            var readyDir=Path.Combine(Path.GetDirectoryName(file)!,"ready-"+nonce);
            await Task.Run(()=>FolderBundle.Unpack(input,readyDir),ct).ConfigureAwait(false);
            executable=Path.Combine(readyDir,FolderBundle.MainName);
        }
        var start=new ProcessStartInfo(executable){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(executable)!,
            ArgumentList={"--apply-update",Environment.ProcessId.ToString(),nonce,resume?"resume":"show"}};
        ct.ThrowIfCancellationRequested();
        using var process=Process.Start(start)??throw new UserError("无法启动更新程序。");
        var watch=Stopwatch.StartNew();
        while(!ready.WaitOne(0))
        {
            if(process.HasExited||watch.Elapsed.TotalSeconds>65)
                throw new UserError("无法完成新版自检或写入当前目录。可在下载目录中手动打开已校验的新版。");
            await Task.Delay(120,ct).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        approval.Set();
    }
    internal static void Replace(string stage,string target,Action<string> launch) =>
        ReplaceAll([(stage,target)],()=>launch(target));

    // All files are staged on the destination volume. If a file is locked or
    // the new host cannot start, restore earlier files in reverse order.
    internal static void ReplaceAll(IEnumerable<(string Stage,string Target)> files,Action launch)
    {
        var backups=new Stack<(string Path,string Target)>();
        try
        {
            foreach(var (stage,target) in files)
            {
                if(File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
                string previous=target+"."+Guid.NewGuid().ToString("N")+".previous";
                File.Replace(stage,target,previous);
                backups.Push((previous,target));
            }
            launch();
        }
        catch
        {
            foreach(var (path,dest) in backups)
            {
                try {File.Replace(path,dest,null);}
                catch(IOException){}catch(UnauthorizedAccessException){} // Keep the recovery file.
            }
            throw;
        }
        foreach(var (path,_) in backups)
            try{File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}
    }

    static async Task VerifyWindow(string file)
    {
        using var process=Process.Start(new ProcessStartInfo(file)
            {UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(file)!,ArgumentList={"--check-startup"}})
            ??throw new IOException();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(22));
        try{await process.WaitForExitAsync(timeout.Token);}
        catch(OperationCanceledException){if(!process.HasExited)process.Kill();throw;}
        if(process.ExitCode!=0)throw new InvalidDataException();
    }

    // Run inside the verified new executable. Derive the destination from a
    // live OneClash desktop process, never a path supplied on the command line.
    internal static async Task<int> Apply(int pid,string nonce,string mode)
    {
        var pending=new List<(string Stage,string Target,string Sha)>();
        bool committed=false;
        try
        {
            if(!Guid.TryParseExact(nonce,"N",out _)||mode is not ("resume" or "show")||pid==Environment.ProcessId)return 23;
            using var ready=EventWaitHandle.OpenExisting(Prefix+nonce);
            using var approval=EventWaitHandle.OpenExisting(Prefix+nonce+".apply");
            using var parent=Process.GetProcessById(pid);
            var target=parent.MainModule!.FileName;
            var old=FileVersionInfo.GetVersionInfo(target);
            var file=Environment.ProcessPath!;
            if(old.ProductName!="OneClash"||old.CompanyName!="OneClash"||old.OriginalFilename!="OneClash.dll"||
                !Version.TryParse(old.FileVersion,out var v)||v>=new Version(ProductInfo.Version)||
                !Path.GetExtension(target).Equals(".exe",StringComparison.OrdinalIgnoreCase)||
                Path.GetFileName(target).Equals("OneClash.Tunnel.exe",StringComparison.OrdinalIgnoreCase)||
                File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint))return 23;
            var source=Path.GetDirectoryName(file)!;
            var folder=Path.GetDirectoryName(target)!;
            if(FolderBundle.Enabled&&(Path.GetFileName(source)!="ready-"+nonce||Path.GetFileName(file)!=FolderBundle.MainName||
                old.FileDescription!=FolderBundle.Description))return 23;
            string packageDir=FolderBundle.Enabled?Path.GetDirectoryName(source)!:source;
            string manifest=Path.Combine(packageDir,Manifest);
            if(new FileInfo(manifest).Length>Limit)return 23;
            var release=Parse(await File.ReadAllBytesAsync(manifest));
            if(release.Version!=ProductInfo.Version)return 23;
            if(!FolderBundle.Enabled&&Path.GetFileName(file)!=release.Asset.Name)return 23;
            var package=Path.Combine(packageDir,release.Asset.Name);
            await using var signed=File.OpenRead(package);
            await Verify(signed,release.Asset,CancellationToken.None);
            IReadOnlyDictionary<string,string> expected=FolderBundle.Enabled?FolderBundle.Digests(signed):
                new Dictionary<string,string>{{FolderBundle.MainName,release.Asset.Sha256.ToUpperInvariant()}};
            if(FolderBundle.Enabled)FolderBundle.CheckRuntime(source);

            foreach(var (name,sha) in expected)
            {
                bool main=name==FolderBundle.MainName;
                string from=main?file:Path.Combine(source,name);
                string destination=main?target:Path.Combine(folder,name);
                if(FolderBundle.Hash(from)!=sha)return 23;
                if(!main&&FolderBundle.Hash(destination)==sha)continue;
                string staged=destination+"."+nonce+".new";
                File.Copy(from,staged,false);
                pending.Add((staged,destination,sha));
                if(FolderBundle.Hash(staged)!=sha)return 23;
            }
            await Bootstrap.VerifyDistribution();
            await VerifyWindow(file);
            ready.Set();
            if(!approval.WaitOne(5000)||!parent.WaitForExit(45000))return 24;
            committed=true;
            if(FileVersionInfo.GetVersionInfo(target).FileVersion!=old.FileVersion)throw new IOException();
            foreach(var row in pending)if(FolderBundle.Hash(row.Stage)!=row.Sha)throw new InvalidDataException();
            ReplaceAll(pending.Select(p=>(p.Stage,p.Target)),()=>
            {
                using var launched=Process.Start(new ProcessStartInfo(target)
                    {UseShellExecute=false,WorkingDirectory=folder,ArgumentList={"--updated",mode}})
                    ??throw new IOException();
                if(launched.WaitForExit(1500)&&launched.ExitCode!=0)throw new IOException();
            });
            return 0;
        }
        catch
        {
            if(committed)MessageBox.Show("无法替换程序，请从下载目录打开已校验的新版。订阅和设置已保留。","OneClash",MessageBoxButton.OK,MessageBoxImage.Warning);
            return 25;
        }
        finally{foreach(var row in pending)try{File.Delete(row.Stage);}catch{}}
    }
}
