using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using OneClash.Engine;
using OneClash.SetupLab;

namespace OneClash.Tests;

internal static partial class Program
{
    // The caller supplies a copy of the already frozen desktop + service.
    // No fixture for release B is opened on the online path. No SCM, actual
    // registry proxy, external business endpoint or elevated process is used.
    static async Task<int> FrozenUpgrade(Vault vault,string source,string output)
    {
        bool online=source=="online"||source.StartsWith("official:",StringComparison.Ordinal);
        string? requested=source.StartsWith("official:",StringComparison.Ordinal)?source[9..]:null;
        if(requested!=null&&!EngineRelease.ValidTag(requested))return 1;
        if(Directory.Exists(output)&&Directory.EnumerateFileSystemEntries(output).Any())return 1;
        string root=AppContext.BaseDirectory;
        var before=new Dictionary<string,string>(StringComparer.Ordinal);
        var events=new List<object>();
        var started=DateTimeOffset.UtcNow;
        string run=Guid.NewGuid().ToString("N");
        var code=Environment.GetEnvironmentVariable("ONECLASH_CODE_SHA");
        var diff=Environment.GetEnvironmentVariable("ONECLASH_DIFF_SHA");
        Directory.CreateDirectory(output);
        var dest=Path.Combine(output,"frozen-windows.json");
        var files=new[]{"OneClash.exe","OneClash.dll","OneClash.TunnelHost.exe","OneClash.TunnelHost.dll","OneClash.Tests.dll"};
        var timer=Stopwatch.StartNew();
        var factory=MihomoLock.Factory;
        EnginePackage? package=null;
        var disk=new List<object>();
        var store=new EngineStore(vault);
        void SampleDisk(string phase)
        {
            // Only the test vault. Installer, pinned inputs and the independent
            // service store are measured separately and are not subtracted here.
            Sizes Image(EnginePackage p)=>Meter.MeasureTree(Path.Combine(store.Root,p.Release.Key));
            var a=Image(factory);
            var b=package==null?null:Image(package);
            var total=Meter.MeasureTree(vault.Root);
            var engines=Meter.MeasureTree(store.Root);
            Expect(a.Files==2&&(b==null||b.Files==2)&&total.Logical>=engines.Logical&&
                engines.Logical>=a.Logical+(b?.Logical??0),phase+" installed image accounting");
            disk.Add(new{phase,total,engines,factory=a,candidate=b});
        }
        static string Digest(string path)
        {
            using var f=File.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(f));
        }
        var held=new List<FileStream>();
        int requests=0;
        Dictionary<string,string> Images()=>files.ToDictionary(file=>file,file=>Digest(Path.Combine(root,file)));
        void Record(int exit,string? reason=null)
        {
            var after=files.Where(f=>File.Exists(Path.Combine(root,f))).ToDictionary(f=>f,f=>Digest(Path.Combine(root,f)));
            var state=new{run,code,diff,started,recorded=DateTimeOffset.UtcNow,platform="windows",abi=EngineRelease.Architecture,
                mode="local",scope="isolated Client API, no installed UI or SCM",source=online?"official-stable":"offline-replay",requested,
                before,after,factory,package,events,disk,requests,elapsedMs=timer.ElapsedMilliseconds,exit,reason};
            File.WriteAllText(dest+"."+run,JsonSerializer.Serialize(state,new JsonSerializerOptions{WriteIndented=true}));
            File.Move(dest+"."+run,dest,true);
        }
        try
        {
            Record(2);
            if(!MihomoEvidence.Digest(code,40)||!MihomoEvidence.Digest(diff)){Record(2,"source-missing");return 2;}
            if(online&&File.Exists(Path.Combine(root,"fixtures","previous.json")))throw new InvalidDataException("fixture entered freeze");
            if(files.Any(f=>!File.Exists(Path.Combine(root,f)))){Record(2,"host-files-missing");return 2;}
            foreach(var f in files)held.Add(File.Open(Path.Combine(root,f),FileMode.Open,FileAccess.Read,FileShare.Read));
            before=Images();
            using var time=new CancellationTokenSource(TimeSpan.FromMinutes(12));
            var ct=time.Token;
            using var a=new LocalServer();using var b=new LocalServer();using var forbidden=new LocalServer();
            using var allowed=new LocalServer();
            using var feed=new LocalServer{Body=RouteFeed(a,b,"AB")};
            using var rule=new LocalServer{Binary=Convert.FromBase64String(RuleMirrors["onevpn-geosite-cn"])};
            var prefs=OfficialPreferences(forbidden) with{Mode=Routing.Rule,UpdateViaProxy=false};
            var profile=OfficialRemote(feed);
            using var main=new LocalServer{Body=profile.Body.Replace("rules: ['MATCH,Main']",$$"""
                rule-providers:
                  Domestic: {type: http, behavior: domain, format: mrs, url: '{{rule.Url}}/subscription', proxy: DIRECT, interval: 86400}
                rules: ['RULE-SET,Domestic,DIRECT','MATCH,Main']
                """)};
            vault.Save(new ClientState{Settings=prefs});
            string pin=Node.SourceKey("Lab","B");
            var imported=await SubscriptionSource.Download(profile with{Url=main.Url+"/subscription",Body="",
                Stars=[pin],UpdateMinutes=0,UserAgent="OneClash-Lab/1",Overrides=[new("DST-PORT",allowed.Port.ToString(),"DIRECT")]},false,true,ct);
            Expect(imported.Body.Contains("format: mrs"),"real binary declaration in the one subscription");
            void Quiet()
            {
                requests=main.Requests+feed.Requests+rule.Requests-3;
                Expect(requests==0&&main.Requests==1&&feed.Requests==1&&rule.Requests==1,
                    "no subscription, provider or rule mirror re-acquisition");
            }
            async Task Verify(Client client,string id,EnginePackage expected)
            {
                var live=(CoreSession)client.Runtime!;
                var who=live.Identity;
                using var child=Process.GetProcessById(live.ProcessId);
                string actual=Digest(child.MainModule!.FileName!);
                Expect(live.Package==expected&&actual==expected.Digest&&await live.Healthy(prefs.Port,ct)&&who==live.Identity,
                    id+" controller, executable and TCP/UDP listener owner");
                Expect(await RouteRequest(prefs.Port,forbidden,id)&&b.Seen.TryDequeue(out var hit)&&hit==id&&
                    a.Seen.IsEmpty&&forbidden.Seen.IsEmpty,id+" first request received only by the selected member");
                Expect(await RouteRequest(prefs.Port,allowed,id+"-direct")&&allowed.Seen.TryDequeue(out var permitted)&&
                    permitted==id+"-direct",id+" separate personal DIRECT rule");
                var state=vault.Load();
                Expect(state.Profiles.Count==1&&state.Active is {} active&&active.Id==imported.Id&&active.Body==imported.Body&&
                    active.Url==imported.Url&&active.UserAgent==imported.UserAgent&&active.UpdateMinutes==0&&active.ETag==imported.ETag&&
                    active.Selection["Main"]==pin&&active.Stars.SequenceEqual([pin])&&active.Overrides.SequenceEqual(imported.Overrides)&&
                    active.RuleSnapshot?.Files?["Domestic"].Bytes.SequenceEqual(rule.Binary!)==true,id+" encrypted profile, preferences and original binary");
                Quiet();
                SampleDisk(id);
                events.Add(new{id,pid=live.ProcessId,version=live.Package.Release.Tag,actual,archive=live.Package.Release.Sha256,
                    who.Generation,live.ConfigDigest,received="B",personal="DIRECT",elapsedMs=timer.ElapsedMilliseconds});
                Record(2);
            }
            await using(var client=new Client(vault,new FakeInternet()))
            {
                await client.Initialize();
                await client.Import(imported,true,ct);
                await client.CacheRules(client.Active!,ct);
                main.Unavailable=feed.Unavailable=rule.Unavailable=true;
                Quiet();
                await client.Connect(ct);
                await Verify(client,"01-before",factory);
                int first=client.Runtime!.ProcessId;
                if(online)
                {
                    var release=await store.Discover(requested,ct);
                    if(requested!=null&&requested!=release.Tag)throw new InvalidDataException("different upstream release");
                    if(release.Tag==factory.Release.Tag)
                    {Record(2,"no-distinct-stable-release");return 2;}
                    if(Version.Parse(release.Tag[1..])<=Version.Parse(factory.Release.Tag[1..]))
                        throw new InvalidDataException("older stable");
                    var progress=new List<double>();
                    package=await store.Download(release,new ImmediateProgress(progress.Add),ct);
                    Expect(progress.Count>0&&progress[^1]==1&&progress.SequenceEqual(progress.Order()),"complete verified transfer");
                }
                else
                {
                    var other=ReplayKits().SingleOrDefault(k=>k.Release.Tag!=factory.Release.Tag);
                    if(other==null){Record(2,"no-distinct-replay");return 2;}
                    var archive=Path.Combine(source,"mihomo-"+other.Release.Tag,other.Release.Asset);
                    if(!File.Exists(archive)){Record(2,"missing-archive");return 2;}
                    package=await Replay(store,other.Release,archive,ct);
                }
                await client.AddEngine(package,ct);
                Expect(client.Runtime.ProcessId==first&&client.EngineFor(client.Active)==factory,"download does not activate");
                await client.UseEngine(package,false,ct);
                Expect(client.Engines.Default.Pending&&client.Runtime.ProcessId==first&&client.EngineFor(client.Active)==factory,
                    "queued selection separate from live role");
                var diagnostic=await LocalReport.Inspect(client,null,ct);
                Expect(diagnostic.Items.Any(row=>row.Test=="配置检查"&&row.Passed==true&&row.Detail.Contains(factory.Release.Tag))&&
                    diagnostic.Items.Any(row=>row.Topic==CheckTopic.Core&&row.Passed==true&&row.Detail.Contains(factory.Release.Tag))&&
                    !diagnostic.Items.Any(row=>row.Detail.Contains(package.Release.Tag))&&client.Runtime.ProcessId==first,
                    "diagnostics stay with the live, verified artifact while an update is pending");
                await Verify(client,"02-queued",factory);
                await client.UseEngine(package,true,ct);
                Expect(client.Runtime.ProcessId!=first&&client.Engines.Default.CanRollback,"explicit live switch retained original role");
                await Verify(client,"03-switch",package);
                await client.Disconnect();
            }
            await using(var client=new Client(vault,new FakeInternet()))
            {
                await client.Initialize();await client.Connect(ct);
                await Verify(client,"04-reopen",package!);
                var old=(CoreSession)client.Runtime!;
                int pid=old.ProcessId;
                old.BeforeCommit=_=>throw new UserError("受控预检失败。");
                await Reject(()=>client.UseEngine(null,true,ct),"injected candidate failure");
                old.BeforeCommit=null;
                Expect(pid==client.Runtime!.ProcessId,"failed activation kept original PID");
                await Verify(client,"05-failure",package!);
                await client.UseEngine(client.Engines.Default.Previous,true,ct);
                await Verify(client,"06-rollback",factory);
                await client.Disconnect();
            }
            Quiet();
            SampleDisk("07-closed");
            Expect(WindowsIntegration.PortAvailable(prefs.Port)&&Images().OrderBy(p=>p.Key).SequenceEqual(before.OrderBy(p=>p.Key)),
                "port released and all host images unchanged");
            Record(0);
            Console.WriteLine($"PASS frozen {factory.Release.Tag} to {package.Release.Tag} to {factory.Release.Tag} / {timer.ElapsedMilliseconds} ms");
            return 0;
        }
        catch(Exception e)
        {
            string reason=e is UserError?Journal.Clean(e.Message):e.Message.StartsWith("FAILED ",StringComparison.Ordinal)?e.Message:
                e is HttpRequestException http?$"{http.HttpRequestError} {http.StatusCode}":e.GetType().Name;
            Console.Error.WriteLine($"FAIL frozen {reason} · {e.TargetSite?.Name}");
            Record(1,reason);
            return 1;
        }
        finally{foreach(var file in held)file.Dispose();}
    }
    sealed class ImmediateProgress(Action<double> notify):IProgress<double>
    {
        public void Report(double value)=>notify(value);
    }
}
