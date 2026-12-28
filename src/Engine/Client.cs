namespace OneClash.Engine;

// All mutations enter through one gate. HTTP downloads run outside it and are checked for stale results.
internal sealed partial class Client : IAsyncDisposable
{
    public Vault Vault {get;}
    public Journal Log {get;}=new();
    public ClientState State {get; private set;}
    public Preferences Prefs=>State.Settings;
    public Profile? Active=>State.Active;
    public CorePackage Package {get;}
    public Catalog Catalog {get;private set;}=Catalog.Empty;
    public IEngineSession? Runtime {get;private set;}
    public bool Connected=>Runtime is {Probe:false,Alive:true};
    public bool Connecting {get;private set;}
    public bool Probing=>Runtime is {Probe:true,Alive:true};
    public DateTimeOffset? StartedAt {get;private set;}
    public bool Changing=>_gate.CurrentCount==0;
    public ProxyLease Proxy {get;}
    public event Action? Changed;
    public event Action<string,bool>? Alert;
    public Dictionary<string,int> Latencies {get;}=new(StringComparer.Ordinal);
    public Dictionary<string,int> Counts {get;}=[];
    // Keep a projection for the rules editor. Looking at an inactive subscription
    // must not switch the live core or borrow the active subscription's targets.
    readonly Dictionary<string,RuleBook> _ruleBooks=[];
    public RuleBook RulesFor(string id)=>id==Active?.Id ? RuleBook.From(Catalog) : _ruleBooks.GetValueOrDefault(id)??RuleBook.Empty;
    void IndexProfile(string id,Catalog catalog)
    {
        Counts[id]=catalog.Count;
        _ruleBooks[id]=RuleBook.From(catalog);
    }
    public Traffic Traffic {get;private set;}=Traffic.Zero;
    public List<Sample> History {get;}=[];
    public IReadOnlyCollection<string> Refreshing=>_refreshing;
    public bool Testing=>_test!=null;
    public int Tested {get;private set;}
    public int TestCount {get;private set;}
    public event Action? TestProgress;
    public event Action? Tick;
    readonly HashSet<string> _refreshing=[];
    readonly SemaphoreSlim _gate=new(1,1);
    readonly CancellationTokenSource _close=new();
    readonly bool _sandbox;
    internal delegate Task<TunSession> TunnelLauncher(Journal log,Profile profile,Preferences preferences,CancellationToken token);
    readonly TunnelLauncher? _sandboxTunnel;
    internal bool NeedsTunnelSetup=>_sandbox ? _sandboxTunnel==null : !TunService.Ready&&!WindowsIntegration.IsAdministrator;
    readonly SynchronizationContext? _ui=SynchronizationContext.Current;
    DateTimeOffset _probeUsed,_lastStats,_lastCatalog;
    CancellationTokenSource? _test;
    int _failures;
    CancellationTokenSource? _recovery;
    public bool Recovering=>_recovery!=null;
    bool _stopping, _polling, _maintaining;
    public Client(Vault vault,IProxyBackend? backend=null,TunnelLauncher? tunnel=null)
    {
        Vault=vault; State=vault.Load(); _sandbox=backend!=null;
        if(tunnel!=null&&!_sandbox)throw new ArgumentException("A test tunnel requires an isolated proxy backend.");
        _sandboxTunnel=tunnel;
        Proxy=new ProxyLease(vault,backend??new InternetOptions(),!_sandbox);
        Package=new CorePackage(vault);
        Package.Choose(State.Upgrade);
    }

    public async Task Initialize()
    {
        if(File.Exists(Vault.CrashRecord))
        {
            try { if(Proxy.Restore())Log.Add("已恢复上次中断前的系统代理设置。"); }
            catch(Exception e){Log.Add(Journal.Friendly(e),"warning");}
        }
        if(Vault.Recovered) Alert?.Invoke("已从最近的备份恢复配置。",false);
        if(State.Upgrade!=null)
        {
            try { await Package.Verify(_close.Token); }
            catch
            {
                Package.Choose(null);
                await Save(State with{Upgrade=null});
                Alert?.Invoke("本地升级包无法验证，已恢复随附内核。",true);
            }
        }
        if(!_sandbox && Prefs.Autostart!=WindowsIntegration.StartupEnabled)
            State=State with{ Settings=Prefs with{Autostart=WindowsIntegration.StartupEnabled} };
        var all=State.Profiles.ToArray();
        foreach(var p in all.OrderByDescending(x=>x.Id==State.ActiveId))
        {
            try
            {
                var parsed=await Task.Run(()=>Configuration.Build(p,Prefs).Catalog,_close.Token);
                IndexProfile(p.Id,parsed);
                if(Active==p)Catalog=parsed;
            }
            catch(Exception ex){ Log.Add("配置读取失败 · "+Journal.Friendly(ex),"error"); }
        }
        Log.Add($"OneClash {ProductInfo.Version} 已就绪 · Mihomo {Package.Version}");
        Changed?.Invoke();
    }

