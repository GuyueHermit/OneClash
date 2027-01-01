namespace OneClash.Engine;

// The host embeds one factory lock, never a list of permitted update versions.
// Release objects from old encrypted records retain Id and the empty Checksum.
internal sealed record EngineRelease(string Id,string Tag,string Arch,string Commit,string Sha256,long Size,string Checksum="")
{
    public long AssetId {get;init;}
    internal static string Architecture=>ProductInfo.Platform.ToLowerInvariant();
    internal const string Repository="MetaCubeX/mihomo";
    internal const string Api="https://api.github.com/repos/"+Repository;
    internal string Name=>"Mihomo";
    internal string Repo=>Repository;
    internal string Key=>$"mihomo-{Tag}-{Arch}-{Sha256}";
    internal string Asset=>$"mihomo-windows-{(Arch=="x64"?"amd64-v1":"arm64")}-{Tag}.zip";
    internal string Page=>$"https://github.com/{Repository}/releases/tag/{Tag}";
    internal string Link(string asset)=>$"https://github.com/{Repository}/releases/download/{Tag}/{asset}";
    internal static bool ValidTag(string? tag)=>tag!=null&&Regex.IsMatch(tag,@"\Av(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){2}\z");
    internal static bool ValidHash(string? value)=>value!=null&&Regex.IsMatch(value,@"\A[a-f0-9]{64}\z");
    internal void Check()
    {
        if(Id!="mihomo"||Arch!=Architecture||!ValidTag(Tag)||Size is <=0 or >128_000_000||
           !ValidHash(Sha256)||Commit==null||!Regex.IsMatch(Commit,@"\A[a-f0-9]{40}\z")||
           AssetId<=0||Checksum!="")throw new UserError("Mihomo 版本、架构或官方摘要不符。");
    }
    internal bool SameArtifact(EngineRelease release)=>
        this==release||AssetId==0&&this with{AssetId=release.AssetId}==release;

    static string String(JsonElement el,string key)=>el.Get(key) is {ValueKind:JsonValueKind.String} s?s.GetString()!:
        throw new UserError("上游正式版的必要字段缺失或类型错误。");
    internal static EngineRelease Parse(JsonElement release,JsonElement commit,string? exact=null)
    {
        var tag=String(release,"tag_name");
        if(!ValidTag(tag)||exact!=null&&exact!=tag||release.Get("draft").ValueKind!=JsonValueKind.False||
            release.Get("prerelease").ValueKind!=JsonValueKind.False||release.Num("id")<1||
            String(release,"url")!=Api+"/releases/"+release.Num("id")||String(release,"html_url")!=$"https://github.com/{Repository}/releases/tag/{tag}")
            throw new UserError("未找到指定仓库、标签和来源一致的正式版。");
        var sha=String(commit,"sha");
        if(String(commit,"url")!=Api+"/commits/"+sha)throw new UserError("发布标签来源不符。");
        var result=new EngineRelease("mihomo",tag,Architecture,sha,"",0);
        var entries=release.Get("assets").Items().Where(a=>a.Str("name")==result.Asset).ToArray();
        if(entries.Length!=1)throw new UserError($"未找到唯一的 Windows {ProductInfo.Platform} 官方安装包。");
        var file=entries[0];
        var hash=String(file,"digest");
        if(!hash.StartsWith("sha256:",StringComparison.Ordinal)||String(file,"state")!="uploaded"||file.Num("id")<=0||
           String(file,"url")!=Api+"/releases/assets/"+file.Num("id")||String(file,"browser_download_url")!=result.Link(result.Asset))
            throw new UserError("官方安装包尚未发布完整，或缺少可信摘要。");
        result=result with{Sha256=hash[7..],Size=file.Num("size"),AssetId=file.Num("id")};
        result.Check();
        return result;
    }
}

