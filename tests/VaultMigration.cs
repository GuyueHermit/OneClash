using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task CheckEngineReview(Vault parent)
    {
        // Pure bookkeeping with distinct roles. No constructed package is executed.
        var seed=MihomoLock.Factory;
        var b=seed with{Release=seed.Release with{Tag="v1.19.35"}};
        var c=seed with{Release=seed.Release with{Tag="v1.19.34"}};
        var queued=new EngineChoice().Next(b,false);
        Expect(queued.Pending&&queued.RollbackArtifact==seed&&queued.CanRevert&&
            !queued.Next(null,false).CanRevert&&!queued.Abort().CanRevert,
            "cancelling a pending change does not offer the factory as its own rollback");
        var stable=queued.Confirm();
        var trial=stable.Next(c,false);
        Expect(stable.CanRevert&&trial.Previous==null&&trial.RollbackArtifact==b&&trial.Abort()==stable&&
            trial.Next(b,false)==stable&&trial.Confirm().Previous==b&&trial.Confirm().Verified==c,
            "pending and confirmed updates retain distinct rollback roles");
        var old=new EngineChoice(b,c,c,true){CanRollback=true};
        Expect(!old.Next(c,false).CanRevert&&!old.Abort().CanRevert,
            "a historical pending choice cannot roll back to itself");
        var cancelData=new Vault(Path.Combine(parent.Root,"cancel-tunnel"));
        var pendingState=new ClientState{Engines=new(){Installed=[b,c],Default=stable,Tunnel=trial}};
        Expect(pendingState.Engines.HasDesktop(c)&&pendingState.Engines.HasDesktop(seed)&&
            !(pendingState.Engines with{Installed=[b]}).HasDesktop(c),
            "availability of the matching probe package is independent of the desktop default");
        cancelData.Save(pendingState);
        await using(var owner=new Client(cancelData,new FakeInternet()))
        {
            await Reject(()=>owner.CancelTunnel(TunInventory.Key(b),Ct),"stale cancellation cannot replace the pending TUN version");
            Expect(owner.Engines.Tunnel==trial,"a stale TUN cancellation leaves the queued choice intact");
            await owner.CancelTunnel(TunInventory.Key(c),Ct);
            Expect(owner.Engines.Tunnel==stable&&cancelData.Load().Engines?.Tunnel==stable&&owner.Engines.Default==stable,
                "cancelling a pending TUN change also restores the client's verified choice on disk");
        }
        var inventory=new TunInventory{Revision=8,Installed=[b,c],Selected=TunInventory.Key(b),Previous=TunInventory.Key(c)};
        var delay=DeferredTunnel.Create(inventory,trial,true);
        var wait=trial with{Deferred=delay};
        var hello=TunHello.Idle(inventory);
        delay.Check(hello,wait);
        await Reject(()=>Task.FromResult(DeferredTunnel.Create(inventory with{Previous=null},trial,true)),
            "only the protected previous version can be queued as a rollback");
        await Reject(()=>Task.Run(()=>delay.Check(hello with{Revision=9},wait)),
            "a changed service inventory cannot silently accept a deferred choice");
        Expect(wait.Confirm().Deferred==null&&wait.Abort()==stable,"both commit and rollback retire deferred TUN work");
        cancelData.Save(pendingState with{Engines=pendingState.Engines! with{Tunnel=wait}});
        await using(var owner=new Client(cancelData,new FakeInternet()))
        {
            Expect(owner.Engines.Tunnel==wait,"a pending service change survives a normal desktop restart");
            await owner.CancelTunnel(TunInventory.Key(c),Ct);
            Expect(cancelData.Load().Engines?.Tunnel==stable,"a delayed service change can be cancelled without an idle pipe");
        }

        using var feed=new LocalServer{Unavailable=true};
        var p=Single("""
            proxies: [{name: X, type: http, server: 127.0.0.1, port: 1}]
            proxy-groups: [{name: Main, type: select, proxies: [X]}]
            rules: ['MATCH,Main']
            """) with{Selection=new(){{"Main","X"}},Stars=["X"]};
        var remote=OfficialRemote(feed) with{Url=feed.Url+"/subscription"};
        var blocked=Single("""
            proxies: [{name: unsafe, type: module, server: 127.0.0.1, port: 1}]
            rules: ['MATCH,unsafe']
            """);
        var state=new ClientState{Settings=new(){Transport=Transport.Local,Port=WindowsIntegration.FreePort()}}
            .Put(p).Put(remote).Put(blocked);
        var data=new Vault(Path.Combine(parent.Root,"review"));
        data.Save(state);
        await using(var app=new Client(data,new FakeInternet()))
        {
            await app.Initialize();
            var initial=app.State;
            var before=File.ReadAllBytes(data.Data);
            var all=await app.ReviewEngine(null,false,false,null,Ct);
            Expect(all.Profiles.Count==3&&all.Ready&&all.Active?.Status==EngineStatus.Checked&&
                all.Directory?.Usable==1&&all.Profiles.Single(x=>x.Id==remote.Id).Status==EngineStatus.Unknown&&
                all.Profiles.Single(x=>x.Id==blocked.Id).Status==EngineStatus.Blocked,
                "desktop review distinguishes current, uncached and incompatible saved profiles");
            var one=await app.ReviewEngine(null,true,false,null,Ct);
            var tun=await app.ReviewEngine(null,false,true,null,Ct);
            Expect(one.Ready&&one.Profiles.Count==1&&tun.Ready&&tun.Active?.Status==EngineStatus.Checked&&
                tun.Settings.TunRealDns&&!app.Connected&&ReferenceEquals(initial,app.State)&&
                File.ReadAllBytes(data.Data).SequenceEqual(before)&&feed.Requests==0,
                "review cannot fetch a missing snapshot, activate a TUN or mutate the vault");
            await Reject(()=>app.UseEngine(null,false,Ct,true,all),"wrong review scope is rejected");
            await app.Star("X");
            await Reject(()=>app.UseEngine(null,false,Ct,review:all),"stale review cannot overwrite a later choice");
            using var stop=new CancellationTokenSource();stop.Cancel();
            try{await app.ReviewEngine(null,false,false,null,stop.Token);throw new Exception("cancelled review");}
            catch(OperationCanceledException){Expect(app.Active!.Stars.Count==0,"cancelled review cannot undo a preference");}
        }
        var change=new Vault(Path.Combine(parent.Root,"replace-pin"));
        var stale=p with{Selection=new(){{"Main","old-X"},{"GLOBAL","Main"}}};
        change.Save(state with{Profiles=[stale]});
        await using(var app=new Client(change,new FakeInternet()))
        {
            await app.Initialize();
            var held=await app.ReviewEngine(null,true,false,null,Ct);
            Expect(!held.Ready&&held.Reselect?.Name=="Main"&&held.Active?.Status==EngineStatus.Blocked,
                "stale manual pin is never approved as an implicit default");
            await Reject(()=>app.UseEngine(null,false,Ct,true,held),"held pin blocks commit even if the UI is skipped");
            var denied=await app.ReviewEngine(null,false,true,null,Ct);
            Expect(!denied.Ready&&denied.Active?.Status==EngineStatus.Blocked,"TUN blocks the same stale pin with real DNS");
            await Reject(()=>app.UseEngine(null,false,Ct,review:denied,forTunnel:true),"blocked TUN review cannot be submitted");
            var proposal=new Dictionary<string,string>{{"Main","X"}};
            var fixedPin=await app.ReviewEngine(null,true,false,proposal,Ct);
            proposal.Clear();
            Expect(fixedPin.Ready&&app.Active!.Selection["Main"]=="old-X","review only proposes a manual replacement");
            await app.UseEngine(null,false,Ct,true,fixedPin);
            Expect(app.Active!.Selection["Main"]=="X"&&app.Active.Selection["GLOBAL"]=="Main"&&
                app.Active.Stars.SequenceEqual(["X"])&&app.Active.Body==stale.Body,
                "confirmed replacement preserves the other pins, favorites and subscription bytes");
        }
        var separate=new Vault(Path.Combine(parent.Root,"separate"));
        separate.Save(state with{ActiveId=remote.Id,Engines=new(){Profiles=new(){{remote.Id,new()}}}});
        await using(var app=new Client(separate,new FakeInternet()))
        {
            await app.Initialize();
            var prior=app.Active;
            var directory=app.Catalog;
            var global=await app.ReviewEngine(null,false,false,null,Ct);
            Expect(global.Ready&&global.Active==null&&global.Independent==1&&global.Profiles.Count==2&&
                !global.CanSwitchNow,"global review excludes the independent active subscription");
            await app.UseEngine(null,false,Ct,review:global);
            Expect(ReferenceEquals(prior,app.Active)&&ReferenceEquals(directory,app.Catalog)&&
                app.Engines.Profiles.ContainsKey(remote.Id)&&feed.Requests==0,
                "a separate uncached subscription cannot block or be modified by the global choice");
            await Reject(()=>app.ClearEngineOverride(Ct),"following the default also requires the affected profile snapshot");
            Expect(app.Engines.Profiles.ContainsKey(remote.Id)&&feed.Requests==0,
                "failed override removal retains the binding and makes no background requests");
        }
    }

    static async Task CheckVaultMigration(Vault parent)
    {
        const string legacyDigest="D57F3DB13D685E5998C75D48AB2EB9A0CEE66247610E2A759D46C5B0DCAEEC50";
        var original=Single("""
            proxies: [{name: A, type: http, server: 127.0.0.1, port: 1}]
            proxy-groups: [{name: Main, type: select, proxies: [A]}]
            rules: ['MATCH,Main']
            """) with{Stars=["A"],Selection=new(){{"Main","A"}}};
        var state=new ClientState{Settings=new(){Transport=Transport.Local,AutoConnect=true,Port=WindowsIntegration.FreePort()}}.Put(original);
        var factory=MihomoLock.Factory;
        string Backup(string path,byte[] input)=>path+".before-mihomo-"+Convert.ToHexStringLower(SHA256.HashData(input));
        Vault New(string id)=>new(Path.Combine(parent.Root,"migration-"+id));
        foreach(string kind in new[]{"plain","exact","same-tag","other"})
        {
            var vault=New(kind);
            InstalledCore? receipt=kind switch{
                "plain"=>null,
                "exact"=>new(factory.Release.Tag,factory.Digest.ToUpperInvariant()),
                "same-tag"=>new(factory.Release.Tag,legacyDigest),
                _=>new("v1.18.1",factory.Digest)};
            Vault.Write(vault.Data,state with{Upgrade=receipt});
            var bytes=File.ReadAllBytes(vault.Data);
            var migrated=vault.Load();
            var after=File.ReadAllBytes(vault.Data);
            var reload=vault.Load();
            bool hold=kind is "same-tag" or "other";
            Expect(migrated.Upgrade==null&&reload.MihomoFormat==ClientState.CurrentFormat&&
                reload.Active?.Id==original.Id&&reload.Active.Body==original.Body&&reload.Active.Stars.SequenceEqual(["A"])&&
                reload.Active.Selection["Main"]=="A"&&reload.Settings.AutoConnect==!hold&&
                (reload.Engines?.Default.RequiresConfirmation??false)==hold&&
                File.ReadAllBytes(Backup(vault.Data,bytes)).SequenceEqual(bytes)&&!after.SequenceEqual(bytes)&&
                after.SequenceEqual(File.ReadAllBytes(vault.Data))&&Directory.GetFiles(vault.Root,"*.before-mihomo-*").Length==1,
                "idempotent migration, exact encrypted backup and receipt policy: "+kind);
        }

        var broken=New("blocked");
        broken.Save(new ClientState());
        Vault.Write(broken.Data,state,true);
        var legacy=File.ReadAllBytes(broken.Data);
        string backup=Backup(broken.Data,legacy);
        File.WriteAllBytes(backup,[0,1,2]);
        await Reject(()=>Task.Run(broken.Load),"a conflicting migration backup stops before replacing the primary");
        Expect(!broken.Recovered&&File.ReadAllBytes(broken.Data).SequenceEqual(legacy)&&new FileInfo(backup).Length==3,
            "migration conflict never rolls back to a stale .bak or overwrites the other file");
        File.Move(backup,backup+".conflict");
        using(File.Open(broken.Data,FileMode.Open,FileAccess.Read,FileShare.Read))
            await Reject(()=>Task.Run(broken.Load),"interrupted primary replacement is retriable");
        Expect(File.ReadAllBytes(backup).SequenceEqual(legacy)&&File.ReadAllBytes(broken.Data).SequenceEqual(legacy)&&
            broken.Load().Active?.Id==original.Id&&!Directory.GetFiles(broken.Root,"*.tmp").Any(),
            "retry after backup commit uses the existing complete encrypted backup");
        Vault.Write(broken.Data,state with{MihomoFormat=ClientState.CurrentFormat+1},true);
        var newer=File.ReadAllBytes(broken.Data);
        await Reject(()=>Task.Run(broken.Load),"never downgrade a future vault from the previous backup");
        Expect(!broken.Recovered&&newer.SequenceEqual(File.ReadAllBytes(broken.Data)),"future primary remains byte-identical");

        var recovery=New("recovery");
        Vault.Write(recovery.Data+".bak",state);
        var savedBackup=File.ReadAllBytes(recovery.Data+".bak");
        File.WriteAllBytes(recovery.Data,[0]);
        Expect(recovery.Load().Active?.Id==original.Id&&recovery.Recovered&&
            File.ReadAllBytes(Backup(recovery.Data+".bak",savedBackup)).SequenceEqual(savedBackup)&&
            Vault.Read<ClientState>(recovery.Data).MihomoFormat==ClientState.CurrentFormat&&
            recovery.Load().Active?.Id==original.Id&&!recovery.Recovered,
            "recovery from a previous schema archives the correct backup bytes exactly once");

        var dev=New("old-dev");
        var retired=factory with{Release=factory.Release with{AssetId=0,Id="removed"}};
        var same=factory with{Release=factory.Release with{AssetId=0},Digest=legacyDigest};
        var other=Single(original.Body);
        var old=new DesktopEngines{Installed=[retired,same],Profiles=new(){
            [original.Id]=new(retired),[other.Id]=new(same)},Retired=new(){
            ["Endpoint"]=JsonSerializer.SerializeToElement(new{Port=10001,Socks=true}),
            ["Choices"]=JsonSerializer.SerializeToElement(new Dictionary<string,object>{{original.Id+"/removed",original.Selection}})}};
        Vault.Write(dev.Data,state.Put(other) with{Engines=old});
        var before=File.ReadAllBytes(dev.Data);
        await using(var app=new Client(dev,new FakeInternet()))
        {
            await app.Initialize();
            Expect(app.Engines is {Installed.Count:0,Default.RequiresConfirmation:true,Tunnel.RequiresConfirmation:false}&&
                app.Engines.For(original).RequiresConfirmation&&app.Engines.For(other).RequiresConfirmation&&
                !app.Prefs.AutoConnect&&app.Engines.Retired==null&&File.ReadAllBytes(Backup(dev.Data,before)).SequenceEqual(before),
                "archived development fields cannot become runnable packages");
            await Reject(()=>app.ConnectAutomatically(Ct),"automatic launch stays blocked for a retired choice");
            await Reject(()=>app.TestNodes(["A"],Ct),"a speed test cannot implicitly confirm the removed engine");
            await app.UseEngine(null,false,Ct,profileOnly:true);
            Expect(!app.Engines.For(original).RequiresConfirmation&&app.Engines.For(other).RequiresConfirmation&&
                app.Engines.Default.RequiresConfirmation&&!app.Connected&&app.Active?.Selection["Main"]=="A",
                "confirming one subscription does not authorize the default or other subscriptions");
            await Reject(()=>app.ClearEngineOverride(Ct),"an unconfirmed default cannot silently replace a confirmed choice");
            await app.UseEngine(null,false,Ct);
            Expect(!app.Engines.Default.RequiresConfirmation&&dev.Load().Engines!.For(other).RequiresConfirmation,
                "default confirmation leaves an unrelated retired choice suspended across restart");
        }

        var split=New("split");
        var prior=factory with{Release=factory.Release with{Tag="v1.19.35",AssetId=100}};
        split.Save(state with{Settings=state.Settings with{Transport=Transport.Tun,AutoConnect=false},
            Engines=new(){Installed=[prior],Tunnel=new(prior)}});
        await using var offline=new Client(split,new FakeInternet());
        Expect(offline.EngineFor(original)==prior&&offline.SamplePath.Contains(prior.Release.Tag),
            "offline TUN probes resolve the selected tunnel artifact, never the desktop default");
    }
}
