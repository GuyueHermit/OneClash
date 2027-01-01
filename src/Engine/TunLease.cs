namespace OneClash.Engine;

// Every privileged session is bound to its process, profile and generation.
internal interface ITunInstance:IEngineSession
{
    EngineIdentity Identity {get;}
    bool DnsCapable=>false;
    bool HasFamily=>false;
    DnsState PolicyState=>DnsState.Off;
    Task ConfigureDns(bool enabled,CancellationToken ct)=>throw new UserError(TunProtocol.Upgrade);
    Task<(int Code,int Count)> QueryStatus(string name,bool ipv6,CancellationToken ct)=>throw new UserError(TunProtocol.Upgrade);
    Task<(JsonElement Tun,string Epoch)> TunnelState(CancellationToken ct)=>throw new UserError(TunProtocol.Upgrade);
}

internal sealed partial class CoreSession:ITunInstance
{
    internal IDisposable? DirectLease {get;set;}
    EngineIdentity ITunInstance.Identity=>Identity;
    bool ITunInstance.DnsCapable=>DnsCapable;
    bool ITunInstance.HasFamily=>true;
    DnsState ITunInstance.PolicyState=>PolicyState;
    Task ITunInstance.ConfigureDns(bool enabled,CancellationToken ct)=>ConfigureDns(enabled,ct);
    Task<(int Code,int Count)> ITunInstance.QueryStatus(string name,bool ipv6,CancellationToken ct)=>QueryStatus(name,ipv6,ct);
    Task<(JsonElement Tun,string Epoch)> ITunInstance.TunnelState(CancellationToken ct)=>TunnelState(ct);
}

// A fresh instance for every pipe. Neither an object cached at service
// startup nor a desktop receipt determines which privileged image is run.
internal sealed class TunLease(TunLedger ledger,TunLease.Launch launch,TunLease.Check check)
{
    internal delegate Task<ITunInstance> Launch(EnginePackage package,Journal log,Profile profile,Preferences prefs,CancellationToken ct);
    internal delegate Task Check(EnginePackage? package,Profile profile,Preferences prefs,CancellationToken ct);
    TunInventory? _view;
    Guid? _trial;
    EnginePackage? _expected;
    internal bool AwaitingCommit=>_trial!=null;
    internal TunHello Hello()
    {
        if(_view!=null)throw new UserError(TunInventory.Changed);
        _view=ledger.Snapshot();
        return TunHello.Idle(_view);
    }
    internal async Task<TunReply> Prepare(TunRequest request,CancellationToken ct)
    {
        if(_view==null||_trial!=null)throw new UserError(TunInventory.Changed);
        if(request.Action=="check-v2")_view=ledger.Snapshot();
        string key=request.Name??throw new UserError(TunInventory.Changed);
        var package=_view.Find(key);
        if(request==new TunRequest("cancel-v2",Name:key))
        {
            _view=ledger.Change(s=>s.Cancel(key),_view.Revision);
            return new(Answers:["cancelled",key]);
        }
        if(request.Action=="rollback-v2"&&key!=_view.Previous)throw new UserError(TunInventory.Changed);
        if(request!=new TunRequest(request.Action,request.Input,key,request.Value)||
           request.Action is not ("choose-v2" or "rollback-v2" or "check-v2")||request.Input is not {} input||
           request.Value is not ("start" or "start-dual-v1" or "start-v4-v1"))throw new UserError(TunInventory.Changed);
        var profile=input.AsProfile(TunProtocol.Decode(request.Value));
        await check(package,profile,input.Settings,ct);
        ct.ThrowIfCancellationRequested();
        if(request.Action!="check-v2")
            _view=ledger.Change(s=>s.Queue(key),_view.Revision);
        return new(Answers:["checked",key]);
    }
    internal async Task<ITunInstance> Start(TunBroker.Factory factory,string key,Journal log,Profile profile,
        Preferences prefs,CancellationToken ct)
    {
        if(_view==null||_trial!=null)throw new UserError(TunInventory.Changed);
        _expected=_view.Find(key);
        ct.ThrowIfCancellationRequested();
        var trial=Guid.NewGuid();
        _view=ledger.Change(s=>s.Begin(key,trial),_view.Revision);
        _trial=trial;
        var engine=_expected==null?await factory(log,profile,prefs,ct):await launch(_expected,log,profile,prefs,ct);
        try
        {
            engine.Identity.Verify(engine.ProcessId,_expected);
            ct.ThrowIfCancellationRequested();
            return engine;
        }
        catch{await engine.DisposeAsync();throw;}
    }
    internal async Task Confirm(ITunInstance engine,TunRequest request,int port,CancellationToken ct)
    {
        var identity=engine.Identity;
        if(_view==null||_trial is not {} trial||request!=new TunRequest("commit-v2",Value:identity.Session.ToString("N"))||
           !engine.Alive||!await engine.Healthy(port,ct)||engine.Identity!=identity)
            throw new UserError(TunInventory.Changed);
        identity.Verify(engine.ProcessId,_expected);
        ct.ThrowIfCancellationRequested();
        _view=ledger.Change(s=>s.Finish(trial,true),_view.Revision);
        _trial=null;
    }
    internal void Abort()
    {
        if(_trial is not {} trial)return;
        ledger.Change(s=>s.Finish(trial,false));
        _trial=null;
    }
}