    async Task Exclusive(Func<CancellationToken,Task> action,CancellationToken token=default)
    {
        using var source=CancellationTokenSource.CreateLinkedTokenSource(token,_close.Token);
        await _gate.WaitAsync(source.Token);
        try { await action(source.Token); }
        finally { _gate.Release(); if(!_stopping)Changed?.Invoke(); }
    }
    async Task Save(ClientState next,bool forget=false)
    {
        await Task.Run(()=>Vault.Save(next,forget));
        State=next;
    }
    void ResetStats()
    {
        Traffic=Traffic.Zero;History.Clear();_lastStats=DateTimeOffset.Now;_lastCatalog=default;
    }
    async Task StartInternal(Profile p,Preferences settings,bool probe,CancellationToken ct)
    {
        // A measurement-only core must never make the desktop look connected.
        if(probe){await OpenCore(p,settings,true,ct);return;}
        Connecting=true;
        try
        {
            Changed?.Invoke();
            await OpenCore(p,settings,false,ct);
        }
        finally {Connecting=false;}
    }
    async Task OpenCore(Profile p,Preferences settings,bool probe,CancellationToken ct)
    {
        bool tun=!probe&&settings.Transport==Transport.Tun;
        if(tun&&NeedsTunnelSetup)throw new UserError("请先在设置中安装虚拟网卡服务。");
        IEngineSession session;
        if(tun&&_sandboxTunnel!=null)session=await _sandboxTunnel(Log,p,settings,ct);
        else if(tun&&TunService.Ready)session=await TunSession.Connect(Log,p,settings,ct);
        else session=await CoreSession.Start(Package,Vault,Log,p,settings,probe,ct);
        try
        {
            if(!probe&&settings.Transport==Transport.SystemProxy)
                Proxy.Apply(settings.Port,settings.Bypass);
            Runtime=session;
            Runtime.Exited+=UnexpectedExit;
            if(!session.Alive) throw new UserError("启动时内核已退出。");
            Catalog=session.Catalog;
            Counts[p.Id]=Catalog.Count;
            StartedAt=probe?null:DateTimeOffset.Now;
            ResetStats();
            _probeUsed=DateTimeOffset.Now;
            Log.Add(probe?"测速内核已就绪，未开启流量接入。":"已启动 · "+Describe(settings.Transport));
        }
        catch
        {
            session.Exited-=UnexpectedExit;
            Runtime=null;
            StartedAt=null;
            try { if(Proxy.Active)Proxy.Restore(); }
            finally { await session.DisposeAsync(); }
            throw;
        }
    }

