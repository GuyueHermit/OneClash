namespace OneClash.Engine;

// The only information retained for a background profile is its short summary.
// A directory may contain thousands of entries, including private endpoints.
internal enum EngineStatus { Checked, Limited, Unknown, Blocked }
internal sealed record EngineImpact(string Id,string Title,EngineStatus Status,string Summary,string Detail)
{
    internal string Label=>Status switch
    {
        EngineStatus.Checked=>"离线已验证",EngineStatus.Limited=>"受限",
        EngineStatus.Blocked=>"不兼容",_=>"未验证"
    };
}

internal sealed record EngineReview(ClientState State,AccessIntent Access,
    EnginePackage Artifact,bool ProfileOnly,bool Tunnel,Preferences Settings)
{
    internal List<EngineImpact> Profiles {get;}=[];
    internal Dictionary<string,string> Changes {get;init;}=[];
    internal int Independent {get;set;}
    internal Catalog? Directory {get;set;}
    internal Node? Reselect {get;set;}
    internal EngineImpact? Active=>Profiles.FirstOrDefault(row=>row.Id==State.ActiveId);
    internal bool Ready=>Reselect==null&&(Active==null||Active.Status is EngineStatus.Checked or EngineStatus.Limited);
    internal bool CanSwitchNow=>Active!=null&&Access.Online&&Tunnel==(State.Settings.Transport==Transport.Tun);

    internal void Check(Client owner)
    {
        if(!ReferenceEquals(owner.State,State)||!Access.Current(owner))
            throw new UserError("预检后订阅、设置或连接已变化，请重新预检。");
    }
}

internal sealed partial class Client
{
    static Preferences ReviewSettings(Preferences settings,bool tunnel,EnginePackage artifact)=>tunnel?settings with
        {Transport=Transport.Tun,TunRealDns=settings.TunRealDns||!TunSafety.CanTestFakeIp(artifact)}:
        settings.Transport==Transport.Tun?settings with{Transport=Transport.Local}:settings;
    static Profile Proposed(Profile p,IReadOnlyDictionary<string,string>? changes)
    {
        if(changes==null||changes.Count==0)return p;
        var pins=new Dictionary<string,string>(p.Selection);
        var snapshot=p.ProxySnapshot;
        foreach(var (group,key) in changes)
        {
            pins[group]=key;
            snapshot=snapshot?.Forget(group);
        }
        return p with{Selection=pins,ProxySnapshot=snapshot};
    }
    static Node? InvalidPin(Profile p,Catalog catalog)
    {
        foreach(var (name,pin) in p.Selection)
        {
            if(!catalog.Nodes.TryGetValue(name,out var group)||!group.Selectable||group.Restriction!=null)
                throw EnginePlan.Unsupported("手选策略组不可用");
            if(catalog.RestoreKey(pin,group) is not {} key||catalog.ChangedType(pin,key)||
                catalog.Replaced(p,name,key)||catalog.Nodes[key].Restriction!=null||catalog.IsHeld(group,p))return group;
        }
        return null;
    }

    // Prepare runs the real target's version and parser checks. Only discovery
    // of an already sealed directory may need a private loopback process.
    static async Task<Catalog> CheckLocalEngine(EngineStore store,EnginePackage artifact,Profile p,
        Preferences settings,CancellationToken ct)
    {
        if(await Task.Run(()=>ExternalInputs.Missing(p),ct))throw new UserError("缺少本地集合快照。请先更新集合，再切换版本。");
        await using var check=await EngineWorker.Prepare(store,artifact,p,settings with{AutoGeo=false},ct);
        if(settings.Transport==Transport.Tun)TunSafety.Check(check.Plan.Text,artifact);
        return check.Plan.Catalog;
    }

    static async Task<Catalog> InspectImpact(EngineStore store,EnginePackage artifact,Profile p,
        Preferences settings,CancellationToken ct)
    {
        try{return await CheckLocalEngine(store,artifact,p,settings,ct);}
        catch(UserError error) when(error.RequiresSelection&&p.Selection.Count>0)
        {
            // A restricted member may prevent preparing the pinned graph. Read
            // the available directory on a disposable copy solely for choosing
            // a replacement. It can never authorize a connection or a save.
            var directory=await CheckLocalEngine(store,artifact,p with{Selection=[]},settings,ct);
            if(InvalidPin(p,directory)==null)throw;
            return directory;
        }
    }

    internal async Task<EngineReview> ReviewEngine(EnginePackage? package,bool profileOnly,bool tunnel,
        IReadOnlyDictionary<string,string>? changes,CancellationToken ct)
    {
        if(profileOnly&&tunnel)throw new UserError("虚拟网卡版本由本机服务单独管理。");
        var snapshot=State;
        var active=snapshot.Active;
        if(active==null&&(profileOnly||tunnel))throw new UserError("请先选中订阅。");
        var artifact=package??MihomoLock.Factory;
        var settings=ReviewSettings(snapshot.Settings,tunnel,artifact);
        var result=new EngineReview(snapshot,Access,artifact,profileOnly,tunnel,settings);
        if(changes!=null)foreach(var (group,key) in changes)result.Changes.Add(group,key);
        var store=new EngineStore(Vault);
        using var held=await store.Lock(artifact,ct);
        foreach(var item in snapshot.Profiles.OrderByDescending(x=>x.Id==snapshot.ActiveId))
        {
            ct.ThrowIfCancellationRequested();
            result.Check(this);
            bool current=item.Id==snapshot.ActiveId;
            if(profileOnly&&!current)continue;
            if(!profileOnly&&!tunnel&&snapshot.Engines?.Profiles.ContainsKey(item.Id)==true)
            {
                result.Independent++;continue;
            }
            var p=current?Proposed(item,result.Changes):item;
            string counts="";
            try
            {
                var cat=await InspectImpact(store,artifact,p,settings,ct);
                if(current)result.Directory=cat;
                int groups=cat.Nodes.Values.Count(n=>n.Group&&!n.BuiltIn);
                counts=$"节点 {cat.Usable}/{cat.Count} · 组 {groups} · 代理集 {cat.Providers.Count} · 规则 {cat.Rules.Count} · 规则集 {cat.RuleSets.Count}";
                var group=InvalidPin(p,cat);
                string detail=cat.AddressSummary;
                var status=cat.Usable<cat.Count||cat.Skipped>0?EngineStatus.Limited:EngineStatus.Checked;
                if(group!=null)
                {
                    if(current)result.Reselect=group;
                    status=EngineStatus.Blocked;
                    detail="手选线路已失效或来源有变，请重选「"+group.Name+"」。";
                }
                else if(tunnel&&current)
                {
                    // Ask only about the foreground subscription on explicit
                    // service action. Never pass all saved profiles to SYSTEM.
                    result.Check(this);
                    await PreviewTunnel(package,p,settings,ct);
                }
                if(!current&&status==EngineStatus.Limited&&cat.Nodes.Values.FirstOrDefault(n=>n.Restriction!=null) is {} limited)
                    detail=limited.Restriction!;
                result.Profiles.Add(new(p.Id,p.Title,status,counts,detail));
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                var message=ex is UserError err?Journal.Clean(err.Message):
                    ex is OperationCanceledException?"预检超时，请重试。":"本地预检未完成，请核对文件与可用空间。";
                result.Profiles.Add(new(p.Id,p.Title,ex is UserError {Incompatible:true}?EngineStatus.Blocked:EngineStatus.Unknown,
                    counts,message));
            }
        }
        ct.ThrowIfCancellationRequested();
        result.Check(this);
        return result;
    }
}
