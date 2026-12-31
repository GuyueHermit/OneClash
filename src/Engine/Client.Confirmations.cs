namespace OneClash.Engine;

// Identity at the time the action was described. An intervening disconnect
// matters even when a later session happens to have the same profile name.
internal readonly record struct AccessIntent(IEngineSession? Session,string? Owner,Transport Transport,
    int StopVersion,bool Online,long Source)
{
    internal bool Current(Client client)=>!client.Connecting&&!client.Disconnecting&&!client.Recovering&&
        client.Access==this;
}

internal sealed partial class Client
{
    internal AccessIntent Access=>new(Runtime,Active?.Id,Prefs.Transport,StopVersion,Connected,MeasurementRevision);

    internal Task ManageTunnel(AccessIntent shown,bool remove,CancellationToken ct,Func<Task>? simulate=null)
        =>Exclusive(async token=>
    {
        if(_sandbox!=(simulate!=null))throw new InvalidOperationException();
        if(!shown.Current(this)||StopRequested||Runtime is TunSession||Connected&&Prefs.Transport==Transport.Tun)
            throw new UserError("连接状态已变化，请重新打开服务管理。");
        if(!_sandbox&&TunService.Conflict)throw new UserError("服务归属已变化，请检查注册状态。");
        token.ThrowIfCancellationRequested();
        if(simulate!=null)await simulate();
        else await TunService.Manage(remove);
        _dnsNeedsRepair=false;
    },ct);

    internal Task PrepareClientUpdate(AccessIntent shown,CancellationToken ct,
        Func<bool,Func<bool>,CancellationToken,Task> prepare)=>Exclusive(async token=>
    {
        bool StillCurrent()=>shown.Current(this)&&!StopRequested&&!token.IsCancellationRequested;
        if(!StillCurrent())throw new OperationCanceledException("连接已变化，请重新确认安装。");
        await prepare(shown.Online,StillCurrent,token);
    },ct);
}