    public static string Describe(Transport transport)=>transport switch {
        Transport.SystemProxy=>"系统代理",Transport.Tun=>"虚拟网卡",_=>"仅本地端口"
    };
    async Task StopInternal()
    {
        CancelTests();
        var old=Runtime;
        Runtime=null;
        StartedAt=null;
        if(old!=null)old.Exited-=UnexpectedExit;
        try
        {
            if(Proxy.Active && !Proxy.Restore())
                Log.Add("系统代理已在其他应用中修改，保留当前设置。","warning");
        }
        finally
        {
            if(old!=null)
            {
                await old.DisposeAsync();
                if(!old.Probe) { ResetStats();Log.Add("已断开连接。"); }
                else Log.Add("测速内核已释放。");
            }
        }
    }
    public Task Connect(CancellationToken ct=default)=>Exclusive(async token=>
    {
        if(Connected)return;
        var p=Active??throw new UserError("请先添加订阅或导入配置。");
        if(Runtime!=null)await StopInternal();
        _failures=0;
        await StartInternal(p,Prefs,false,token);
    },ct);
    public Task Disconnect()
    {
        _recovery?.Cancel();
        return Exclusive(async _=>{await StopInternal();});
    }
    public Task Restart(CancellationToken ct=default)=>Exclusive(async token=>
    {
        var profile=Active??throw new UserError("请先添加订阅或导入配置。");
        await StopInternal();
        _failures=0;
        await StartInternal(profile,Prefs,false,token);
    },ct);
    void UnexpectedExit(IEngineSession session)
    {
        if(_ui!=null)_ui.Post(state=>{_=HandleExit(session);},null);
        else _=Task.Run(()=>HandleExit(session));
    }
    async Task HandleExit(IEngineSession session)
    {
        if(_stopping)return;
        try
        {
            await Exclusive(async ct=>
            {
                if(Runtime!=session||_stopping)return;
                var reconnect=!session.Probe && Prefs.Reconnect && Active!=null;
                if(Proxy.Active)
                {
                    try { reconnect&=Proxy.OwnsCurrent(); } catch { reconnect=false; }
                }
                if(StartedAt!=null && DateTimeOffset.Now-StartedAt>TimeSpan.FromMinutes(3))_failures=0;
                await StopInternal();
                if(session.Probe)return;
                Log.Add("Mihomo 意外退出。","error");
                if(reconnect && _failures<3)
                {
                    using var retry=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    _recovery=retry;
                    Changed?.Invoke();
                    try
                    {
                        while(_failures<3)
                        {
                            int attempt=++_failures;
                            Log.Add($"将在 {attempt} 秒后重试连接（{attempt}/3）。","warning");
                            await Task.Delay(1000*attempt,retry.Token);
                            try
                            {
                                await StartInternal(Active!,Prefs,false,retry.Token);
                                Alert?.Invoke("内核已重新连接。",false);
                                return;
                            }
                            catch(Exception e) when (!retry.IsCancellationRequested)
                            { Log.Add("重连失败 · "+Journal.Friendly(e),"warning"); }
                        }
                        Alert?.Invoke("连续重连失败，已停止连接，请检查端口或配置。",true);
                    }
                    catch(OperationCanceledException) when(retry.IsCancellationRequested) {}
                    finally { _recovery=null; }
                }
                else Alert?.Invoke("内核意外退出，已停止连接。",true);
            });
        }
        catch(Exception e)
        {
            if(!_stopping)
            {
                Log.Add("恢复连接失败 · "+Journal.Friendly(e),"error");
                Alert?.Invoke("恢复连接失败 · "+Journal.Friendly(e),true);
            }
        }
    }

