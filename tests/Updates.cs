using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task CheckWebImport()
    {
        const string address="https://portal.invalid:8443/s/private/clash.yaml?format=a%2Bb&v=1";
        const string prefix="oneclash://install-config?url=";
        var raw=prefix+Uri.EscapeDataString(address)+"&name=OneVPN";
        var request=ImportLink.Parse(raw);
        Expect(request.Url==address&&request.Title=="OneVPN","OneVPN import decodes the nested HTTPS URL exactly once");
        Expect(ImportLink.Command(@"C:\Program Files\OneClash.exe")==@" ""C:\Program Files\OneClash.exe"" --uri ""%1""".Trim(),
            "protocol command quotes both the binary and URI");
        var sent=new TaskCompletionSource<ImportLink>(TaskCreationOptions.RunContinuationsAsynchronously);
        var id="OneClash.Test."+Guid.NewGuid().ToString("N");
        using var inbox=new LinkInbox(id,v=>sent.TrySetResult(v));
        Expect(await LinkInbox.Send(id,raw)&&await sent.Task.WaitAsync(TimeSpan.FromSeconds(3))==request,
            "a second launch forwards a link to the same-user named pipe");
        foreach(var invalid in new[]{"oneclash://other?url=https://example.invalid",prefix+"file:///example",raw+"&url=https://other.invalid",
            prefix+"https%3A%2F%2Fa%40b.example",prefix+"https://portal.invalid/%0d%0aheader",raw+"#fragment"})
            await Reject(()=>Task.FromResult(ImportLink.Parse(invalid)),"reject invalid web import without network access");
    }
    static async Task CheckManifest(byte[] signed,string pub)
    {
        int requests=0;
        Task<HttpResponseMessage> Interrupt(CancellationToken token)
        {
            requests++;
            if(requests==1)throw new HttpRequestException("connection reset");
            var response=new HttpResponseMessage{Content=new ByteArrayContent(requests==2?signed[..^1]:signed)};
            response.Content.Headers.ContentLength=signed.Length;
            return Task.FromResult(response);
        }
        var found=await ClientUpdate.FetchManifest(Interrupt,Ct);
        Expect(requests==3&&ClientUpdate.Parse(found,pub).Newer,"retry reset and early EOF, then require a valid signed manifest");
        requests=0;
        await Reject(()=>ClientUpdate.FetchManifest(_=>{requests++;throw new IOException();},Ct),"bounded manifest attempts");
        Expect(requests==3,"a failing manifest stops after two retries");
        requests=0;
        await Reject(()=>ClientUpdate.FetchManifest(_=>{requests++;throw new UserError("denied");},Ct),"refused update request");
        await Reject(()=>ClientUpdate.FetchManifest(_=>{requests++;return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.PartialContent));},Ct),"reject partial manifest");
        await Reject(()=>ClientUpdate.FetchManifest(_=>{requests++;return Task.FromResult(new HttpResponseMessage{Content=new ByteArrayContent(new byte[ClientUpdate.Limit+1])});},Ct),"reject oversized manifest");
        Expect(requests==3,"refused and invalid manifest responses do not retry");
        using var stop=new CancellationTokenSource();
        requests=0;
        try
        {
            await ClientUpdate.FetchManifest(_=>{requests++;stop.Cancel();throw new IOException();},stop.Token);
            throw new Exception("cancel ignored");
        }
        catch(OperationCanceledException){Expect(requests==1,"caller cancellation suppresses retries even on a simultaneous reset");}
    }
    static string NextClientVersion
    {
        get
        {
            var v=new Version(ProductInfo.Version);
            return new Version(v.Major,v.Minor,v.Build+1).ToString();
        }
    }
    static async Task CheckUpdates(Vault vault)
    {
        var content="this is only a non-executable test file"u8.ToArray();
        var digest=Convert.ToHexString(SHA256.HashData(content));
        using var key=RSA.Create(2048);
        var pub=Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        var next=NextClientVersion;
        byte[] Sign(string? version=null,bool bad=false,string variant=ClientUpdate.Variant)
        {
            version??=next;
            var suffix=variant.EndsWith("-compat")?"zip":"exe";
            var data=JsonSerializer.SerializeToUtf8Bytes(new{version,notes="测试",files=new[]{
                new{name=$"OneClash-{version}-{variant}.{suffix}",sha256=digest,size=content.Length}}});
            byte[] signature=key.SignData(data,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            if(bad)signature[0]^=1;
            return JsonSerializer.SerializeToUtf8Bytes(new{payload=data,signature});
        }
        await CheckManifest(Sign(),pub);
        ClientRelease Distribution(params string[] extra)
        {
            var packages=new[]{"win-x64-setup.exe","win-arm64-setup.exe","android-universal.apk",
                "android-arm64-v8a.apk","android-armeabi-v7a.apk","android-x86_64.apk"}.Concat(extra);
            var payload=JsonSerializer.SerializeToUtf8Bytes(new{version=next,notes="",files=packages.Select(n=>
                new{name=$"OneClash-{next}-"+n,sha256=digest,size=content.Length})});
            var signature=key.SignData(payload,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            return ClientUpdate.Parse(JsonSerializer.SerializeToUtf8Bytes(new{payload,signature}),pub);
        }
        Expect(PublishedInstallers(Distribution(),pub).Length==6,"default release serves both Windows and four OneVPN Android downloads");
        Expect(PublishedInstallers(Distribution("win-x64.exe","win-x64-standalone.exe","win-arm64-standalone.exe",
            "win-x64-compat.zip","win-arm64-compat.zip"),pub).Length==11,"complete legacy bridge remains verifiable");
        try{PublishedInstallers(Distribution("win-x64.exe"),pub);throw new Exception("partial legacy set accepted");}
        catch(InvalidDataException){Expect(true,"no accidental extra upload names");}
        var release=ClientUpdate.Parse(Sign(),pub);
        Expect(release.Newer&&release.Notes=="测试"&&release.Url==ClientUpdate.Repository+$"/releases/download/v{next}/OneClash-{next}-win-x64-setup.exe",
            "signed release selects the right architecture and fixed download host");
        Expect(!ClientUpdate.Parse(Sign(ProductInfo.Version),pub).Newer&&!ClientUpdate.Parse(Sign("0.9.0"),pub).Newer,
            "updates never downgrade the client");
        foreach(string type in new[]{"win-x64-compat","win-arm64-compat"})
        {
            var zip=ClientUpdate.Parse(Sign(variant:type),pub,type);
            Expect(zip.Newer&&zip.Asset.Name==$"OneClash-{next}-"+type+".zip","legacy updater can verify signed setup in "+type+" ZIP");
            await Reject(()=>Task.FromResult(ClientUpdate.Parse(Sign(variant:"win-x64-standalone"),pub,type)),"no switch back to a self-extracting EXE");
        }
        await Reject(()=>Task.FromResult(ClientUpdate.Parse(Sign(bad:true),pub)),"reject changed signatures");
        await Reject(()=>Task.FromResult(ClientUpdate.Parse(Sign())),"production key rejects other publishers");
        await Reject(()=>Task.FromResult(ClientUpdate.Parse(Sign("../2.0.1"),pub)),"reject malformed tag even when signed");
        await Reject(()=>Task.FromResult(ClientUpdate.Parse(Sign(variant:"linux-x64"),pub)),"reject wrong platform");
        var target=Path.Combine(vault.Root,"download.tmp");
        Task Send(byte[] data)=>ClientUpdate.Transfer((_,_)=>Task.FromResult(new HttpResponseMessage{Content=new ByteArrayContent(data)}),
            target,release.Asset,null,Ct);
        await Send(content);
        await Reject(()=>Send(content[..^1]),"reject truncated package");
        await Reject(()=>Send([..content,42]),"reject excess bytes");
        await Reject(()=>Send(new byte[content.Length]),"reject same-size corruption");
        Expect(File.ReadAllBytes(target).SequenceEqual(content)&&!Directory.GetFiles(vault.Root,"*.part").Any(),"only verified data becomes available");
        await CheckTransfers(target,release,content);
        string cache=Path.Combine(vault.Root,"updates");
        string Slot(string folderName,ClientRelease update,string? id=null)
        {
            string path=Directory.CreateDirectory(Path.Combine(cache,folderName,id??Guid.NewGuid().ToString("N"))).FullName;
            File.WriteAllBytes(Path.Combine(path,ClientUpdate.Manifest),update.Envelope);
            string exe=Path.Combine(path,update.Asset.Name);
            File.WriteAllBytes(exe,content);
            return exe;
        }
        var wrongVersion=Slot("2.1.0",release);
        Slot(next,release,"not-a-guid");
        Slot(next+".0",release);
        Slot(ProductInfo.Version,ClientUpdate.Parse(Sign(ProductInfo.Version),pub));
        Slot("3.0.0",ClientUpdate.Parse(Sign("3.0.0"),pub) with{Envelope=Sign("3.0.0",bad:true)});
        Slot("4.0.0",release with{Envelope=new byte[ClientUpdate.Limit+1]});
        Expect(await ClientUpdate.FindPending(vault,Ct,pub)==null,
            "offline recovery rejects stale, wrongly filed, oversized and unsigned cached manifests");
        var cached=Slot(release.Version,release);
        Expect(await ClientUpdate.FindPending(vault,Ct)==null,"cached update still requires the embedded publisher key");
        using(var blocked=new FileStream(cached,FileMode.Open,FileAccess.Read,FileShare.None))
            Expect(await ClientUpdate.FindPending(vault,Ct,pub)==null,"a locked installer cannot break desktop startup");
        var restored=await ClientUpdate.FindPending(vault,Ct,pub);
        Expect(restored?.File==cached&&restored.Value.Release.Version==release.Version&&
            restored.Value.Release.Envelope.SequenceEqual(release.Envelope),"restart restores the authenticated local installer without network I/O");
        var newer=Slot("2.2.0",ClientUpdate.Parse(Sign("2.2.0"),pub));
        Expect((await ClientUpdate.FindPending(vault,Ct,pub))?.File==newer,"choose the latest locally verified version");
        File.WriteAllBytes(newer,new byte[content.Length]);
        Expect((await ClientUpdate.FindPending(vault,Ct,pub))?.File==cached,"skip damaged newer entry and keep a verified update accessible");
        File.Move(cached,cached+".other");
        Expect(await ClientUpdate.FindPending(vault,Ct,pub)==null&&File.Exists(wrongVersion),
            "renamed package is ignored and recovery never deletes unknown files");
        using var stopped=new CancellationTokenSource();
        stopped.Cancel();
        try{await ClientUpdate.FindPending(vault,stopped.Token,pub);throw new Exception("cancel ignored");}
        catch(OperationCanceledException){Expect(true,"cancel recovery before shutdown");}
        var old=ClientUpdate.Parse(Sign("1.2.4",variant:"win-x64-standalone"),pub);
        Expect(!old.Newer,"stale signed feed is readable before the first setup release");
        await Reject(()=>Task.FromResult(ClientUpdate.Parse(Sign(next,variant:"win-x64-standalone"),pub)),
            "installed clients cannot install a future portable build");
        await Reject(()=>Task.FromResult(ClientUpdate.Parse(Sign(next,variant:"win-arm64-setup"),pub)),
            "refuse a setup intended for another processor");
        try {ClientUpdate.Parse(" <html>private contents"u8.ToArray(),pub);throw new Exception("HTML manifest accepted");}
        catch(UserError e){Expect(e.Message.Contains("网页")&&!e.Message.Contains("private"),"distinguish an HTML update response from a bad signature");}
    }
    // An ordinary release has two installers and four Android packages.
    // If legacy Windows aliases are requested, require the complete set.
    static UpdateFile[] PublishedInstallers(ClientRelease release,string? publicKey=null)
    {
        using var envelope=JsonDocument.Parse(release.Envelope);
        using var payload=JsonDocument.Parse(envelope.RootElement.GetProperty("payload").GetBytesFromBase64());
        var assets=payload.RootElement.GetProperty("files").EnumerateArray().Select(f=>new UpdateFile(
            f.GetProperty("name").GetString()!,f.GetProperty("size").GetInt64(),f.GetProperty("sha256").GetString()!)).ToArray();
        var windows=new List<string>{"win-x64-setup","win-arm64-setup"};
        if(assets.Length==11)windows.AddRange(["win-x64","win-x64-standalone","win-arm64-standalone","win-x64-compat","win-arm64-compat"]);
        var expected=windows.Select(v=>ClientUpdate.Parse(release.Envelope,publicKey,v).Asset.Name).ToList();
        foreach(string abi in new[]{"universal","arm64-v8a","armeabi-v7a","x86_64"})
            expected.Add($"OneClash-{release.Version}-android-{abi}.apk");
        if(assets.Length!=expected.Count||!expected.ToHashSet(StringComparer.Ordinal).SetEquals(assets.Select(a=>a.Name))||
            assets.Any(a=>a.Size<=0||a.Sha256.Length!=64||!a.Sha256.All(Uri.IsHexDigit)))
            throw new InvalidDataException("Incomplete package set or unexpected download name.");
        return assets;
    }
    static string ReleaseSourceRoot()
    {
        for(var directory=new DirectoryInfo(AppContext.BaseDirectory);directory!=null;directory=directory.Parent)
            if(File.Exists(Path.Combine(directory.FullName,"README.md"))&&File.Exists(Path.Combine(directory.FullName,"global.json")))
                return directory.FullName;
        throw new InvalidDataException("OneClash source root was not found for release documentation checks.");
    }
    static void CheckReleaseDocumentation()
    {
        var root=ReleaseSourceRoot();
        var version=ProductInfo.Version;
        var readme=File.ReadAllText(Path.Combine(root,"README.md"));
        var manifest=File.ReadAllText(Path.Combine(root,"src","app.manifest"));
        var project=File.ReadAllText(Path.Combine(root,"src","OneClash.csproj"));
        Expect(readme.Contains($"[下载 OneClash {version}](https://github.com/GuyueHermit/OneClash/releases/tag/v{version})"),
            "README download banner points at the current release");
        var links=Regex.Matches(readme,@"https://github\.com/GuyueHermit/OneClash/releases/download/v(\d+\.\d+\.\d+)/OneClash-(\d+\.\d+\.\d+)-([A-Za-z0-9._-]+)");
        Expect(links.Count>0&&links.All(m=>m.Groups[1].Value==version&&m.Groups[2].Value==version),
            "README installer and APK links match the current version");
        Expect(readme.Contains($"输出在 `artifacts\\{version}`。"),"README build output directory matches the current version");
        Expect(manifest.Contains($"version=\"{version}.0\"")&&project.Contains($"<Version>{version}</Version>"),
            "desktop manifest and project version match ProductInfo.Version");
    }
    static async Task CheckPublished(string? file)
    {
        var release=file==null?await ClientUpdate.Latest(Ct):ClientUpdate.Parse(File.ReadAllBytes(file));
        Expect(release.Version==ProductInfo.Version&&!release.Newer,"published manifest validates with embedded production public key");
        var assets=PublishedInstallers(release);
        if(file!=null)
        {
            foreach(var asset in assets)
            {
                using var input=File.OpenRead(Path.Combine(Path.GetDirectoryName(file)!,asset.Name));
                await ClientUpdate.Verify(input,asset,Ct);
                Expect(true,asset.Name+" matches the signed digest on disk");
            }
            return;
        }
        // Compare server-reported hashes to the signed feed. Never download
        // the installer matrix to verify publication over a metered VPN.
        using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(30),MaxResponseContentBufferSize=512*1024};
        http.DefaultRequestHeaders.UserAgent.ParseAdd("OneClash-Release-Check/"+ProductInfo.Version);
        var url="https://api.github.com/repos/GuyueHermit/OneClash/releases/tags/v"+release.Version;
        using var data=JsonDocument.Parse(await http.GetByteArrayAsync(url,Ct));
        var root=data.RootElement;
        Expect(root.GetProperty("tag_name").GetString()=="v"+release.Version&&
            !root.GetProperty("draft").GetBoolean()&&!root.GetProperty("prerelease").GetBoolean(),"release is public and stable");
        var published=root.GetProperty("assets").EnumerateArray().ToDictionary(a=>a.GetProperty("name").GetString()!,StringComparer.Ordinal);
        foreach(var asset in assets)
        {
            var entry=published[asset.Name];
            Expect(entry.GetProperty("state").GetString()=="uploaded"&&entry.GetProperty("size").GetInt64()==asset.Size&&
                string.Equals(entry.GetProperty("digest").GetString(),"sha256:"+asset.Sha256,StringComparison.OrdinalIgnoreCase),
                asset.Name+" matches the size and SHA-256 reported by GitHub");
        }
    }
}
