using System.Net.Sockets;
using System.Collections.Concurrent;
namespace OneClash.Engine;

// Only this gate owns the public TCP listener. A candidate's private loopback
// listener is never handed to the Windows proxy or used as the business port.
internal sealed class ManagedSession : IEngineSession
{
    readonly EngineStore _store;
    readonly TcpListener _listener;
    readonly CancellationTokenSource _stop=new();
    readonly ConcurrentDictionary<long,Task> _active=new();
    readonly SemaphoreSlim _transition=new(1,1);
    readonly SemaphoreSlim _slots=new(512,512);
    EngineWorker _worker;
    Profile _profile;
    Preferences _prefs;
    long _id,_down,_up;
    Task? _accept;
    public EnginePackage Package {get;private set;}
    internal string ConfigDigest=>_worker.Digest;
    internal Func<int,IDisposable>? BeforeStart {get;set;}
    internal Func<EngineWorker,ValueTask>? BeforeCommit {get;set;}
    public int ProcessId=>_worker.Pid;
    public int PrivatePort=>_worker.Plan.Port;
    public bool Alive=>!_stop.IsCancellationRequested&&_worker.Alive;
    public bool Probe=>false;
    public Catalog Catalog=>_worker.Plan.Catalog;
    public event Action<IEngineSession>? Exited;
    ManagedSession(EngineStore store,EnginePackage package,Profile profile,Preferences prefs,EngineWorker worker)
    {
        _store=store;Package=package;_profile=profile;_prefs=prefs;_worker=worker;
        _listener=new(IPAddress.Loopback,prefs.Port){ExclusiveAddressUse=true};
    }

