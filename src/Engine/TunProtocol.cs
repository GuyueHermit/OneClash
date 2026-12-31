using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Encodings.Web;
using System.Text.Json.Serialization;

namespace OneClash.Engine;

// A single named pipe leases exactly one connection. No paths, executable names,
// controller tokens, HTTP request URLs or command lines are accepted as operations.
internal sealed record TunnelInput(string Body, Dictionary<string,string> Selection, List<OverrideRule> Overrides, Preferences Settings)
{
    internal AddressPolicy Addresses { get; init; }
    public static TunnelInput From(Profile p,Preferences prefs,bool readsAddressPolicy=false,AddressPolicy? network=null)
    {
        var policy=network??AddressPolicy.Inspect();
        var (body,allow)=readsAddressPolicy?(p.Body,policy.AllowV6):policy.ForOlderService(p.Body);
        return new(body,p.Selection,p.Overrides,
            prefs with {Ipv6=allow,FixedPort=false,LanPassword=prefs.AllowLan?prefs.LanPassword:"",Autostart=false,Silent=false,AutoConnect=false})
            {Addresses=policy};
    }
    public Profile AsProfile(TunFamily family=TunFamily.Auto)
    {
        if(Settings.Transport!=Transport.Tun||!Enum.IsDefined(Settings.Mode))
            throw new UserError("服务只能启动虚拟网卡。");
        Settings.Validate();
        if(string.IsNullOrWhiteSpace(Body)||Encoding.UTF8.GetByteCount(Body)>SubscriptionSource.Limit||
            Overrides.Count>50000||Selection.Count>2000)
            throw new UserError("虚拟网卡配置无效或过大。");
        var p=new Profile{Title="OneClash",Family=family,Body=Body,Selection=Selection,Overrides=Overrides};
        p.Check();
        return p;
    }
}

internal sealed record TunRequest(string Action,TunnelInput? Input=null,string? Name=null,string? Value=null,
    bool Flag=false, Routing Mode=Routing.Rule);
internal sealed record TunReply(int Pid=0,Catalog? Nodes=null,Traffic? Traffic=null,string[]? Answers=null,
    JournalEntry[]? Log=null,string? Error=null);

internal sealed record EngineIdentity(string Id,string Version,string Digest,int Pid,Guid Session,long Generation);

internal static class TunProtocol
{
    internal const string Upgrade="请在「设置 → 网络与恢复」更新虚拟网卡服务后再切换 IPv6 接管方式。";
    internal static string Verb(bool reload,TunFamily family,bool supported)
    {
        string verb=reload?"reload":"start";
        if(family==TunFamily.Auto)return verb;
        if(!supported)throw new UserError(Upgrade);
        return family switch
        {
            TunFamily.Dual=>verb+"-dual-v1",TunFamily.V4=>verb+"-v4-v1",_=>throw new UserError(Upgrade)
        };
    }
    internal static TunFamily Decode(string action)=>action switch
    {
        "start-dual-v1" or "reload-dual-v1"=>TunFamily.Dual,
        "start-v4-v1" or "reload-v4-v1"=>TunFamily.V4,
        "start" or "reload"=>TunFamily.Auto,
        _=>throw new UserError(Upgrade)
    };

