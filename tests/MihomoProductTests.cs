using System.IO;
using System.IO.Compression;
using System.Text;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class MihomoEvidence
{
    // Entirely inert package bodies, deliberately re-hashed after selected
    // mutations. None of these synthetic observations leave the test driver.
    static int ProductExample(string name)
    {
        var root=Directory.CreateTempSubdirectory("OneClash-products-");
        var files=new List<string>();
        var folders=new List<DirectoryInfo>();
        var plans=new Dictionary<string,Plan>();
        var version=Version.Parse(ProductInfo.Version);
        var issues=new SortedSet<string>();var gaps=new SortedSet<string>();
        void Put(string path,byte[] bytes)
        {
            string file=Path.Combine(root.FullName,path);
            files.Add(file);Save(file,bytes);
        }
        byte[] Archive(string variant)
        {
            using var stream=new MemoryStream();
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Create,true))
            {
                string Entry(string key,byte[] data)
                {
                    using var file=zip.CreateEntry(key).Open();
                    file.Write(data);return Hash(data);
                }
                var manifest=new EngineAsset(1,"mihomo",ProductInfo.CoreVersion,"VpnService-fd",[]);
                foreach(string abi in DeliveryAbis.Where(a=>a==variant||variant=="universal"))
                {
                    var pair=manifest.Variants[abi]=[];
                    foreach(string lib in new[]{"libmihomo.so","libbridge.so"})
                    {
                        string body=abi+lib;
                        if(name=="products-universal"&&variant=="universal"&&lib=="libbridge.so")body+="other";
                        string hash=Entry($"lib/{abi}/{lib}",Encoding.UTF8.GetBytes(body));
                        pair[lib]=name=="products-metadata"?H("other"):hash;
                    }
                }
                if(name=="products-extra")Entry("lib/x86_64/unexpected.so",[0]);
                Entry("assets/engine.json",Serialize(manifest));
                Entry("classes.dex",name=="products-dex"&&variant=="x86_64"?[1]:[0]);
                Entry("AndroidManifest.xml",[1,2]);
                if(name=="products-duplicate")Entry("Classes.dex",[0]);
            }
            return stream.ToArray();
        }
        try
        {
            folders.Add(root.CreateSubdirectory("evidence"));
            folders.Add(root.CreateSubdirectory("android"));
            var apks=new Dictionary<string,byte[]>();
            foreach(string abi in DeliveryAbis.Append("universal"))
                Put("android/"+Prefix+"android-"+abi+".apk",apks[abi]=Archive(abi));
            foreach(string rid in new[]{"win-x64","win-arm64"})
            {
                var stamp=new SetupReceipt(rid,["createdump.exe","OneClash.exe","OneClash.TunnelHost.exe"],7,100,
                    H("exe"),H("dll"),H("worker"),Hash([0,1,2]),3);
                Put("evidence/"+rid+".json",Serialize(stamp));
                if(name!="products-missing"||rid!="win-x64")
                    Put(Prefix+rid+"-setup.exe",name=="products-setup"?[0,2,1]:[0,1,2]);
            }
            var initial=DateTimeOffset.UtcNow.AddHours(-1);
            string stale=Ticket();
            foreach(var (scope,lab) in Labs)
            {
                string abi=lab.Abi,run=name=="products-stale"?stale:Ticket(),env=H(scope);
                string binary=H(abi+"libmihomo.so"),kind=lab.Android?"physical-test-device-declared":"isolated-windows";
                if(lab.Android&&name=="products-emulator")kind="emulator";
                var image=new Image(ProductInfo.CoreVersion,H("archive"),name=="products-payload"?H("other"):binary);
                var b=new Build(Ticket(),H("code")[..40],H("tree"),H("a"),H("driver"),lab.Platform,abi,lab.Mode,scope,
                    initial.ToUnixTimeSeconds(),true);
                plans[scope]=new(b,new(){{"B",image}},[]);
                folders.Add(root.CreateSubdirectory(scope));
                folders.Add(root.CreateSubdirectory(scope+"/candidate"));
                int index=0;
                foreach(string phase in ProductPhases)
                {
                    bool active=phase=="active";
                    var at=initial.AddMinutes(++index);
                    if(name is "products-gap" or "products-mixed"&&active&&lab.Android)continue;
                    byte[] bytes;
                    if(lab.Android)
                    {
                        long size=apks[abi].Length;
                        string hash=Hash(apks[abi]);
                        var installed=new Footprint(size+20,600,new(hash,size,200),new(binary,10,200),
                            new(name=="products-bridge"?H("old"):H(abi+"libbridge.so"),10,200));
                        var apk=new Apk(name=="products-sandbox"?"app.oneclash.sandbox":"app.oneclash",10100,
                            hash,abi,1000000L*version.Major+1000*version.Minor+version.Build,ProductInfo.Version,installed,active?[new(71,70)]:[],0);
                        bytes=Serialize(new AndroidSample{
                            Platform=lab.Platform,Mode="builtin",Abi=abi,Environment=env,Scope="installed-observation-v1",Run=run,
                            Utc=at,Phase=phase,Files=new(){{"main-apk",hash}},Kind=kind,Code=0,Failed=[],Incomplete=[],Api=36,
                            Main=apk,Component=null,Owner=active?"builtin":null,Peer=new("app.oneclash.fixture",10101),
                            TunnelService=active,Foreground=active});
                    }
                    else
                    {
                        bool svc=lab.Mode=="service",tunnel=active&&lab.Mode is "service" or "admin";
                        bool proxy=active&&lab.Mode=="system";
                        var hashes=new Dictionary<string,string>{
                            {"exe",H("exe")},{"dll",H(name=="products-dll"?"changed":"dll")},
                            {"worker",H(name is "products-worker" or "products-mixed"?"changed":"worker")}};
                        if(svc)hashes.Add("service",H("registered"));
                        bytes=Serialize(new WindowsSample{
                            Platform=lab.Platform,Mode=lab.Mode,Abi=abi,Environment=env,Scope="installed-observation-v1",Run=run,
                            Utc=at,Phase=phase,Files=hashes,Kind=kind,Code=0,Failed=[],Incomplete=[],Port=17391,ObserverElevated=svc,
                            Service=svc?new(true,true,true,30,"2.0.0"):null,
                            Worker=active?new(31,30,binary,svc?"system":"bound-user",tunnel?lab.Mode:"desktop",image.Version,image.Artifact):null,
                            Listener=active?new([31],[31]):new([],[]),Proxy=H(proxy?"active":"base"),ProxyTargetsPort=proxy,
                            TunInterfaces=tunnel?1:0,TunRoutes=tunnel?1:0,Nrpt=H("nrpt")});
                    }
                    Put(scope+"/candidate/"+phase+".json",bytes);
                }
            }
            var products=ProductFiles(root.FullName,root.FullName,plans,[],issues,gaps);
            if(issues.Count!=0)return 1;
            if(gaps.Count!=0)return 2;
            return products.Count==6&&products.Values.Sum(p=>p.Observations.Count)==11?0:1;
        }
        finally
        {
            foreach(string file in files)File.Delete(file);
            foreach(var folder in folders.AsEnumerable().Reverse())folder.Delete();
            root.Delete();
        }
    }
}