    public static async Task<ManagedSession> Start(EngineStore store,EnginePackage pkg,Profile p,Preferences prefs,CancellationToken ct)
    {
        var worker=await EngineWorker.Prepare(store,pkg,p,prefs,ct);
        var result=new ManagedSession(store,pkg,p,prefs,worker);
        try
        {
            await worker.Start(ct);ct.ThrowIfCancellationRequested();
            worker.Exited+=result.Lost;
            try{result._listener.Start();}
            catch(SocketException){throw new UserError(WindowsIntegration.PortBusy(prefs.Port));}
            result._accept=result.Accept(result._stop.Token);
            return result;
        }
        catch{await result.DisposeAsync();throw;}
    }
    void Lost(EngineWorker worker)
    {
        if(!_stop.IsCancellationRequested&&worker==Volatile.Read(ref _worker))Exited?.Invoke(this);
    }
    async Task Accept(CancellationToken ct)
    {
        try
        {
            while(!ct.IsCancellationRequested)
            {
                await _slots.WaitAsync(ct);
                var input=await _listener.AcceptTcpClientAsync(ct);
                var id=Interlocked.Increment(ref _id);
                var worker=Volatile.Read(ref _worker);
                _active[id]=Forward(input,worker,ct);
                _=Finish(id);
            }
        }
        catch(Exception) when(ct.IsCancellationRequested){}
        catch(SocketException){Lost(_worker);}
    }
    async Task Finish(long id)
    {
        try{await _active[id];}
        finally{_active.TryRemove(id,out _);_slots.Release();}
    }
    async Task Forward(TcpClient local,EngineWorker worker,CancellationToken ct)
    {
        using(local)
        using(var remote=new TcpClient())
        using(var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct))
        try
        {
            if(!worker.Alive)return;
            await remote.ConnectAsync(IPAddress.Loopback,worker.Plan.Port,ct);
            if(!worker.Owns()||worker!=Volatile.Read(ref _worker))return;
            async Task Pipe(TcpClient from,TcpClient to,bool download)
            {
                var buffer=new byte[16384];var src=from.GetStream();var dst=to.GetStream();
                while(await src.ReadAsync(buffer,lifetime.Token) is int n&&n!=0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0,n),lifetime.Token);
                    if(download)Interlocked.Add(ref _down,n);else Interlocked.Add(ref _up,n);
                }
                to.Client.Shutdown(SocketShutdown.Send);
            }
            var send=Pipe(local,remote,false);var receive=Pipe(remote,local,true);
            var done=await Task.WhenAny(send,receive);
            if(done==receive||done.IsFaulted)lifetime.Cancel();
            await Task.WhenAll(send,receive);
        }
        catch(Exception e) when(e is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException){}
    }
    public async Task Change(EnginePackage next,Profile profile,Preferences prefs,CancellationToken ct)
    {
        if(prefs.Port!=_prefs.Port||prefs.Transport!=_prefs.Transport)throw EnginePlan.Unsupported("切换接入方式需要重连");
        await _transition.WaitAsync(ct);
        try
        {
            var candidate=await EngineWorker.Prepare(_store,next,profile,prefs,ct);
            try
            {
                using var guard=BeforeStart?.Invoke(candidate.Plan.Port);
                await candidate.Start(ct);
                if(BeforeCommit is {} verify)await verify(candidate);
                ct.ThrowIfCancellationRequested();
                if(!candidate.Owns()||_stop.IsCancellationRequested)throw new UserError("候选内核已退出。");
            }
            catch{await candidate.DisposeAsync();throw;}
            var old=_worker;
            candidate.Exited+=Lost;
            Volatile.Write(ref _worker,candidate);
            if(!candidate.Alive)
            {
                Volatile.Write(ref _worker,old);
                candidate.Exited-=Lost;
                await candidate.DisposeAsync();
                throw new UserError("候选内核已退出。");
            }
            old.Exited-=Lost;_prefs=prefs;_profile=profile;Package=next;
            await old.DisposeAsync();
        }
        finally{_transition.Release();}
    }
    public Task Reload(Profile p,Preferences prefs,CancellationToken ct)=>Change(Package,p,prefs,ct);
    public Task ChangeMode(Routing mode,CancellationToken ct)=>Reload(_profile,_prefs with{Mode=mode},ct);
    public Task Select(string group,string name,CancellationToken ct)
    {
        var pins=new Dictionary<string,string>(_profile.Selection);
        if(name.Length==0)pins.Remove(group);
        else pins[group]=Catalog.StoreKey(name);
        return Reload(_profile with{Selection=pins},_prefs,ct);
    }
    public Task<Catalog> Nodes(CancellationToken ct)=>Task.FromResult(Catalog);
    public Task<Traffic> Stats(bool details,CancellationToken ct)=>Task.FromResult(new Traffic(
        Interlocked.Read(ref _down),Interlocked.Read(ref _up),0,_active.Count,[]));
    public Task<bool> Healthy(int port,CancellationToken ct)=>Task.FromResult(
        port==_prefs.Port&&_worker.Owns()&&WindowsIntegration.OwnsPort(port,Environment.ProcessId));
    public Task Drop(string? id,CancellationToken ct)=>throw EnginePlan.Unsupported("独立关闭连接");
    public Task RefreshProvider(string name,bool rules,CancellationToken ct)=>throw EnginePlan.Unsupported("刷新集合");
    public Task Flush(bool fake,CancellationToken ct)=>throw EnginePlan.Unsupported("清理 DNS");
    public Task UpdateGeo(CancellationToken ct)=>throw EnginePlan.Unsupported("在线更新 GEO");
    public Task<string[]> Resolve(string host,CancellationToken ct,bool ipv6=false)=>throw EnginePlan.Unsupported("内核 DNS 诊断");
    public async ValueTask DisposeAsync()
    {
        if(_stop.IsCancellationRequested)return;
        _stop.Cancel();_listener.Stop();
        if(_accept!=null)await _accept;
        await _transition.WaitAsync();
        try
        {
            await _worker.DisposeAsync();
            await Task.WhenAll(_active.Values);
        }
        finally{_transition.Release();_stop.Dispose();}
    }
}
