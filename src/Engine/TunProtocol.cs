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
    internal sealed record Inputs(string Id,string Origin,ProviderSnapshot? Proxies,EngineRules? Rules);
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public Inputs? Snapshots {get;init;}
    internal TunnelInput Bind(Profile p)
    {
        if(Body!=p.Body||ExternalInputs.Missing(p))throw new UserError("虚拟网卡需要完整的本地集合快照。"+TunSafety.Refresh);
        return this with{Snapshots=new(p.Id,p.SourceOrigin,p.ProxySnapshot,p.RuleSnapshot)};
    }
    public static TunnelInput From(Profile p,Preferences prefs,bool readsAddressPolicy=false,AddressPolicy? network=null)
    {
        var policy=network??AddressPolicy.Inspect();
        var (body,allow)=readsAddressPolicy?(p.Body,policy.AllowV6):policy.ForOlderService(p.Body);
        return new(body,p.Selection,p.Overrides,
            TunSafety.Runtime(prefs) with {Ipv6=allow,FixedPort=false,LanPassword=prefs.AllowLan?prefs.LanPassword:"",Autostart=false,Silent=false,AutoConnect=false})
            {Addresses=policy};
    }
    public Profile AsProfile(TunFamily family=TunFamily.Auto)
    {
        if(Settings.Transport!=Transport.Tun||!Enum.IsDefined(Settings.Mode))
            throw new UserError("服务只能启动虚拟网卡。");
        Settings.Validate();
        if(Settings.AutoGeo)throw new UserError(TunSafety.GeoRisk);
        if(string.IsNullOrWhiteSpace(Body)||Encoding.UTF8.GetByteCount(Body)>SubscriptionSource.Limit||
            Overrides.Count>50000||Selection.Count>2000)
            throw new UserError("虚拟网卡配置无效或过大。");
        var p=new Profile{Title="OneClash",Family=family,Body=Body,Selection=Selection,Overrides=Overrides};
        if(Snapshots is {} s)
        {
            if(!Guid.TryParseExact(s.Id,"N",out _)||s.Origin==null||s.Origin.Length!=0&&!EngineRelease.ValidHash(s.Origin)||
                s.Proxies is {Feeds:null} or {Pins:null}||s.Proxies?.Feeds.Count>64||s.Proxies?.Pins.Count>2000||
                s.Rules is {Values:null}||s.Rules?.Files?.Count>128||s.Rules?.Values.Count>128)
                throw new UserError("服务收到的集合快照字段无效。");
            p=p with{Id=s.Id,SealedOrigin=s.Origin,ProxySnapshot=s.Proxies,RuleSnapshot=s.Rules};
            if(ExternalInputs.Missing(p))throw new UserError("虚拟网卡缺少必要集合。"+TunSafety.Refresh);
            string revision=EngineRules.Fingerprint(p);
            if(s.Proxies!=null&&s.Proxies.Revision!=revision||s.Rules!=null&&s.Rules.Revision!=revision)
                throw new UserError("集合版本与当前订阅不一致。"+TunSafety.Refresh);
        }
        p.Check();
        return p;
    }
}

internal sealed record TunProof(Guid Session,long Generation);
internal sealed record TunRequest(string Action,TunnelInput? Input=null,string? Name=null,string? Value=null,
    bool Flag=false, Routing Mode=Routing.Rule)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public TunProof? Proof {get;init;}
}
internal sealed record TunReply(int Pid=0,Catalog? Nodes=null,Traffic? Traffic=null,string[]? Answers=null,
    JournalEntry[]? Log=null,string? Error=null)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public EngineIdentity? Instance {get;init;}
}

internal sealed record EngineIdentity(string Id,string Version,string Digest,int Pid,Guid Session,long Generation)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? Archive {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? Seal {get;init;}
    internal TunProof Proof=>new(Session,Generation);
    internal void VerifyChange(EngineIdentity prior,int pid,EnginePackage package)
    {
        Verify(pid,package);
        if(Session!=prior.Session||this!=prior&&Generation!=prior.Generation+1)
            throw new UserError(TunInventory.Changed);
    }
    // An absent selection means factory only when the service actually
    // identifies that image. V1 may serve a different build with the same tag.
    internal EnginePackage? MatchedImage(int pid,EnginePackage? selection)
    {
        if(pid<=0||Pid!=pid||Session==Guid.Empty||Generation<1)return null;
        var expected=selection??MihomoLock.Factory;
        if(Id!=expected.Release.Id||Version!=expected.Release.Tag||Digest!=expected.Digest.ToUpperInvariant())return null;
        if(selection==null&&Archive==null&&Seal==null)return expected;
        return Archive==expected.Release.Sha256&&Seal==expected.Seal?expected:null;
    }
    internal void Verify(int pid,EnginePackage? package,bool legacy=false)
    {
        bool matches=legacy&&package==null?
            Id=="mihomo"&&CorePackage.IsVersion(Version)&&pid>0&&Pid==pid&&Session!=Guid.Empty&&Generation>=1:
            MatchedImage(pid,package)!=null;
        if(!matches||Digest==null||!Regex.IsMatch(Digest,@"\A[A-F0-9]{64}\z"))
            throw new UserError("虚拟网卡服务返回的实例信息不一致。");
    }
}

