using System.Security.Cryptography;
using System.IO.Compression;

namespace OneClash.Engine;

internal sealed record ReleaseInfo(string Version,long Size,Uri Url,string Sha256,CoreChannel? Channel=null);
internal sealed partial class CorePackage(Vault vault)
{
    public static string License(string name)
    {
        if(name=="Runtime")return ".NET 10\r\n\r\n"+License("RuntimeLicense")+"\r\nWindows Desktop\r\n\r\n"+License("DesktopLicense")+"\r\n"+License("RuntimeNotices");
        if(name=="Fonts")return "KN Maiyuan\r\n"+License("RoundLicense")+"\r\n\r\nFredoka\r\n"+License("LabelLicense");
        if(name is not ("RoundLicense" or "LabelLicense" or "MihomoLicense" or "GVisorLicense" or "GeoNotices" or "YamlLicense" or "RuntimeLicense" or "DesktopLicense" or "RuntimeNotices"))
            throw new UserError("无效的许可文件。");
        using var file=typeof(CorePackage).Assembly.GetManifestResourceStream("OneClash."+name);
        if(file==null)throw new UserError("无法读取许可文件。");
        using var text=new StreamReader(file);
        return text.ReadToEnd();
    }
    public static bool IsVersion(string v)=>Regex.IsMatch(v,@"\Av[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z");
    private string PathFor(string version)=>IsVersion(version)
        ? Path.Combine(vault.Root,"versions",version,"mihomo.exe") : throw new UserError("内核版本信息无效。");
    public string Version {get; private set;} = ProductInfo.CoreVersion;
    public string PathToExe {get; private set;} = Path.Combine(vault.Root,"versions",ProductInfo.CoreFolder,"mihomo.exe");
    string _digest = ProductInfo.CoreSha256;

    internal CoreChannel? Channel {get;private set;}
    internal bool Factory {get;private set;}=true;
    internal bool SupportsRoute4=>Factory||Channel!=null;
    internal string Label=>Channel?.Label??(Factory?ProductInfo.CoreBuild:Version+" · 上游原版");
    string PathFor(CoreChannel release)=>Path.Combine(vault.Root,"versions",$"route4-r{release.Revision}-{ProductInfo.Rid}-{release.Digest[..16]}","mihomo.exe");

