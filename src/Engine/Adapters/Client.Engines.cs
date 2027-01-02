using System.Text.Json.Serialization;

namespace OneClash.Engine;

// For display only. An old observation is never a source for an executable,
// permission to activate it, or a reason to retain its files.
internal sealed record EngineVisit(Transport Mode,bool Direct,string? Tag,string? Digest)
{
    internal static EngineVisit Seen(Transport mode,bool direct,EnginePackage? package)=>
        new(mode,direct,package?.Release.Tag,package?.Digest);
    internal string Summary
    {
        get
        {
            var role=Mode==Transport.Tun?Direct?"管理员直启":"虚拟网卡服务":Client.Describe(Mode);
            string version=Tag is {Length:>1 and <32}&&Tag[0]=='v'&&Version.TryParse(Tag[1..],out _)&&
                Digest is {Length:64}&&Digest.All(char.IsAsciiHexDigit)?Tag+" · "+Digest[..12]:"版本未核实";
            return role+" · "+version;
        }
    }
}

// Null in a saved choice always means the factory role. Resolve it to an
// artifact before validation, execution, probes or comparisons with a live PID.
internal sealed record EngineChoice(EnginePackage? Selected=null,EnginePackage? Previous=null,
    EnginePackage? Verified=null,bool Pending=false)
{
    public bool Trial {get;init;}
    public bool RequiresConfirmation {get;init;}
    public bool CanRollback {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public DeferredTunnel? Deferred {get;init;}
    internal EnginePackage Artifact=>Selected??MihomoLock.Factory;
    internal EnginePackage RollbackArtifact=>(Pending?Verified:Previous)??MihomoLock.Factory;
    internal bool CanRevert=>(Pending||CanRollback)&&RollbackArtifact!=Artifact;
    internal EngineChoice Next(EnginePackage? pkg,bool live)
    {
        // A pending trial must not evict the previous confirmed rollback.
        // Older records used Previous for the current (Verified) package.
        var last=Pending?Abort():this;
        if((pkg??MihomoLock.Factory)==last.Artifact)
            return new(pkg,last.CanRevert?last.Previous:null,pkg){CanRollback=last.CanRevert};
        return live?new(pkg,last.Selected,pkg){CanRollback=true}:
            new(pkg,last.CanRevert?last.Previous:null,last.Selected,true){CanRollback=last.CanRevert};
    }
    internal EngineChoice Confirm()=>Pending?new(Selected,Verified,Selected)
        {CanRollback=Artifact!=(Verified??MihomoLock.Factory)}:this with{Trial=false,Verified=Selected};
    internal EngineChoice Abort()
    {
        bool keep=CanRollback&&(Previous??MihomoLock.Factory)!=(Verified??MihomoLock.Factory);
        return new(Verified,keep?Previous:null,Verified){CanRollback=keep};
    }
}
internal sealed record DesktopEngines
{
    public EngineChoice Default {get;init;}=new();
    public EngineChoice Tunnel {get;init;}=new();
    public Dictionary<string,EngineChoice> Profiles {get;init;}=new();
    public List<EnginePackage> Installed {get;init;}=[];
    [JsonPropertyName("NeedsReview"),JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool LegacyReview {get;init;}
    [JsonExtensionData] public Dictionary<string,JsonElement>? Retired {get;init;}
    internal bool NeedsReview=>Default.RequiresConfirmation||Tunnel.RequiresConfirmation||Profiles.Values.Any(p=>p.RequiresConfirmation);
    internal bool HasDesktop(EnginePackage? package)=>package==null||package==MihomoLock.Factory||Installed.Contains(package);
    internal EngineChoice Choice(Profile? p,Preferences settings)=>settings.Transport==Transport.Tun?Tunnel:For(p);
    public EngineChoice For(Profile? p)=>p!=null&&Profiles.TryGetValue(p.Id,out var value)?value:Default;
    internal DesktopEngines Set(string? scope,EngineChoice choice)=>scope==null?this with{Default=choice}:
        this with{Profiles=new(Profiles){[scope]=choice}};
    internal DesktopEngines WithChoice(Profile? p,bool tunnel,EngineChoice choice)=>tunnel?this with{Tunnel=choice}:
        Set(p!=null&&Profiles.ContainsKey(p.Id)?p.Id:null,choice);
}
internal sealed partial class Client
{
    internal const string ReviewMessage="请先在「设置 → 内核更新」确认此配置的 Mihomo 版本。";
    internal DesktopEngines Engines=>State.Engines??new();
    internal EnginePackage? TunnelFor(Profile? p)=>Engines.Tunnel.Selected;
    internal EnginePackage? FakeIpCandidate
    {
        get
        {
            var choice=Engines.Tunnel;
            if(choice.Pending||choice.RequiresConfirmation||!TunSafety.CanTestFakeIp(choice.Artifact))return null;
            if(Connected&&Prefs.Transport==Transport.Tun&&RunningPackage(Runtime)!=choice.Artifact)return null;
            return choice.Artifact;
        }
    }
    static EnginePackage? RunningPackage(IEngineSession? runtime)=>runtime switch
    {
        CoreSession live=>live.Package,
        TunSession service=>service.VerifiedPackage,
        _=>null
    };
    internal EnginePackage? KnownEngineFor(Profile? p)=>p!=null&&Active?.Id==p.Id&&Connected?
        RunningPackage(Runtime):Engines.Choice(p,Prefs).Artifact;
    internal EnginePackage EngineFor(Profile? p)=>KnownEngineFor(p)??
        throw new UserError("当前服务内核身份未核实，请先断开或更新虚拟网卡服务。");
    internal string EngineName=>"Mihomo";
    // Reading the sidebar must not require permission to run a new session.
    // Never label an unidentified live engine with the next offline choice.
    internal string EngineVersion
    {
        get
        {
            if(Runtime is {} live)return RunningPackage(live)?.Release.Tag??"版本未核实";
            var next=Engines.Choice(Active,Prefs);
            return next.RequiresConfirmation?"待确认":next.Artifact.Release.Tag;
        }
    }
    internal bool Referenced(EnginePackage pkg)=>pkg==MihomoLock.Factory||
        Engines.Profiles.Values.Append(Engines.Default).Append(Engines.Tunnel)
            .Any(c=>c.Selected==pkg||c.Verified==pkg||c.Previous==pkg)||
            Runtime is CoreSession live&&live.Package==pkg||TunnelPackage(Runtime)==pkg;

    internal Task RepairFactory(CancellationToken ct)=>Exclusive(async token=>
    {
        if(Runtime!=null||Testing||ProviderLoading)
            throw new UserError("请先断开连接并结束测速或集合刷新。");
        var store=new EngineStore(Vault);
        await store.RepairFactory(token);
        await TunSafety.VerifyInstallation(store,MihomoLock.Factory,token);
    },ct);

    internal Task RemoveEngine(EnginePackage pkg,CancellationToken ct)=>Exclusive(async token=>
    {
        if(Referenced(pkg)||Testing||ProviderLoading||!Engines.Installed.Contains(pkg))
            throw new UserError("此版本仍在使用或用于恢复。");
        var old=State;
        await Save(State with{Engines=Engines with{Installed=Engines.Installed.Where(x=>x!=pkg).ToList()}});
        try{await new EngineStore(Vault).Remove(pkg,token);}
        catch{await Save(old);throw;}
    },ct);

    internal Task ClearEngineOverride(CancellationToken ct,EngineReview? review=null)=>Exclusive(async token=>
    {
        review?.Check(this);
        if(Connected||Testing||ProviderLoading||Active==null)throw new UserError("请断开后恢复默认内核。");
        if(Engines.Default.RequiresConfirmation)throw new UserError("请先在内核更新中确认全局默认版本。");
        if(review!=null&&(!review.ProfileOnly||review.Tunnel||review.Artifact!=Engines.Default.Artifact||!review.Ready))
            throw new UserError("默认版本已变化，请重新预检。");
        var p=Proposed(Active,review?.Changes);
        var parsed=await CheckLocalEngine(new(Vault),Engines.Default.Artifact,p,ReviewSettings(Prefs,false,Engines.Default.Artifact),token);
        if(InvalidPin(p,parsed)!=null)throw new UserError("手选线路已失效或来源有变，请先重选。");
        var profiles=new Dictionary<string,EngineChoice>(Engines.Profiles);
        profiles.Remove(p.Id);
        review?.Check(this);
        if(Prefs.Transport==Transport.Tun&&review?.Changes.Count>0)throw new UserError("请切换到桌面接入方式后再修改手选线路。");
        if(Probing&&Prefs.Transport!=Transport.Tun)await StopInternal();
        token.ThrowIfCancellationRequested();
        var state=Prefs.Transport==Transport.Tun?State:State.Put(parsed.BindSources(p));
        await Save(state with{Engines=Engines with{Profiles=profiles}});
        if(Prefs.Transport!=Transport.Tun){Catalog=parsed;ResetMeasurements(keepReport:true);}
    },ct);
    static ClientState ConfirmEngine(ClientState state,Profile p,EnginePackage pkg,bool tunnel)
    {
        if(state.Engines is not {} settings)return state;
        var choice=tunnel?settings.Tunnel:settings.For(p);
        if(!choice.Pending||choice.Artifact!=pkg)return state;
        return state with{Engines=settings.WithChoice(p,tunnel,choice.Confirm())};
    }
    async Task RecoverTrial()
    {
        var e=Engines;
        if(e.NeedsReview)Alert?.Invoke("旧版内核选择已备份，请在内核更新中重新确认。",true);
        if(!e.Default.Trial&&!e.Tunnel.Trial&&e.Profiles.Values.All(v=>!v.Trial))return;
        static EngineChoice Repair(EngineChoice choice)=>choice.Trial?choice.Abort():choice;
        await Save(State with{Engines=e with{Default=Repair(e.Default),Tunnel=Repair(e.Tunnel),
            Profiles=e.Profiles.ToDictionary(p=>p.Key,p=>Repair(p.Value))}});
        Alert?.Invoke("上次内核切换未完成，已恢复原来的选择。",true);
    }
    async Task<Preferences> OpenSelected(Profile p,Preferences settings,CancellationToken ct,ProxyValues? proxy,bool editing)
    {
        bool tunnel=settings.Transport==Transport.Tun;
        var choice=Engines.Choice(p,settings);
        if(choice.RequiresConfirmation)throw new UserError(ReviewMessage);
        var deferred=tunnel?choice.Deferred:null;
        if(!choice.Pending||(editing||Active!=p)&&deferred==null)return await OpenCore(p,settings,ct,proxy,editing);
        // A stopped process cannot leave the next launch in an endless trial loop.
        await Save(State with{Engines=Engines.WithChoice(p,tunnel,choice with{Trial=true})});
        bool queued=tunnel&&deferred==null;
        try
        {
            if(deferred!=null)
            {
                await PreviewTunnel(choice.Selected,p,settings,ct,true,deferred.Rollback,deferred);
                queued=true;
            }
            return await OpenCore(p,settings,ct,proxy,editing);
        }
        catch(Exception e)when(e is not OutOfMemoryException)
        {
            if(queued)await UndoTunnelChoice(choice.Selected);
            await Save(State with{Engines=Engines.WithChoice(p,tunnel,choice.Abort())});
            Log.Add("新内核未完成连接，已恢复上次选择。","warning");
            if(ct.IsCancellationRequested||StopRequested||e is OperationCanceledException||Connected||editing)throw;
            Alert?.Invoke("新版本连接失败，正在恢复原内核。",true);
            return await OpenCore(p,settings,ct,proxy,editing);
        }
    }
    internal async Task<Catalog> ValidateProfile(Profile p,Preferences prefs,CancellationToken ct,bool continuing=false)
    {
        // A queued package only owns the next launch. In-place edits and
        // diagnostics still belong to the exact binary serving this profile.
        if(continuing&&Connected&&Active?.Id==p.Id)
        {
            var running=EngineFor(p);
            if(!ProbeMatches(running))throw new UserError("当前服务内核身份未知，请先断开再编辑。");
            return await EngineWorker.Validate(new(Vault),running,p,prefs,ct);
        }
        var package=Engines.Choice(p,prefs).Artifact;
        if(prefs.Transport==Transport.Tun&&CanStageTunnel&&!ExternalInputs.Missing(p))
            return await PreviewTunnel(TunnelFor(p),p,prefs,ct);
        return await EngineWorker.Validate(new(Vault),package,p,prefs,ct);
    }
    internal Task AddEngine(EnginePackage pkg,CancellationToken ct)=>Exclusive(async token=>
    {
        var store=new EngineStore(Vault);
        if(Engines.Installed.Any(p=>p.Release.Tag==pkg.Release.Tag&&p!=pkg))
            throw new UserError("同名同版本已安装，不能替换为不同内容。");
        await TunSafety.VerifyInstallation(store,pkg,token);
        if(!Engines.Installed.Contains(pkg)&&pkg!=MihomoLock.Factory)
            await Save(State with{Engines=Engines with{Installed=[..Engines.Installed,pkg]}});
    },ct);

    internal Task UseEngine(EnginePackage? pkg,bool now,CancellationToken ct,bool profileOnly=false,
        EngineReview? review=null,bool tunnelRollback=false,bool? forTunnel=null)=>Exclusive(async token=>
    {
        if(Testing||ProviderLoading)throw new UserError("请先停止测速或等待读取完成。");
        review?.Check(this);
        var old=State;var p=Active;var engines=Engines;
        bool tunnel=forTunnel??Prefs.Transport==Transport.Tun;
        if(tunnel&&profileOnly)throw new UserError("虚拟网卡版本由本机服务单独管理。");
        if(pkg==MihomoLock.Factory)pkg=null;
        var artifact=pkg??MihomoLock.Factory;
        if(review!=null&&(!review.Ready||review.Artifact!=artifact||review.ProfileOnly!=profileOnly||review.Tunnel!=tunnel))
            throw new UserError("预检范围或结果不符，请重新预检。");
        var store=new EngineStore(Vault);
        using var locked=await store.Lock(artifact,token);
        var scope=profileOnly?p?.Id??throw new UserError("请先选中订阅。"):null;
        bool applies=tunnel==(Prefs.Transport==Transport.Tun)&&(tunnel||scope!=null||p==null||!engines.Profiles.ContainsKey(p.Id));
        bool live=now&&Connected&&applies;
        if(pkg!=null&&!engines.Installed.Contains(pkg))engines=engines with{Installed=[..engines.Installed,pkg]};
        var previous=tunnel?engines.Tunnel:profileOnly?engines.For(p):engines.Default;
        var choice=previous.Next(pkg,live);
        var next=tunnel?engines with{Tunnel=choice}:engines.Set(scope,choice);
        if(p==null||!tunnel&&!profileOnly&&engines.Profiles.ContainsKey(p.Id))
        {
            if(tunnel)throw new UserError("先选择一份配置以验证服务版本。");
            await TunSafety.VerifyInstallation(store,artifact,token);
            review?.Check(this);
            token.ThrowIfCancellationRequested();
            await Save(State with{Engines=next});return;
        }
        var prior=p;
        if(review?.Changes.Count>0)
        {
            if(!applies||Connected&&!live)throw new UserError("请先断开或立即切换，才能修改当前接入方式的手选线路。");
            p=Proposed(p,review.Changes);
        }
        var settings=ReviewSettings(Prefs,tunnel,artifact);
        var preview=await CheckLocalEngine(store,artifact,p,settings,token);
        if(InvalidPin(p,preview)!=null)throw new UserError("手选线路已失效或来源有变，请先重选。");
        if(tunnel)await PreviewTunnel(pkg,p,settings,token);
        review?.Check(this);
        token.ThrowIfCancellationRequested();
        if(applies&&Probing)await StopInternal();
        if(live&&Proxy.Active&&!Proxy.OwnsCurrent())throw new UserError("系统代理已被修改，请先断开。");
        if(live&&!tunnel&&Runtime is CoreSession session)
        {
            await session.Change(artifact,p,settings,token,
                bound=>Save(State.Put(bound) with{Engines=next,LastEngine=EngineVisit.Seen(settings.Transport,false,artifact)}),
                ()=>RestoredChanges++);
            Catalog=session.Catalog;
        }
        else
        {
            var updated=State with{Engines=next};
            if(tunnel&&settings.TunRealDns!=Prefs.TunRealDns)
                updated=updated with{Settings=Prefs with{TunRealDns=settings.TunRealDns}};
            if(applies&&(!Connected||live))updated=updated.Put(preview.BindSources(p));
            var proxy=Proxy.Previous;
            if(live)await StopInternal();
            bool prepared=false;
            try
            {
                if(tunnel&&!live&&Runtime is TunSession service)
                {
                    // PreviewTunnel already checked the package over this
                    // connection. Mutating requests require an idle service.
                    if(service.VerifiedPackage!=(choice.Pending?choice.RollbackArtifact:choice.Artifact))
                        throw new UserError(TunInventory.Changed);
                    if(choice.Pending)
                        updated=updated with{Engines=next with{Tunnel=choice with{
                            Deferred=DeferredTunnel.Create(TunnelInventory,choice,tunnelRollback)}}};
                }
                else if(tunnel&&CanStageTunnel)
                {
                    await PreviewTunnel(pkg,p,settings,token,true,tunnelRollback);
                    prepared=true;
                }
                State=updated;
                if(live)await StartInternal(updated.Profiles.Single(item=>item.Id==p.Id),Prefs,token,proxy);
                token.ThrowIfCancellationRequested();
                await Save(State);
                if(applies&&!Connected)Catalog=preview;
            }
            catch
            {
                if(live)await StopInternal();
                State=old;
                if(prepared)await UndoTunnelChoice(pkg);
                if(live)await Rollback(prior,Prefs,proxy);
                throw;
            }
        }
        if(applies&&(live||!Connected))ResetMeasurements(keepReport:true);
        Log.Add((tunnel?"虚拟网卡内核":"桌面内核")+(live?"已切换 · ":"下次连接 · ")+artifact.Label);
    },ct);
}
