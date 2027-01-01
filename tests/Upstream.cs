using System.Diagnostics;
using System.IO;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    // Never reuse the factory's extracted program when the test is meant to
    // verify an actual new download, even if both happen to be the same tag.
    static async Task<int> CompareUpstream(Vault vault,bool compare)
    {
        string[] roles=compare?["factory","previous","upstream"]:["upstream"];
        var codes=new List<int>();
        foreach(string role in roles)
        {
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(12));
                var ct=deadline.Token;
                var store=new EngineStore(new Vault(Path.Combine(vault.Root,role)));
                EnginePackage package;
                if(role=="factory")package=MihomoLock.Factory;
                else
                {
                    var prior=role=="previous"?ReplayKits().SingleOrDefault(k=>k!=MihomoLock.Factory):null;
                    if(role=="previous"&&prior==null){Console.WriteLine("INCOMPLETE previous image");codes.Add(2);continue;}
                    var release=await store.Discover(prior?.Release.Tag,ct);
                    if(prior!=null)Expect(release==prior.Release,"previous stable identity unchanged");
                    double progress=0;
                    package=await store.Download(release,new ImmediateProgress(value=>progress=value),ct);
                    Expect(progress==1&&release==package.Release&&(prior==null||package==prior),
                        "downloaded archive and selected image match");
                }
                await CheckUpstreamPath(store,package,role,ct);
                codes.Add(0);
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                Console.Error.WriteLine($"FAIL {role} {error.GetType().Name}");
                codes.Add(1);
            }
        }
        return codes.Contains(1)?1:codes.Contains(2)?2:0;
    }
    static async Task CheckUpstreamPath(EngineStore store,EnginePackage package,string role,CancellationToken ct)
    {
        using var answer=new LocalServer();using var direct=new LocalServer();
        var profile=Single($$"""
            proxies:
              - {name: Check, type: http, server: 127.0.0.1, port: {{answer.Port}}}
            proxy-groups:
              - {name: Selector, type: select, proxies: [Check,DIRECT]}
            rules:
              - GEOSITE,cn,DIRECT
              - GEOIP,CN,DIRECT,no-resolve
              - MATCH,Selector
            """);
        var prefs=new Preferences{Transport=Transport.Local,Port=WindowsIntegration.FreePort(),FixedPort=true};
        await using(var worker=await EngineWorker.Prepare(store,package,profile,prefs,ct))
        {
            await worker.Start(ct);
            Expect(worker.Plan.Catalog.Rules.Count==3&&worker.Owns(),"offline GEO and controller ownership");
        }
        var number=Guid.NewGuid().ToString("N");
        int pid;
        await using(var session=await CoreSession.Start(store,package,profile,prefs,ct))
        {
            pid=session.ProcessId;
            using var child=Process.GetProcessById(pid);
            Expect(session.Package==package&&MihomoEvidence.FileHash(child.MainModule!.FileName!)==package.Digest&&
                await session.Healthy(prefs.Port,ct),"actual PID image and listener");
            Expect(await RouteRequest(prefs.Port,direct,number)&&answer.Seen.TryDequeue(out var received)&&
                received==number&&answer.Seen.IsEmpty&&direct.Seen.IsEmpty,"numbered delivery through the actual image");
        }
        Expect(WindowsIntegration.PortAvailable(prefs.Port),"test listener released");
        Console.WriteLine($"PASS {role} {package.Release.Tag} {package.Release.Arch} asset={package.Release.AssetId} "+
            $"archive={package.Release.Sha256} binary={package.Digest} pid={pid} received={number}");
    }
}
