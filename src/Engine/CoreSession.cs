namespace OneClash.Engine;

internal static class JsonFields
{
    public static JsonElement Get(this JsonElement el,string key)=>
        el.ValueKind==JsonValueKind.Object && el.TryGetProperty(key,out var child)?child:default;
    public static string Str(this JsonElement el,string key)=>el.Get(key).ToString();
    public static long Num(this JsonElement el,string key)=>el.Get(key) is { ValueKind:JsonValueKind.Number } n && n.TryGetInt64(out var value)?value:0;
    public static string RequiredName(this JsonElement el)=>
        el.ValueKind==JsonValueKind.String&&el.GetString() is {Length:>0} name?name:throw EnginePlan.Unsupported("控制器名称格式");
    public static bool TryCount(this JsonElement el,string key,out long value)
    {
        var field=el.Get(key);
        value=0;
        return field.ValueKind==JsonValueKind.Number&&field.TryGetInt64(out value)&&value>=0;
    }
    public static IEnumerable<JsonElement> Items(this JsonElement el)=>el.ValueKind==JsonValueKind.Array?el.EnumerateArray():[];
    public static IEnumerable<JsonProperty> Fields(this JsonElement el)=>el.ValueKind==JsonValueKind.Object?el.EnumerateObject():[];
}

internal sealed partial class CoreSession : IEngineSession
{
    readonly EngineStore _packages;
    readonly Journal _log;
    readonly CancellationTokenSource _lifetime=new();
    readonly SemaphoreSlim _transition=new(1,1);
    readonly Guid _session=Guid.NewGuid();
    long _generation=1;
    int _closed;
    EngineWorker _worker;
    Profile _profile;
    Preferences _prefs;
    TunView? _link;

    internal EnginePackage Package {get;private set;}
    internal bool IsTunnel=>_tun;
    bool _tun=>_prefs.Transport==Transport.Tun&&!Probe;
    internal EngineIdentity Identity=>new("mihomo",Package.Release.Tag,Package.Digest.ToUpperInvariant(),
        ProcessId,_session,_generation)
    {
        Archive=Package.Release.Sha256,
        Seal=Package.Seal
    };
    internal string ConfigDigest=>_worker.Digest;
    internal int ApiPort=>_worker.Plan.Api;
    internal int ListenerPort=>Probe?_worker.Plan.Port:_prefs.Port;
    internal Func<int,IDisposable>? BeforeStart {get;set;}
    internal Func<EngineWorker,ValueTask>? BeforeCommit {get;set;}
    internal Profile SealedProfile=>_profile;
    public int ProcessId=>_worker.Pid;
    public bool Alive=>Volatile.Read(ref _closed)==0&&_worker.Alive;
    public bool Probe=>_worker.Plan.Probe;
    public Catalog Catalog=>_worker.Plan.Catalog;
    public event Action<IEngineSession>? Exited;

