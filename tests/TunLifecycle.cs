using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    // Real named pipes and real, independently locked official processes.
    // The broker here runs as the current user. Launch permission is confined
    // to LoopbackOnly, even if a test accidentally asks for a real takeover.
    static async Task<int> TunLifecycle(Vault vault,EngineStore store,List<EnginePackage> packages,StreamWriter sink)
    {
        if(store.Trusted||WindowsIntegration.IsAdministrator)return 2;
        var ledger=TunLedger.Isolated(vault);
        using var account=WindowsIdentity.GetCurrent();
        var sid=account.User!;
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var ct=deadline.Token;
        foreach(var package in packages)ledger.Change(s=>s.Add(package));
        string channel="OneClash.Tests.Native."+Guid.NewGuid().ToString("N");
        var allSessions=new HashSet<Guid>();
        int count=0;
        Task<CoreSession> Never(Journal j,Profile p,Preferences settings,CancellationToken cancel)
            =>throw new InvalidOperationException("No historical fallback allowed");
        async Task<ITunInstance> Launch(EnginePackage pkg,Journal log,Profile p,Preferences prefs,CancellationToken token)
        {
            if(store.Trusted)throw new InvalidOperationException();
            return await CoreSession.Start(store,pkg,p,prefs with{Transport=Transport.Local,AllowLan=false},token,log);
        }
        Task Check(EnginePackage? pkg,Profile p,Preferences prefs,CancellationToken token)=>
            EngineWorker.Validate(store,pkg??throw new InvalidOperationException(),p,prefs,token);
        async Task WithPeer(Func<System.IO.Pipes.NamedPipeClientStream,Task> body)
        {
            using var listener=TunBroker.Listen(channel,sid);
            var accepted=listener.WaitForConnectionAsync(ct);
            using var pipe=TunService.NewPipe(channel);
            await pipe.ConnectAsync(3000,ct);await accepted;
            var served=TunBroker.Serve(listener,sid,Never,ct,lease:new TunLease(ledger,Launch,Check));
            try{await body(pipe);}
            finally{pipe.Dispose();await served.WaitAsync(TimeSpan.FromSeconds(8),ct);}
        }
        foreach(var group in packages.GroupBy(p=>p.Release.Id))
        {
            var pair=group.Take(2).ToArray();
            foreach(var (package,step) in new[]{(pair[0],"choose-A"),(pair[1],"choose-B"),(pair[0],"rollback-A")})
            {
                string phase="listen",key=TunInventory.Key(package);
                int pid=0,reconfigured=0;
                Guid sessionId=default;long generation=0;
                try
                {
                    using var a=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
                    using var b=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
                    a.Start();b.Start();
                    using var decoy=new TcpListener(IPAddress.Loopback,WindowsIntegration.FreePort()){ExclusiveAddressUse=true};
                    decoy.Start();
                    int first=((IPEndPoint)a.LocalEndpoint).Port,second=((IPEndPoint)b.LocalEndpoint).Port;
                    int target=((IPEndPoint)decoy.LocalEndpoint).Port;
                    using var unused=LocalUdp(IPAddress.Loopback,target);
                    var profile=Single($$"""
                        proxies:
                          - {name: A, type: socks5, server: 127.0.0.1, port: {{first}}, udp: true}
                          - {name: B, type: socks5, server: 127.0.0.1, port: {{second}}, udp: true}
                        proxy-groups: [{name: Test, type: select, proxies: [A,B]}]
                        rules: ["MATCH,Test"]
                        """) with{Selection=new(){{"Test","B"}}};
                    var prefs=new Preferences{Transport=Transport.Tun,Port=WindowsIntegration.FreePort(),DnsServers="192.0.2.53"};
                    var input=TunnelInput.From(profile,prefs,true,new(true,false));
                    phase="prepare";
                    await WithPeer(async pipe=>
                    {
                        await TunProtocol.Negotiate(pipe,package,ct);
                        await TunProtocol.Write(pipe,new TunRequest(step=="rollback-A"?"rollback-v2":"choose-v2",input,key,"start"),ct);
                        TunSession.ConfirmCheck(await TunProtocol.Read<TunReply>(pipe,ct),key);
                    });
                    if(ledger.Snapshot().Pending!=key)throw new InvalidDataException();
                    phase="new-lease";
                    await WithPeer(async pipe=>
                    {
                        await using var session=await TunSession.Start(pipe,new Journal(),profile,prefs,ct,input,true,true,true,package);
                        var firstId=session.Identity??throw new InvalidDataException();
                        firstId.Verify(session.ProcessId,package);
                        if(session.Package!=package||session.VerifiedPackage!=package||!allSessions.Add(firstId.Session)||ledger.Snapshot().Selected!=key||
                           ledger.Snapshot().Trial!=null||session.Catalog.CurrentNode(Routing.Rule)!="B")
                            throw new InvalidDataException();
                        pid=session.ProcessId;sessionId=firstId.Session;
                        phase="B-tcp";
                        await ThroughSelectedProxy(b,prefs.Port,target,false,ct);
                        phase="B-udp";
                        await ThroughSelectedProxy(b,prefs.Port,target,true,ct);
                        if(a.Pending()||decoy.Pending()||unused.Available!=0)throw new InvalidDataException();
                        phase="invalid-reload";
                        await Reject(()=>session.Reload(profile with{Body=profile.Body+"\nexternal-ui: bad"},prefs,ct),
                            "W2 unsupported reload retains previous image");
                        if(session.Identity!=firstId||!await session.Healthy(prefs.Port,ct))throw new InvalidDataException();
                        phase="replace-generation";
                        await session.Select("Test","A",ct);
                        var next=session.Identity??throw new InvalidDataException();
                        next.VerifyChange(firstId,session.ProcessId,package);
                        if(session.VerifiedPackage!=package||next.Pid==pid||next.Generation!=2||!await session.Healthy(prefs.Port,ct)||
                           (await session.Nodes(ct)).CurrentNode(Routing.Rule)!="A")throw new InvalidDataException();
                        reconfigured=next.Pid;generation=next.Generation;
                        phase="A-tcp";
                        await ThroughSelectedProxy(a,prefs.Port,target,false,ct);
                        phase="A-udp";
                        await ThroughSelectedProxy(a,prefs.Port,target,true,ct);
                        if(b.Pending()||decoy.Pending()||unused.Available!=0)throw new InvalidDataException();
                    });
                    phase="released";
                    if(WindowsIntegration.OwnsPort(prefs.Port,pid)||WindowsIntegration.OwnsPort(prefs.Port,reconfigured)||
                        Directory.EnumerateDirectories(store.Root,"session-*").Any())throw new InvalidDataException();
                    count++;
                    sink.WriteLine(JsonSerializer.Serialize(new{scope="user-broker-pipe-loopback",systemService=false,tun=false,
                        hostPid=Environment.ProcessId,step,key,pid,reconfigured,generation,session=sessionId,sha256=package.Digest,
                        selected=ledger.Snapshot().Selected,previous=ledger.Snapshot().Previous,phase}));
                    Console.WriteLine($"W2 {key} {step} pid {pid} → {reconfigured}");
                }
                catch(Exception e) when(e is not OutOfMemoryException)
                {
                    sink.WriteLine(JsonSerializer.Serialize(new{scope="user-broker-pipe-loopback",step,key,phase,error=e.GetType().Name}));
                    Console.Error.WriteLine($"W2 {key} {step} {phase} {e.GetType().Name}");
                    return 1;
                }
            }
        }
        return count==3?0:1;
    }
}
