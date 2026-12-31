namespace OneClash.Engine;

internal sealed record EngineChoice(EnginePackage? Selected=null,EnginePackage? Previous=null,EnginePackage? Verified=null,bool Pending=false)
{
    internal EngineChoice Next(EnginePackage? pkg,bool live)=>new(pkg,Selected==pkg?Previous:Selected,live?pkg:Verified,!live);
}
internal sealed record DesktopEngines
{
    public EngineChoice Default {get;init;}=new();
    public Dictionary<string,EngineChoice> Profiles {get;init;}=new();
    public List<EnginePackage> Installed {get;init;}=[];
    public EngineChoice For(Profile? p)=>p!=null&&Profiles.TryGetValue(p.Id,out var value)?value:Default;
    internal DesktopEngines Set(string? scope,EngineChoice choice)=>scope==null?this with{Default=choice}:
        this with{Profiles=new(Profiles){[scope]=choice}};
}
internal sealed partial class Client
{
    internal DesktopEngines Engines=>State.Engines??new();
    internal EnginePackage? EngineFor(Profile? p)=>Engines.For(p).Selected;
    internal string EngineName=>Runtime is ManagedSession run?run.Package.Release.Name:Connected?"Mihomo":EngineFor(Active)?.Release.Name??"Mihomo";
    internal string EngineVersion=>Runtime is ManagedSession run?run.Package.Release.Tag:EngineFor(Active)?.Release.Tag??Package.Version;
    internal bool Referenced(EnginePackage pkg)=>Engines.Profiles.Values.Append(Engines.Default)
        .Any(c=>c.Selected==pkg||c.Previous==pkg||c.Verified==pkg)||Runtime is ManagedSession live&&live.Package==pkg;
    internal Task RemoveEngine(EnginePackage pkg,CancellationToken ct)=>Exclusive(async token=>
    {
        if(Referenced(pkg)||Testing||ProviderLoading||!Engines.Installed.Contains(pkg))
            throw new UserError("此版本仍在使用或用于恢复。");
        var store=new EngineStore(Vault);
        await store.Remove(pkg,token);
        await Save(State with{Engines=Engines with{Installed=Engines.Installed.Where(x=>x!=pkg).ToList()}});
    },ct);
    internal Task ClearEngineOverride(CancellationToken ct)=>Exclusive(async token=>
    {
        if(Connected||Testing||ProviderLoading||Active==null)throw new UserError("请断开后恢复默认内核。");
        if(Probing)await StopInternal();
        var profiles=new Dictionary<string,EngineChoice>(Engines.Profiles);
        profiles.Remove(Active.Id);
        await Save(State with{Engines=Engines with{Profiles=profiles}});
        ResetMeasurements();
    },ct);
    static ClientState ConfirmEngine(ClientState state,Profile p,EnginePackage pkg)
    {
        if(state.Engines is not {} settings||settings.For(p) is not {Pending:true} choice||choice.Selected!=pkg)return state;
        return state with{Engines=settings.Set(settings.Profiles.ContainsKey(p.Id)?p.Id:null,choice with{Pending=false,Verified=pkg})};
    }
    internal async Task<Catalog> ValidateProfile(Profile p,Preferences prefs,CancellationToken ct)
    {
        if(EngineFor(p) is not {} pkg)return await CoreSession.Validate(Package,Vault,p,prefs,ct);
        await using var worker=await EngineWorker.Prepare(new(Vault),pkg,p,prefs,ct);
        return worker.Plan.Catalog;
    }
    internal Task AddEngine(EnginePackage pkg,CancellationToken ct)=>Exclusive(async token=>
    {
        using var files=await new EngineStore(Vault).Lock(pkg,token);
        if(!Engines.Installed.Contains(pkg))await Save(State with{Engines=Engines with{Installed=[..Engines.Installed,pkg]}});
    },ct);

    internal Task UseEngine(EnginePackage? pkg,bool now,CancellationToken ct,bool profileOnly=false)=>Exclusive(async token=>
    {
        if(Testing||ProviderLoading)throw new UserError("请先停止测速或等待读取完成。");
        var old=State;var p=Active;var engines=Engines;
        string? scope=profileOnly?(p?.Id??throw new UserError("请先选中订阅。")):null;
        bool applies=scope!=null||p==null||!engines.Profiles.ContainsKey(p.Id);
        bool live=Connected&&applies;
        if(live&&!now)throw new UserError("断开后可应用此版本。");
        if(pkg!=null&&!engines.Installed.Contains(pkg))engines=engines with{Installed=[..engines.Installed,pkg]};
        var previous=profileOnly?engines.For(p):engines.Default;
        var next=engines.Set(scope,previous.Next(pkg,live));
        if(!applies||p==null)
        {
            if(pkg!=null){using var files=await new EngineStore(Vault).Lock(pkg,token);}
            await Save(State with{Engines=next});return;
        }
        if(Probing)await StopInternal();
        if(live&&Runtime is ManagedSession session&&pkg!=null)
        {
            var before=session.Package;
            await session.Change(pkg,p,Prefs,token);
            try{token.ThrowIfCancellationRequested();await Save(State with{Engines=next});}
            catch
            {
                try{await session.Change(before,p,Prefs,_close.Token);}
                catch{await StopInternal();}
                throw;
            }
            Catalog=session.Catalog;
        }
        else
        {
            if(pkg!=null)
            {
                await using var check=await EngineWorker.Prepare(new(Vault),pkg,p,Prefs,token);
                await check.Start(token);
            }
            else await CoreSession.Validate(Package,Vault,p,Prefs,token);
            var proxy=Proxy.Previous;
            if(live&&Proxy.Active&&!Proxy.OwnsCurrent())throw new UserError("系统代理已被修改，请先断开。");
            if(live)await StopInternal();
            try
            {
                State=State with{Engines=next};
                if(live)await StartInternal(p,Prefs,token,proxy);
                token.ThrowIfCancellationRequested();
                await Save(State);
            }
            catch
            {
                if(live)await StopInternal();
                State=old;
                if(live)await Rollback(p,Prefs,proxy);
                throw;
            }
        }
        ResetMeasurements();Log.Add("桌面内核 · "+(pkg?.Label??"原有 Mihomo"));
    },ct);
}