    CoreSession(EngineStore packages,EnginePackage pkg,Profile profile,Preferences prefs,Journal log,EngineWorker worker)
    {
        _packages=packages;Package=pkg;_log=log;_worker=worker;_prefs=prefs;
        _profile=worker.Plan.Catalog.BindSources(profile);
    }
    internal static Task<Catalog> Validate(CorePackage pkg,Vault vault,Profile profile,Preferences prefs,CancellationToken ct)=>
        EngineWorker.Validate(new(vault),pkg.Factory,profile,prefs,ct);
    internal static async Task<CoreSession> Start(CorePackage pkg,Vault vault,Journal log,Profile p,Preferences prefs,
        bool probe,CancellationToken ct,bool measurement=false)
    {
#if !ONECLASH_TUNNEL
        if(prefs.Transport!=Transport.Tun&&!measurement)p=await ExternalInputs.First(p,ct,new(new EngineStore(vault),pkg.Factory,prefs));
#endif
        return await Start(new EngineStore(vault),pkg.Factory,p,prefs,ct,log,probe);
    }
    internal static async Task<CoreSession> Start(EngineStore store,EnginePackage pkg,Profile p,Preferences prefs,
        CancellationToken ct,Journal? log=null,bool probe=false)
    {
        if(!probe&&prefs.Transport==Transport.Tun&&!store.Trusted)throw new UserError(TunHealth.Permission);
        var worker=await EngineWorker.Prepare(store,pkg,p,prefs,ct,probe:probe);
        var result=new CoreSession(store,pkg,p,prefs,log??new(),worker);
        try
        {
            worker.Exited+=result.Lost;
            await worker.Start(ct);
            if(!probe)result._link=await Open(worker,p,prefs,ct);
#if ONECLASH_TUNNEL
            result.DnsConfig(prefs,worker.Plan.Text);
#endif
            ct.ThrowIfCancellationRequested();
            if(!worker.Alive)throw new UserError("验证完成前 Mihomo 已退出。");
            return result;
        }
        catch{await result.DisposeAsync();throw;}
    }
    void Lost(EngineWorker worker)
    {
        if(_closed==0&&worker==Volatile.Read(ref _worker))Exited?.Invoke(this);
    }
    static async Task<TunView?> Open(EngineWorker worker,Profile p,Preferences settings,CancellationToken ct)
    {
        if(settings.Transport==Transport.Tun)TunSafety.Check(worker.Plan.Text,worker.Package);
        if(settings.Transport==Transport.Tun)
        {
            // A previous adapter may still be tearing down after the old kernel
            // or controller exited. Never reset or take over a live adapter.
            await TunHealth.WaitForRelease(ct);
            try{await worker.Expose(settings,ct);}
            catch(UserError error) when(error.Message==TunHealth.Busy)
            {
                await Task.Delay(650,ct);
                await TunHealth.WaitForRelease(ct);
                await worker.Expose(settings,ct);
            }
        }
        else await worker.Expose(settings,ct);
        if(settings.Transport!=Transport.Tun)return null;
        var dns=YamlTools.Read(worker.Plan.Text).Map("dns")!;
        string? pool=dns.Text("enhanced-mode")=="fake-ip"?dns.Get("fake-ip-range6")?.Str():null;
        var clock=Stopwatch.StartNew();
        for(int i=0;;i++)
        {
            ct.ThrowIfCancellationRequested();
            var tun=(await worker.CheckEntry(settings.Port,settings.AllowLan,true,ct)).Get("tun");
            TunView? view;
            try{view=TunView.Find(tun);}
            catch(System.Net.NetworkInformation.NetworkInformationException){view=null;}
            if(view?.Agrees(p.Family,settings.StrictRoute,pool)==true)
            {
                if(p.Family==TunFamily.Dual&&pool!=null)await DnsProbe.CheckPool(view.Primary,AddressPlan.Range(pool),ct);
                if(TunView.Find((await worker.Get("configs",ct)).Get("tun"))!=view)break;
                return view;
            }
            if(clock.Elapsed>=TunHealth.ReadinessWait)break;
            await Task.Delay(i<16?150:250,ct);
        }
        throw new UserError(TunHealth.FamilyFailure);
    }
    internal async Task Change(EnginePackage next,Profile profile,Preferences prefs,CancellationToken ct,
        Func<Profile,Task>? persist=null,Action? restored=null)
    {
        if(Probe||prefs.Port!=_prefs.Port||prefs.Transport!=_prefs.Transport)
            throw EnginePlan.Unsupported("切换接入方式需要重连");
        if(DirectLease!=null)prefs=TunSafety.Runtime(prefs);
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token,ct);
        ct=linked.Token;
        await _transition.WaitAsync(ct);
        try
        {
            var old=_worker;
            var candidate=await EngineWorker.Prepare(_packages,next,profile,prefs,ct);
            bool released=false;
            TunView? link;
            Profile bound;
            try
            {
                using var guard=BeforeStart?.Invoke(candidate.Plan.Api);
                await candidate.Start(ct);
                if(BeforeCommit is {} verify)await verify(candidate);
                ct.ThrowIfCancellationRequested();
                if(!candidate.Owns()||!old.Owns())throw new UserError("候选或当前内核已退出。");
                if(_tun)TunSafety.Check(candidate.Plan.Text,next);
                bound=candidate.Plan.Catalog.BindSources(profile);
#if ONECLASH_TUNNEL
                if(_tun&&!await StopDns())throw new UserError(DnsState.Repair.Describe());
#endif
                released=true;
                await old.Expose(null,ct);
                link=await Open(candidate,profile,prefs,ct);
                ct.ThrowIfCancellationRequested();
                if(!candidate.Owns())throw new UserError("候选内核已退出。");
                if(persist!=null)await persist(bound);
            }
            catch
            {
                await candidate.DisposeAsync();
                if(released&&_closed==0)
                {
                    try
                    {
                        if(_tun)
                            _link=await TunHealth.Recover(ct=>Open(old,_profile,_prefs,ct),_lifetime.Token);
                        else
                        {
                            using var restore=new CancellationTokenSource(TimeSpan.FromSeconds(15));
                            _link=await Open(old,_profile,_prefs,restore.Token);
                        }
                    }
                    catch
                    {
                        Lost(old);
                        throw new UserError("新内核未能接管入口，原入口也已失效。已停止本次连接，请检查端口或网卡。");
                    }
                    restored?.Invoke();
                }
                throw;
            }
            bool drain=!_tun&&!prefs.DisconnectOnSwitch&&_profile.Id==profile.Id&&
                Package.Digest==next.Digest&&_prefs.AllowLan==prefs.AllowLan;
            old.Exited-=Lost;
            candidate.Exited+=Lost;
            _link=link;_profile=bound;_prefs=prefs;Package=next;_generation++;
            Volatile.Write(ref _worker,candidate);
#if ONECLASH_TUNNEL
            DnsConfig(prefs,candidate.Plan.Text);
#endif
            await RetireTraffic(old,drain);
            if(!candidate.Alive)Lost(candidate);
        }
        finally{_transition.Release();}
    }
    public Task Reload(Profile p,Preferences prefs,CancellationToken ct)=>Change(Package,p,prefs,ct);
    public Task ChangeMode(Routing mode,CancellationToken ct)=>Reload(_profile,_prefs with{Mode=mode},ct);
    public void ValidateSelection(string group,string name)
    {
        if(!Catalog.Nodes.TryGetValue(group,out var current))throw EnginePlan.Unsupported("选线组已变化");
        var key=Catalog.RestoreKey(name,current)??Catalog.Unwrap(name);
        if(!current.Accepts(key)||
            name!=""&&(!Catalog.Nodes.TryGetValue(key,out var n)||n.Restriction!=null||
                Catalog.DirectAlias(key)!=Catalog.Granted(name)))
            throw EnginePlan.Unsupported("选线授权已变化");
    }
    public Task Select(string group,string name,CancellationToken ct)
    {
        ValidateSelection(group,name);
        var pins=new Dictionary<string,string>(_profile.Selection);
        if(name.Length==0)pins.Remove(group);
        else
        {
            var saved=Catalog.StoreKey(Catalog.Unwrap(name));
            pins[group]=Catalog.Granted(name)?Catalog.AllowAlias(saved):saved;
        }
        return Reload(_profile with{Selection=pins,ProxySnapshot=_profile.ProxySnapshot?.Forget(group)},_prefs,ct);
    }
    public Task<Catalog> Nodes(CancellationToken ct)=>Observe(ct);
    public Task<Traffic> Stats(bool details,CancellationToken ct)=>ReadTraffic(details,ct);
    public Task Drop(string? id,CancellationToken ct)=>CloseTraffic(id,ct);
    public async Task<bool> Healthy(int port,CancellationToken ct)
    {
        if(!Alive||!_worker.Owns()||port!=ListenerPort)return false;
        var worker=_worker;
        try
        {
            var state=await worker.CheckEntry(port,!Probe&&_prefs.AllowLan,_tun,ct);
            return worker==_worker&&worker.Owns()&&(!_tun||_link!=null&&TunView.Find(state.Get("tun"))==_link);
        }
        catch(Exception ex)when(!ct.IsCancellationRequested&&ex is not OutOfMemoryException){return false;}
    }
    internal async Task<(JsonElement Tun,string Epoch)> TunnelState(CancellationToken ct)
    {
        if(!_tun||!Alive||_link==null)throw new UserError(TunHealth.FamilyFailure);
        var before=Identity;
        var config=await _worker.CheckEntry(_prefs.Port,_prefs.AllowLan,true,ct);
        if(Identity!=before||!Alive||TunView.Find(config.Get("tun"))!=_link)throw new UserError(TunHealth.FamilyFailure);
        return (config.Get("tun"),before.Session.ToString("N")+"-"+before.Generation);
    }
    public Task RefreshProvider(string name,bool rules,CancellationToken ct)=>
        throw EnginePlan.Unsupported("请通过配置页更新集合快照");
    public Task Flush(bool fake,CancellationToken ct)=>Send(HttpMethod.Post,fake?"cache/fakeip/flush":"cache/dns/flush",null,ct);
    public Task UpdateGeo(CancellationToken ct)=>Send(HttpMethod.Post,"configs/geo",null,ct);
    internal Task<(long Down,long Up)> Rate(CancellationToken ct)=>_worker.Rate(ct);
    internal Task<JsonElement> Get(string path,CancellationToken ct)=>_worker.Get(path,ct);
    Task<JsonElement> Send(HttpMethod verb,string path,object? body,CancellationToken ct)=>_worker.Send(verb,path,body,ct);
    static string Encode(string name)
    {
        if(name is "" or "." or ".." || name.Any(char.IsControl)) throw new UserError("无效的内核对象名称。");
        return Uri.EscapeDataString(name);
    }
    internal Task SetLogLevel(string level,CancellationToken ct)=>
        Send(HttpMethod.Patch,"configs",new Dictionary<string,string>{{"log-level",level}},ct);
    public async Task<string[]> Resolve(string host,CancellationToken ct,bool ipv6=false)
    {
        var root=await Get("dns/query?type="+(ipv6?"AAAA":"A")+"&name="+Encode(host),ct);
        return Addresses(root,ipv6);
    }
    internal static string[] Addresses(JsonElement root,bool ipv6)
    {
        if(!root.TryCount("Status",out long code)||code is not (0 or 3)||
           root.Get("Answer").ValueKind is not (JsonValueKind.Array or JsonValueKind.Null or JsonValueKind.Undefined))
            throw new UserError("DNS 服务器未能完成解析。");
        if(code==3)return [];
        var family=ipv6?System.Net.Sockets.AddressFamily.InterNetworkV6:System.Net.Sockets.AddressFamily.InterNetwork;
        return root.Get("Answer").Items().Where(x=>x.Num("type")==(ipv6?28:1))
            .Select(x=>x.Str("data").Trim()).Where(x=>IPAddress.TryParse(x,out var ip)&&ip.AddressFamily==family).Distinct().ToArray();
    }
    internal static async Task EnsureGlobal(IEngineSession session,Profile profile,Routing mode,Journal log,CancellationToken ct)
    {
        var current=session.Catalog;
        if(current.GlobalChoice(profile,!session.Probe&&mode==Routing.Global) is not {} target)return;
        var global=current.Nodes["GLOBAL"];
        if(global.Now==target&&(!profile.Selection.ContainsKey("GLOBAL")||current.Providers.Count==0))return;
        await session.Select("GLOBAL",current.Command(profile.Selection.GetValueOrDefault("GLOBAL"),target),ct);
        if((await session.Nodes(ct)).Nodes.GetValueOrDefault("GLOBAL")?.Now!=target)
            throw new UserError("全局节点切换未生效，请重新选择节点。");
        if(profile.Selection.TryGetValue("GLOBAL",out var previous)&&previous!=target)
            log.Add("原全局节点已失效，已改用当前配置中的可用线路。","warning");
    }
    readonly string _directoryId=Guid.NewGuid().ToString("N");

    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref _closed,1)!=0)return;
        _lifetime.Cancel();
        await _transition.WaitAsync();
        try
        {
#if ONECLASH_TUNNEL
            await StopDns();
#endif
            _worker.Exited-=Lost;
            await _worker.DisposeAsync();
            await FinishDrains();
        }
        finally
        {
            DirectLease?.Dispose();DirectLease=null;
            _transition.Release();_lifetime.Dispose();
        }
    }
}
