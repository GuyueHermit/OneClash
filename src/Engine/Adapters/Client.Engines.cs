namespace OneClash.Engine;

internal sealed record EngineChoice(EnginePackage? Selected=null,EnginePackage? Previous=null,EnginePackage? Verified=null,bool Pending=false)
{
    internal EngineChoice Next(EnginePackage? pkg,bool live)=>new(pkg,Selected==pkg?Previous:Selected,live?pkg:Verified,!live);
}
internal sealed record DesktopEngines
{
    public EngineChoice Default {get;init;}=new();
    public LinkedEndpoint? Endpoint {get;init;}
    public Dictionary<string,EngineChoice> Profiles {get;init;}=new();
    public List<EnginePackage> Installed {get;init;}=[];
    public List<string> Disabled {get;init;}=[];
    public Dictionary<string,Dictionary<string,string>> Choices {get;init;}=new();
    internal static string Key(Profile p,EnginePackage? pkg)=>p.Id+"/"+(pkg?.Release.Id??"factory");
    internal Profile Restore(Profile p,EnginePackage? pkg)=>Choices.TryGetValue(Key(p,pkg),out var selection)?
        p with{Selection=new(selection)}:p;
    public EngineChoice For(Profile? p)=>p!=null&&Profiles.TryGetValue(p.Id,out var value)?value:Default;
    internal DesktopEngines Set(string? scope,EngineChoice choice)=>scope==null?this with{Default=choice}:
        this with{Profiles=new(Profiles){[scope]=choice}};
}
internal sealed partial class Client
{
    internal DesktopEngines Engines=>State.Engines??new();
    internal EnginePackage? EngineFor(Profile? p)=>Engines.For(p).Selected;
    internal string EngineName=>Runtime is ManagedSession run?run.Package.Release.Name:Connected?"Mihomo":EngineFor(Active)?.Release.Name??"Mihomo";
    internal string EngineVersion=>Runtime switch{ManagedSession run=>run.Package.Release.Tag,
        TunSession service=>service.Identity?.Version??"未知",_=>EngineFor(Active)?.Release.Tag??Package.Version};
    internal bool Referenced(EnginePackage pkg)=>Engines.Profiles.Values.Append(Engines.Default)
        .Any(c=>c.Selected==pkg)||Runtime is ManagedSession live&&live.Package==pkg;
    internal Task RemoveEngine(EnginePackage pkg,CancellationToken ct)=>Exclusive(async token=>
    {
        if(Referenced(pkg)||Testing||ProviderLoading||!Engines.Installed.Contains(pkg))
            throw new UserError("此版本仍在使用或用于恢复。");
        var store=new EngineStore(Vault);
        await store.Remove(pkg,token);
        EngineChoice Drop(EngineChoice choice)=>choice with{Previous=choice.Previous==pkg?null:choice.Previous,
            Verified=choice.Verified==pkg?null:choice.Verified};
        await Save(State with{Engines=Engines with{Default=Drop(Engines.Default),Disabled=Engines.Disabled.Where(k=>k!=pkg.Release.Key).ToList(),
            Profiles=Engines.Profiles.ToDictionary(p=>p.Key,p=>Drop(p.Value)),
            Installed=Engines.Installed.Where(x=>x!=pkg).ToList()}});
    },ct);
    internal Task ClearEngineOverride(CancellationToken ct)=>Exclusive(async token=>
    {
        if(Connected||Testing||ProviderLoading||Active==null)throw new UserError("请断开后恢复默认内核。");
        if(Probing)await StopInternal();
        var profiles=new Dictionary<string,EngineChoice>(Engines.Profiles);
        profiles.Remove(Active.Id);
        var key=DesktopEngines.Key(Active,EngineFor(Active));
        var target=key==DesktopEngines.Key(Active,Engines.Default.Selected)?Active:Engines.Restore(Active,Engines.Default.Selected);
        Catalog parsed;
        if(Engines.Default.Selected is {} pkg)
        {
            await using var check=await EngineWorker.Prepare(new(Vault),pkg,target,Prefs,token);
            await check.Start(token);
            parsed=check.Plan.Catalog;
        }
        else parsed=await CoreSession.Validate(Package,Vault,target,Prefs,token);
        token.ThrowIfCancellationRequested();
        await Save(State.Put(target) with{Engines=Engines with{Profiles=profiles,
            Choices=new(Engines.Choices){[key]=new(Active.Selection)}}});
        Catalog=parsed;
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
        if(pkg.Release.Extension!=null&&Engines.Installed.Any(p=>p.Release.Id==pkg.Release.Id&&p.Release.Tag==pkg.Release.Tag&&p!=pkg))
            throw new UserError("同名同版本已安装，不能替换为不同内容。");
        if(!Engines.Installed.Contains(pkg))await Save(State with{Engines=Engines with{Installed=[..Engines.Installed,pkg]}});
    },ct);
    internal Task ToggleExtension(EnginePackage pkg,CancellationToken ct)=>Exclusive(async token=>
    {
        if(pkg.Release.Extension==null||!Engines.Installed.Contains(pkg)||Referenced(pkg)||Testing||ProviderLoading)
            throw new UserError("请先切换到其他内核，再管理扩展。");
        var denied=new List<string>(Engines.Disabled);
        if(!denied.Remove(pkg.Release.Key))denied.Add(pkg.Release.Key);
        await Save(State with{Engines=Engines with{Disabled=denied}});
    },ct);
    internal void CheckExtension(EnginePackage? pkg)
    {
        if(pkg?.Release.Extension!=null&&(!Engines.Installed.Contains(pkg)||Engines.Disabled.Contains(pkg.Release.Key)))
            throw new UserError("适配器未安装或已停用。");
    }

