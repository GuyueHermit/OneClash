using System.IO;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task CheckIntegrity(Vault root)
    {
        var errors=new List<string>();
        void Record(bool good,string label)
        {
            if(good)Expect(true,label);
            else {Console.WriteLine("REGRESSION "+label);errors.Add(label);}
        }
        using var a=new LocalServer();
        using var b=new LocalServer();
        using var c=new LocalServer();
        var prefs=new Preferences {Port=WindowsIntegration.FreePort(),Transport=Transport.Local,TestUrl=c.Url+"/delay"};
        var pool=Single($$"""
            proxies:
              - {name: 香港 01, type: http, server: 127.0.0.1, port: {{c.Port}}}
            proxy-providers:
              One: {type: inline, payload: [{name: 香港 01, type: http, server: 127.0.0.1, port: {{a.Port}}}]}
              Two: {type: inline, payload: [{name: 香港 01, type: http, server: 127.0.0.1, port: {{b.Port}}}]}
            proxy-groups:
              - {name: Main, type: select, proxies: [香港 01], use: [One, Two]}
            rules: ['MATCH,Main']
            """);
        var vault=new Vault(Path.Combine(root.Root,"identity"));
        vault.Save(new ClientState{Settings=prefs}.Put(pool));
        await using(var app=new Client(vault,new FakeInternet()))
        {
            await app.Initialize();
            await app.Connect();
            var members=app.Catalog.Nodes["Main"].Members;
            Record(app.Catalog.Count==3&&members.Distinct().Count()==3,"P1-02 static and two homonymous providers retain distinct identities");
            await app.TestNodes(members);
            Record(a.ProxyRequests>0&&b.ProxyRequests>0&&c.ProxyRequests>0&&app.Tested==3,"P1-02 all three actual delay endpoints receive their own traffic");
            var one=Node.SourceKey("One","香港 01");
            var two=Node.SourceKey("Two","香港 01");
            Expect(app.Catalog.RestoreKey("香港 01",app.Catalog.Nodes["Main"])==null,
                "ambiguous legacy pin cannot bind by name");
            await app.TestNodes([two]);
            Expect(app.Delay(two)>0&&app.Delay(one)>0&&app.Delay("香港 01")>0,"individual delay result does not replace a homonym");
            foreach(string key in new[]{"香港 01",one,two})
            {
                var target=key==one?a:key==two?b:c;
                int prior=target.ProxyRequests;
                var report=await DownloadTest.Run(app.Package,prefs,pool,app.Catalog.Nodes[key],
                    "http://measurement.invalid/payload?distinct",Ct);
                Expect(report.Bytes==1048576&&target.ProxyRequests>prior,"download uses "+key);
            }
            await app.Star(two);await app.Choose("Main",two);
            await app.Restart();
            Expect(vault.Load().Active!.Stars.SequenceEqual([two])&&app.Catalog.Nodes["Main"].Now==two,
                "favorite and pin survive restart with the original provider");
            await RouteRequest(prefs.Port,c,"two");
            var reduced=pool.Body.Replace("use: [One, Two]","use: [One]");
            await app.Edit(pool.Id,p=>p with {Body=reduced});
            await RouteRequest(prefs.Port,c,"missing");
            Expect(b.Seen.Contains("two")&&!a.Seen.Contains("missing")&&!c.Seen.Contains("missing")&&
                app.Catalog.Nodes["Main"].Now=="REJECT","losing one source cannot silently select another");
            await app.Choose("Main","香港 01");
            await app.Restart();
            await RouteRequest(prefs.Port,c,"static");
            Expect(c.Seen.Contains("static")&&app.Active!.Stars.Contains(two),
                "a deliberate static homonym remains distinct after a second restart");
        }
        vault=new Vault(Path.Combine(root.Root,"ownership"));
        var first=Single($"proxies: [{{name: First, type: http, server: 127.0.0.1, port: {a.Port}}}]") with{Url=a.Url+"/subscription"};
        var second=Single($"proxies: [{{name: Second, type: http, server: 127.0.0.1, port: {b.Port}}}]");
        var backend=new FakeInternet();
        vault.Save(new ClientState{Settings=prefs with {Transport=Transport.SystemProxy}}.Put(first).Put(second));
        await using(var app=new Client(vault,backend))
        {
            await app.Initialize();
            await app.Connect();
            var original=app.Active!;
            await app.Use(second.Id);
            var session=app.Runtime!;
            await app.Import(original with {Title="renamed"},true,Ct,original);
            Record(app.Active!.Id==second.Id&&app.Runtime==session&&app.Catalog.Nodes.ContainsKey("Second"),"P1-05 stale active flag cannot switch back to the edited subscription");
            var takeover=new ProxyValues(3,"external:3128","<local>","");
            backend.Current=takeover;
            try{await app.Restart();}catch(UserError){}
            Record(backend.Current==takeover,"P1-04 restart before poll respects an external proxy");
            await app.Connect();
            var live=app.Runtime;
            backend.RejectWrites=true;
            await Reject(()=>app.Restart(),"restart surfaces a failed release write");
            Expect(app.Connected&&live==app.Runtime&&app.Proxy.OwnsCurrent(),"failed release keeps a working listener and the lease");
            backend.RejectWrites=false;
            await app.Restart();
            Expect(app.Connected&&live!=app.Runtime&&app.Proxy.OwnsCurrent(),"normal retry safely reacquires the same endpoint");
            foreach(var other in new[]{takeover with {Pac="https://test.invalid/pac",Flags=5},takeover with {Bypass="replace.local"},
                        takeover with {Flags=1},takeover with {Server="third:8080"}})
            {
                backend.AfterRelease=other;
                await Reject(()=>app.Restart(),"losing ownership during restart cancels proxy takeover");
                Expect(!app.Connected&&backend.Read()==other&&!app.Proxy.Active&&!File.Exists(vault.CrashRecord),
                    "externally changed PAC, exceptions, enabled flags or endpoint remain intact");
                await app.Connect();
            }
            var edited=app.State.Profiles.Single(p=>p.Id==first.Id);
            await app.Edit(edited.Id,p=>p with {Title="newer"});
            await Reject(()=>app.Import(edited with {Title="conflict"},true,Ct,edited),"overlapping title edits report a conflict");
            Expect(app.Active!.Id==second.Id&&app.State.Profiles.Single(p=>p.Id==first.Id).Title=="newer",
                "conflicting save keeps the running subscription and the newer metadata");
            var editor=app.State.Profiles.Single(x=>x.Id==first.Id);
            string refreshed=editor.Body+"\n# update while editing";
            await app.Edit(first.Id,x=>x with{Body=refreshed,ETag="changed"});
            await app.Use(first.Id);
            var sameProcess=app.Runtime;
            await app.Import(editor with{Title="after refresh"},true,Ct,editor);
            Expect(app.Runtime==sameProcess&&app.Active is {Title:"after refresh",ETag:"changed"}&&app.Active.Body==refreshed,
                "switching back and saving only a title retains the refreshed source and live process");
            await app.Use(second.Id);
            await app.Delete(first.Id);
            await Reject(()=>app.Import(editor,true,Ct,editor),"an editor cannot recreate a deleted subscription");
            Expect(app.Active!.Id==second.Id&&app.Connected&&app.Runtime==sameProcess,
                "deletion and stale save leave the other subscription running");
        }
        foreach(bool delete in new[]{true,false})
        {
            vault=new Vault(Path.Combine(root.Root,"atomic-"+delete));
            var state=new ClientState{Settings=prefs}.Put(first).Put(second);
            vault.Save(state);
            vault.Save(state.Put(first with {Title="v2"}));
            var backup=File.ReadAllBytes(vault.Data+".bak");
            await using var app=new Client(vault,new FakeInternet());
            await app.Initialize();
            using(File.Open(vault.Data,FileMode.Open,FileAccess.Read,FileShare.None))
            {
                if(delete)await Reject(()=>app.Delete(second.Id),"locked primary refuses deletion");
                else await Reject(()=>app.Edit(first.Id,p=>p with {Url=b.Url+"/subscription"}),"locked primary refuses URL change");
            }
            Record(File.Exists(vault.Data+".bak")&&backup.SequenceEqual(File.ReadAllBytes(vault.Data+".bak"))&&
                vault.Load().Profiles.Count==2,"P2-02 failed "+(delete?"deletion":"URL change")+" preserves original backup and primary");
        }
        var interrupted=new Vault(Path.Combine(root.Root,"interrupted"));
        var stateA=new ClientState{Settings=prefs}.Put(first);
        interrupted.Save(stateA);
        interrupted.Save(stateA.Put(second));
        var pending=Vault.RetireBackup(interrupted.Data);
        Expect(interrupted.Load().Profiles.Count==2&&File.Exists(interrupted.Data+".bak")&&!File.Exists(pending),
            "interruption before primary replacement reactivates its own encrypted backup");
        pending=Vault.RetireBackup(interrupted.Data);
        Vault.Write(interrupted.Data,stateA);
        Expect(interrupted.Load().Profiles.Count==1&&!File.Exists(interrupted.Data+".bak")&&!File.Exists(pending),
            "interruption after replacement never resurrects the deleted subscription");
        using(File.Open(interrupted.Data,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            // A new valid backup, and a primary that can be read but not replaced.
            Vault.Write(interrupted.Data+".bak",stateA);
            await Reject(()=>Task.Run(()=>interrupted.Save(new ClientState(),true)),"readable but irreplaceable primary aborts commit");
        }
        Expect(interrupted.Load().Profiles.Count==1&&Vault.Read<ClientState>(interrupted.Data+".bak").Profiles.Count==1,
            "replacement failure restores the backup from its reserved name");
        Expect(errors.Count==0,"identity, ownership, edits and backup integrity");
    }
}
