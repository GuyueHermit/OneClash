using System.IO;
using System.Text;
using OneClash.Engine;
using static OneClash.Tests.MihomoEvidence;

namespace OneClash.Tests;

internal static partial class Program
{
    sealed partial class RouteLab
    {
        internal async Task Measurements()
        {
            for(int index=0;index<kits.Length;index++)
            {
                string role=index==0?"A":"B",a=Node.SourceKey("Lab","A"),b=Node.SourceKey("Lab","B");
                var next=kits[index];
                await Case("probe/"+role,async (flags,events)=>{
                    await using var client=new Client(vault,new FakeInternet());
                    await client.Initialize();await client.UseEngine(next,false,ct);await client.Connect(ct);
                    var current=(CoreSession)client.Runtime!;
                    int pid=current.ProcessId;
                    var original=await current.Stats(false,ct);
                    int heads=Left.HeadRequests,wrong=Right.HeadRequests+Right.PayloadRequests+Target.HeadRequests+Target.PayloadRequests;
                    var delays=await client.TestNodes([a],ct);
                    flags["latency"]=delays.Responses==1&&Left.HeadRequests>heads;
                    var plan=new BenchmarkPlan([a],Target.Url+"/paced-payload",Settings.TestUrl,524288,524288,5000);
                    bool reserved=true;
                    long usage=0;
                    var combined=await client.Benchmark(subscriptionId,plan,row=>{
                        reserved&=row.Used>=usage&&row.Used+row.Reserved<=plan.Budget&&row.Reserved>=0;
                        usage=row.Used;
                    },ct);
                    var sample=combined.Rows.Single();
                    flags["budget"]=reserved&&combined.Used==plan.Budget&&usage==combined.Used&&Left.LastRange=="bytes=0-524287";
                    flags["combined"]=sample.Status=="ok"&&sample.Idle.Valid==3&&sample.Loaded.Valid==3&&sample.Delta.HasValue;
                    heads=Left.HeadRequests;
                    var download=await client.Benchmark(subscriptionId,plan with{DownloadOnly=true},null,ct);
                    flags["download"]=Left.HeadRequests==heads&&download.Used==plan.Budget&&download.Rows.Single().Completed;
                    var empty=await current.Stats(false,ct);
                    flags["isolated"]=original.Down==empty.Down&&original.Up==empty.Up&&
                        wrong==Right.HeadRequests+Right.PayloadRequests+Target.HeadRequests+Target.PayloadRequests;
                    using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var pause=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    Left.BeforeReply=async line=>{
                        if(!line.Contains("/paced-payload"))return;
                        entered.TrySetResult();await pause.Task.WaitAsync(TimeSpan.FromSeconds(12));
                    };
                    bool cancelled=false;
                    try
                    {
                        var pending=client.Benchmark(subscriptionId,plan,null,stop.Token);
                        await entered.Task.WaitAsync(TimeSpan.FromSeconds(12),ct);
                        events.Add(await Packet(client,index));
                        var workers=client.ActiveProbes;
                        flags["concurrency"]=client.Testing&&!pending.IsCompleted&&current.ProcessId==pid&&events[0].Owner&&
                            workers is [{Pid:>0}]&&workers[0].Pid!=pid&&workers[0].Package==next&&
                            client.ProbeSummary.Contains(next.Digest[..12]);
                        stop.Cancel();
                        try{await pending;}catch(OperationCanceledException)when(!ct.IsCancellationRequested){cancelled=true;}
                    }
                    finally{Left.BeforeReply=null;pause.TrySetResult();}
                    events.Add(await Packet(client,index));
                    flags["cancel"]=cancelled&&!client.Testing&&current.Alive&&events[1].Owner&&
                        client.ActiveProbes.Length==0&&client.ProbeSummary=="未运行";
                    flags["unchanged"]=client.Runtime==current&&current.ProcessId==pid&&client.Catalog.Nodes["Main"].Now==b&&
                        current.Package==next&&client.EngineFor(client.Active)==next;
                    await client.Disconnect();
                });
                await Case("usage/"+role,async (flags,events)=>{
                    await using var client=new Client(vault,new FakeInternet());
                    await client.Initialize();await client.UseEngine(next,false,ct);await client.Connect(ct);
                    var current=(CoreSession)client.Runtime!;
                    await client.ConfigureUsage(0,true,ct);
                    var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var resume=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    string id=Ticket();
                    Right.BeforeReply=async line=>{
                        if(!line.Contains(id))return;
                        entered.TrySetResult();await resume.Task.WaitAsync(TimeSpan.FromSeconds(12));
                    };
                    var open=RouteRequest(Settings.Port,Target,id,"/chunk/4096",timeout:14000);
                    try
                    {
                        await entered.Task.WaitAsync(TimeSpan.FromSeconds(8),ct);
                        var flow=await current.Stats(true,ct);
                        flags["attribution"]=flow.Flows.Any(x=>x.Chain.Contains(b))&&flow.Usage?.Values.Any(x=>
                            x.Node=="B"&&x.Provider=="Lab"&&x.Up>0)==true;
                        await client.Poll(true);await client.ConfigureUsage(0,true,ct);await client.Poll(false);
                        flags["reset"]=client.Usage.Read(DateTimeOffset.Now,false).Total.Sum==0;
                    }
                    finally{Right.BeforeReply=null;resume.TrySetResult();}
                    if(!await open||!Right.Seen.TryDequeue(out var held)||held!=id+"/chunk/4096")throw new InvalidDataException("Flow");
                    events.Add(await Packet(client,index));
                    await client.Poll(true);
                    var prior=client.Usage.Read(DateTimeOffset.Now,false);
                    await client.Poll(false);
                    flags["watermark"]=prior.Total==client.Usage.Read(DateTimeOffset.Now,false).Total&&prior.Total.Down>=8192&&
                        prior.Nodes.Values.Sum(v=>v.Sum)==prior.Total.Sum&&prior.Apps.Values.Sum(v=>v.Sum)==prior.Total.Sum;
                    var checks=await client.TestNodes([a],ct);
                    await client.Poll(false);
                    flags["excluded"]=checks.Responses==1&&client.Usage.Read(DateTimeOffset.Now,false).Total==prior.Total;
                    await client.Customize(Settings with{Mode=Routing.Direct},ct);
                    events.Add(await Packet(client,index,true));
                    await client.Poll(true);await client.Disconnect();
                    var saved=client.Usage.Read(DateTimeOffset.Now,false);
                    var nextBook=new UsageLedger(vault.Root);
                    flags["restart"]=!nextBook.Unreadable&&nextBook.Read(DateTimeOffset.Now,false).Total==saved.Total;
                    var ledger=Vault.Read<UsageBook>(client.Usage.FileName);
                    flags["daily"]=saved.Total.Down>=prior.Total.Down+4096&&ledger.Schema==1&&ledger.Days.Count>0&&
                        ledger.Days.Values.Sum(d=>d.Total.Sum)==saved.Total.Sum&&
                        !Encoding.UTF8.GetString(File.ReadAllBytes(client.Usage.FileName)).Contains("oneclash",StringComparison.OrdinalIgnoreCase);
                    // Verify the supported previous ledger format and charge deltas from
                    // real observations across a month boundary. No wall clock changes.
                    var archive=new UsageLedger(new Vault(Path.Combine(vault.Root,"old-"+role)).Root);
                    var midnight=new DateTimeOffset(2026,8,1,0,0,0,TimeSpan.FromHours(8));
                    var session=new object();
                    archive.Observe(session,subscriptionId,new(prior.Total.Down,prior.Total.Up,0,0,[]),midnight.AddSeconds(-1));
                    archive.Observe(session,subscriptionId,new(saved.Total.Down,saved.Total.Up,0,0,[]),midnight);
                    await archive.Flush(true);
                    var migrated=new UsageLedger(Path.GetDirectoryName(archive.FileName)!);
                    flags["migration"]=migrated.Read(midnight.AddSeconds(-1),false).Total==prior.Total&&
                        migrated.Read(midnight,false).Total.Sum==saved.Total.Sum-prior.Total.Sum;
                    await client.Customize(Settings,ct);
                });
            }
        }
    }
}
