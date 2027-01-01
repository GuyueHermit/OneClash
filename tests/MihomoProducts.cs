using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

// Bind a release to the deliverables, not just the revision of the test
// driver. A frozen A-only installation and the shipping B host are distinct.
internal static partial class MihomoEvidence
{
    private sealed record Delivery(string Sha256,long Size,string? Receipt,SortedDictionary<string,string> Observations);
    private sealed record SetupReceipt(string Rid,string[] Executables,int Count,long Bytes,string Client,
        string Assembly,string Worker,string Setup,long Length);
    private sealed record EngineAsset(int Format,string Id,string Version,string Build,
        Dictionary<string,Dictionary<string,string>> Variants);
    private sealed record MobilePackage(Delivery File,string Common,Dictionary<string,string> Native);
    static readonly string[] DeliveryAbis=["arm64-v8a","armeabi-v7a","x86_64"];
    const string Prefix="OneClash-"+ProductInfo.Version+"-";
    const int Mib=1024*1024;

    static FileStream LockPackage(string path)
    {
        var file=new FileInfo(path);
        if(!file.Exists)throw new FileNotFoundException();
        for(var parent=file.Directory;parent!=null;parent=parent.Parent)
            RequireSample(!parent.Attributes.HasFlag(FileAttributes.ReparsePoint));
        RequireSample(!file.Attributes.HasFlag(FileAttributes.ReparsePoint));
        return new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
    }
    static string MeasureStream(Stream input)=>Convert.ToHexStringLower(SHA256.HashData(input));
    static Delivery DesktopDelivery(Stream installer,byte[] record,string rid,out Dictionary<string,string> expected)
    {
        var stamp=Decode<SetupReceipt>(record);
        RequireSample(stamp.Rid==rid&&stamp.Executables.SequenceEqual(new[]{"createdump.exe","OneClash.exe","OneClash.TunnelHost.exe"})&&
            stamp.Count>=3&&stamp.Bytes>0&&stamp.Length==installer.Length&&installer.Length is >0 and <=200*Mib);
        string digest=MeasureStream(installer);
        RequireSample(stamp.Setup==digest);
        expected=new Dictionary<string,string>{
            ["exe"]=stamp.Client.ToLowerInvariant(),["dll"]=stamp.Assembly.ToLowerInvariant(),["worker"]=stamp.Worker.ToLowerInvariant()
        };
        RequireSample(expected.Values.All(v=>Digest(v)));
        return new(digest,installer.Length,Hash(record),new(StringComparer.Ordinal));
    }