    internal Task UseEngine(EnginePackage? pkg,bool now,CancellationToken ct,bool profileOnly=false,
        Dictionary<string,string>? reselect=null)=>Exclusive(async token=>
    {
        if(Testing||ProviderLoading)throw new UserError("请先停止测速或等待读取完成。");
        var old=State;var p=Active;var engines=Engines;
        CheckExtension(pkg);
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
        var prior=p;
        var current=DesktopEngines.Key(p,previous.Selected);
        if(current!=DesktopEngines.Key(p,pkg))
        {
            next=next with{Choices=new(next.Choices){[current]=new(p.Selection)}};
            p=next.Restore(p,pkg);
        }
        if(reselect!=null)p=p with{Selection=new(reselect)};
        var updated=State.Put(p) with{Engines=next};
        if(Probing)await StopInternal();
        if(live&&Runtime is ManagedSession session&&pkg!=null)
        {
            var before=session.Package;
            await session.Change(pkg,p,Prefs,token);
            try{token.ThrowIfCancellationRequested();await Save(updated);}
            catch
            {
                try{await session.Change(before,prior,Prefs,_close.Token);}
                catch{await StopInternal();}
                throw;
            }
            Catalog=session.Catalog;
        }
        else
        {
            Catalog preview;
            if(pkg!=null)
            {
                await using var check=await EngineWorker.Prepare(new(Vault),pkg,p,Prefs,token);
                await check.Start(token);
                preview=check.Plan.Catalog;
            }
            else preview=await CoreSession.Validate(Package,Vault,p,Prefs,token);
            var proxy=Proxy.Previous;
            if(live&&Proxy.Active&&!Proxy.OwnsCurrent())throw new UserError("系统代理已被修改，请先断开。");
            if(live)await StopInternal();
            try
            {
                State=updated;
                if(live)await StartInternal(p,Prefs,token,proxy);
                token.ThrowIfCancellationRequested();
                await Save(State);
                if(!live)Catalog=preview;
            }
            catch
            {
                if(live)await StopInternal();
                State=old;
                if(live)await Rollback(prior,Prefs,proxy);
                throw;
            }
        }
        ResetMeasurements();Log.Add("桌面内核 · "+(pkg?.Label??"原有 Mihomo"));
    },ct);
}
