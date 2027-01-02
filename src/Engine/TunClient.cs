#if !ONECLASH_TUNNEL
namespace OneClash.Engine;

// A connected service only accepts a read-only check. Bind the user's
// delayed choice to that exact inventory and recheck it on an idle pipe.
internal sealed record DeferredTunnel(long Revision,bool Rollback)
{
    internal static DeferredTunnel Create(TunInventory? view,EngineChoice choice,bool rollback)
    {
        var key=TunInventory.Key(choice.Selected);
        if(!choice.Pending||view is not {Pending:null,Trial:null}||view.Selected!=TunInventory.Key(choice.Verified)||
           view.Find(key)!=choice.Selected||rollback&&view.Previous!=key)
            throw new UserError(TunInventory.Changed);
        return new(view.Revision,rollback);
    }
    internal void Check(TunHello hello,EngineChoice choice)
    {
        if(!choice.Pending||hello.Revision!=Revision||hello.Pending!=null||hello.Selected!=TunInventory.Key(choice.Verified)||
           Rollback&&hello.Previous!=TunInventory.Key(choice.Selected))
            throw new UserError(TunInventory.Changed);
    }
}

internal sealed partial class Client
{
    internal static EnginePackage? TunnelPackage(IEngineSession? runtime)=>runtime switch
    {
        TunSession pipe=>pipe.Package,
        CoreSession {IsTunnel:true} local when local.Package!=MihomoLock.Factory=>local.Package,
        _=>null
    };
    internal TunRoot? TunnelLocation=>_sandbox||TunService.Conflict?null:TunService.Installed?
        new TunRoot():WindowsIntegration.IsAdministrator?new TunRoot(true):null;
    internal bool CanStageTunnel=>TunnelLocation is {} root&&(root.Direct||TunService.InspectHost().CanMaintain);
    internal TunInventory? TunnelInventory=>TunnelLocation is {} location?TunLedger.Inspect(location):null;
    internal Task StageTunnel(EnginePackage package,bool remove,CancellationToken ct)=>Exclusive(async token=>
    {
        if(Testing||ProviderLoading)throw new UserError("请先停止测速或等待读取完成。");
        if(!CanStageTunnel||TunnelLocation is not {} root)throw new UserError(TunProtocol.UpgradeService);
        if(package.Release.Id!="mihomo"||remove&&(TunnelPackage(Runtime)==package||Engines.Tunnel.Selected==package))
            throw new UserError(TunInventory.Missing);
        await TunService.MaintainEngine(package,remove,root,token);
    },ct);
    internal Task CancelTunnel(string key,CancellationToken ct)=>Exclusive(async token=>
    {
        if(Testing||ProviderLoading)throw new UserError("请先停止测速或等待读取完成。");
        var next=Engines.Tunnel;
        var view=TunnelInventory;
        bool local=next.Pending&&TunInventory.Key(next.Selected)==key;
        if(next.Trial||view?.Trial!=null||!local&&view?.Pending!=key)throw new UserError(TunInventory.Changed);
        if(local)
        {
            bool idle=!Connected&&Prefs.Transport==Transport.Tun;
            if(idle&&Probing)await StopInternal();
            token.ThrowIfCancellationRequested();
            // Save first. If clearing the service fails, its remaining queue
            // blocks a mismatched launch and can be cancelled independently.
            await Save(State with{Engines=Engines with{Tunnel=next.Abort()}});
            if(idle)ResetMeasurements(keepReport:true);
        }
        if(view?.Pending==key)await ResetTunnel(key,token,view.Revision);
    },ct);
    async Task ResetTunnel(string key,CancellationToken ct,long? revision=null)
    {
        if(TunnelLocation is not {} root||TunnelInventory is not {} current||current.Pending!=key)
        {
            if(revision!=null)throw new UserError(TunInventory.Changed);
            return;
        }
        if(revision!=null&&current.Revision!=revision)throw new UserError(TunInventory.Changed);
        if(root.Direct)
        {
            TunLedger.Open(root).Change(s=>s.Cancel(key),current.Revision);
            return;
        }
        using var pipe=await TunService.Open(ct,true);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var info=await TunProtocol.Negotiate(pipe,current.Find(key),deadline.Token);
        if(info.Revision!=current.Revision)throw new UserError(TunInventory.Changed);
        await TunProtocol.Write(pipe,new TunRequest("cancel-v2",Name:key),deadline.Token);
        var reply=await TunProtocol.Read<TunReply>(pipe,deadline.Token);
        if(reply.Error!=null||reply.Answers is not ["cancelled",var value]||value!=key)
            throw new UserError(TunInventory.Changed);
    }
    async Task UndoTunnelChoice(EnginePackage? package)
    {
        try{await ResetTunnel(TunInventory.Key(package),_close.Token);}
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {Log.Add("未能取消待应用的虚拟网卡内核，请在服务副本中核对。","warning");}
    }
    async Task<IEngineSession> OpenTunnel(Profile p,Preferences settings,CancellationToken ct)
    {
        settings=TunSafety.Runtime(settings);
        var package=TunnelFor(p);
        if(_sandbox)
        {
            if(_sandboxTunnel==null||package!=null)throw new UserError(TunInventory.Missing);
            return await _sandboxTunnel(Log,p,settings,ct);
        }
        if(package is {Release.Id:not "mihomo"})throw new UserError(TunInventory.Missing);
        if(TunService.Conflict)throw TunService.MaintenanceError(42);
        if(TunService.Ready)return await TunSession.Connect(Log,p,settings,ct,package);
        if(TunnelLocation is not {Direct:true} root)throw new UserError(TunProtocol.UpgradeService);
        root.Create();
        var ledger=TunLedger.Open(root);
        string path=Path.Combine(root.Data,"active-session.lock");
        if(File.Exists(path))TunPermissions.Verify(new FileInfo(path));
        FileStream? guard=null;
        ITunInstance? active=null;
        Guid? trial=null;
        try
        {
            try{guard=File.Open(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException ex){throw new UserError(TunHealth.Busy,ex);}
            ledger.Recover();
            var state=ledger.Snapshot();
            string key=TunInventory.Key(package);
            if(state.Find(key)!=package)throw new UserError(TunInventory.Missing);
            var id=Guid.NewGuid();
            ledger.Change(s=>s.Begin(key,id),state.Revision);
            trial=id;
            active=await CoreSession.Start(EngineStore.ProtectedReplica(root),package??MihomoLock.Factory,p,settings,ct,Log);
            active.Identity.Verify(active.ProcessId,package);
            if(!await active.Healthy(settings.Port,ct))throw new UserError(TunSafety.Lost);
            ct.ThrowIfCancellationRequested();
            ledger.Change(s=>s.Finish(id,true));
            trial=null;
            ((CoreSession)active).DirectLease=guard;
            guard=null;
            return active;
        }
        catch
        {
            try{if(active!=null)await active.DisposeAsync();}
            finally{if(trial is {} id)ledger.Change(s=>s.Finish(id,false));}
            throw;
        }
        finally{guard?.Dispose();}
    }
    // Checks come before the previous lease is released. A connected host
    // uses that lease's authenticated pipe, never a second parallel client.
    internal async Task<Catalog> PreviewTunnel(EnginePackage? package,Profile p,Preferences prefs,
        CancellationToken ct,bool choose=false,bool rollback=false,DeferredTunnel? deferred=null)
    {
        prefs=TunSafety.Runtime(prefs);
        if(package is {Release.Id:not "mihomo"})throw new UserError(TunInventory.Missing);
        if(deferred!=null&&(!choose||!CanStageTunnel||TunnelLocation is not {Direct:false}||Runtime is TunSession||
            package!=Engines.Tunnel.Selected||deferred.Rollback!=rollback))throw new UserError(TunInventory.Changed);
        if(package==null&&(_sandbox||!CanStageTunnel))
            return await CoreSession.Validate(Package,Vault,p,prefs,ct);
        if(!CanStageTunnel||TunnelLocation is not {} root)throw new UserError(TunProtocol.UpgradeService);
        string key=TunInventory.Key(package);
        if(root.Direct)
        {
            root.Create();
            var ledger=TunLedger.Open(root);
            var view=ledger.Snapshot();
            if(view.Find(key)!=package)throw new UserError(TunInventory.Missing);
            var parsed=await EngineWorker.Validate(EngineStore.ProtectedReplica(root),package??MihomoLock.Factory,p,prefs,ct);
            if(rollback&&view.Previous!=key)throw new UserError(TunInventory.Changed);
            if(choose)ledger.Change(s=>s.Queue(key),view.Revision);
            return parsed;
        }
        var result=await Task.Run(()=>Configuration.Build(p,prefs).Catalog,ct);
        var input=TunnelInput.From(p,prefs,true).Bind(p);
        var request=new TunRequest(choose?rollback?"rollback-v2":"choose-v2":"check-v2",
            input,key,TunProtocol.Verb(false,p.Family,true));
        if(Runtime is TunSession active)
        {
            if(TunnelInventory?.Find(key)!=package)throw new UserError(TunInventory.Missing);
            await active.CheckCandidate(request,ct);
        }
        else
        {
            using var pipe=await TunService.Open(ct,true);
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(95));
            var hello=await TunProtocol.Negotiate(pipe,package,limit.Token);
            deferred?.Check(hello,Engines.Tunnel);
            if(!hello.Operations.Contains("sealed-input-v1"))throw new UserError(TunProtocol.UpgradeService);
            await TunProtocol.Write(pipe,request,limit.Token);
            TunSession.ConfirmCheck(await TunProtocol.Read<TunReply>(pipe,limit.Token),key);
        }
        return result;
    }
}
#endif