    static MobilePackage InspectPackage(Stream apk,string variant)
    {
        RequireSample(apk.Length is >0 and <=200*Mib);
        var file=new Delivery(MeasureStream(apk),apk.Length,null,new(StringComparer.Ordinal));
        apk.Position=0;
        using var zip=new ZipArchive(apk,ZipArchiveMode.Read,true);
        RequireSample(zip.Entries.Count is >0 and <=10000);
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var common=new SortedDictionary<string,string>(StringComparer.Ordinal);
        var native=new Dictionary<string,string>(StringComparer.Ordinal);
        EngineAsset? manifest=null;
        long remaining=320L*Mib;
        byte[] buffer=new byte[65536];
        foreach(var entry in zip.Entries)
        {
            var name=entry.FullName;
            RequireSample(names.Add(name)&&!name.Contains('\\')&&name.Length<=1024&&
                !name.Split('/').Any(piece=>piece is "." or ".." or "")&&entry.Length>=0&&entry.Length<=remaining);
            remaining-=entry.Length;
            if(name is "META-INF/MANIFEST.MF" or "META-INF/ONECLASH.RSA" or "META-INF/ONECLASH.SF")continue;
            using var stream=entry.Open();
            if(name=="assets/engine.json")
            {
                RequireSample(entry.Length is >0 and <=8192);
                byte[] data=new byte[entry.Length];
                stream.ReadExactly(data);RequireSample(stream.ReadByte()==-1);
                manifest=Decode<EngineAsset>(data);
            }
            else
            {
                // Do not trust the central directory's uncompressed length.
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long size=0;
                int n;
                while((n=stream.Read(buffer))>0)
                {
                    size+=n;
                    RequireSample(size<=entry.Length);
                    hash.AppendData(buffer,0,n);
                }
                RequireSample(size==entry.Length);
                string digest=Convert.ToHexStringLower(hash.GetHashAndReset());
                if(name.StartsWith("lib/",StringComparison.Ordinal))native.Add(name,digest);
                else common.Add(name,digest);
            }
        }
        string[] abis=variant=="universal"?DeliveryAbis:[variant];
        RequireSample(common.ContainsKey("classes.dex")&&common.ContainsKey("AndroidManifest.xml")&&
            manifest is {Format:1,Id:"mihomo",Build:"VpnService-fd"}&&manifest.Version==ProductInfo.CoreVersion&&
            manifest.Variants.Count==abis.Length&&native.Count==2*abis.Length);
        foreach(string abi in abis)
        {
            var pair=manifest!.Variants[abi];
            RequireSample(pair.Count==2);
            foreach(string lib in new[]{"libmihomo.so","libbridge.so"})
                RequireSample(native[$"lib/{abi}/{lib}"]==pair[lib]&&Digest(pair[lib]));
        }
        return new(file,Hash(Serialize(common)),native);
    }
    static void MatchUniversal(MobilePackage split,MobilePackage universal)
    {
        RequireSample(split.Common==universal.Common&&split.Native.All(kv=>universal.Native.GetValueOrDefault(kv.Key)==kv.Value));
    }
    private static readonly string[] ProductPhases=["before","active","after"];
    // Use a new run for the shipping host. The A-only freeze has a different
    // installation digest, even when both builds use the same sources.
    static bool CandidateObservations(string folder,Lab lab,HashSet<string> runs,
        out Dictionary<string,Inventory> entries,out string digest)
    {
        entries=new(StringComparer.Ordinal);
        var raw=new SortedDictionary<string,string>(StringComparer.Ordinal);
        Inventory? start=null;
        var last=DateTimeOffset.UnixEpoch;
        if(Directory.Exists(folder))
        {
            RequireSample(!File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint));
            foreach(var f in Directory.EnumerateFileSystemEntries(folder))
                RequireSample(ProductPhases.Any(p=>Path.GetFileName(f)==p+".json")&&File.Exists(f)&&
                    !File.GetAttributes(f).HasFlag(FileAttributes.ReparsePoint));
        }
        foreach(var phase in ProductPhases)
        {
            string path=Path.Combine(folder,phase+".json");
            if(!File.Exists(path))continue;
            byte[] data=ReadBytes(path);
            RequireSample(data.Length<=32768);
            raw.Add(phase,Hash(data));
            using var json=JsonDocument.Parse(data);
            var sample=json.RootElement;
            int code=sample.GetProperty("code").GetInt32();
            RequireSample(code is 0 or 2&&sample.GetProperty("failed").GetArrayLength()==0);
            if(code==2)continue;
            Inventory row=lab.Android?Decode<AndroidSample>(data):Decode<WindowsSample>(data);
            if(start==null){RequireSample(Digest(row.Run,32)&&runs.Add(row.Run));start=row;}
            RequireSample(row.Scope=="installed-observation-v1"&&row.Platform==lab.Platform&&row.Abi==lab.Abi&&
                row.Mode==(lab.Android?"builtin":lab.Mode)&&row.Kind==start.Kind&&row.Phase==phase&&
                row.Run==start.Run&&Digest(row.Environment)&&row.Environment==start.Environment&&
                row.Utc>last&&row.Utc<=DateTimeOffset.UtcNow.AddMinutes(5)&&(row.Utc-start.Utc).TotalDays<=7&&
                row.Incomplete.Length==0&&row.Files.Count==start.Files.Count&&
                start.Files.All(p=>Digest(p.Value)&&row.Files.GetValueOrDefault(p.Key)==p.Value));
            last=row.Utc;
            entries.Add(phase=="active"?"b":phase,row);
        }
        digest=Hash(Serialize(raw));
        return entries.Count==ProductPhases.Length;
    }
    static bool CurrentAndroid(IEnumerable<AndroidSample> entries,MobilePackage split,string abi)
    {
        var version=Version.Parse(ProductInfo.Version);
        long code=version.Major*1000000L+version.Minor*1000L+version.Build;
        AndroidSample? start=null;
        foreach(var row in entries)
        {
            start??=row;
            var host=row.Main;
            bool active=row.Phase=="active";
            CheckApk(host,"app.oneclash",start.Main.Uid,abi,split.Native[$"lib/{abi}/libmihomo.so"]);
            RequireSample(row.Kind is "physical-test-device-declared" or "emulator"&&row.Api>=28&&row.Api==start.Api&&
                host.Code==code&&host.Version==ProductInfo.Version&&host.Uid>=10000&&host.Sha256==split.File.Sha256&&
                row.Files.Count==1&&row.Files["main-apk"]==host.Sha256&&host.Installed.Apk.Logical==split.File.Size&&
                host.Installed.Bridge.Sha256==split.Native[$"lib/{abi}/libbridge.so"]&&host.Installed==start.Main.Installed&&
                row.Peer==start.Peer&&row.Peer is {Package:"app.oneclash.fixture",Uid:>=10000}&&row.Peer.Uid!=host.Uid&&
                row.Component==null&&row.TunnelService==active&&row.Foreground==active&&row.Owner==(active?"builtin":null)&&
                host.Workers.Length==(active?1:0));
            if(active)RequireSample(host.Workers.Single() is {Pid:>0,Parent:>0} w&&w.Pid!=w.Parent);
        }
        return start?.Kind=="physical-test-device-declared";
    }
    static void MatchDesktopFiles(Dictionary<string,string> expected,Dictionary<string,string> observed)
    {
        RequireSample(expected.All(p=>observed.GetValueOrDefault(p.Key)==p.Value));
    }
    static SortedDictionary<string,Delivery> ProductFiles(string root,string? directory,
        Dictionary<string,Plan> plans,HashSet<string> runs,SortedSet<string> issues,SortedSet<string> gaps)
    {
        var products=new SortedDictionary<string,Delivery>(StringComparer.Ordinal);
        if(directory==null){gaps.Add("delivery-folder");return products;}
        var windows=new Dictionary<string,Dictionary<string,string>>();
        var mobile=new Dictionary<string,MobilePackage>();
        void Check(string label,Action work)
        {
            try{work();}
            catch(FileNotFoundException){gaps.Add(label);}
            catch(DirectoryNotFoundException){gaps.Add(label);}
            catch(Exception e) when(e is not OutOfMemoryException){issues.Add(label);}
        }
        foreach(string rid in new[]{"win-x64","win-arm64"})
        {
            string name=Prefix+rid+"-setup.exe";
            Check("package/"+rid,()=>{
                var record=ReadBytes(Path.Combine(directory,"evidence",rid+".json"));
                RequireSample(record.Length<=8192);
                using var file=LockPackage(Path.Combine(directory,name));
                products.Add(name,DesktopDelivery(file,record,rid,out var expected));
                windows.Add(rid,expected);
            });
        }
        foreach(string abi in DeliveryAbis.Append("universal"))
        {
            string name=Prefix+"android-"+abi+".apk";
            Check("package/android-"+abi,()=>{
                using var file=LockPackage(Path.Combine(directory,"android",name));
                var apk=InspectPackage(file,abi);
                products.Add(name,apk.File);
                mobile.Add(abi,apk);
            });
        }
        if(mobile.TryGetValue("universal",out var all))
            foreach(string abi in DeliveryAbis.Where(mobile.ContainsKey))
                Check("universal/"+abi,()=>MatchUniversal(mobile[abi],all));

        bool device=false;
        foreach(var (scope,lab) in Labs)
        {
            string key="candidate/"+scope;
            Check(key,()=>{
                bool complete=CandidateObservations(Path.Combine(root,scope,"candidate"),lab,runs,out var rows,out string digest);
                if(!complete)gaps.Add(key);
                plans.TryGetValue(scope,out var plan);
                if(lab.Android)
                {
                    if(!mobile.TryGetValue(lab.Abi,out var apk))return;
                    if(plan!=null)RequireSample(plan.Images["B"].Binary==apk.Native[$"lib/{lab.Abi}/libmihomo.so"]);
                    if(CurrentAndroid(rows.Values.Cast<AndroidSample>(),apk,lab.Abi)&&complete)device=true;
                    if(complete)apk.File.Observations.Add(scope,digest);
                }
                else
                {
                    string rid="win-"+lab.Abi;
                    if(!windows.TryGetValue(rid,out var expected))return;
                    foreach(var row in rows.Values)
                    {
                        MatchDesktopFiles(expected,row.Files);
                        RequireSample(row.Kind=="isolated-windows"&&InstalledFiles(lab,row.Files,expected["dll"]));
                    }
                    if(plan!=null&&!WindowsInventory(plan,lab,rows,new()))gaps.Add(key);
                    if(complete)products[Prefix+rid+"-setup.exe"].Observations.Add(scope,digest);
                }
            });
        }
        if(!device)gaps.Add("candidate/android-physical-device");
        return products;
    }
}
