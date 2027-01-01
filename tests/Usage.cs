using System.IO;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task CheckUsage(Vault root)
    {
        var vault=new Vault(Path.Combine(root.Root,"usage"));
        var ledger=new UsageLedger(vault.Root);
        object old=new(),next=new();
        var july=new DateTimeOffset(2026,7,31,23,59,59,TimeSpan.FromHours(8));
        var august=july.AddSeconds(1);
        Traffic Feed(long d,long u,string node="HK",string provider="One",string app="app.exe")=>
            new(d,u,0,0,[]){Usage=new(1,[new(1,node,provider,app,d,u)])};
        var one=Feed(100,20);
        Expect(ledger.Read(july,true).Total.Sum==0&&ledger.LimitMiB==0&&!File.Exists(ledger.FileName),
            "legacy profile opens with an empty independent local ledger and no reminder");
        ledger.Observe(old,"profile",one,july);
        ledger.Observe(old,"profile",one,july);
        ledger.Observe(old,"profile",Feed(250,30),august);
        ledger.Observe(old,"profile",one,july);
        Expect(ledger.Read(july,true).Total.Sum==120&&ledger.Read(august,false).Total==new UsageBytes(150,10),
            "midnight and month rollover charge only positive deltas, late samples are ignored");
        ledger.Observe(old,"profile",Feed(260,30),august.ToOffset(TimeSpan.Zero));
        ledger.Observe(old,"profile",Feed(300,30),august.AddHours(7));
        Expect(ledger.Read(july,false).Total.Sum==130&&ledger.Read(august,true).Total.Sum==200,
            "timezone reversal and sleep keep observed local days and exact totals");
        ledger.Observe(next,"other",Feed(10,2),august);
        ledger.Observe(next,"other",Feed(80,8,"https://test.invalid/secret","Two","C:\\hidden\\private.exe"),august);
        var month=ledger.Read(august,true);
        Expect(month.Total.Sum==300&&month.Nodes.Count==3&&month.Apps["app.exe"].Sum==212&&month.Apps[UsageLedger.Unknown].Sum==88,
            "same aliases in different subscriptions are separate, unverified process paths are unknown");
        await ledger.Flush(true);
        var saved=JsonSerializer.Serialize(Vault.Read<UsageBook>(ledger.FileName));
        Expect(!saved.Contains("test.invalid")&&!saved.Contains("private.exe")&&!saved.Contains("secret")&&!saved.Contains("profile")&&
            !System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(ledger.FileName)).Contains("app.exe"),
            "encrypted storage excludes URLs, process paths, domain history and subscription identifiers");
        var recovered=new UsageLedger(vault.Root);
        Expect(recovered.Read(august,true).Total.Sum==300,"durable usage snapshot survives restart");
        await ledger.Configure(1,true);
        ledger.Observe(next,"other",Feed(10,2),august);
        Expect(ledger.Read(august,true).Total.Sum==0,"clearing live counters retains their watermarks");
        var big=Feed(1048586,2);
        Expect(ledger.Observe(next,"other",big,august)&&!ledger.Observe(next,"other",big,august),
            "opt-in local threshold emits once per month");
        await ledger.Flush(false);
        recovered=new UsageLedger(vault.Root);
        Expect(!recovered.Observe(old,"other",big,august)&&recovered.Read(august,true).Total.Sum==2097164,
            "notification watermark is durable across process restart");
        await recovered.Configure(0,false);
        var unknown=new Traffic(123,45,0,0,[new("id","not-stored.test","1.2.3.4","80","guess.exe","TCP","MATCH","HK",3,1,july)]);
        Expect(!recovered.Observe(next,"other",unknown,august.AddMonths(1))&&
            recovered.Read(august.AddMonths(1),true).Nodes[UsageLedger.Unknown].Sum==168,
            "older service totals stay unknown rather than inferred from unrelated active connections");
        using(File.Open(ledger.FileName,FileMode.Open,FileAccess.Read,FileShare.None))
        {
            var locked=new UsageLedger(vault.Root);
            Expect(locked.Unreadable,"a locked ledger is never silently reset");
            await Reject(()=>locked.Configure(1,false),"failed settings change preserves an unreadable ledger");
        }
        Expect(new UsageLedger(vault.Root).Read(august,true).Total.Sum==2097164,
            "the previous checkpoint survives an unflushed session or denied write");

        var dense=new UsageLedger(new Vault(Path.Combine(root.Root,"bounded")).Root);
        var entries=Enumerable.Range(0,300).Select(i=>new UsageCounter(3,"node-"+i,"","app"+i+".exe",4,1)).ToArray();
        dense.Observe(next,"other",new Traffic(1200,300,0,0,[]){Usage=new(3,entries)},july);
        var many=dense.Read(july,false);
        Expect(many.Total.Sum==1500&&many.Apps.Count==257&&many.Nodes.Count==257&&many.Nodes[UsageLedger.Unknown].Sum==220,
            "a high-cardinality day is bounded and overflow stays in the totals");
        for(int i=1;i<=65;i++)dense.Observe(new object(),"other",Feed(2,3),july.AddDays(i));
        await dense.Flush(true);
        Expect(Vault.Read<UsageBook>(dense.FileName).Days.Count==64&&dense.Read(july,false).Total.Sum==0&&
            dense.Read(july.AddDays(65),false).Total.Sum==5,"only the most recent 64 active local dates survive");
        using var a=new LocalServer();
        using var b=new LocalServer();
        using var target=new LocalServer();
        var local=new Vault(Path.Combine(root.Root,"accounting"));
        var prefs=new Preferences{Transport=Transport.Local,Port=WindowsIntegration.FreePort(),IdentifyProcesses=true};
        var p=Single($$"""
            proxy-providers:
              One: {type: inline, payload: [{name: HK, type: http, server: 127.0.0.1, port: {{a.Port}}}]}
              Two: {type: inline, payload: [{name: HK, type: http, server: 127.0.0.1, port: {{b.Port}}}]}
            proxy-groups: [{name: Main, type: select, use: [One, Two]}]
            rules: ['MATCH,Main']
            """) with{Selection=new(){{"Main",Node.SourceKey("One","HK")}}};
        local.Save(new ClientState{Settings=prefs}.Put(p));
        await using var client=new Client(local,new FakeInternet());
        await client.Initialize();await client.Connect();
        for(int i=0;i<6;i++)Expect(await RouteRequest(prefs.Port,target,"short-"+i,"/chunk/16384"),"short route to first source "+i);
        await client.Choose("Main",Node.SourceKey("Two","HK"));
        await RouteRequest(prefs.Port,target,"after-switch","/chunk/8192");
        await client.Poll(false);
        UsagePeriod Today()=>client.Usage.Read(DateTimeOffset.Now,false);
        var today=Today();
        Console.WriteLine("Usage "+JsonSerializer.Serialize(today));
        Expect(today.Total.Down==client.Traffic.Down&&today.Total.Up==client.Traffic.Up&&today.Total.Down>=6*16384+8192&&
            today.Nodes.Values.Sum(x=>x.Sum)==today.Total.Sum&&today.Apps.Values.Sum(x=>x.Sum)==today.Total.Sum&&
            today.Nodes.Keys.All(k=>k==UsageLedger.Unknown||k.Contains("One")||k.Contains("Two"))&&
            a.Seen.Count==6&&b.Seen.Count==1&&target.Seen.IsEmpty,
            "two real providers receive all seven requests, totals reconcile and closed-only bytes are not guessed");
        string caller=Path.GetFileName(Environment.ProcessPath!);
        Expect(today.Apps.Keys.All(name=>name==UsageLedger.Unknown||name.Equals(caller,StringComparison.OrdinalIgnoreCase)),
            "OS app attribution is the originating process or explicitly unknown");
        await client.Poll(false);Expect(Today().Total==today.Total,"repeat poll never counts completed flows twice");
        await client.Restart();
        await RouteRequest(prefs.Port,target,"restart","/chunk/32768");
        await client.Disconnect();
        Expect(new UsageLedger(local.Root).Read(DateTimeOffset.Now,false).Total.Down>=today.Total.Down+32768,
            "normal restart and disconnect settle the final bytes before closing");
        await client.Connect();
        await RouteRequest(prefs.Port,target,"clear-before","/chunk/16384");
        await client.ConfigureUsage(0,true);
        await client.Poll(false);
        Expect(Today().Total.Sum==0,"live clear takes a fresh watermark before discarding history");
        await RouteRequest(prefs.Port,target,"clear-after","/chunk/4096");
        await client.Poll(false);
        Expect(Today().Total.Down>=4096&&Today().Total.Down<8192,"only post-clear data enters the new ledger");
        var before=Today().Total;
        var second=p with{Id=Guid.NewGuid().ToString("N"),Title="Different subscription",
            Selection=new(){{"Main",Node.SourceKey("Two","HK")}}};
        int original=client.Runtime!.ProcessId;
        await client.Import(second,true);
        await RouteRequest(prefs.Port,target,"post-swap","/chunk/2048");
        await client.Poll(false);
        var switched=Today();
        Expect(client.Runtime!.ProcessId!=original&&switched.Nodes.Values.Sum(x=>x.Sum)==switched.Total.Sum&&switched.Total.Down-before.Down is >=2048 and <4096,
            "a hot profile replacement has its own epoch even for an identical provider and node");
    }
}
