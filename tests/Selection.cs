using System.IO;
using OneClash.Engine;
using static OneClash.Engine.YamlTools;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task CheckSelections(Vault root)
    {
        using var server=new LocalServer();
        var vault=new Vault(Path.Combine(root.Root,"selection"));
        var settings=new Preferences {Transport=Transport.Local,Mode=Routing.Global,Port=WindowsIntegration.FreePort()};
        var profile=Single($$"""
            proxies:
              - {name: A, type: http, server: 127.0.0.1, port: {{server.Port}}}
              - {name: B, type: http, server: 127.0.0.1, port: {{server.Port}}}
            proxy-groups:
              - {name: Main, type: select, proxies: [A, B, DIRECT]}
              - {name: Fast, type: url-test, proxies: [A, B], url: "{{server.Url}}/delay"}
              - {name: Backup, type: fallback, proxies: [A, B], url: "{{server.Url}}/delay"}
              - {name: Balance, type: load-balance, proxies: [A, B], url: "{{server.Url}}/delay"}
            """) with { Selection=new(){{"GLOBAL","Removed"},{"Main","B"}} };
        var prepared=Configuration.Build(profile,settings);
        var managed=Read(prepared.Yaml).Seq("proxy-groups")!.Children.Last() as YamlDotNet.RepresentationModel.YamlMappingNode;
        Expect(managed?.Text("name")=="GLOBAL"&&managed.Seq("proxies")!.Children.First().Str()=="REJECT",
            "generated GLOBAL blocks traffic before restoring the configured route");
        Expect(prepared.Catalog.CurrentNode(Routing.Global)=="B","offline GLOBAL ignores a removed node");
        var custom=profile with {Body=profile.Body+"\n  - {name: GLOBAL, type: select, proxies: [DIRECT, A]}\n"};
        var guarded=Configuration.Build(custom,settings);
        Expect(guarded.Catalog.CurrentNode(Routing.Global)=="A"&&guarded.Catalog.HideInitialReject&&
            guarded.Catalog.Nodes["GLOBAL"].Members.SequenceEqual(["DIRECT","A"]),
            "stale choice in custom GLOBAL skips DIRECT when the primary is not a member");
        var nested=profile with {Body=profile.Body.Replace("[A, B, DIRECT]","[DIRECT, A]"),
            Selection=new(){{"GLOBAL","Main"},{"Main","Removed"}}};
        var unavailable=Configuration.Build(nested,settings).Catalog;
        Expect(unavailable.CurrentNode(Routing.Global)=="REJECT"&&unavailable.NeedsChoice(nested),
            "a missing pin in a nested manual group cannot fall through to DIRECT");
        var blocked=custom with {Body=custom.Body.Replace("[DIRECT, A]","[DIRECT]")};
        var blockedIndex=Configuration.Build(blocked,settings).Catalog;
        await Reject(()=>Task.FromResult(blockedIndex.GlobalChoice(blocked,true)),
            "a stale GLOBAL without a proxy route cannot silently become DIRECT");
        vault.Save(new ClientState{Settings=settings});
        await using var app=new Client(vault,new FakeInternet());
        await app.Initialize();
        await app.Import(profile,true);
        await Reject(()=>app.Choose("Balance","A"),"offline load balance is read-only");
        await Reject(()=>app.Choose("Main",""),"manual groups cannot clear a selection");
        await app.Choose("Fast","B");
        await app.Choose("Fast","");
        Expect(!app.Active!.Selection.ContainsKey("Fast")&&app.Catalog.Nodes["Fast"].Now=="",
            "offline automatic reset removes the override and the fixed display");
        await app.Connect();
        Expect(app.Catalog.Nodes["GLOBAL"].Now=="Main"&&app.Catalog.CurrentNode(Routing.Global)=="B",
            "live GLOBAL uses the restored primary after a node disappears");
        await Reject(()=>app.Choose("Balance","B"),"live load balance is read-only");
        foreach(string name in new[]{"Fast","Backup"})
        {
            await app.Choose(name,"B");
            Expect(app.Active!.Selection[name]=="B"&&app.Catalog.Nodes[name].Now=="B",name+" supports manual preference");
            using(File.Open(vault.Data,FileMode.Open,FileAccess.Read,FileShare.None))
                await Reject(()=>app.Choose(name,""),name+" reset reports storage failure");
            Expect(app.Active!.Selection[name]=="B"&&app.Catalog.Nodes[name].Now=="B",name+" restores preference on failure");
            await app.Choose(name,"");
            Expect(!app.Active!.Selection.ContainsKey(name)&&!vault.Load().Active!.Selection.ContainsKey(name),
                name+" live reset is persisted without an empty pin");
        }
        await app.Choose("GLOBAL","DIRECT");
        await app.Restart();
        Expect(app.Catalog.CurrentNode(Routing.Global)=="DIRECT","explicit DIRECT survives restart");
        await app.Choose("GLOBAL","A");
        await app.Edit(profile.Id,p=>p with {Body=p.Body.Replace("name: A,","name: C,").Replace("[A, B","[C, B")});
        Expect(app.Catalog.CurrentNode(Routing.Global)=="B","live reload recovers a removed global choice");
        var reminders=new List<bool>();
        app.ChoiceChanged+=reminders.Add;
        await app.Customize(settings with {Mode=Routing.Rule});
        await app.Edit(profile.Id,_=>nested);
        await app.Customize(settings);
        Expect(app.Catalog.CurrentNode(Routing.Global)=="REJECT"&&app.Catalog.NeedsChoice(app.Active!)&&
            app.Active!.Selection["Main"]=="Removed","switching from rule mode keeps a stale nested choice blocked until reselected");
        await app.Edit(profile.Id,_=>custom);
        Expect(reminders.SequenceEqual([true,false])&&!Client.ChoiceReminder.Contains("阻"),
            "A03 a held group emits one neutral reminder and resolves on source recovery");
        app.ChoiceChanged-=reminders.Add;
        Expect(app.Catalog.CurrentNode(Routing.Global)=="A"&&app.Catalog.Nodes["GLOBAL"].Members.SequenceEqual(["DIRECT","A"]),
            "custom global selection recovers without exposing the temporary guard");
        await app.Edit(profile.Id,p=>p with {Body=p.Body+"\n# explicit default",Selection=[]});
        Expect(app.Catalog.CurrentNode(Routing.Global)=="DIRECT","custom default is restored when no saved choice was lost");
    }
}
