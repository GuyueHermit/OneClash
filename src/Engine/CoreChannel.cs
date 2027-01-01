using System.Security.Cryptography;

namespace OneClash.Engine;

// Never take an executable name, download host or path from the JSON or the
// desktop. The same verifier is compiled into the independent service image.
internal sealed record CoreChannel(int Revision,string Tag,string Digest,long Length,long Size,string ArchiveHash,string Ticket)
{
    internal const string Feed="https://raw.githubusercontent.com/GuyueHermit/OneClash/main/updates/mihomo.json";
    internal const string Kind="OneClash.Mihomo.Route4.v1";
    internal const int Limit=16384;
    internal string Name=>$"OneClash-Mihomo-r{Revision}-{ProductInfo.Rid}.zip";
    internal string Label=>$"{Tag} · Route4 r{Revision}";
    internal InstalledCore Installed=>new(Tag,Digest,Ticket);
    internal ReleaseInfo Asset=>new(Tag,Size,new Uri($"https://github.com/GuyueHermit/OneClash/releases/download/mihomo-r{Revision}/{Name}"),ArchiveHash,this);

    static string PublicKey()
    {
        using var file=typeof(CoreChannel).Assembly.GetManifestResourceStream("OneClash.UpdateKey")!;
        using var reader=new StreamReader(file);
        return reader.ReadToEnd().Trim();
    }

    internal static CoreChannel Read(string ticket)=>Authenticate(ticket,PublicKey());
    internal static CoreChannel Authenticate(string ticket,string publicKey)
    {
        try
        {
            if(ticket.Length is <1 or >Limit)throw new InvalidDataException();
            var options=new JsonDocumentOptions{MaxDepth=8,AllowDuplicateProperties=false};
            using var envelope=JsonDocument.Parse(ticket,options);
            var body=envelope.RootElement.GetProperty("payload").GetBytesFromBase64();
            var sig=envelope.RootElement.GetProperty("signature").GetBytesFromBase64();
            using var rsa=RSA.Create();
            var key=Convert.FromBase64String(publicKey);
            rsa.ImportSubjectPublicKeyInfo(key,out var n);
            if(n!=key.Length||rsa.KeySize<3072||!rsa.VerifyData(body,sig,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))
                throw new UserError("内核清单签名无效，已停止更新。");
            using var doc=JsonDocument.Parse(body,options);
            var root=doc.RootElement;
            static string Hash(JsonElement obj,string name)
            {
                var value=obj.GetProperty(name).GetString();
                if(value is not {Length:64}||!value.All(char.IsAsciiHexDigit))throw new InvalidDataException();
                return value.ToUpperInvariant();
            }
            int revision=root.GetProperty("revision").GetInt32();
            string tag=root.GetProperty("tag").GetString()??"";
            if(root.GetProperty("kind").GetString()!=Kind||revision is <1 or >2100000000||
                !Regex.IsMatch(tag,@"\Av(0|[1-9][0-9]{0,2})(\.(0|[1-9][0-9]{0,2})){2}\z")||
                new Version(tag[1..])<new Version(ProductInfo.CoreVersion[1..]))throw new InvalidDataException();
            _=Hash(root,"source");
            string digest=Hash(root.GetProperty("binaries"),ProductInfo.Rid);
            var asset=root.GetProperty("files").GetProperty(ProductInfo.Rid);
            var release=new CoreChannel(revision,tag,digest,asset.GetProperty("length").GetInt64(),
                asset.GetProperty("size").GetInt64(),Hash(asset,"sha256"),ticket);
            if(release.Size is <=0 or >120000000||release.Length is <=0 or >200000000||
                asset.GetProperty("name").GetString()!=release.Name)throw new InvalidDataException();
            return release;
        }
        catch(Exception e) when(e is ArgumentException or InvalidDataException or JsonException or
            InvalidOperationException or KeyNotFoundException or FormatException or CryptographicException or OverflowException)
        {throw new UserError("内核清单无效或不兼容，已保留当前版本。");}
    }
    internal void CheckNewer(CoreChannel? accepted)
    {
        if(accepted!=null&&(Revision<accepted.Revision||new Version(Tag[1..])<new Version(accepted.Tag[1..])||
            Revision==accepted.Revision&&(Digest!=accepted.Digest||ArchiveHash!=accepted.ArchiveHash)))
            throw new UserError("内核清单过旧或版本冲突，已停止更新。");
    }

    static readonly string[] Hosts=["api.github.com","github.com","raw.githubusercontent.com",
        "release-assets.githubusercontent.com","objects.githubusercontent.com"];
    internal static async Task<HttpResponseMessage> Get(HttpClient http,Uri address,CancellationToken token)
    {
        for(int hop=0;hop<=5;hop++)
        {
            if(address.Scheme!="https"||!address.IsDefaultPort||address.UserInfo.Length>0||
                !Hosts.Contains(address.IdnHost,StringComparer.OrdinalIgnoreCase))break;
            var response=await http.GetAsync(address,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            if(response.StatusCode==HttpStatusCode.OK&&response.Content.Headers.ContentRange==null)return response;
            using(response)
            {
                if((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)||response.Headers.Location==null)break;
                address=new Uri(address,response.Headers.Location);
            }
        }
        throw new UserError("无法从 GitHub 获取内核或更新清单，请检查网络后重试。");
    }
    internal static async Task<byte[]> Small(HttpClient http,Uri url,int limit,CancellationToken token)
    {
        using var response=await Get(http,url,token);
        if(response.Content.Headers.ContentLength>limit)throw new UserError("内核更新信息过大。");
        await response.Content.LoadIntoBufferAsync(limit,token);
        return await response.Content.ReadAsByteArrayAsync(token);
    }
}
