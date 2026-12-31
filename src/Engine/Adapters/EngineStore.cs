using System.IO.Compression;
using System.Security.Cryptography;
using System.Reflection.PortableExecutable;
using System.Text.Json.Serialization;

namespace OneClash.Engine;

internal sealed record EngineRelease(string Id,string Tag,string Arch,string Commit,string Sha256,long Size,string Checksum)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ExtensionManifest? Extension {get;init;}
    internal static string Architecture=>ProductInfo.Platform.ToLowerInvariant();
    internal static readonly Dictionary<string,(string Name,string Repo)> Sources=new()
    {
        ["mihomo"]=("Mihomo","MetaCubeX/mihomo"), ["concord"]=("Concord","concord-net/concord"),
        ["singbox"]=("sing-box","SagerNet/sing-box"), ["xray"]=("Xray","XTLS/Xray-core")
    };
    internal string Name=>Extension?.EngineId??Sources[Id].Name;
    internal string Repo=>Extension?.AdapterId??Sources[Id].Repo;
    internal string Key=>$"{Id}-{Tag}-{Arch}-{Sha256}";
    internal string Asset=>Id switch
    {
        "mihomo"=>$"mihomo-windows-{(Arch=="x64"?"amd64-v1":"arm64")}-{Tag}.zip",
        "concord"=>$"concord-{Tag.Replace('+','.')}-{(Arch=="x64"?"x86_64":"aarch64")}-pc-windows-msvc.zip",
        "singbox"=>$"sing-box-{Tag[1..]}-windows-{(Arch=="x64"?"amd64":"arm64")}.zip",
        "xray"=>$"Xray-windows-{(Arch=="x64"?"64":"arm64-v8a")}.zip",
        _ when Extension!=null=>"adapter.zip",
        _=>throw new UserError("没有对应的官方安装源。")
    };
    internal string Companion=>Id switch{"concord"=>"SHA256SUMS","xray"=>Asset+".dgst",_=>""};
    internal string Link(string asset)=>$"https://github.com/{Repo}/releases/download/{Uri.EscapeDataString(Tag)}/{asset}";
    internal void Check()
    {
        if(Extension is {} ext)
        {
            ext.Check();
            if(Id!=ext.EngineId||Tag!=ext.Version||Arch!=ext.Arch||Size is <=0 or >128_000_000||
               !Regex.IsMatch(Sha256,@"\A[a-f0-9]{64}\z")||Checksum!=""||Commit!="")
                throw new UserError("外部适配器记录不一致。");
            return;
        }
        if(!Sources.ContainsKey(Id)||Arch!=Architecture||Size is <=0 or >128_000_000||
           !Regex.IsMatch(Tag,Id=="concord"?@"\Av\d{1,5}\.\d{1,5}\.\d{1,5}(\+\d{1,5})?\z":@"\Av[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z",RegexOptions.ECMAScript)||
           !Regex.IsMatch(Sha256,@"\A[a-f0-9]{64}\z")||!Regex.IsMatch(Commit,@"\A[a-f0-9]{40}\z")||
           (Companion.Length>0&&!Regex.IsMatch(Checksum,@"\A[a-f0-9]{64}\z")))
            throw new UserError("内核版本、架构或官方摘要不符。");
    }
}
internal sealed record EnginePackage(EngineRelease Release,string Digest,string Seal)
{
    internal string Label=>Release.Name+" "+Release.Tag;
}
internal sealed class EngineFiles(string exe,List<FileStream> handles) : IDisposable
{
    public string Exe {get;}=exe;
    public void Dispose(){foreach(var h in handles)h.Dispose();}
}

// Only the desktop host can open this store. Never pass one of these paths to the tunnel worker.
internal sealed partial class EngineStore(Vault vault)
{
    internal string Root=>Path.Combine(vault.Root,"engines");
    static readonly SemaphoreSlim Updates=new(1,1);
    static readonly JsonSerializerOptions Strict=new(){UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,AllowDuplicateProperties=false};
    public static EngineRelease[] Pinned()
    {
        using var stream=typeof(EngineStore).Assembly.GetManifestResourceStream("OneClash.EngineReleases")!;
        return JsonSerializer.Deserialize<EngineRelease[]>(stream,Strict)!.Where(x=>x.Arch==EngineRelease.Architecture).ToArray();
    }
    static void Safe(string path)
    {
        for(var p=new FileInfo(path);p!=null;p=p.Directory==null?null:new FileInfo(p.Directory.FullName))
            if((File.Exists(p.FullName)||Directory.Exists(p.FullName))&&File.GetAttributes(p.FullName).HasFlag(FileAttributes.ReparsePoint))
                throw new UserError("内核目录不可使用重解析点。");
    }
    static async Task<string> Hash(Stream input,CancellationToken ct)=>Convert.ToHexStringLower(await SHA256.HashDataAsync(input,ct));
    static void Digest(bool pass){if(!pass)throw new UserError("官方内核包不完整或校验失败，请重新下载。");}