    public void Choose(InstalledCore? upgrade)
    {
        var channel=upgrade?.Ticket is {} ticket?CoreChannel.Read(ticket):null;
        if(channel!=null&&channel.Installed!=upgrade)throw new UserError("内核版本与签名记录不一致。");
        if(upgrade!=null&&(upgrade.Digest is not {Length:64}||!upgrade.Digest.All(char.IsAsciiHexDigit)))
            throw new UserError("内核摘要无效。");
        PathToExe=upgrade==null?Path.Combine(vault.Root,"versions",ProductInfo.CoreFolder,"mihomo.exe"):
            channel==null?PathFor(upgrade.Version):PathFor(channel);
        Version=upgrade?.Version ?? ProductInfo.CoreVersion;
        _digest=upgrade?.Digest ?? ProductInfo.CoreSha256;
        Factory=upgrade==null;
        Channel=channel;
    }
    void SafePath(string path)
    {
        foreach(string item in new[]{vault.Root,Path.Combine(vault.Root,"versions"),Path.GetDirectoryName(path)!,path})
        {
            try
            {
                if((File.GetAttributes(item)&FileAttributes.ReparsePoint)!=0)
                    throw new UserError("内核目录或文件包含链接，已拒绝操作。");
            }
            catch(FileNotFoundException){}
            catch(DirectoryNotFoundException){}
        }
    }
    internal async Task<FileStream> OpenVerified(CancellationToken ct,bool repair=true)
    {
        var path=PathToExe;
        SafePath(path);
        if(Factory&&!File.Exists(path))await Verify(ct);
        if(!File.Exists(path))throw new UserError("找不到选用的内核，请重新下载或切回随附版。");
        var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,131072,true);
        try
        {
            if(Channel!=null&&file.Length!=Channel.Length||
                !Convert.ToHexString(await SHA256.HashDataAsync(file,ct)).Equals(_digest,StringComparison.OrdinalIgnoreCase))
            {
                file.Dispose();
                if(!Factory||!repair)throw new UserError("内核文件已改变，已阻止启动。请在设置中切回随附版。");
                await Verify(ct);
                return await OpenVerified(ct,false);
            }
            file.Position=0;
            return file;
        }
        catch{file.Dispose();throw;}
    }
    public async Task Verify(CancellationToken token=default)
    {
        var path=PathToExe;
        SafePath(path);
        if(File.Exists(path) && (await HashFile(path,token)).Equals(_digest,StringComparison.OrdinalIgnoreCase))return;
        if(!Factory)
            throw new UserError("Mihomo 文件校验失败，已阻止启动。请在设置中切回随附内核。");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string part=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using var packed=typeof(CorePackage).Assembly.GetManifestResourceStream("OneClash.PackedCore")
                ?? throw new UserError("无法读取内置内核，请重新下载 OneClash。");
            await using(var input=new BrotliStream(packed,CompressionMode.Decompress))
            await using(var output=new FileStream(part,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true))
                await input.CopyToAsync(output,131072,token).ConfigureAwait(false);
            if(!ProductInfo.CoreSha256.Equals(await HashFile(part,token).ConfigureAwait(false),StringComparison.OrdinalIgnoreCase))
                throw new UserError("随附的 Mihomo 完整性校验未通过。");
            if(File.Exists(path)&&(await HashFile(path,token)).Equals(ProductInfo.CoreSha256,StringComparison.OrdinalIgnoreCase))return;
            File.Move(part,path,true);
        }
        finally { if(File.Exists(part))File.Delete(part); }
    }
    static async Task<string> HashFile(string file,CancellationToken token)
    {
        await using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream,token));
    }

    static HttpClient GitHub()
    {
        var http=new HttpClient(new SocketsHttpHandler{ConnectCallback=ControlConnection.Open,UseCookies=false,AllowAutoRedirect=false,ConnectTimeout=TimeSpan.FromSeconds(15),AutomaticDecompression=DecompressionMethods.All})
            { Timeout=TimeSpan.FromMinutes(5),MaxResponseContentBufferSize=3*1024*1024 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("OneClash/"+ProductInfo.Version);
        return http;
    }
    internal static async Task<CoreChannel> Compatible(CancellationToken token)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(40));
        using var http=GitHub();
        var bytes=await CoreChannel.Small(http,new Uri(CoreChannel.Feed),CoreChannel.Limit,timeout.Token);
        return CoreChannel.Read(new UTF8Encoding(false,true).GetString(bytes));
    }
    public static async Task<ReleaseInfo> Latest(CancellationToken token,string? requested=null)
    {
        using var http=GitHub();
        if(requested!=null&&!IsVersion(requested))throw new UserError("请填写 Mihomo 稳定版本号，例如 v1.19.36。");
        var uri=requested==null?ProductInfo.ReleaseApi:"https://api.github.com/repos/MetaCubeX/mihomo/releases/tags/"+requested;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(40));
        using var doc=JsonDocument.Parse(await CoreChannel.Small(http,new Uri(uri),3145728,timeout.Token));
        var root=doc.RootElement;
        var v=root.GetProperty("tag_name").GetString()??"";
        if(!IsVersion(v)||requested!=null&&requested!=v||root.GetProperty("prerelease").GetBoolean()||root.GetProperty("draft").GetBoolean())
            throw new UserError("未获取到正式版内核。");
        string name=$"mihomo-windows-{ProductInfo.CoreAsset}-{v}.zip";
        foreach(var asset in root.GetProperty("assets").EnumerateArray())
        {
            if(asset.GetProperty("name").GetString()!=name||asset.GetProperty("state").GetString()!="uploaded") continue;
            var digest=asset.GetProperty("digest").GetString()??"";
            var url=asset.GetProperty("browser_download_url").GetString();
            long size=asset.GetProperty("size").GetInt64();
            if(!Regex.IsMatch(digest,@"^sha256:[a-f0-9]{64}$") || size is <=0 or >120000000 ||
               url!=$"https://github.com/MetaCubeX/mihomo/releases/download/{v}/{name}") break;
            return new(v,size,new Uri(url),digest[7..]);
        }
        throw new UserError($"该版本没有可校验的 Windows {ProductInfo.Platform} 内核。");
    }

    public async Task<InstalledCore> Fetch(ReleaseInfo release, IProgress<double>? progress,CancellationToken token)
    {
        if(release.Channel is {} route)
        {
            if(CoreChannel.Read(route.Ticket).Asset!=release)throw new UserError("内核包信息与签名不符。");
        }
        else if(!IsVersion(release.Version)||System.Version.Parse(release.Version[1..])<System.Version.Parse(ProductInfo.CoreVersion[1..])||
            release.Url.AbsoluteUri!=$"https://github.com/MetaCubeX/mihomo/releases/download/{release.Version}/mihomo-windows-{ProductInfo.CoreAsset}-{release.Version}.zip")
            throw new UserError("请使用与当前客户端兼容的官方稳定版。");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(8));
        token=timeout.Token;
        var target=release.Channel==null?PathFor(release.Version):PathFor(release.Channel);
        SafePath(target);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string file=target+"."+Guid.NewGuid().ToString("N")+".part";
        try
        {
            using var http=GitHub();
            using var request=await CoreChannel.Get(http,release.Url,token);
            if(request.Content.Headers.ContentLength is long size&&size!=release.Size)throw new UserError("内核下载长度与清单不符。");
            await using(var network=await request.Content.ReadAsStreamAsync(token))
            await using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true))
            {
                byte[] chunk=new byte[131072];
                int n;
                while((n=await network.ReadAsync(chunk,token))>0)
                {
                    if(output.Length+n>release.Size) throw new UserError("下载大小超过预期，已取消。");
                    await output.WriteAsync(chunk.AsMemory(0,n),token);
                    progress?.Report((double)output.Length/release.Size);
                }
                if(output.Length!=release.Size) throw new UserError("内核包下载不完整。");
            }
            return await Stage(release,file,token);
        }
        finally{if(File.Exists(file))File.Delete(file);}
    }

    internal async Task<InstalledCore> Stage(ReleaseInfo release,string file,CancellationToken token)
    {
        if(release.Channel is {} channel&&CoreChannel.Read(channel.Ticket).Asset!=release)
            throw new UserError("内核清单内容与下载不一致。");
        var target=release.Channel==null?PathFor(release.Version):PathFor(release.Channel);
        SafePath(target);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string temp=target+"."+Guid.NewGuid().ToString("N")+".part.exe";
        try
        {
            using(var archive=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(archive.Length!=release.Size||!release.Sha256.Equals(Convert.ToHexString(await SHA256.HashDataAsync(archive,token)),StringComparison.OrdinalIgnoreCase))
                    throw new UserError("内核压缩包校验不通过。");
                archive.Position=0;
                using var zip=new ZipArchive(archive,ZipArchiveMode.Read);
                var exe=zip.Entries.SingleOrDefault(e=>e.Name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase));
                if(zip.Entries.Count!=1||exe==null||exe.Name!=exe.FullName||exe.Name.Contains('\\')||exe.Length is <=0 or >200000000||
                    release.Channel!=null&&(exe.Name!="mihomo.exe"||exe.Length!=release.Channel.Length))throw new UserError("内核包格式不正确。");
                await using var input=exe.Open();
                await using var output=File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                await CopyBounded(input,output,exe.Length,token);
                if(input.ReadByte()!=-1)throw new UserError("内核文件长度超出清单。");
            }
            string hash;
            using(var candidate=File.Open(temp,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                hash=Convert.ToHexString(await SHA256.HashDataAsync(candidate,token));
                if(release.Channel!=null&&hash!=release.Channel.Digest)throw new UserError("内核程序校验不通过。");
                using var p=Process.Start(new ProcessStartInfo(temp,"-v"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true})
                    ?? throw new UserError("无法验证内核版本。");
                try
                {
                    await p.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(8),token);
                    var version=await p.StandardOutput.ReadToEndAsync(token);
                    if(p.ExitCode!=0||!version.StartsWith("Mihomo Meta "+release.Version+$" windows {ProductInfo.CoreArch} ",StringComparison.Ordinal)||
                        release.Channel!=null&&!version.Split('\n')[0].TrimEnd().EndsWith($" OneClash-Route4-r{release.Channel.Revision}",StringComparison.Ordinal))
                        throw new UserError("内核版本或平台不符。");
                }
                finally { if(!p.HasExited)p.Kill(true); }
            }
            SafePath(target);
            if(!File.Exists(target)||!hash.Equals(await HashFile(target,token),StringComparison.OrdinalIgnoreCase))
                File.Move(temp,target,true);
            return new(release.Version,hash,release.Channel?.Ticket);
        }
        finally
        {
            if(File.Exists(temp)) File.Delete(temp);
        }
    }
    internal static async Task CopyBounded(Stream source,Stream output,long remaining,CancellationToken token)
    {
        var bytes=new byte[131072];
        while(remaining>0)
        {
            int n=await source.ReadAsync(bytes.AsMemory(0,(int)Math.Min(remaining,bytes.Length)),token);
            if(n==0)throw new EndOfStreamException("内核文件不完整。");
            await output.WriteAsync(bytes.AsMemory(0,n),token);
            remaining-=n;
        }
    }
}