    public Task Use(string id,CancellationToken ct=default)=>Exclusive(async token=>
    {
        if(id==State.ActiveId)return;
        var next=State.Profiles.First(p=>p.Id==id);
        await CommitProfile(next,true,token);
    },ct);
    public Task Import(Profile profile,bool use,CancellationToken ct=default,Profile? original=null,bool editingBody=false)=>Exclusive(async token=>
    {
        // A scheduled refresh or tray action can finish while an editor is open.
        if(original!=null)
        {
            var current=State.Profiles.FirstOrDefault(x=>x.Id==original.Id);
            if(current==null || original.Id!=profile.Id)throw new UserError("此配置已移除，请重新打开编辑器。");
            bool metadataOnly=original.Remote && !editingBody && profile.Url==original.Url && profile.UserAgent==original.UserAgent;
            if(metadataOnly)
                profile=current with {Title=profile.Title,UpdateMinutes=profile.UpdateMinutes};
            else
            {
                if(current.Body!=original.Body || current.Url!=original.Url || current.UserAgent!=original.UserAgent)
                    throw new UserError("编辑期间配置已更新。请先复制你的修改，重新打开最新配置再保存。");
                profile=profile with {Selection=current.Selection,Stars=current.Stars,Overrides=current.Overrides};
            }
        }
        if(State.Profiles.Any(p=>p.Id!=profile.Id&&profile.Remote&&p.Url==profile.Url))
            throw new UserError("此订阅已存在，直接更新即可。");
        await CommitProfile(profile,use,token);
    },ct);
    public Task Edit(string id,Func<Profile,Profile> change,CancellationToken ct=default)=>Exclusive(async token=>
    {
        var src=State.Profiles.FirstOrDefault(x=>x.Id==id)??throw new UserError("配置已移除。");
        await CommitProfile(change(src),false,token);
    },ct);
    async Task CommitProfile(Profile p,bool activate,CancellationToken ct)
    {
        p.Check();
        var prior=State.Profiles.FirstOrDefault(x=>x.Id==p.Id);
        bool current=activate||Active==null||State.ActiveId==p.Id;
        bool runtimeChange=current && (p.Id!=Active?.Id||p.Body!=Active?.Body||p.Overrides!=Active?.Overrides);
        Catalog? parsed=null;
        if(runtimeChange || prior==null || prior.Body!=p.Body || prior.Overrides!=p.Overrides)
            parsed=await CoreSession.Validate(Package,Vault,p,Prefs,ct);
        var before=Active;
        var next=State.Put(p,activate);
        bool reloaded=false;
        try
        {
            if(runtimeChange)
            {
                CancelTests();
                if(Probing)await StopInternal();
                if(Connected)
                {
                    reloaded=true;
                    await Runtime!.Reload(p,Prefs,ct);
                    parsed=Runtime.Catalog;
                }
            }
            await Save(next);
        }
        catch
        {
            if(reloaded && before!=null) await Rollback(before,Prefs);
            throw;
        }
        if(parsed!=null)IndexProfile(p.Id,parsed);
        if(runtimeChange)
        {
            Catalog=parsed!;
            if(prior?.Body!=p.Body||before?.Id!=p.Id)Latencies.Clear();
        }
        if(parsed is {Skipped:>0}) Alert?.Invoke($"有 {parsed.Skipped} 个不支持的分享链接已跳过。",true);
        Log.Add(prior==null?"配置已导入并通过校验。":activate?"已切换配置。":"配置已保存。");
    }
    async Task Rollback(Profile prior,Preferences prefs)
    {
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
            if(Runtime is {Alive:true,Probe:false})
            {
                await Runtime.Reload(prior,prefs,timeout.Token);
                Catalog=Runtime.Catalog;
            }
            else
            {
                await StopInternal();
                await StartInternal(prior,prefs,false,timeout.Token);
            }
            Log.Add("已恢复原有运行配置。","warning");
        }
        catch
        {
            await StopInternal();
            Alert?.Invoke("原有配置仍已保留，内核恢复失败，请手动重新连接。",true);
        }
    }
    public Task Delete(string id)=>Exclusive(async ct=>
    {
        if(id==State.ActiveId && Connected) throw new UserError("请切换配置或断开连接后再删除当前配置。");
        var next=State.Remove(id);
        if(State.ActiveId==id)
        {
            if(Runtime!=null)await StopInternal();
            var replacement=next.Active is {} p ? await Task.Run(()=>Configuration.Build(p,Prefs).Catalog,ct) : Catalog.Empty;
            await Save(next,true);
            Catalog=replacement;Latencies.Clear();
        }
        else await Save(next,true);
        Counts.Remove(id);
        _ruleBooks.Remove(id);
        Log.Add("已删除配置。");
    });

    public async Task Refresh(string id,bool manual,CancellationToken ct=default)
    {
        var initial=State.Profiles.FirstOrDefault(x=>x.Id==id);
        if(initial is not {Remote:true}||!_refreshing.Add(id))return;
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct,_close.Token);
        try
        {
            Profile latest=await SubscriptionSource.Download(initial,Prefs.UpdateViaProxy,manual,linked.Token);
            await Exclusive(async token=>
            {
                var current=State.Profiles.FirstOrDefault(x=>x.Id==id);
                if(current==null||current.Url!=initial.Url||current.Body!=initial.Body||current.UserAgent!=initial.UserAgent)return;
                latest=latest with {Overrides=current.Overrides,Selection=current.Selection,Stars=current.Stars,Title=current.Title,UpdateMinutes=current.UpdateMinutes};
                await CommitProfile(latest,false,token);
                Log.Add(manual?"订阅更新完成。":"订阅已自动更新。");
            },linked.Token);
        }
        catch(Exception e) when(!linked.IsCancellationRequested)
        {
            string msg=Journal.Friendly(e);
            await Exclusive(async _=>
            {
                var existing=State.Profiles.FirstOrDefault(x=>x.Id==id);
                if(existing?.Url==initial.Url&&existing.Body==initial.Body)
                    await Save(State.Put(existing with { Error=msg, LastAttempt=DateTimeOffset.Now }));
            });
            Log.Add("订阅更新失败 · "+msg,"warning");
            if(manual) throw new UserError(msg+" 已保留上次可用配置。");
            if(initial.Error.Length==0)Alert?.Invoke("订阅自动更新失败，已保留原配置。",true);
        }
        finally { _refreshing.Remove(id); if(!_stopping)Changed?.Invoke(); }
    }
    public async Task Maintenance()
    {
        if(_maintaining || _stopping || Changing) return;
        _maintaining=true;
        try
        {
            if(Probing && !Testing && DateTimeOffset.Now-_probeUsed>TimeSpan.FromSeconds(75))
                await Exclusive(async _=>{ if(Probing&&!Testing)await StopInternal(); });
            foreach(var p in State.Profiles.ToList())
                if(p.NextUpdate<=DateTimeOffset.Now && !_stopping) await Refresh(p.Id,false);
        }
        catch(Exception e){if(!_stopping)Log.Add(Journal.Friendly(e),"warning");}
        finally { _maintaining=false; }
    }

    public async ValueTask DisposeAsync()
    {
        if(_stopping)return;
        _stopping=true;
        CancelTests();
        _close.Cancel();
        await _gate.WaitAsync();
        try { await StopInternal(); }
        finally { _gate.Release(); }
    }
}