internal static class MihomoLock
{
    internal static EnginePackage From(Stream stream)
    {
        using var doc=JsonDocument.Parse(stream);
        var pin=doc.RootElement;
        var arch=EngineRelease.Architecture;
        var image=pin.Get("Windows").Get(arch);
        var release=new EngineRelease("mihomo",pin.Str("Tag"),arch,pin.Str("Commit"),image.Str("Sha256"),image.Num("Size"))
            {AssetId=image.Num("AssetId")};
        release.Check();
        string digest=image.Str("Executable");
        if(!EngineRelease.ValidHash(digest)||release.AssetId<=0)throw new InvalidDataException("出厂文件摘要缺失。");
        return new(release,digest,EngineStore.Seal(new(){{"mihomo.exe",digest}}));
    }
    static EnginePackage Read()
    {
        using var stream=typeof(MihomoLock).Assembly.GetManifestResourceStream("OneClash.MihomoLock")
            ??throw new InvalidDataException("缺少出厂版本记录。");
        return From(stream);
    }
    internal static EnginePackage Factory {get;}=Read();
}

internal sealed partial class EngineStore
{
    // Online confirmation is bound to a particular asset and tag. A later
    // release must neither redirect an accepted B to C nor replace B's bytes.
    internal static async Task<EngineRelease> Official(string? tag,CancellationToken ct)
    {
        using var http=Web();
        return await ReadOfficial(http,tag,ct);
    }
    internal static async Task<EngineRelease> ReadOfficial(HttpClient http,string? tag,CancellationToken ct)
    {
        if(tag!=null&&!EngineRelease.ValidTag(tag))throw new UserError("请输入以 v 开头的三段式正式版本号。");
        string path=tag==null?"latest":"tags/"+tag;
        using var metadata=await ReadMetadata(http,"/releases/"+path,ct);
        string actual=metadata.RootElement.Str("tag_name");
        if(!EngineRelease.ValidTag(actual)||tag!=null&&tag!=actual)throw new UserError("指定的正式版本不可用。");
        using var commit=await ReadMetadata(http,"/commits/"+actual,ct);
        return EngineRelease.Parse(metadata.RootElement,commit.RootElement,tag);
    }
    internal static Task<EngineRelease> Latest(CancellationToken ct)=>Official(null,ct);
    internal string TrustPath(EngineRelease release)
    {
        release.Check();
        return Path.Combine(Root,"verified-"+release.Arch+"-"+release.Tag+".dat");
    }
    internal bool Known(EngineRelease release)
    {
        if(release==MihomoLock.Factory.Release)return true;
#if ONECLASH_TUNNEL
        return false;
#else
        if(Trusted)return false;
        var path=TrustPath(release);Safe(path);
        return File.Exists(path)&&release==Vault.Read<EngineRelease>(path);
#endif
    }
    internal async Task<EngineRelease> Discover(string? tag,CancellationToken ct)
    {
        var release=await Official(tag,ct);
        CheckAccess(release,true);
        if(release.Tag==MihomoLock.Factory.Release.Tag&&!release.SameArtifact(MihomoLock.Factory.Release))
            throw new UserError("同标签的出厂安装包已改变，保留当前版本。");
#if !ONECLASH_TUNNEL
        await Updates.WaitAsync(ct);
        try
        {
            Safe(Root);Directory.CreateDirectory(Root);
            var path=TrustPath(release);Safe(path);
            if(File.Exists(path)&&!Known(release))throw new UserError("同一版本的官方资产已变更，已保留原有验证记录。");
            if(!File.Exists(path))Vault.Write(path,release);
        }
        finally{Updates.Release();}
#endif
        return release;
    }
#if !ONECLASH_TUNNEL
    internal EngineRelease IdentifyArchive(string path)
    {
        var match=Regex.Match(Path.GetFileName(path),@"\Amihomo-windows-"+ProductInfo.CoreAsset+@"-(v[0-9.]+)\.zip\z");
        var tag=match.Groups[1].Value;
        if(!EngineRelease.ValidTag(tag))throw new UserError("请保留适用于本机的官方 ZIP 文件名。");
        var factory=MihomoLock.Factory.Release;
        if(tag==factory.Tag)return factory;
        var receipt=TrustPath(factory with{Tag=tag});Safe(receipt);
        if(!File.Exists(receipt))throw new UserError("缺少该版本的官方验证记录，请先联网检查指定版本。");
        var release=Vault.Read<EngineRelease>(receipt);
        release.Check();
        if(release.Tag!=tag||!Known(release))throw new UserError("离线包的验证记录不一致。");
        return release;
    }
#endif
}