internal static class TunProtocol
{
    internal static bool ChangesProcess(string action)=>action is "reload" or "reload-dual-v1" or "reload-v4-v1" or "mode" or "select";
    internal const string UpgradeService="请在「设置 → 网络与恢复」更新虚拟网卡服务。需要 2.0.0 服务才能核验并运行官方内核。";
    internal static async Task<TunHello> Negotiate(NamedPipeClientStream pipe,EnginePackage? expected,CancellationToken ct)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        await Write(pipe,new TunRequest("hello-v2"),timeout.Token);
        var reply=await Read<TunReply>(pipe,timeout.Token,512*1024);
        if(reply.Error==DnsStatus.RepairNotice)throw new UserError(DnsStatus.RepairNotice);
        if(reply.Error!=null||reply.Pid<=0||!TunService.IsPeer(pipe,(uint)reply.Pid)||
           reply.Answers is not [var json]||JsonSerializer.Deserialize<TunHello>(json,Json) is not {} info)
            throw new UserError(UpgradeService);
        info.Verify(expected);
        return info;
    }
    internal static string StartVerb(TunFamily family)=>family switch
    {
        TunFamily.Auto=>"start-v2",TunFamily.Dual=>"start-dual-v2",TunFamily.V4=>"start-v4-v2",
        _=>throw new UserError(Upgrade)
    };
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
        MaxDepth=24,IgnoreReadOnlyProperties=true,AllowDuplicateProperties=false,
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
    public static async Task<T> Read<T>(Stream stream,CancellationToken ct,int limit=Maximum) where T:class
    {
        byte[] head=new byte[4];
        await stream.ReadExactlyAsync(head,ct).ConfigureAwait(false);
        int size=BinaryPrimitives.ReadInt32LittleEndian(head);
        if(size is <=0 or >Maximum||size>limit)throw new InvalidDataException("服务消息大小无效。");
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
        if(!SupportsFamily||Package!=null)return (null,"");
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
    internal EnginePackage? Package {get;private set;}
    internal EnginePackage? VerifiedPackage=>Identity?.MatchedImage(ProcessId,Package);
    int _port;
    internal bool Negotiated=>_negotiated;
    internal async Task CheckCandidate(TunRequest request,CancellationToken ct)
    {
        if(!_negotiated||request.Action!="check-v2"||request.Input?.Snapshots!=null&&!_sealed)throw new UserError(TunProtocol.UpgradeService);
        ConfirmCheck(await Call(request,ct),request.Name);
    }
    internal static void ConfirmCheck(TunReply reply,string? key)
    {
        if(reply.Error!=null)throw new UserError(reply.Error);
        if(reply.Answers is not ["checked",var id]||key!=id)throw new UserError(TunInventory.Changed);
    }
    bool _negotiated,_sealed;
    Catalog Loaded(Catalog nodes,AddressPolicy policy)=>nodes with{Addresses=policy,Frozen=_sealed};
    async Task ReadIdentity(CancellationToken ct)
    {
        var reply=await Call(new("identity-v2"),ct);
        if(reply.Pid!=ProcessId||reply.Answers is not [var json]||json.Length>1024||
           JsonSerializer.Deserialize<EngineIdentity>(json) is not {} info||
           Identity is {} prior&&(prior.Session!=info.Session||prior.Digest!=info.Digest||prior.Generation>info.Generation))
            throw new UserError("虚拟网卡服务返回的实例信息不一致。");
        info.Verify(ProcessId,Package,!_negotiated);
        Identity=info;
    }
    public bool Alive=>_closing==0 && _broken==0 && _pipe.IsConnected;
    public bool Probe=>false;
    public event Action<IEngineSession>? Exited;

    public static async Task<TunSession> Connect(Journal log,Profile p,Preferences settings,CancellationToken ct,
        EnginePackage? package=null)
    {
        // Resolve legacy settings before opening the service's time-limited pipe.
        var host=TunService.InspectHost();
        if(!host.HasV2)throw new UserError(TunProtocol.UpgradeService);
        if(package is {Release.Id:not "mihomo"})throw new UserError(TunInventory.Missing);
        TunProtocol.Verb(false,p.Family,host.SupportsFamily);
        bool native=host.ReadsAddressPolicy;
        if(!host.HasRouteGuard)Configuration.CheckLegacy(p,settings,true);
        var input=await Task.Run(()=>TunnelInput.From(p,settings,native),ct).ConfigureAwait(false);
        async Task<TunSession> OpenSession()
        {
            var pipe=await TunService.Open(ct,host.HasV2).ConfigureAwait(false);
            var session=await Start(pipe,log,p,settings,ct,input,native,host.SupportsFamily,host.HasV2,package).ConfigureAwait(false);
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
        TunnelInput? prepared=null,bool readsAddressPolicy=false,bool supportsFamily=false,bool v2=false,EnginePackage? package=null)
    {
        var session=new TunSession(pipe,log){Package=package,_negotiated=v2,_port=settings.Port};
        try
        {
            session._readsAddressPolicy=readsAddressPolicy;
            var input=prepared??TunnelInput.From(p,settings,readsAddressPolicy);
            if(!v2&&package!=null)throw new UserError(TunProtocol.UpgradeService);
            if(v2)
            {
                var hello=await TunProtocol.Negotiate(pipe,package,ct);
                session._sealed=hello.Operations.Contains("sealed-input-v1");
                if(session._sealed)input=input.Bind(p);
            }
            if(!session._sealed&&(p.ProxySnapshot!=null||p.RuleSnapshot!=null||ExternalInputs.Missing(p)))
                throw new UserError(TunProtocol.UpgradeService);
            _=session.Receive();
            var action=v2?TunProtocol.StartVerb(p.Family):TunProtocol.Verb(false,p.Family,supportsFamily);
            var ready=await session.Call(new(action,input,v2?TunInventory.Key(package):null,"scope-v1/"+Guid.NewGuid().ToString("N")),ct);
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
            if(v2)
            {
                if(session.Identity==null)throw new UserError(TunInventory.Changed);
                var commit=await session.Call(new("commit-v2",Value:session.Identity.Session.ToString("N")),ct);
                if(commit.Pid!=session.ProcessId||commit.Answers is not ["committed"])throw new UserError(TunInventory.Changed);
            }
            session.Catalog=session.Loaded(ready.Nodes,input.Addresses);
            if(!v2&&package==null)await CoreSession.EnsureGlobal(session,p,settings.Mode,log,ct);
            return session;
        }
        catch {session.ClosePipe();throw;}
    }
    TunSession(NamedPipeClientStream pipe,Journal log)
    {
        _pipe=pipe;_log=log;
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
                if(_negotiated&&Identity!=null&&request.Action!="commit-v2")
                    request=request with{Proof=Identity.Proof};
                await TunProtocol.Write(_pipe,request,deadline.Token).ConfigureAwait(false);
                result=await waiting.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
                if(_negotiated&&Identity!=null&&TunProtocol.ChangesProcess(request.Action))
                {
                    var next=result.Instance??throw new UserError(TunInventory.Changed);
                    if(Package==null&&!_sealed)
                    {
                        next.Verify(ProcessId,null);
                        if(next.Session!=Identity.Session||next.Generation<Identity.Generation)
                            throw new UserError(TunInventory.Changed);
                    }
                    else next.VerifyChange(Identity,result.Pid,Package??MihomoLock.Factory);
                    int port=result.Error==null&&request.Input!=null?request.Input.Settings.Port:_port;
                    if(!WindowsIntegration.OwnsMixedPort(port,next.Pid))
                        throw new UserError(TunSafety.Lost);
                    Identity=next;ProcessId=next.Pid;_port=port;
                }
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
        if(_sealed)input=input.Bind(profile);
        else if(profile.ProxySnapshot!=null||profile.RuleSnapshot!=null||ExternalInputs.Missing(profile))
            throw new UserError(TunProtocol.UpgradeService);
        var data=await Call(new(action,input),ct).ConfigureAwait(false);
        Catalog=Loaded(data.Nodes??throw new InvalidDataException(),input.Addresses);
        if(Identity!=null)await ReadIdentity(ct);
        if(!_negotiated&&Package==null)await CoreSession.EnsureGlobal(this,profile,settings.Mode,_log,ct);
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
        if(nodes!=null)Catalog=Loaded(nodes,Catalog.Addresses);
        return Catalog;
    }
    public async Task<Catalog> Nodes(CancellationToken ct)=>Catalog=Loaded((await Call(new("nodes"),ct)).Nodes??throw new InvalidDataException(),Catalog.Addresses);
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