    // Bounded messages and a private typed contract. Malformed clients lose the lease.
    const int Maximum=48*1024*1024;
    static readonly JsonSerializerOptions Json=new()
    {
        MaxDepth=24,IgnoreReadOnlyProperties=true,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull,
        Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static async Task Write<T>(Stream stream,T value,CancellationToken ct)
    {
        byte[] payload=JsonSerializer.SerializeToUtf8Bytes(value,Json);
        if(payload.Length>Maximum)throw new InvalidDataException("服务消息过长。");
        byte[] head=new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(head,payload.Length);
        await stream.WriteAsync(head,ct).ConfigureAwait(false);
        await stream.WriteAsync(payload,ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }
    public static async Task<T> Read<T>(Stream stream,CancellationToken ct) where T:class
    {
        byte[] head=new byte[4];
        await stream.ReadExactlyAsync(head,ct).ConfigureAwait(false);
        int size=BinaryPrimitives.ReadInt32LittleEndian(head);
        if(size is <=0 or >Maximum)throw new InvalidDataException("服务消息大小无效。");
        var data=new byte[size];
        await stream.ReadExactlyAsync(data,ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(data,Json)??throw new InvalidDataException();
    }
}

// An authenticated connection to the installed service. The caller never receives
// a controller password or an unauthenticated REST proxy.
internal sealed class TunSession : IEngineSession
{
    readonly NamedPipeClientStream _pipe;
    bool _supportsDns;
    internal bool SupportsFamily {get;private set;}
    internal async Task<(TunView? View,string Epoch)> Observation(CancellationToken ct)
    {
        if(!SupportsFamily)return (null,"");
        var reply=await Call(new("view-v1"),ct);
        if(reply.Pid!=ProcessId||reply.Answers is not [var json,var epoch])return (null,"");
        return (TunView.Find(JsonSerializer.Deserialize<JsonElement>(json)),epoch);
    }
    internal DnsState PolicyState {get;private set;}
    internal async Task ConfigureDns(bool enabled,CancellationToken ct)
    {
        if(!_supportsDns){PolicyState=enabled?DnsState.Legacy:DnsState.Off;return;}
        if(!enabled&&PolicyState==DnsState.Off)return;
        PolicyState=DnsState.Checking;
        var result=await Call(new("nrpt-v1",Flag:enabled),ct);
        PolicyState=result.Answers is [var s]&&Enum.TryParse<DnsState>(s,out var state)&&Enum.IsDefined(state)?state:DnsState.Repair;
    }
    bool _checkHealth,_readsAddressPolicy,_legacy,_queryV6;
    readonly Journal _log;
    readonly SemaphoreSlim _turn=new(1,1);
    readonly CancellationTokenSource _lifetime=new();
    TaskCompletionSource<TunReply>? _waiting;
    int _closing,_broken;
    public Catalog Catalog {get;private set;}=Catalog.Empty;
    public int ProcessId {get;private set;}
    internal EngineIdentity? Identity {get;private set;}
    async Task ReadIdentity(CancellationToken ct)
    {
        var reply=await Call(new("identity-v2"),ct);
        if(reply.Pid!=ProcessId||reply.Answers is not [var json]||json.Length>1024||
           JsonSerializer.Deserialize<EngineIdentity>(json) is not {Id:"mihomo",Generation:>=0} info||
           !CorePackage.IsVersion(info.Version)||info.Pid!=ProcessId||info.Session==Guid.Empty||
           !Regex.IsMatch(info.Digest,@"\A[A-F0-9]{64}\z")||
           Identity is {} prior&&(prior.Session!=info.Session||prior.Digest!=info.Digest||prior.Generation>info.Generation))
            throw new UserError("虚拟网卡服务返回的实例信息不一致。");
        Identity=info;
    }
    public bool Alive=>_closing==0 && _broken==0 && _pipe.IsConnected;
    public bool Probe=>false;
    public event Action<IEngineSession>? Exited;

    public static async Task<TunSession> Connect(Journal log,Profile p,Preferences settings,CancellationToken ct)
    {
        // Resolve legacy settings before opening the service's time-limited pipe.
        var host=TunService.InspectHost();
        TunProtocol.Verb(false,p.Family,host.SupportsFamily);
        bool native=host.ReadsAddressPolicy;
        if(!host.HasRouteGuard)Configuration.CheckLegacy(p,settings,true);
        var input=await Task.Run(()=>TunnelInput.From(p,settings,native),ct).ConfigureAwait(false);
        async Task<TunSession> OpenSession()
        {
            var pipe=await TunService.Open(ct).ConfigureAwait(false);
            var session=await Start(pipe,log,p,settings,ct,input,native,host.SupportsFamily).ConfigureAwait(false);
            session._legacy=!host.HasRouteGuard;
            return session;
        }
        try{return await TunHealth.Connect(OpenSession,log,ct).ConfigureAwait(false);}
        catch(UserError ex) when(OfflineGeo.DownloadFailed(ex.Message))
        {
            throw new UserError("虚拟网卡服务未能获取规则库。请到「设置 → 网络与恢复」更新或修复服务以启用离线规则库。");
        }
    }
    internal static async Task<TunSession> Start(NamedPipeClientStream pipe,Journal log,Profile p,Preferences settings,CancellationToken ct,
        TunnelInput? prepared=null,bool readsAddressPolicy=false,bool supportsFamily=false)
    {
        var session=new TunSession(pipe,log);
        try
        {
            session._readsAddressPolicy=readsAddressPolicy;
            var input=prepared??TunnelInput.From(p,settings,readsAddressPolicy);
            var action=TunProtocol.Verb(false,p.Family,supportsFamily);
            var ready=await session.Call(new(action,input,Value:"scope-v1/"+CoreSession.ProofScope),ct);
            if(ready.Pid<=0||ready.Nodes==null)throw new UserError("虚拟网卡服务没有返回内核状态。");
            session.ProcessId=ready.Pid;
            // Older helpers verified only TCP. Do not publish a half-open
            // mixed listener if UDP was taken between preflight and start.
            for(int attempt=0;!WindowsIntegration.OwnsMixedPort(settings.Port,ready.Pid);attempt++)
            {
                if(attempt>=6)
                {
                    await session.DisposeAsync();
                    throw new UserError("内核未能监听混合端口，请检查端口设置。");
                }
                await Task.Delay(100,ct);
            }
            session.SupportsFamily=supportsFamily&&ready.Answers?.Contains("family-v1")==true;
            if(p.Family!=TunFamily.Auto&&!session.SupportsFamily)throw new UserError(TunProtocol.Upgrade);
            session._supportsDns=ready.Answers?.Contains("nrpt-v1")==true;
            session._checkHealth=ready.Answers?.Contains("health-v1")==true;
            session._queryV6=ready.Answers?.Contains("dns-aaaa")==true;
            if(ready.Answers?.Contains("identity-v2")==true)await session.ReadIdentity(ct);
            session.Catalog=ready.Nodes with {Addresses=input.Addresses};
            await CoreSession.EnsureGlobal(session,p,settings.Mode,log,ct);
            return session;
        }
        catch {session.ClosePipe();throw;}
    }
    TunSession(NamedPipeClientStream pipe,Journal log)
    {
        _pipe=pipe;_log=log;
        _=Receive();
    }
    void ClosePipe()
    {
        if(Interlocked.Exchange(ref _broken,1)!=0)return;
        _lifetime.Cancel();
        _pipe.Dispose();
        var lost=new UserError("与虚拟网卡服务的连接已中断。");
        Interlocked.Exchange(ref _waiting,null)?.TrySetException(lost);
        if(_closing==0)Exited?.Invoke(this);
    }
    async Task Receive()
    {
        try
        {
            while(!_lifetime.IsCancellationRequested)
            {
                var reply=await TunProtocol.Read<TunReply>(_pipe,_lifetime.Token).ConfigureAwait(false);
                var request=Interlocked.Exchange(ref _waiting,null);
                if(request==null)break;
                request.TrySetResult(reply);
            }
        }
        catch(Exception e) when(e is IOException or InvalidOperationException or OperationCanceledException or JsonException or InvalidDataException){}
        finally {ClosePipe();}
    }
    async Task<TunReply> Transact(TunRequest request,CancellationToken ct)
    {
        await _turn.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            if(_broken!=0||(_closing!=0 && request.Action!="stop"))throw new UserError("虚拟网卡服务已断开。");
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(120));
            var waiting=new TaskCompletionSource<TunReply>(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Exchange(ref _waiting,waiting);
            TunReply result;
            try
            {
                await TunProtocol.Write(_pipe,request,deadline.Token).ConfigureAwait(false);
                result=await waiting.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
            }
            catch
            {
                ClosePipe();
                throw;
            }
            if(result.Log!=null)foreach(var line in result.Log)_log.Add(line.Message,line.Level);
            if(result.Error!=null)throw new UserError(result.Error);
            return result;
        }
        finally {_turn.Release();}
    }
    Task<TunReply> Call(TunRequest request,CancellationToken ct)
        =>Transact(request,ct).WaitAsync(ct);
    public async Task Reload(Profile profile,Preferences settings,CancellationToken ct)
    {
        string action=TunProtocol.Verb(true,profile.Family,SupportsFamily);
        if(_legacy)Configuration.CheckLegacy(profile,settings,true);
        var input=await Task.Run(()=>TunnelInput.From(profile,settings,_readsAddressPolicy),ct).ConfigureAwait(false);
        var data=await Call(new(action,input),ct).ConfigureAwait(false);
        Catalog=(data.Nodes??throw new InvalidDataException()) with {Addresses=input.Addresses};
        if(Identity!=null)await ReadIdentity(ct);
        await CoreSession.EnsureGlobal(this,profile,settings.Mode,_log,ct);
    }
    public Task ChangeMode(Routing mode,CancellationToken ct)
    {
        if(_legacy&&mode==Routing.Global)Configuration.CheckLegacyGlobal(Catalog,true);
        return Call(new("mode",Mode:mode),ct);
    }
    public void ValidateSelection(string group,string name)
    {
        if(_legacy)Configuration.CheckLegacyPin(Catalog,group,name,true);
    }
    public Task Select(string group,string name,CancellationToken ct)
    {
        ValidateSelection(group,name);
        return Call(new("select",Name:group,Value:name),ct);
    }
    public Task Drop(string? id,CancellationToken ct)=>Call(new("drop",Name:id),ct);
    public Task RefreshProvider(string name,bool rules,CancellationToken ct)=>Call(new("provider",Name:name,Flag:rules),ct);
    public Task Flush(bool fake,CancellationToken ct)=>Call(new("flush",Flag:fake),ct);
    public Task UpdateGeo(CancellationToken ct)=>Call(new("geo"),ct);
    internal async Task<(int,int)> QueryStatus(string name,bool v6,CancellationToken ct)
    {
        if(!_supportsDns)return (50,0);
        while(true)
        {
            var data=(await Call(new("dns-check",Name:name,Flag:v6),ct)).Answers;
            if(data is [var code,var count])return (int.Parse(code),int.Parse(count));
            if(data is not ["pending"])return (170,0);
            await Task.Delay(40,ct);
        }
    }
    public async Task<string[]> Resolve(string host,CancellationToken ct,bool ipv6=false)
    {
        if(ipv6&&!_queryV6)throw new NotSupportedException();
        return (await Call(new("dns",Name:host,Flag:ipv6),ct)).Answers??[];
    }
    public bool CompactDirectory=>!_legacy;
    public async Task<Catalog> Observe(CancellationToken ct)
    {
        if(_legacy)return await Nodes(ct);
        var nodes=(await Call(new("observe"),ct)).Nodes;
        if(nodes!=null)Catalog=nodes with{Addresses=Catalog.Addresses};
        return Catalog;
    }
    public async Task<Catalog> Nodes(CancellationToken ct)=>Catalog=((await Call(new("nodes"),ct)).Nodes??throw new InvalidDataException()) with {Addresses=Catalog.Addresses};
    public async Task<bool> Healthy(int port,CancellationToken ct)
    {
        if(!_checkHealth)
        {
            // Hosts before 1.3 understand "stats" but not the new verb.
            await Stats(false,ct);
            return WindowsIntegration.OwnsMixedPort(port,ProcessId);
        }
        var reply=(await Call(new("health",Value:_supportsDns?"nrpt-v1":null),ct)).Answers;
        if(!_supportsDns)return reply is ["ready"];
        if(reply is not [var health,var s]||!Enum.TryParse<DnsState>(s,out var state)||!Enum.IsDefined(state))return false;
        PolicyState=state;
        return health=="ready"&&state!=DnsState.Repair;
    }
    public async Task<Traffic> Stats(bool details,CancellationToken ct)=>(await Call(new("stats",Flag:details,Value:"usage-v1"),ct)).Traffic??throw new InvalidDataException();

    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref _closing,1)!=0)return;
        try
        {
            using var end=new CancellationTokenSource(TimeSpan.FromSeconds(_supportsDns?15:7));
            if(_broken==0)
            {
                await Call(new("stop"),end.Token);
                PolicyState=DnsState.Off;
            }
            else if(_supportsDns&&PolicyState is DnsState.Effective or DnsState.Checking)PolicyState=DnsState.Repair;
        }
        catch(Exception e)
        {
            if(_supportsDns&&(PolicyState is DnsState.Effective or DnsState.Checking||e.Message==DnsStatus.RepairNotice))
                PolicyState=DnsState.Repair;
            _log.Add("虚拟网卡服务已关闭 · "+Journal.Friendly(e),"warning");
        }
        finally {ClosePipe();}
    }
}
