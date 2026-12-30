using System.IO;
using System.Security.Principal;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    enum OverlapStage { Prepare, InFlight, Callback }
    enum OverlapProbe { Latency, Download, Combined }

    // These are rendezvous, not timing guesses. Entry comes from the first
    // operation itself or an HTTP request at the loopback proxy.
    sealed class OverlapBarrier(CancellationToken ct)
    {
        readonly TaskCompletionSource entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly TaskCompletionSource proceed=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task Wait(CancellationToken cancel)
        {
            if(!entered.TrySetResult())return; // nested Changed during the second action
            await proceed.Task.WaitAsync(TimeSpan.FromSeconds(30),cancel);
        }
        public async Task Until(Task operation)
        {
            if(await Task.WhenAny(entered.Task,operation).WaitAsync(TimeSpan.FromSeconds(30),ct)!=entered.Task)
            {
                await operation;
                throw new Exception("First operation ended before the rendezvous");
            }
        }
        public void Release()=>proceed.TrySetResult();
    }

    static async Task CheckOverlap(Vault root)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(10));
        using var identity=WindowsIdentity.GetCurrent();
        var sid=identity.User!;
        var ct=timeout.Token;
        int seen=0;
        foreach(var mode in Enum.GetValues<Transport>())
        {
            using var source=new LocalServer();
            var vault=new Vault(Path.Combine(root.Root,"overlap-"+mode));
            var prefs=new Preferences{Transport=mode,Port=WindowsIntegration.FreePort(),TestUrl=source.Url+"/matrix/delay",
                Timeout=12000,UnifiedDelay=false};
            var profile=Single($$"""
                proxies:
                  - {name: Manual, type: http, server: 127.0.0.1, port: {{source.Port}}}
                  - {name: Sample, type: http, server: 127.0.0.1, port: {{source.Port}}}
                proxy-groups:
                  - {name: Main, type: select, proxies: [Sample, Manual]}
                rules:
                  - MATCH,Main
                """) with{Selection=new(){{"Main","Manual"}}};
            vault.Save(new ClientState{Settings=prefs}.Put(profile,true));
            var network=new FakeInternet{Current=new(1,"","","")};
            var initial=network.Current;
            var serving=new List<Task>();
            var pkg=new CorePackage(vault);
            async Task<TunSession> Launch(Journal log,Profile p,Preferences settings,CancellationToken token)
            {
                // Keep the production broker and control protocol. Only its OS
                // adapter is substituted. Never install a service or change routes.
                string name="OneClash.Overlap."+Guid.NewGuid().ToString("N");
                var server=TunBroker.Listen(name,sid);
                async Task Serve()
                {
                    using(server)
                    {
                        await server.WaitForConnectionAsync(ct);
                        await TunBroker.Serve(server,sid,(j,item,s,t)=>
                            CoreSession.Start(pkg,vault,j,item,s with{Transport=Transport.Local,AllowLan=false},false,t),ct);
                    }
                }
                serving.Add(Serve());
                var pipe=TunService.NewPipe(name);
                try
                {
                    await pipe.ConnectAsync(4000,token);
                    return await TunSession.Start(pipe,log,p,settings,token);
                }
                catch{pipe.Dispose();throw;}
            }
            await using var client=new Client(vault,network,Launch);
            await client.Initialize();
            foreach(var kind in Enum.GetValues<OverlapProbe>())
            foreach(bool testFirst in new[]{true,false})
            foreach(var phase in Enum.GetValues<OverlapStage>())
            {
                string scenario=$"{mode} {kind} {(testFirst?"test-first":"connect-first")} {phase}";
                Console.WriteLine($"RUN {scenario}");
                await OverlapCase(client,source,kind,phase,testFirst,scenario,ct);
                await client.Disconnect();
                await Task.WhenAll(serving).WaitAsync(TimeSpan.FromSeconds(8),ct);
                serving.Clear();
                Expect(client.Runtime==null&&!client.Testing&&!client.Proxy.Active&&network.Read()==initial&&
                    WindowsIntegration.PortAvailable(client.Prefs.Port),"C01 settled "+scenario);
                seen++;
            }
        }
        Expect(seen==54,"C01 Windows 3 transports x 3 probes x 2 orders x 3 stages");
    }

    static async Task OverlapCase(Client client,LocalServer source,OverlapProbe kind,OverlapStage phase,bool testFirst,string name,CancellationToken ct)
    {
        const int cap=131072;
        var gate=new OverlapBarrier(ct);
        var mode=client.Prefs.Transport;
        var owner=client.Active!.Id;
        var plan=new BenchmarkPlan(["Sample"],source.Url+"/matrix/payload",source.Url+"/matrix/delay",
            cap,cap,12000,kind==OverlapProbe.Download);
        int bodies=0,mainStarts=0;
        LatencyBatch? latency=null;
        BenchmarkReport? report=null;
        Task? first=null;
        async Task Measure()
        {
            if(kind==OverlapProbe.Latency)latency=await client.TestNodes(["Sample"],ct);
            else report=await client.Benchmark(owner,plan,p=>
            {
                if(p.Used<0||p.Reserved<0||p.Used+p.Reserved>cap)
                    throw new Exception("budget exceeded "+name);
            },ct);
        }
        void Changed()
        {
            if(!testFirst&&(phase==OverlapStage.Prepare&&client.Connecting||
                phase==OverlapStage.Callback&&client.Connected&&!client.Changing))
                gate.Wait(ct).GetAwaiter().GetResult();
        }
        void Progress()
        {
            if(testFirst&&phase==OverlapStage.Callback&&client.Tested==1)
                gate.Wait(ct).GetAwaiter().GetResult();
        }
        client.BeforeConnectionCommit=(core,token)=>
        {
            if(!core.Alive||core.Probe||Interlocked.Increment(ref mainStarts)!=1)
                throw new Exception("not a single live main "+name);
            return !testFirst&&phase==OverlapStage.InFlight?gate.Wait(token):Task.CompletedTask;
        };
        client.BeforeProbe=token=>testFirst&&phase==OverlapStage.Prepare?gate.Wait(token):Task.CompletedTask;
        source.BeforeReply=line=>
        {
            if(line.Contains("/matrix/payload"))Interlocked.Increment(ref bodies);
            bool sample=line.Contains(kind==OverlapProbe.Latency?"/matrix/delay":"/matrix/payload");
            return testFirst&&phase==OverlapStage.InFlight&&sample?gate.Wait(ct):Task.CompletedTask;
        };
        client.Changed+=Changed;
        client.TestProgress+=Progress;
        bool changesPath=testFirst&&mode==Transport.Tun;
        try
        {
            if(testFirst)
            {
                first=Task.Run(Measure,ct);await gate.Until(first);
                var handle=client.TestHandle!;
                Expect(handle!=null&&!handle.IsCancellationRequested&&!client.Connected&&client.ChangingTestPath==changesPath,
                    "one offline batch at "+name);
                await Reject(Measure,"second measurement refused "+name);
                if(changesPath)
                {
                    await Reject(()=>client.Connect(ct),"TUN waits for the decision "+name);
                    Expect(client.TestHandle==handle&&!handle!.IsCancellationRequested&&mainStarts==0,
                        "continuing the measurement has no connection side effect "+name);
                    var stopping=client.StopForConnection(handle!,ct);
                    gate.Release();
                    try{await first;}catch(OperationCanceledException){}
                    await stopping;
                    Expect(!client.Testing&&client.TestAllowance<=cap&&client.TestBytes<=cap,"settled before route change "+name);
                    await client.Connect(ct);
                }
                else
                {
                    await client.Connect(ct);
                    Expect(client.Connected&&client.TestHandle==handle&&!handle!.IsCancellationRequested,
                        "independent engine still measuring "+name);
                    gate.Release();await first;
                }
            }
            else
            {
                first=Task.Run(()=>client.Connect(ct),ct);await gate.Until(first);
                if(phase!=OverlapStage.Callback)
                {
                    await Reject(Measure,"incomplete launch rejects a premature sample "+name);
                    Expect(!client.Testing&&bodies==0,"no hidden download during startup "+name);
                    gate.Release();await first;
                    await Measure(); // a deliberate fresh action, never an automatic retry
                }
                else
                {
                    await Measure();
                    gate.Release();await first;
                }
            }
            var session=client.Runtime;
            await client.Connect(ct);
            Expect(mainStarts==1&&session==client.Runtime&&client.Connected&&!client.Testing&&!client.Probing&&
                client.Proxy.Active==(mode==Transport.SystemProxy)&&client.Active!.Selection["Main"]=="Manual"&&
                client.Catalog.CurrentNode(Routing.Rule)=="Manual","single main, same route and lease "+name);
            if(kind==OverlapProbe.Latency)
                Expect(bodies==0&&(changesPath||latency is {Responses:1,Items.Count:1}),"latency settled "+name);
            else
                Expect(bodies==(changesPath&&phase==OverlapStage.Prepare?0:1)&&
                    (changesPath?client.TestBytes<=cap:report is {Used:cap,Rows.Count:1}&&report.Rows[0].Bytes==cap),
                    $"one bounded body {name}, requests={bodies}, used={report?.Used??client.TestBytes}");
        }
        finally
        {
            gate.Release();client.Changed-=Changed;client.TestProgress-=Progress;
            client.BeforeConnectionCommit=null;client.BeforeProbe=null;source.BeforeReply=null;
            if(first!=null&&!first.IsCompleted)
            {
                client.CancelTests();
                try{await first.WaitAsync(TimeSpan.FromSeconds(15),ct);}catch(OperationCanceledException){}
            }
        }
    }
}
