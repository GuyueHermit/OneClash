using System.IO;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task CheckLatencyProgress(Vault root)
    {
        await CheckAutomaticProbes(new Vault(Path.Combine(root.Root,"group-probes")));
        using var fast=new LocalServer();
        using var slow=new LocalServer();
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var ct=limit.Token;
        var vault=new Vault(Path.Combine(root.Root,"latency-progress"));
        var prefs=new Preferences{Port=WindowsIntegration.FreePort(),Transport=Transport.Local,
            TestUrl=fast.Url+"/delay",Timeout=3200,Parallelism=4,UnifiedDelay=false};
        string Members(string prefix,string indent)=>string.Concat(Enumerable.Range(1,10).Select(i=>
            $"{indent}- {{name: {prefix}{i}, type: http, server: 127.0.0.1, port: {(i==10?slow:fast).Port}}}\n"));
        var profile=Single("proxies:\n"+Members("S","  ")+
            "proxy-providers:\n  Pool:\n    type: inline\n    payload:\n"+Members("D","      ")+
            "proxy-groups:\n  - {name: Main, type: select, proxies: [S1], use: [Pool]}\nrules: ['MATCH,Main']");
        vault.Save(new ClientState{Settings=prefs}.Put(profile,true));
        await using var c=new Client(vault,new FakeInternet());
        await c.Initialize();await c.Connect(ct);
        var original=c.Catalog;
        string Dynamic(int n)=>original.Nodes.Values.Single(x=>x.Provider=="Pool"&&x.RawName=="D"+n).Name;
        string[] NameList(Func<int,string> make)=>Enumerable.Range(1,10).Select(make).ToArray();
        bool all=true;
        foreach(string kind in new[]{"dynamic","static","mixed","timeout"})
        {
            string[] names=NameList(i=>kind=="static"||kind=="mixed"&&i%2==1?"S"+i:Dynamic(i));
            if(kind=="mixed")names[0]="Main";
            var tail=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var ninth=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            slow.BeforeReply=async _=>{tail.TrySetResult();await release.Task.WaitAsync(ct);};
            int events=0,seenPending=0;
            void Progress()
            {
                if(c.Probes is not {} state)return;
                if(state.Pending>0&&state.Received==state.Pending+state.Verified)Interlocked.Exchange(ref seenPending,1);
                if(state.Received>=9&&Interlocked.Increment(ref events)==1)ninth.TrySetResult();
            }
            c.TestProgress+=Progress;
            try
            {
                var task=c.TestNodes(names,ct);
                var points=Task.WhenAll(tail.Task,ninth.Task);
                if(await Task.WhenAny(points,task).WaitAsync(ct)!=points){await task;throw new Exception("W05 missing replies "+kind);}
                for(int i=0;i<50&&c.Tested+c.Unavailable<9;i++)await Task.Delay(20,ct);
                bool early=c.Probes is {Received:9,Verified:9,Pending:0,Unavailable:0,Total:10}&&!task.IsCompleted;
                Expect(early&&seenPending==(kind=="static"?0:1),"W05 progress counts pending separately "+kind);
                Console.WriteLine($"W05 {kind} nine responses before slow tail, verified={c.Tested} unavailable={c.Unavailable}");
                if(kind=="timeout")
                {
                    var completed=await task;
                    Expect(completed.Responses==9&&completed.Items[names[^1]]==SampleStatus.Timeout&&c.Tested==10,
                        "W05 timed-out tail is accounted separately from nine responses");
                }
                else
                {
                    await c.StopForConnection(c.TestHandle!,ct);
                    try{await task;throw new Exception("W05 stop was ignored");}catch(OperationCanceledException){}
                    Console.WriteLine($"W05 {kind} verified after stop={c.LastLatency?.Responses} cancelled="+
                        c.LastLatency?.Items.Values.Count(x=>x==SampleStatus.Cancelled));
                    all&=early&&c.LastLatency is {Responses:9} last&&last.Items[names[^1]]==SampleStatus.Cancelled&&
                        names.Take(9).All(n=>c.Delay(n)>0);
                }
            }
            finally {c.TestProgress-=Progress;release.TrySetResult();slow.BeforeReply=null;}
        }
        Expect(all,"W05 real provider, group, static and mixed rows are verified incrementally before stopping");
        await c.Customize(prefs with{Parallelism=1},ct);
        var target=Dynamic(1);
        var proof=c.Catalog;
        c.Latencies.Remove(target);
        var before=fast.ProxyRequests;
        ProbeProgress? pending=null;
        void StopWhileUnverified()
        {
            if(c.Probes is not {Pending:1} state)return;
            pending=state;
            c.CancelTests();
        }
        c.TestProgress+=StopWhileUnverified;
        try{await c.TestNodes([target,Dynamic(2),Dynamic(3)],ct);}
        catch(OperationCanceledException){}
        finally{c.TestProgress-=StopWhileUnverified;}
        Expect(pending is {Received:1,Verified:0,Pending:1,Total:3} frame&&
            UI.MainShell.ProbeText(frame).Contains("1 项待核验")&&UI.MainShell.ProbeText(frame,true).Contains("已核验 0 项可保留")&&
            fast.ProxyRequests==before+1&&c.Delay(target)==null&&c.LastLatency!.Items[target]==SampleStatus.Unverified&&
            c.LastLatency.Items[Dynamic(2)]==SampleStatus.Cancelled,
            "W05 stop before validation does not rank a staged reply or start another request");
        int changes=0;
        void ReplaceOne()
        {
            if(c.Probes is not {Pending:>0}||Interlocked.Increment(ref changes)!=1)return;
            var next=proof with{MemberProofs=new(proof.MemberProofs!){[target]="different"}};
            typeof(Client).GetProperty(nameof(Client.Catalog))!.SetValue(c,next);
        }
        c.TestProgress+=ReplaceOne;
        var changed=await c.TestNodes([target,Dynamic(2),"S1"],ct);
        c.TestProgress-=ReplaceOne;
        Expect(changed.Items[target]==SampleStatus.Changed&&changed.Responses==2&&c.Delay(target)==null&&
            c.Tested==2&&c.Unavailable==1,"W05 a source changed in transit is counted apart and excluded from ranking");
    }

    static async Task CheckAutomaticProbes(Vault vault)
    {
        using var a=new LocalServer();
        using var b=new LocalServer();
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct=limit.Token;
        var profile=Single($$"""
            proxies:
              - {name: A, type: http, server: 127.0.0.1, port: {{a.Port}}}
              - {name: B, type: http, server: 127.0.0.1, port: {{b.Port}}}
              - {name: C, type: http, server: 127.0.0.1, port: {{a.Port}}}
              - {name: D, type: http, server: 127.0.0.1, port: {{b.Port}}}
              - {name: E, type: http, server: 127.0.0.1, port: {{a.Port}}}
            proxy-groups:
              - {name: OneVPN, type: select, proxies: [稳定优先, 自动优选, A, B, C, D, E, DIRECT]}
              - {name: 稳定优先, type: fallback, url: '{{a.Url}}/delay', lazy: true, interval: 30, proxies: [B, C, A, D, E]}
              - {name: 自动优选, type: url-test, url: '{{a.Url}}/delay', lazy: true, interval: 60, tolerance: 15, proxies: [A, B, C, D, E]}
            rules: ['MATCH,OneVPN']
            """) with{Selection=new(){{"OneVPN","E"}}};
        var prefs=new Preferences{Port=WindowsIntegration.FreePort(),Transport=Transport.Local,TestUrl=a.Url+"/delay",UnifiedDelay=false};
        vault.Save(new ClientState{Settings=prefs}.Put(profile,true));
        await using var app=new Client(vault,new FakeInternet());
        await app.Initialize();
        string[] keys=["稳定优先","自动优选","A","B","C","D","E"];
        var results=await app.TestNodes(keys,ct);
        Expect(results.Responses==7&&keys.All(k=>app.Latencies.GetValueOrDefault(k)>0)&&
            a.ProxyRequests==4&&b.ProxyRequests==3,"offline automatic groups and all five proxy nodes get real replies");
        var report=await app.Benchmark(profile.Id,new(keys[..2],"http://measurement.invalid/paced-payload",prefs.TestUrl,
            BenchmarkPlan.MiB,2*BenchmarkPlan.MiB,5000,DownloadOnly:true),null,ct);
        Expect(report.Rows.Count==2&&report.Rows.All(row=>row.Completed)&&a.PayloadRequests==1&&b.PayloadRequests==1&&
            app.Active!.Selection.Single().Value=="E","automatic group downloads respect budget and manual selection");
        var directory=app.Catalog;
        const string group="自动优选";
        Catalog WithWinner(string name)=>directory with{Nodes=new(directory.Nodes){[group]=directory.Nodes[group] with{Now=name}}};
        var live=WithWinner("D");
        int before=b.ProxyRequests;
        var probe=new EngineProbe(new(vault),app.EngineFor(profile),profile,prefs,live,online:true);
        Expect(await probe.Delay(group,ct)>0&&b.ProxyRequests==before+1&&!SampleScope.SameMember(live,WithWinner("A"),group),
            "the observed non-first winner wins over the probe default and a change invalidates it");
        Expect(WithWinner("DIRECT").ProbeTarget(group,profile,true)==null&&WithWinner("").ProbeTarget(group,profile,true)==null&&
            WithWinner("").ProbeTarget(group,profile with{Selection=new(){{group,"removed"}}},false)==null,
            "no automatic probe replaces a missing, direct or stale pinned exit");
    }
}