    static void Platform(Stream fs)
    {
        fs.Position=0;
        using var pe=new PEReader(fs,PEStreamOptions.LeaveOpen);
        Digest(pe.PEHeaders.CoffHeader.Machine==(EngineRelease.Architecture=="x64"?Machine.Amd64:Machine.Arm64));
    }
    internal static string[] Required(string id)=>id switch
    {
        "mihomo"=>["mihomo.exe"],
        "concord"=>["concord.exe","concord_tsnet.dll","dist.json","LICENSE","THIRD_PARTY_NOTICES.md"],
        "singbox"=>["sing-box.exe","libcronet.dll","LICENSE"],
        "xray"=>["xray.exe","wintun.dll","geoip.dat","geosite.dat","LICENSE","LICENSE-Wintun"],
        _ when id.StartsWith("ext.",StringComparison.Ordinal)=>["engine.exe","adapter.exe","manifest.json"],
        _=>throw new UserError("缺少受信适配器。")
    };
    sealed record Receipt(EnginePackage Package,Dictionary<string,string> Hashes);
    public async Task<EngineFiles> Lock(EnginePackage package,CancellationToken ct)
    {
        var release=package.Release;release.Check();
        if(WindowsIntegration.IsAdministrator)throw new UserError("请使用普通用户权限运行桌面内核。");
        var dir=Path.Combine(Root,release.Key);Safe(dir);
        if(!Directory.Exists(dir))throw new UserError("未安装指定的内核版本。");
        var locks=new List<FileStream>();
        try
        {
            string[] names=Required(release.Id);
            var files=Directory.GetFileSystemEntries(dir);
            Digest(files.Length==names.Length+1);
            foreach(var path in files)Safe(path);
            FileStream Open(string key)
            {
                var f=new FileStream(Path.Combine(dir,key),FileMode.Open,FileAccess.Read,FileShare.Read,131072,true);
                locks.Add(f);return f;
            }
            var info=Open("package.json");
            Digest(info.Length<16384);
            var receipt=await JsonSerializer.DeserializeAsync<Receipt>(info,Strict,ct);
            Digest(receipt!=null&&receipt.Package==package&&receipt.Hashes.Count==names.Length&&receipt.Hashes[names[0]]==package.Digest&&
                Seal(receipt.Hashes)==package.Seal);
            foreach(string name in names)
            {
                var f=Open(name);Digest(await Hash(f,ct)==receipt!.Hashes[name]);
                if(name.EndsWith(".exe")||name.EndsWith(".dll"))Platform(f);
            }
            return new EngineFiles(Path.Combine(dir,names[0]),locks);
        }
        catch{foreach(var f in locks)f.Dispose();throw;}
    }

