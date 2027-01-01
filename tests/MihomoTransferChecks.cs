using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

// Synthetic HTTP messages only. No alternate URL, trust root or network switch
// enters the product. Actual downloads are exercised separately by --compatibility.
internal static partial class Program
{
    sealed class ReleaseFeed(Func<Uri,int,HttpResponseMessage> reply):HttpMessageHandler
    {
        public readonly List<Uri> Requests=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if(request.Method!=HttpMethod.Get||request.Headers.Authorization!=null||request.Headers.Range!=null)
                throw new InvalidOperationException("Unexpected release request");
            var uri=request.RequestUri!;
            Requests.Add(uri);
            return Task.FromResult(reply(uri,Requests.Count));
        }
    }

    static async Task<int> CheckTransfers(Vault vault,string? archives=null)
    {
        int start=passed;
        var factory=MihomoLock.Factory;
        byte[] bytes=[3,7,1,5,9,11];
        var b=factory.Release with{Tag="v321.9.12345",Commit=new string('a',40),Size=bytes.Length,
            Sha256=Convert.ToHexStringLower(SHA256.HashData(bytes)),AssetId=999};
        var c=b with{Tag="v321.10.0",Commit=new string('b',40),AssetId=1001};
        static HttpResponseMessage Binary(byte[] data)=>new(HttpStatusCode.OK){Content=new ByteArrayContent(data)};
        static HttpResponseMessage Text(string s)=>Binary(Encoding.UTF8.GetBytes(s));
        static HttpResponseMessage Move(string value)=>new(HttpStatusCode.Found){Headers={Location=new(value,UriKind.RelativeOrAbsolute)}};
        static string Release(EngineRelease r)=>JsonSerializer.Serialize(new
        {
            tag_name=r.Tag,id=808,url=EngineRelease.Api+"/releases/808",html_url=r.Page,draft=false,prerelease=false,
            future=new{format=5},
            assets=new[]{new{name=r.Asset,size=r.Size,id=r.AssetId,state="uploaded",digest="sha256:"+r.Sha256,
                url=EngineRelease.Api+"/releases/assets/"+r.AssetId,browser_download_url=r.Link(r.Asset),future=9}}
        });
        static string Commit(EngineRelease r)=>JsonSerializer.Serialize(new{sha=r.Commit,url=EngineRelease.Api+"/commits/"+r.Commit,extra=true});
        static async Task<EngineRelease> Query(string body,string commit,string? target=null)
        {
            using var client=new HttpClient(new ReleaseFeed((uri,n)=>Text(n==1?body:commit)));
            return await EngineStore.ReadOfficial(client,target,Ct);
        }
        string good=Release(b),commit=Commit(b);
        Expect(await Query(good,commit)==b,"T02 authenticated schema accepts future stable versions and optional fields");
        var advance=new ReleaseFeed((uri,n)=>Text(n switch{1=>Release(c),2=>Commit(c),3=>good,4=>commit,_=>throw new Exception()}));
        using(var client=new HttpClient(advance))
        {
            Expect(await EngineStore.ReadOfficial(client,null,Ct)==c&&await EngineStore.ReadOfficial(client,b.Tag,Ct)==b&&
                advance.Requests.Select(u=>u.AbsoluteUri).SequenceEqual(new[]{"/releases/latest","/commits/"+c.Tag,
                    "/releases/tags/"+b.Tag,"/commits/"+b.Tag}.Select(x=>EngineRelease.Api+x)),
                "T02 latest C does not substitute for the previously selected B");
        }
        foreach(string tag in new[]{"v1.2.3-beta","v1.02.3","1.2.3","v1.2.3\n","v1.2.3/..","v1.2.100000"})
            await Reject(()=>Query(good,commit,tag),"T02 reject noncanonical or ambiguous release tag");
        foreach(var (from,to) in new (string,string)[]{
            ("\"draft\":false","\"draft\":true"),("\"prerelease\":false","\"prerelease\":true"),
            ("\"id\":808","\"id\":808,\"id\":808"),("\"id\":808","\"id\":\"808\""),
            ("\"tag_name\":","\"unknown\":"), ("\"uploaded\"","\"draft\""),("\"digest\":","\"lost\":"),
            ("sha256:","sha1:"),("MetaCubeX/mihomo","elsewhere/repo"),(b.Asset,"unknown.zip"),
            (b.Link(b.Asset),"https://example.invalid/a.zip"),("\"size\":6","\"size\":999999999"),
            ("\"id\":999","\"id\":998"),("\"assets\":[","\"assets\":[{\"name\":\""+b.Asset+"\"},")})
        {
            string changed=good.Replace(from,to);
            if(changed==good)throw new Exception("Missing release fixture field");
            await Reject(()=>Query(changed,commit),"T02 reject inconsistent "+from.Split(':')[0]);
        }
        await Reject(()=>Query(Release(c),Commit(c),b.Tag),"T02 withdrawn tag cannot be replaced by a different stable release");
        await Reject(()=>Query(good,commit.Replace("api.github.com","example.invalid")),"T02 reject commit from another origin");
        await Reject(()=>Query("{",commit),"T02 reject broken metadata");
        await Reject(()=>Query("{}",commit),"T02 reject empty success");
        foreach(var status in new[]{HttpStatusCode.Forbidden,HttpStatusCode.TooManyRequests,HttpStatusCode.Gone,HttpStatusCode.NotFound,
            HttpStatusCode.ServiceUnavailable,HttpStatusCode.Redirect})
        {
            var limited=new ReleaseFeed((uri,n)=>new(status){Headers={RetryAfter=new RetryConditionHeaderValue(TimeSpan.FromSeconds(55))}});
            using var client=new HttpClient(limited);
            await Reject(()=>EngineStore.ReadOfficial(client,null,Ct),"T02 explicit upstream error "+status);
            Expect(limited.Requests.Count==1,"T02 no busy retry or metadata redirect");
        }
        foreach(string destination in new[]{"http://github.com/path","https://github.com/someone/other",
            "https://release-assets.githubusercontent.com.example.invalid/file","https://user@objects.githubusercontent.com/file",
            "https://objects.githubusercontent.com:8443/file","/relative","https://objects.githubusercontent.com/file#fragment"})
        {
            var unsafeMove=new ReleaseFeed((_,_)=>Move(destination));
            using var client=new HttpClient(unsafeMove);
            using var target=new MemoryStream();
            await Reject(()=>EngineStore.ReadArchive(client,b,target,null,Ct),"T02 deny untrusted release redirect");
            Expect(unsafeMove.Requests.Count==1&&target.Length==0,"T02 no request to a refused destination");
        }
        const string cdn="https://release-assets.githubusercontent.com/fixture";
        var redirects=new ReleaseFeed((_,_)=>Move(cdn));
        using(var client=new HttpClient(redirects))
        using(var target=new MemoryStream())
        {
            await Reject(()=>EngineStore.ReadArchive(client,b,target,null,Ct),"T02 bounded CDN redirect chain");
            Expect(redirects.Requests.Count==4,"T02 redirect bound");
        }
        var retry=new ReleaseFeed((_,n)=>n switch
        {
            1=>new(HttpStatusCode.BadGateway),
            2 or 4=>Move(cdn),
            3=>new(HttpStatusCode.OK){Content=new ByteArrayContent([0,0,0]){Headers={ContentLength=b.Size}}},
            5=>Binary(bytes),
            _=>throw new Exception("Unbounded retry")
        });
        using(var client=new HttpClient(retry))
        using(var output=new MemoryStream())
        {
            var progress=new List<double>();
            await EngineStore.ReadArchive(client,b,output,new ImmediateProgress(progress.Add),Ct);
            Expect(output.ToArray().SequenceEqual(bytes)&&progress.SequenceEqual([0,.5,0,1])&&
                retry.Requests[0].AbsoluteUri==b.Link(b.Asset)&&retry.Requests[3].AbsoluteUri==b.Link(b.Asset),
                "T02 retry 502 and cut body from byte zero with bounded progress");
        }
        var badBody=new ReleaseFeed((_,_)=>new(HttpStatusCode.OK){Content=new ByteArrayContent(bytes){Headers={ContentRange=new(0,5,6)}}});
        using(var client=new HttpClient(badBody))
        using(var output=new MemoryStream())
        {
            await Reject(()=>EngineStore.ReadArchive(client,b,output,null,Ct),"T02 200 with Content-Range rejected");
            Expect(badBody.Requests.Count==1&&output.Length==0,"T02 do not append a mismatched range");
        }
        using(var cancel=new CancellationTokenSource())
        using(var client=new HttpClient(new ReleaseFeed((_,_)=>Binary(bytes))))
        using(var output=new MemoryStream())
        {
            try{await EngineStore.ReadArchive(client,b,output,new ImmediateProgress(_=>cancel.Cancel()),cancel.Token);
                throw new Exception("Ignored cancellation");}
            catch(OperationCanceledException)when(cancel.IsCancellationRequested){Expect(true,"T02 cancellation does not enter another transfer");}
        }
        await Reject(()=>{EngineStore.CheckCapacity(8*1024*1024+5,b.Size);return Task.CompletedTask;},"T02 low capacity before writing");
        EngineStore.CheckCapacity(8*1024*1024+6,b.Size);
        await Reject(()=>{(b with{Arch="unsupported"}).Check();return Task.CompletedTask;},"T02 reject mismatched architecture");
        await CheckLocalArchives(vault,b);
        await CheckDesktopRepair(new Vault(Path.Combine(vault.Root,"desktop-repair")));
        await CheckEngineLease(new Vault(Path.Combine(vault.Root,"transfer-leases")));
        if(archives!=null)
        {
            var previous=ReplayKits().SingleOrDefault(k=>k!=MihomoLock.Factory);
            if(previous==null||WindowsIntegration.IsAdministrator)return 2;
            string source=Path.Combine(archives,"mihomo-"+previous.Release.Tag,previous.Release.Asset);
            if(!File.Exists(source))return 2;
            var verified=new Vault(Path.Combine(vault.Root,"verified-archive"));
            var store=new EngineStore(verified);
            var kit=await Replay(store,previous.Release,source,Ct);
            var jobs=await Task.WhenAll(store.Import(kit.Release,source,Ct),store.Import(kit.Release,source,Ct));
            Expect(jobs.All(pkg=>pkg==kit)&&!Directory.EnumerateDirectories(store.Root,"install-*").Any(),
                "T02 concurrent official imports leave a single verified package");
            string path=Path.Combine(store.Root,kit.Release.Key);
            using(var held=await store.Lock(kit,Ct))
            {
                await Reject(()=>store.Remove(kit,Ct),"T02 removal cannot partially detach a used image");
                Expect(File.Exists(held.Exe)&&File.Exists(Path.Combine(path,"package.json")),"T02 live receipt and EXE still paired");
            }
            using(var cancelled=new CancellationTokenSource())
            {
                cancelled.Cancel();
                try{await store.Remove(kit,cancelled.Token);throw new Exception("Removed cancelled package");}
                catch(OperationCanceledException){Expect(Directory.Exists(path),"T02 cancelled cleanup preserves package");}
            }
            await store.Remove(kit,Ct);
            Expect(!Directory.Exists(path)&&!Directory.EnumerateDirectories(store.Root,"install-*").Any()&&
                store.IdentifyArchive(source)==kit.Release,"T02 retired image gone, independent offline receipt preserved");
            Expect(await store.Import(kit.Release,source,Ct)==kit,"T02 successful offline reimport after cleanup");
            string exe=Path.Combine(path,"mihomo.exe");
            File.WriteAllBytes(exe,[0,1,2]);
            await Reject(async ()=>{using var unused=await store.Lock(kit,Ct);},"T02 damaged desktop executable cannot be opened");
            Expect(await store.Import(kit.Release,source,Ct)==kit&&MihomoEvidence.FileHash(exe)==kit.Digest,
                "T02 same verified ZIP restores damaged desktop executable");
            await CheckInterruptedTrial(verified,new Vault(Path.Combine(vault.Root,"port-trial-reopen")),kit);
        }
        Console.WriteLine($"PASS {passed-start} offline update checks");
        return 0;
    }

    // Simulate termination at the durable port reservation by reopening an
    // exact copy of the DPAPI file in a second, isolated test vault. Also
    // exercise the normal in-process fallback using the same two real kits.
    static async Task CheckInterruptedTrial(Vault vault,Vault restart,EnginePackage kit)
    {
        using var time=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct=time.Token;
        var factory=MihomoLock.Factory;
        using var a=new LocalServer();using var b=new LocalServer();using var direct=new LocalServer();
        using var feed=new LocalServer{Body=RouteFeed(a,b,"AB")};
        var prefs=OfficialPreferences(direct) with{FixedPort=false};
        var profile=OfficialRemote(feed);
        vault.Save(new ClientState{Settings=prefs}.Put(profile,true));
        var visit=EngineVisit.Seen(Transport.Local,false,factory);

        async Task Verify(Client owner,string stage)
        {
            Expect(owner.Runtime is CoreSession live&&live.Package==factory&&await live.Healthy(owner.Prefs.Port,ct)&&
                owner.State.LastEngine==visit&&owner.Engines.Default is {Trial:false,Pending:false}&&
                owner.Engines.Default.Artifact==factory&&owner.Active?.Id==profile.Id&&
                owner.Active.Selection["Main"]==profile.Selection["Main"],"T01 "+stage+" factory role and selection verified");
            Expect(await RouteRequest(owner.Prefs.Port,direct,stage)&&b.Seen.TryDequeue(out var receipt)&&receipt==stage&&
                a.Seen.IsEmpty&&direct.Seen.IsEmpty&&feed.SubscriptionRequests==1,
                "T01 "+stage+" only B received the first request, frozen feed unchanged");
        }

        await using(var app=new Client(vault,new FakeInternet()))
        {
            await app.Initialize();
            await app.CacheRules(app.Active!,ct);
            feed.Unavailable=true;
            await app.Connect(ct);
            await Verify(app,"before-trial");
            await app.Disconnect();
            await app.UseEngine(kit,false,ct);
            using var busy=new System.Net.Sockets.TcpListener(IPAddress.Loopback,prefs.Port){ExclusiveAddressUse=true};
            busy.Start();
            bool interrupted=false;
            app.AfterPortSave=async session=>
            {
                app.AfterPortSave=null;
                var provisional=vault.Load();
                Expect(session is CoreSession candidate&&candidate.Package==kit&&
                    await candidate.Healthy(provisional.Settings.Port,ct)&&provisional.Settings.Port!=prefs.Port&&
                    provisional.Engines?.Default is {Pending:true,Trial:true} trial&&trial.Artifact==kit&&
                    trial.RollbackArtifact==factory&&provisional.LastEngine==visit,
                    "T01 provisional port records a live but unconfirmed candidate");
                File.Copy(vault.Data,restart.Data);
                await session.DisposeAsync();
                interrupted=true;
            };
            await app.Connect(ct);
            Expect(interrupted&&app.Prefs.Port!=prefs.Port&&app.PortChanges==1,"T01 interruption commits only the recovered port");
            await Verify(app,"worker-exit");
            await app.Disconnect();
        }
        await using var reopened=new Client(restart,new FakeInternet());
        await reopened.Initialize();
        Expect(reopened.Engines.Default is {Trial:false,Pending:false}&&reopened.Engines.Default.Artifact==factory&&
            restart.Load().LastEngine==visit,"T01 interrupted trial reverts before a new process can run");
        await reopened.Connect(ct);
        await Verify(reopened,"recovered-process");
        await reopened.Disconnect();
    }

    static async Task CheckDesktopRepair(Vault vault)
    {
        var store=new EngineStore(vault);
        var factory=MihomoLock.Factory;
        if(WindowsIntegration.IsAdministrator)
        {
            await Reject(()=>store.RepairFactory(Ct),"T02 administrator cannot repair desktop files");
            return;
        }
        string path;
        using(var held=await store.Lock(factory,Ct))path=held.Exe;
        var dir=Path.GetDirectoryName(path)!;
        var record=Path.Combine(dir,"package.json");
        byte[] original=File.ReadAllBytes(record);
        byte[] torn=[1,2,3];
        bool Damaged()=>File.ReadAllBytes(path).SequenceEqual(torn);
        File.WriteAllBytes(path,torn);
        await Reject(async ()=>{using var denied=await store.Lock(factory,Ct);},"T02 launch refuses a damaged factory image");
        using(var cancel=new CancellationTokenSource())
        {
            cancel.Cancel();
            try{await store.RepairFactory(cancel.Token);throw new Exception("Repaired after cancellation");}
            catch(OperationCanceledException){Expect(Damaged(),"T02 cancelled factory repair preserves original bytes");}
        }
        string unknown=Path.Combine(dir,"unknown.dat");
        File.WriteAllBytes(unknown,torn);
        await Reject(()=>store.RepairFactory(Ct),"T02 factory repair refuses an unrelated file");
        Expect(File.ReadAllBytes(unknown).SequenceEqual(torn)&&Damaged(),"T02 foreign files remain intact");
        File.Delete(unknown);
        using(File.Open(record,FileMode.Open,FileAccess.Read,FileShare.Read))
            await Reject(()=>store.RepairFactory(Ct),"T02 factory repair respects a live receipt lock");
        using(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None))
            await Reject(()=>store.RepairFactory(Ct),"T02 factory repair respects a live binary lock");
        Expect(Damaged(),"T02 lock conflict cannot replace the damaged image");
        File.WriteAllBytes(record,original[..5]);
        await Reject(()=>store.RepairFactory(Ct),"T02 two damaged halves do not prove ownership");
        Expect(Damaged()&&File.ReadAllBytes(record).SequenceEqual(original[..5]),"T02 no partial repair without ownership");
        File.WriteAllBytes(record,original);
        await using var client=new Client(vault,new FakeInternet());
        var before=client.State;
        await client.RepairFactory(Ct);
        Expect(MihomoEvidence.FileHash(path)==factory.Digest&&client.State==before,"T02 offline repair and isolated self-test preserve user choices");
        var witness=new DateTime(2023,1,2,0,0,0,DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path,witness);
        File.SetLastWriteTimeUtc(record,witness);
        await store.RepairFactory(Ct);
        Expect(File.GetLastWriteTimeUtc(path)==witness&&File.GetLastWriteTimeUtc(record)==witness,"T02 healthy image and receipt are never rewritten");
        File.WriteAllText(record,"{}");
        await Reject(()=>store.RepairFactory(Ct),"T02 conflicting receipt cannot be overwritten");
        Expect(File.ReadAllText(record)=="{}","T02 conflicting receipt preserved");
        foreach(int size in new[]{5,0,-1})
        {
            if(size<0)File.Delete(record);else File.WriteAllBytes(record,original[..size]);
            await store.RepairFactory(Ct);
            Expect(File.ReadAllBytes(record).SequenceEqual(original)&&File.GetLastWriteTimeUtc(path)==witness,
                "T02 valid executable witnesses a torn or missing receipt "+size);
        }
        File.Delete(path);
        await store.RepairFactory(Ct);
        using var locked=await store.Lock(factory,Ct);
        Expect(locked.Exe==path&&MihomoEvidence.FileHash(path)==factory.Digest&&!Directory.EnumerateDirectories(store.Root,"install-*").Any(),
            "T02 missing executable recovered without leftover stages");
    }

    static async Task CheckLocalArchives(Vault parent,EngineRelease mock)
    {
        if(WindowsIntegration.IsAdministrator)
        {
            // Elevated callers cannot import desktop files. Never change a
            // machine's privileges in order to test the ordinary-user store.
            await Reject(()=>new EngineStore(parent).Import(mock,"unused",Ct),"T02 administrator cannot import desktop archives");
            return;
        }
        var vault=new Vault(Path.Combine(parent.Root,"offline-archives"));
        var store=new EngineStore(vault);
        Directory.CreateDirectory(store.Root);
        var factory=MihomoLock.Factory;
        using var live=await store.Lock(factory,Ct);
        string expected="mihomo-windows-"+ProductInfo.CoreAsset+".exe";
        string archive=Path.Combine(vault.Root,mock.Asset);
        await File.WriteAllBytesAsync(archive,[3,7,1,5,9,11]);
        await Reject(()=>store.Import(mock,archive,Ct),"T02 self-computed archive hash never establishes trust");
        Vault.Write(store.TrustPath(mock),mock);
        Expect(store.IdentifyArchive(archive)==mock,"T02 offline import resolves only an existing exact receipt");
        await Reject(()=>store.Import(mock with{AssetId=mock.AssetId+1},archive,Ct),"T02 same tag with replaced asset ID");
        await File.WriteAllBytesAsync(archive,[3,7,1,5,9,12]);
        await Reject(()=>store.Import(mock,archive,Ct),"T02 same name and size with different bytes");
        // Stop at the static archive/source checks, before any process exists.
        foreach(string issue in new[]{"invalid","non-pe","traversal","link","junction","duplicate","other","empty","ratio"})
        {
            using var body=new MemoryStream();
            if(issue=="invalid")body.WriteByte(42);
            else using(var zip=new ZipArchive(body,ZipArchiveMode.Create,true))
            {
                string name=issue switch{"traversal"=>"../"+expected,"other"=>"other.exe",_=>expected};
                var item=zip.CreateEntry(name);
                item.ExternalAttributes=issue switch{"link"=>unchecked((int)0xa1ff0000),"junction"=>1024,_=>0};
                using(var stream=item.Open())
                {
                    if(issue!="empty")stream.Write(new byte[issue=="ratio"?262144:250]);
                }
                if(issue=="duplicate")zip.CreateEntry(name);
            }
            byte[] file=body.ToArray();
            var receipt=mock with{Sha256=Convert.ToHexStringLower(SHA256.HashData(file)),Size=file.Length};
            Vault.Write(store.TrustPath(mock),receipt);
            await File.WriteAllBytesAsync(archive,file);
            try{await store.Import(receipt,archive,Ct);throw new Exception("Accepted invalid "+issue);}
            catch(Exception error)when(error is UserError or InvalidDataException or BadImageFormatException)
            {
                Expect(!Directory.Exists(Path.Combine(store.Root,receipt.Key))&&!File.Exists(Path.Combine(store.Root,expected))&&
                    !Directory.EnumerateDirectories(store.Root,"install-*").Any(),"T02 refuse "+issue+" with clean staging");
            }
        }
        using var locked=await store.Lock(factory,Ct);
        Expect(locked.Exe==live.Exe&&File.Exists(live.Exe),"T02 original verified image remains available after negative controls");
    }
}
