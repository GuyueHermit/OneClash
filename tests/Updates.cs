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
        var release=ClientUpdate.Parse(Sign(),pub);
        Expect(release.Newer&&release.Notes=="测试"&&release.Url==ClientUpdate.Repository+"/releases/download/v2.0.0/OneClash-2.0.0-win-x64.exe",
            "signed release selects the right architecture and fixed download host");
        Expect(!ClientUpdate.Parse(Sign(ProductInfo.Version),pub).Newer&&!ClientUpdate.Parse(Sign("0.9.0"),pub).Newer,
            "updates never downgrade the client");
        foreach(string type in new[]{"win-x64-compat","win-arm64-compat"})
        {
            var zip=ClientUpdate.Parse(Sign(variant:type),pub,type);
            Expect(zip.Newer&&zip.Asset.Name=="OneClash-2.0.0-"+type+".zip","compatibility installs stay on signed "+type+" ZIP updates");
            await Reject(()=>Task.FromResult(ClientUpdate.Parse(Sign(variant:"win-x64-standalone"),pub,type)),"no switch back to a self-extracting EXE");
        }
        await Reject(()=>Task.FromResult(ClientUpdate.Parse(Sign(bad:true),pub)),"reject changed signatures");
        await Reject(()=>Task.FromResult(ClientUpdate.Parse(Sign())),"production key rejects other publishers");
        await Reject(()=>Task.FromResult(ClientUpdate.Parse(Sign("../2.0.0"),pub)),"reject malformed tag even when signed");
        await Reject(()=>Task.FromResult(ClientUpdate.Parse(Sign(variant:"linux-x64"),pub)),"reject wrong platform");
        var target=Path.Combine(vault.Root,"download.tmp");
        Task Send(byte[] data)=>ClientUpdate.Save(new MemoryStream(data),target,release.Asset,null,Ct);
        await Send(content);
        await Reject(()=>Send(content[..^1]),"reject truncated package");
        await Reject(()=>Send([..content,42]),"reject excess bytes");
        await Reject(()=>Send(new byte[content.Length]),"reject same-size corruption");
        Expect(File.ReadAllBytes(target).SequenceEqual(content)&&!Directory.GetFiles(vault.Root,"*.part").Any(),"only verified data becomes available");
        var stage=target+".new";
        File.WriteAllText(stage,"new");
        try {ClientUpdate.Replace(stage,target,_=>throw new InvalidOperationException());}
        catch(InvalidOperationException){}
        Expect(File.ReadAllBytes(target).SequenceEqual(content),"atomic update rolls back on failed relaunch");
        File.WriteAllText(stage,"updated");
        ClientUpdate.Replace(stage,target,path=>Expect(path==target&&File.ReadAllText(path)=="updated","atomic update targets the same executable path"));
    }
    static async Task CheckPublished(string? file)
    {
        var release=file==null?await ClientUpdate.Latest(Ct):ClientUpdate.Parse(File.ReadAllBytes(file));
        Expect(release.Version==ProductInfo.Version&&!release.Newer,"published manifest validates with embedded production public key");
        foreach(string variant in new[]{"win-x64","win-x64-standalone","win-arm64-standalone","win-x64-compat","win-arm64-compat"})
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
