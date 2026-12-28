using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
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
    static async Task CheckUpdates(Vault vault)
    {
        var content="this is only a non-executable test file"u8.ToArray();
        var digest=Convert.ToHexString(SHA256.HashData(content));
        using var key=RSA.Create(2048);
        var pub=Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        byte[] Sign(string version="2.0.0",bool bad=false,string variant=ClientUpdate.Variant)
        {
            var suffix=variant.EndsWith("-compat")?"zip":"exe";
            var data=JsonSerializer.SerializeToUtf8Bytes(new{version,notes="测试",files=new[]{
                new{name=$"OneClash-{version}-{variant}.{suffix}",sha256=digest,size=content.Length}}});
            byte[] signature=key.SignData(data,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            if(bad)signature[0]^=1;
            return JsonSerializer.SerializeToUtf8Bytes(new{payload=data,signature});
        }
        await CheckManifest(Sign(),pub);
        var release=ClientUpdate.Parse(Sign(),pub);
        Expect(release.Newer&&release.Notes=="测试"&&release.Url==ClientUpdate.Repository+"/releases/download/v2.0.0/OneClash-2.0.0-win-x64-setup.exe",
            "signed release selects the right architecture and fixed download host");
        Expect(!ClientUpdate.Parse(Sign(ProductInfo.Version),pub).Newer&&!ClientUpdate.Parse(Sign("0.9.0"),pub).Newer,
            "updates never downgrade the client");
        foreach(string type in new[]{"win-x64-compat","win-arm64-compat"})
        {
            var zip=ClientUpdate.Parse(Sign(variant:type),pub,type);
            Expect(zip.Newer&&zip.Asset.Name=="OneClash-2.0.0-"+type+".zip","legacy updater can verify signed setup in "+type+" ZIP");
            await Reject(()=>Task.FromResult(ClientUpdate.Parse(Sign(variant:"win-x64-standalone"),pub,type)),"no switch back to a self-extracting EXE");
        }
        await Reject(()=>Task.FromResult(ClientUpdate.Parse(Sign(bad:true),pub)),"reject changed signatures");
        await Reject(()=>Task.FromResult(ClientUpdate.Parse(Sign())),"production key rejects other publishers");
        await Reject(()=>Task.FromResult(ClientUpdate.Parse(Sign("../2.0.0"),pub)),"reject malformed tag even when signed");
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
        Slot("2.0.0",release,"not-a-guid");
        Slot("2.0.0.0",release);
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
        await Reject(()=>Task.FromResult(ClientUpdate.Parse(Sign("2.0.0",variant:"win-x64-standalone"),pub)),
            "installed clients cannot install a future portable build");
        await Reject(()=>Task.FromResult(ClientUpdate.Parse(Sign("2.0.0",variant:"win-arm64-setup"),pub)),
            "refuse a setup intended for another processor");
        try {ClientUpdate.Parse(" <html>private contents"u8.ToArray(),pub);throw new Exception("HTML manifest accepted");}
        catch(UserError e){Expect(e.Message.Contains("网页")&&!e.Message.Contains("private"),"distinguish an HTML update response from a bad signature");}
    }
    static async Task CheckPublished(string? file)
    {
        var release=file==null?await ClientUpdate.Latest(Ct):ClientUpdate.Parse(File.ReadAllBytes(file));
        Expect(release.Version==ProductInfo.Version&&!release.Newer,"published manifest validates with embedded production public key");
        foreach(string variant in new[]{"win-x64-setup","win-arm64-setup","win-x64","win-x64-standalone","win-arm64-standalone","win-x64-compat","win-arm64-compat"})
        {
            var selected=ClientUpdate.Parse(release.Envelope,null,variant);
            using var http=new HttpClient{Timeout=TimeSpan.FromMinutes(6)};
            using var input=file==null?await http.GetStreamAsync(selected.Url):File.OpenRead(Path.Combine(Path.GetDirectoryName(file)!,selected.Asset.Name));
            using var temp=new MemoryStream();
            await input.CopyToAsync(temp);temp.Position=0;
            await ClientUpdate.Verify(temp,selected.Asset,Ct);
            Expect(true,variant+" resolves to matching signed package");
        }
    }
}
