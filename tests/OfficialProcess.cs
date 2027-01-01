using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    // Both the harness and a separate executable open real loopback sockets.
    // Every destination is local, including the independent DIRECT counters.
    static async Task<int> OfficialProcess(Vault root,string cache,string callerExe,string output)
    {
        static string Hash(string file)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
        callerExe=Path.GetFullPath(callerExe);
        var dll=Path.ChangeExtension(callerExe,"dll");
        if(Path.GetFileName(callerExe)!="LoopbackCaller.exe"||!File.Exists(callerExe)||!File.Exists(dll)||
            !File.Exists(Path.ChangeExtension(callerExe,"runtimeconfig.json")))return 2;
        var actor=new{exe=Hash(callerExe),dll=Hash(dll)};
        string run=Guid.NewGuid().ToString("N"),host=Hash(typeof(Client).Assembly.Location),tests=Hash(typeof(Program).Assembly.Location);
        Directory.CreateDirectory(output);
        var path=Path.Combine(output,"route-process.json");
        var cases=new List<object>();var builds=new List<object>();
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(12));
        var ct=deadline.Token;
        int failure=0,missing=0;
        var started=DateTimeOffset.UtcNow;
        async Task Record(int code)
        {
            var json=JsonSerializer.Serialize(new {run,platform="Windows",architecture=ProductInfo.Platform,
                scope="loopback-real-callers-local-and-fake-system-proxy",started,recorded=DateTimeOffset.UtcNow,
                host,tests,actor,builds,cases,failure,missing,code},new JsonSerializerOptions{WriteIndented=true,NewLine="\n"});
            await File.WriteAllTextAsync(path+"."+run,json);
            File.Move(path+"."+run,path,true);
        }
        await Record(2);
        var releases=ReplayReleases();
        foreach(string id in releases.Select(r=>r.Id).Distinct())
        {
            var versions=releases.Where(r=>r.Id==id).ToArray();
            if(versions.Length<2)missing++;
            foreach(var release in versions)
            {
                var source=Path.Combine(cache,release.Id+"-"+release.Tag,release.Asset);
                if(!File.Exists(source))
                {
                    missing++;
                    cases.Add(new{release.Id,release.Tag,status="incomplete",reason="missing locked archive"});
                    continue;
                }
                using var a=new LocalServer();using var b=new LocalServer();
                using var target=new LocalServer();using var allowed=new LocalServer();
                var vault=new Vault(Path.Combine(root.Root,"proc-"+cases.Count));
                var prefs=OfficialPreferences(target) with{Mode=Routing.Rule,IdentifyProcesses=false};
                string name=Path.GetFileName(Environment.ProcessPath)!;
                var profile=Single($$"""
                    proxies:
                      - {name: A, type: http, server: 127.0.0.1, port: {{a.Port}}}
                      - {name: B, type: http, server: 127.0.0.1, port: {{b.Port}}}
                    proxy-groups:
                      - {name: Main, type: select, proxies: [A, B]}
                    rules:
                      - 'DST-PORT,{{allowed.Port}},DIRECT'
                      - 'PROCESS-NAME,LOOPBACKCALLER.EXE,A'
                      - 'PROCESS-NAME,{{name}},Main'
                      - 'MATCH,REJECT'
                    """) with{Selection=new(){{"GLOBAL","Main"},{"Main","B"}}};
                var pids=new List<int>();
                var workers=new List<int>();
                var calls=new Dictionary<string,int>();
                var timer=Stopwatch.StartNew();
                string status="passed";string? reason=null;
                async Task Call(string mode,LocalServer destination,string key)
                {
                    var info=new ProcessStartInfo(callerExe)
                    {
                        WorkingDirectory=Path.GetDirectoryName(callerExe)!,UseShellExecute=false,CreateNoWindow=true,
                        ArgumentList={mode,prefs.Port.ToString(),destination.Port.ToString(),key}
                    };
                    using var process=Process.Start(info)!;
                    try
                    {
                        pids.Add(process.Id);
                        await process.WaitForExitAsync(ct);
                        calls[key]=process.ExitCode;
                    }
                    finally{if(!process.HasExited)process.Kill();}
                }
                try
                {
                    var store=new EngineStore(vault);
                    var package=await Replay(store,release,source,ct);
                    builds.Add(new{release.Id,release.Tag,release.Commit,archive=release.Sha256,executable=package.Digest});
                    OfficialSeed(vault,prefs,profile,package);
                    var fake=new FakeInternet();var initial=fake.Current;
                    await using var client=new Client(vault,fake);
                    await client.Initialize();await client.Connect(ct);
                    workers.Add(client.Runtime!.ProcessId);
                    await Call("http",target,"app-http");
                    await Call("connect",target,"app-connect");
                    await Call("socks",target,"app-socks");
                    await Call("http",allowed,"first-rule");
                    calls["host-local"]=await RouteRequest(prefs.Port,target,"host-local")?0:1;
                    await client.Customize(client.Prefs with{Transport=Transport.SystemProxy},ct);
                    Expect(client.Proxy.Active&&fake.Current!=initial,"fake system proxy not committed");
                    workers.Add(client.Runtime!.ProcessId);
                    await Call("http",target,"app-system");
                    calls["host-system"]=await RouteRequest(prefs.Port,target,"host-system")?0:1;
                    await client.Disconnect();
                    Expect(fake.Current==initial&&workers.Distinct().Count()==2&&pids.All(pid=>pid!=Environment.ProcessId),
                        "lifecycle or second process");
                    Expect(package==MihomoLock.Factory||!File.Exists(new CorePackage(vault).PathToExe),"bundled core materialized");
                    Expect(a.Seen.SequenceEqual(["app-http","app-connect","app-socks","app-system"])&&
                        b.Seen.SequenceEqual(["host-local","host-system"])&&allowed.Seen.SequenceEqual(["first-rule"])&&
                        target.Seen.IsEmpty&&calls.Values.All(n=>n==0),"incorrect process route or first-match ordering");
                    Expect(a.ProxyAuthHeaders+b.ProxyAuthHeaders+allowed.ProxyAuthHeaders+target.ProxyAuthHeaders==0,
                        "proxy credentials crossed relay boundary");
                }
                catch(Exception error)
                {
                    failure++;status="failed";
                    reason=error is UserError?Journal.Clean(error.Message):
                        error.Message.StartsWith("FAILED ",StringComparison.Ordinal)?error.Message:error.GetType().Name;
                }
                cases.Add(new{release.Id,release.Tag,status,reason,elapsed=timer.ElapsedMilliseconds,workers,pids,calls,
                    A=a.Seen.ToArray(),B=b.Seen.ToArray(),permittedDirect=allowed.Seen.ToArray(),unexpectedDirect=target.Seen.ToArray(),
                    proxyAuthHeaders=a.ProxyAuthHeaders+b.ProxyAuthHeaders+allowed.ProxyAuthHeaders+target.ProxyAuthHeaders});
                Console.WriteLine($"{release.Id} {release.Tag} process {status} {reason}");
                await Record(failure>0?1:2);
            }
        }
        int code=failure!=0?1:missing!=0?2:0;
        await Record(code);
        return code;
    }
}