    static string Seal(Dictionary<string,string> files)=>Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes(string.Join("\n",files.OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>x.Key+"="+x.Value)))));
    static HttpClient Web()
    {
        var http=new HttpClient(new SocketsHttpHandler{ConnectCallback=ControlConnection.Open,UseCookies=false,
            ConnectTimeout=TimeSpan.FromSeconds(20),AllowAutoRedirect=false,AutomaticDecompression=DecompressionMethods.All})
            {Timeout=TimeSpan.FromMinutes(6),MaxResponseContentBufferSize=4_000_000};
        http.DefaultRequestHeaders.UserAgent.ParseAdd("OneClash/"+ProductInfo.Version);return http;
    }
    public static async Task<EngineRelease> Latest(string id,CancellationToken ct)
    {
        var repo=EngineRelease.Sources[id].Repo;
        var root="https://api.github.com/repos/"+repo;
        using var http=Web();
        using var doc=JsonDocument.Parse(await http.GetByteArrayAsync(root+"/releases/latest",ct));
        var json=doc.RootElement;
        var tag=json.Str("tag_name");
        Digest(json.GetProperty("prerelease").ValueKind==JsonValueKind.False&&json.GetProperty("draft").ValueKind==JsonValueKind.False&&
            Regex.IsMatch(tag,@"\Av[0-9.+]{5,26}\z")&&json.Str("url").StartsWith(root+"/releases/",StringComparison.Ordinal));
        using var commit=JsonDocument.Parse(await http.GetByteArrayAsync(root+"/commits/"+Uri.EscapeDataString(tag),ct));
        var candidate=new EngineRelease(id,tag,EngineRelease.Architecture,commit.RootElement.Str("sha"),"",0,"");
        (string Hash,long Size) Find(string name)
        {
            var a=json.Get("assets").Items().SingleOrDefault(x=>x.Str("name")==name);
            Digest(a.ValueKind==JsonValueKind.Object&&a.Str("state")=="uploaded"&&
                a.Str("browser_download_url")==candidate.Link(name)&&Regex.IsMatch(a.Str("digest"),@"\Asha256:[a-f0-9]{64}\z"));
            return (a.Str("digest")[7..],a.Num("size"));
        }
        var zip=Find(candidate.Asset);
        candidate=candidate with{Size=zip.Size,Sha256=zip.Hash,Checksum=candidate.Companion==""?"":Find(candidate.Companion).Hash};
        candidate.Check();return candidate;
    }
    public async Task<EnginePackage> Download(EngineRelease r,IProgress<double>? progress,CancellationToken ct)
    {
        if(r.Extension!=null)throw new UserError("外部扩展只能从本地导入。");
        r.Check();
        if(!Pinned().Contains(r)&&await Latest(r.Id,ct)!=r)throw new UserError("发布信息已变化，请重新检查更新。");
        Safe(Root);Directory.CreateDirectory(Root);
        string temp=Path.Combine(Root,Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            using var http=Web();
            async Task Read(string asset,long max)
            {
                var uri=new Uri(r.Link(asset));
                for(int redirect=0;redirect<=3;redirect++)
                {
                    ct.ThrowIfCancellationRequested();
                    if(uri.Scheme!="https"||!uri.IsDefaultPort||uri.UserInfo.Length!=0||
                        uri.Host is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                        throw new UserError("内核下载源不受信任。");
                    using var response=await http.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,ct);
                    if(response.StatusCode is HttpStatusCode.Moved or HttpStatusCode.Redirect or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                    {uri=response.Headers.Location??throw new UserError("下载重定向无效。");continue;}
                    response.EnsureSuccessStatusCode();
                    await using var stream=await response.Content.ReadAsStreamAsync(ct);
                    await using var output=File.Open(Path.Combine(temp,asset),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                    byte[] buffer=new byte[131072];
                    while(await stream.ReadAsync(buffer,ct) is int n&&n!=0)
                    {
                        Digest(output.Length+n<=max);await output.WriteAsync(buffer.AsMemory(0,n),ct);
                        if(asset==r.Asset)progress?.Report((double)output.Length/max);
                    }
                    return;
                }
                throw new UserError("下载重定向次数过多。");
            }
            if(r.Companion!="")await Read(r.Companion,1024*1024);
            await Read(r.Asset,r.Size);
            return await Import(r,Path.Combine(temp,r.Asset),ct,true);
        }
        finally{ClearFlat(temp,[r.Asset,r.Companion]);}
    }
    internal static void ClearFlat(string dir,IEnumerable<string> expected)
    {
        if(!Directory.Exists(dir))return;
        Safe(dir);
        var names=expected.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var path in Directory.EnumerateFiles(dir))
        {
            if(!names.Contains(Path.GetFileName(path)))continue;
            Safe(path);File.Delete(path);
        }
        if(!Directory.EnumerateFileSystemEntries(dir).Any())Directory.Delete(dir);
    }
    internal async Task Remove(EnginePackage package,CancellationToken ct)
    {
        await Updates.WaitAsync(ct);
        try
        {
            var dir=Path.Combine(Root,package.Release.Key);Safe(dir);
            if(!Directory.Exists(dir))return;
            using(await Lock(package,ct)){}
            ct.ThrowIfCancellationRequested();
            var files=Required(package.Release.Id).Append("package.json").ToArray();
            // Loader and scanner handles can survive process exit briefly. Probe
            // the whole package before unlinking the first file. Retain read
            // locks that admit deletion only until every unlink has completed.
            var held=new List<FileStream>();
            try
            {
                for(int attempt=0;;attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        foreach(string name in files)
                            held.Add(File.Open(Path.Combine(dir,name),FileMode.Open,FileAccess.Read,FileShare.Delete));
                        break;
                    }
                    catch(IOException e)when((e.HResult&0xffff) is 32 or 33)
                    {
                        foreach(var h in held)h.Dispose();
                        held.Clear();
                        if(attempt>=10)throw new UserError("内核文件被占用，未移除。请稍后重试。");
                        await Task.Delay(40*(attempt+1),ct);
                    }
                }
                ct.ThrowIfCancellationRequested();
                foreach(string name in files)
                {
                    var path=Path.Combine(dir,name);Safe(path);File.Delete(path);
                }
            }
            finally{foreach(var h in held)h.Dispose();}
            if(!Directory.EnumerateFileSystemEntries(dir).Any())Directory.Delete(dir);
            if(Directory.Exists(dir))throw new UserError("内核文件被占用，请稍后重试。");
        }
        finally{Updates.Release();}
    }

    public async Task<EnginePackage> Import(EngineRelease r,string file,CancellationToken ct)=>await Import(r,file,ct,false);
    async Task<EnginePackage> Import(EngineRelease r,string file,CancellationToken ct,bool fetched)
    {
        r.Check();
        if(r.Extension!=null)
        {
            if(fetched||await InspectExtension(file,ct)!=r)throw new UserError("适配器文件已变化，需重新确认。");
        }
        else if(!fetched&&!Pinned().Contains(r))throw new UserError("离线包需要匹配已核验的版本。");
        if(WindowsIntegration.IsAdministrator)throw new UserError("请使用普通用户权限安装桌面内核。");
        Safe(file);Safe(Root);
        await Updates.WaitAsync(ct);
        string dest=Path.Combine(Root,r.Key);
        string stage=Path.Combine(Root,"stage-"+Guid.NewGuid().ToString("N"));
        var names=Required(r.Id);
        try
        {
            using var input=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read);
            Digest(input.Length==r.Size&&await Hash(input,ct)==r.Sha256);
            if(r.Companion.Length!=0)
            {
                string extra=Path.Combine(Path.GetDirectoryName(file)!,r.Companion);Safe(extra);
                if(!File.Exists(extra))throw new UserError($"请在压缩包旁放置官方 {r.Companion}。");
                using var proof=File.OpenRead(extra);Digest(proof.Length<=1024*1024&&await Hash(proof,ct)==r.Checksum);
                proof.Position=0;using var reader=new StreamReader(proof);
                var lines=(await reader.ReadToEndAsync(ct)).Split('\n',StringSplitOptions.TrimEntries);
                var expected=r.Id=="xray"?"SHA2-256= "+r.Sha256:r.Sha256+"  "+r.Asset;
                Digest(lines.Count(l=>l.Equals(expected,StringComparison.OrdinalIgnoreCase))==1);
            }
            Directory.CreateDirectory(stage);
            input.Position=0;using var archive=new ZipArchive(input,ZipArchiveMode.Read);
            Digest(archive.Entries.Count is >0 and <=64);
            var hashes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long size=0;
            foreach(var e in archive.Entries)
            {
                var name=e.Name;
                string prefix=r.Id=="singbox"?Path.GetFileNameWithoutExtension(r.Asset)+"/":"";
                Digest(e.FullName==prefix+name&&Regex.IsMatch(name,@"\A[a-zA-Z0-9_-][a-zA-Z0-9._-]*\z")&&seen.Add(name)&&
                    (e.ExternalAttributes&1024)==0&&(e.ExternalAttributes>>16&0xf000)!=0xa000&&
                    e.Length is >0 and <=240_000_000&&(size+=e.Length)<=350_000_000);
                if(r.Id=="mihomo"&&name==Path.GetFileNameWithoutExtension(r.Asset).Replace("-"+r.Tag,"")+".exe")name=names[0];
                if(!names.Contains(name))
                {
                    Digest(r.Id=="xray"&&name is "xray_no_window.cmd" or "xray_no_window.vbs" or "xray_no_window.ps1" or "README.md");
                    continue;
                }
                await using var from=e.Open();
                await using var output=File.Open(Path.Combine(stage,name),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
                byte[] chunk=new byte[131072];
                while(await from.ReadAsync(chunk,ct) is int n&&n!=0){Digest(n+output.Length<=e.Length);await output.WriteAsync(chunk.AsMemory(0,n),ct);}
                Digest(output.Length==e.Length);output.Position=0;
                hashes.Add(name,await Hash(output,ct));
                if(name.EndsWith(".exe")||name.EndsWith(".dll"))Platform(output);
            }
            Digest(hashes.Count==names.Length);
            if(r.Extension is {} ext)Digest(hashes["engine.exe"]==ext.EngineSha256&&hashes["adapter.exe"]==ext.AdapterSha256);
            var pkg=new EnginePackage(r,hashes[names[0]],Seal(hashes));
            await File.WriteAllTextAsync(Path.Combine(stage,"package.json"),JsonSerializer.Serialize(new Receipt(pkg,hashes)),ct);
            ct.ThrowIfCancellationRequested();Safe(dest);
            if(!Directory.Exists(dest))Directory.Move(stage,dest);
            using var locked=await Lock(pkg,ct);
            return pkg;
        }
        finally
        {
            try{ClearFlat(stage,[..names,"package.json"]);}finally{Updates.Release();}
        }
    }
}
