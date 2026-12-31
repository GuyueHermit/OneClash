using System.Security.Cryptography;
using System.IO.Compression;

namespace OneClash.Engine;

internal sealed record ReleaseInfo(string Version,long Size,Uri Url,string Sha256);
internal sealed class CorePackage(Vault vault)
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
    public static bool IsVersion(string v)=>Regex.IsMatch(v,@"^v[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}$");
    private string PathFor(string version)=>IsVersion(version)
        ? Path.Combine(vault.Root,"versions",version,"mihomo.exe") : throw new UserError("内核版本信息无效。");
    public string Version {get; private set;} = ProductInfo.CoreVersion;
    public string PathToExe {get; private set;} = Path.Combine(vault.Root,"versions",ProductInfo.CoreFolder,"mihomo.exe");
    string _digest = ProductInfo.CoreSha256;
    internal string Digest=>_digest.ToUpperInvariant();

    internal bool Bundled=>_digest.Equals(ProductInfo.CoreSha256,StringComparison.OrdinalIgnoreCase);

    public void Choose(InstalledCore? upgrade)
    {
        PathToExe=upgrade==null?Path.Combine(vault.Root,"versions",ProductInfo.CoreFolder,"mihomo.exe"):PathFor(upgrade.Version);
        Version=upgrade?.Version ?? ProductInfo.CoreVersion;
        _digest=upgrade?.Digest ?? ProductInfo.CoreSha256;
    }
    public async Task Verify(CancellationToken token=default)
    {
        var path=PathToExe;
        if(File.Exists(path) && (await HashFile(path,token)).Equals(_digest,StringComparison.OrdinalIgnoreCase))return;
        if(Version!=ProductInfo.CoreVersion || _digest!=ProductInfo.CoreSha256)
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
        var http=new HttpClient(new SocketsHttpHandler{ConnectCallback=ControlConnection.Open,UseCookies=false,ConnectTimeout=TimeSpan.FromSeconds(15),AutomaticDecompression=DecompressionMethods.All})
            { Timeout=TimeSpan.FromMinutes(5),MaxResponseContentBufferSize=3*1024*1024 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("OneClash/"+ProductInfo.Version);
        return http;
    }
    public static async Task<ReleaseInfo> Latest(CancellationToken token)
    {
        using var http=GitHub();
        using var doc=JsonDocument.Parse(await http.GetByteArrayAsync(ProductInfo.ReleaseApi,token));
        var root=doc.RootElement;
        var v=root.GetProperty("tag_name").GetString()??"";
        if(!IsVersion(v)||root.GetProperty("prerelease").GetBoolean()||root.GetProperty("draft").GetBoolean())
            throw new UserError("未获取到正式版内核。");
        string name=$"mihomo-windows-{ProductInfo.CoreAsset}-{v}.zip";
        foreach(var asset in root.GetProperty("assets").EnumerateArray())
        {
            if(asset.GetProperty("name").GetString()!=name) continue;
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
        if(System.Version.Parse(release.Version[1..])<=System.Version.Parse(Version[1..])) throw new UserError("已经是最新版本。");
        var target=PathFor(release.Version);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string file=target+"."+Guid.NewGuid().ToString("N")+".part", temp=file+".exe";
        try
        {
            using var http=GitHub();
            using var request=await http.GetAsync(release.Url,HttpCompletionOption.ResponseHeadersRead,token);
            request.EnsureSuccessStatusCode();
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
            if(!release.Sha256.Equals(await HashFile(file,token),StringComparison.OrdinalIgnoreCase)) throw new UserError("内核压缩包校验不通过。");
            using(var zip=ZipFile.OpenRead(file))
            {
                var exe=zip.Entries.SingleOrDefault(e=>e.Name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase));
                if(exe==null||exe.Length is <=0 or >250000000)throw new UserError("内核包格式不正确。");
                await using var input=exe.Open();
                await using var output=File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                await input.CopyToAsync(output,token);
            }
            var hash=await HashFile(temp,token);
            using var p=Process.Start(new ProcessStartInfo(temp,"-v"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true})
                ?? throw new UserError("无法验证内核版本。");
            try
            {
                await p.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(8),token);
                var version=await p.StandardOutput.ReadToEndAsync(token);
                if(p.ExitCode!=0||!version.StartsWith("Mihomo Meta "+release.Version+$" windows {ProductInfo.CoreArch} ",StringComparison.Ordinal))
                    throw new UserError("内核版本或平台不符。");
            }
            finally { if(!p.HasExited)p.Kill(true); }
            File.Move(temp,target,true);
            return new(release.Version,hash);
        }
        finally
        {
            if(File.Exists(temp)) File.Delete(temp);
            if(File.Exists(file)) File.Delete(file);
        }
    }
}
