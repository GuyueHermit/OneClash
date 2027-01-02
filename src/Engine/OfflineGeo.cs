using System.IO.Compression;
using System.Security.Cryptography;

namespace OneClash.Engine;

// Desktop and the tunnel service each seed their own Mihomo home. The service
// never receives a path or a copy of a database from the unelevated client.
internal static class OfflineGeo
{
    static readonly SemaphoreSlim Gate=new(1,1);
    static readonly string[] Names=["geoip.metadb","GeoIP.dat","GeoSite.dat","ASN.mmdb"];
    static readonly Dictionary<string,(long Size,long Write)> Inspected=new(StringComparer.OrdinalIgnoreCase);
    static readonly byte[] Metadata=[0xab,0xcd,0xef, .. "MaxMind.com"u8];
    static Stream Resource(string name)=>typeof(OfflineGeo).Assembly.GetManifestResourceStream("OneClash.Geo."+name)
        ?? throw new UserError("离线规则库缺失，请重新安装 OneClash。");

    // Includes sub-rules, nameserver-policy, overrides and classical rule
    // providers whose actual payload can be unavailable at configuration time.
    // DNS fallback enables a CN GeoIP test by default even without a GEOIP rule.
    // A provider name such as onevpn-geoip-cn is not a database dependency.
    static bool Required(string yaml)=>Regex.IsMatch(yaml,@"(?<![a-z0-9_.-])(?:src-)?(?:geoip|geosite|ip-asn)",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1))
        || yaml.Contains("rule-providers",StringComparison.OrdinalIgnoreCase)&&yaml.Contains("classical",StringComparison.OrdinalIgnoreCase)
        // The selector's empty-fallback and the fallback policy type have
        // no GEO dependency. Only a DNS fallback list adds a GeoIP lookup.
        || Regex.IsMatch(yaml,"(?:^|[\\s{,])['\"]?fallback(?:-filter)?['\"]?\\s*:",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));

    public static bool DownloadFailed(string message)=>message.Contains("can't download MMDB",StringComparison.OrdinalIgnoreCase)
        || message.Contains("can't download ASN",StringComparison.OrdinalIgnoreCase)
        || message.Contains("can't download GeoIP.dat",StringComparison.OrdinalIgnoreCase)
        || message.Contains("can't download GeoSite.dat",StringComparison.OrdinalIgnoreCase);

    // The core can replace the bundled snapshot via a user-requested update.
    // Preserve these files. Also catch interrupted downloads *before* the core
    // deletes them and attempts a blocking download of its own.
    static bool Complete(FileStream input,bool mmdb)
    {
        if(input.Length<64 || input.Length>256L<<20)return false;
        if(mmdb)
        {
            var tail=new byte[Math.Min(input.Length,131072)];
            input.Seek(-tail.Length,SeekOrigin.End);
            input.ReadExactly(tail);
            return tail.AsSpan().IndexOf(Metadata)>=0;
        }
        // GeoIPList and GeoSiteList are sequences of length-delimited field 1.
        // Walk the outer protobuf only. Mihomo validates the payload itself.
        using var reader=new BinaryReader(input,Encoding.UTF8,true);
        try
        {
            while(input.Position<input.Length)
            {
                if(reader.ReadByte()!=10)return false;
                int len=reader.Read7BitEncodedInt();
                if(len<=0 || len>input.Length-input.Position)return false;
                input.Position+=len;
            }
            return true;
        }
        catch(Exception ex) when(ex is EndOfStreamException or FormatException){return false;}
    }

    static bool Usable(string path,bool mmdb)
    {
        var info=new FileInfo(path);
        if(!info.Exists){Inspected.Remove(path);return false;}
        if(info.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new UserError("规则库文件是链接，请检查 OneClash 的数据目录。");
        var stamp=(info.Length,info.LastWriteTimeUtc.Ticks);
        if(Inspected.TryGetValue(path,out var prior)&&stamp==prior)return true;
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(!Complete(input,mmdb))return false;
        if(Inspected.Count>96)Inspected.Clear();
        Inspected[path]=stamp;
        return true;
    }

    // Provision a durable read-only source once per user (or protected service
    // identity). Workers receive separate files so a failed update or parser
    // cannot change the databases of a running session.
    internal static async Task Prepare(string home,string dir,string yaml,CancellationToken ct)
    {
        if(!Required(yaml))return;
        if(File.GetAttributes(home).HasFlag(FileAttributes.ReparsePoint))throw new UserError("规则库目录不可为链接。");
        await Ensure(home,yaml,ct);
        foreach(var name in Names)
        {
            ct.ThrowIfCancellationRequested();
            var source=Path.Combine(home,name);
            if(name=="geoip.metadb")
                source=new[]{"Country.mmdb","geoip.db",name}.Select(n=>Path.Combine(home,n)).First(File.Exists);
            if(File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint))throw new UserError("规则库文件不可为链接。");
            await using var file=File.Open(source,FileMode.Open,FileAccess.Read,FileShare.Read);
            await using var target=File.Open(Path.Combine(dir,name),FileMode.CreateNew,FileAccess.Write,FileShare.None);
            await file.CopyToAsync(target,ct);
        }
    }

    internal static async Task Ensure(string home,string yaml,CancellationToken ct)
    {
        if(!Required(yaml))return;
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var manifest=Resource("manifest");
            using var data=JsonDocument.Parse(manifest);
            var files=data.RootElement.GetProperty("files");
            foreach(string name in Names)
            {
                ct.ThrowIfCancellationRequested();
                bool mmdb=name is "geoip.metadb" or "ASN.mmdb";
                string target=Path.Combine(home,name);
                // Match Mihomo's lookup order for legacy names on Windows.
                if(name=="geoip.metadb")foreach(var alias in new[]{"Country.mmdb","geoip.db"})
                {
                    var path=Path.Combine(home,alias);
                    if(File.Exists(path)){target=path;break;}
                }
                if(Usable(target,mmdb))continue;
                string temp=target+"."+Guid.NewGuid().ToString("N")+".part";
                try
                {
                    using var resource=new BrotliStream(Resource(name+".br"),CompressionMode.Decompress);
                    await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,true))
                    {
                        await resource.CopyToAsync(output,ct).ConfigureAwait(false);
                        output.Position=0;
                        var digest=Convert.ToHexString(await SHA256.HashDataAsync(output,ct).ConfigureAwait(false));
                        if(!digest.Equals(files.GetProperty(name).GetString(),StringComparison.OrdinalIgnoreCase))
                            throw new UserError("内置规则库校验失败，请重新安装 OneClash。");
                    }
                    ct.ThrowIfCancellationRequested();
                    if(!Usable(target,mmdb))File.Move(temp,target,true);
                }
                finally {File.Delete(temp);}
            }
        }
        catch(InvalidDataException e)
        {
            throw new UserError("内置离线规则库损坏，请重新安装 OneClash。",e);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            throw new UserError("无法写入离线规则库，请检查磁盘剩余空间和 OneClash 数据目录的权限。",e);
        }
        finally {Gate.Release();}
    }
}
