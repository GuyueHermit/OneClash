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
    public IEngineSession? Runtime {get;private set;}
    public bool Connected=>Runtime is {Probe:false,Alive:true};
    public bool Connecting {get;private set;}
    bool _changingConnection;
    public bool CanStop=>Connecting||Recovering||Runtime is {Probe:false}||_changingConnection;
    public string IdleState {get;private set;}="未连接";
    internal long RestoredChanges {get;private set;}
    internal string? LastConnectionIssue {get;private set;}
    internal string? LastTunnelIssue {get;private set;}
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
    public bool Testing=>TestHandle!=null;
    public int Tested {get;private set;}
    public int TestCount {get;private set;}
    public event Action? TestProgress;
    public event Action? Tick;
    readonly SemaphoreSlim _gate=new(1,1);
    readonly CancellationTokenSource _close=new();
    readonly bool _sandbox;
    internal delegate Task<TunSession> TunnelLauncher(Journal log,Profile profile,Preferences preferences,CancellationToken token);
    readonly TunnelLauncher? _sandboxTunnel;
    internal Func<IEngineSession,CancellationToken,Task>? BeforeConnectionCommit {get;set;}
    internal Func<IEngineSession,Task>? AfterPortSave {get;set;}
    internal bool NeedsTunnelSetup=>_sandbox ? _sandboxTunnel==null :
        TunService.NeedsSetup(TunService.Installed,TunService.Ready,WindowsIntegration.IsAdministrator,TunService.InspectHost().HasV2);
    readonly SynchronizationContext? _ui=SynchronizationContext.Current;
    DateTimeOffset _probeUsed,_lastStats,_lastCatalog,_lastProxyCheck;
    int _revision;
    CancellationTokenSource? _test;
    int _failures,_stopIntent,_executingIntent;
    volatile CancellationTokenSource? _recovery,_starting;
    bool StopRequested=>_stopping||_executingIntent!=Volatile.Read(ref _stopIntent);
    static void Interrupt(CancellationTokenSource? task)
    {
        try{task?.Cancel();}catch(ObjectDisposedException){/* already finished */}
    }
    public bool Recovering=>_recovery!=null;
    internal int RecoveryAttempt=>Recovering?_failures:0;
    internal int StopVersion=>Volatile.Read(ref _stopIntent);
    int _disconnects;
    internal bool Disconnecting=>Volatile.Read(ref _disconnects)!=0;
    bool _stopping, _polling, _maintaining;
    public Client(Vault vault,IProxyBackend? backend=null,TunnelLauncher? tunnel=null)
    {
        Vault=vault; State=vault.Load(); _sandbox=backend!=null;
        Usage=new UsageLedger(vault.Root);
        _reports=new MeasurementHistory(vault);
        if(tunnel!=null&&!_sandbox)throw new ArgumentException("A test tunnel requires an isolated proxy backend.");
        _sandboxTunnel=tunnel;
        Proxy=new ProxyLease(vault,backend??new InternetOptions(),!_sandbox);
        Package=new CorePackage(vault);
    }

    public async Task Initialize()
    {
        await Task.Run(()=>EngineLease.Recover(new EngineStore(Vault).Root),_close.Token);
        await RecoverTrial();
        if(File.Exists(Vault.CrashRecord))
        {
            try { if(Proxy.Restore())Log.Add("已恢复上次中断前的系统代理设置。"); }
            catch(Exception e){Log.Add(Journal.Friendly(e),"warning");}
        }
        await Task.Run(()=>{_reports.Load();_reports.Update(()=>State);},_close.Token);
        LastMeasurement=_reports.For(Active)?.Download;
        if(Usage.Unreadable)Alert?.Invoke("流量统计暂时无法读取，已保留原文件。",true);
        if(Vault.Recovered) Alert?.Invoke("已从最近的备份恢复配置。",false);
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
        // Capture before queueing. A disconnect can overtake a queued start,
        // a settings rollback or a service update waiting for confirmation.
        int intent=Volatile.Read(ref _stopIntent);
        using var source=CancellationTokenSource.CreateLinkedTokenSource(token,_close.Token);
        await _gate.WaitAsync(source.Token);
        _executingIntent=intent;
        _changingConnection=Runtime is {Probe:false};
        Interlocked.Increment(ref _revision);
        try { await action(source.Token); }
        finally { _changingConnection=false;_gate.Release(); if(!_stopping)Changed?.Invoke(); }
    }
    async Task Save(ClientState next,bool forget=false)
    {
        await Task.Run(()=>Vault.Save(next,forget));
        State=next;
        if(forget)await Task.Run(()=>_reports.Update(()=>State));
    }
    void ResetStats()
    {
        FlowDetails=null;FlowTime=null;TrafficReadFailed=false;
        Traffic=Traffic.Zero;History.Clear();_lastStats=DateTimeOffset.Now;_lastCatalog=_lastProxyCheck=default;
        _checks.Restart(Environment.TickCount64);
        LinkReloads=0;SkippedLinkReload=false;
        _links.Reset(Environment.TickCount64);
    }
    internal int PortChanges {get;private set;}
    void ReportPort(int requested,int working)
    {
        if(requested==working)return;
        PortChanges++;
        var note=$"端口 {requested} 被占用，已切换到 {working}";
        Log.Add(note);
        Alert?.Invoke(note,false);
    }
    async Task<Preferences> StartInternal(Profile p,Preferences settings,CancellationToken ct,
        ProxyValues? expectedProxy=null,bool editing=false)
    {
        using var start=CancellationTokenSource.CreateLinkedTokenSource(ct,_close.Token);
        _starting=start;
        try
        {
            if(StopRequested)throw new OperationCanceledException();
            Connecting=true;
            Changed?.Invoke();
            start.Token.ThrowIfCancellationRequested();
            var live=await OpenSelected(p,settings,start.Token,expectedProxy,editing);
            if(settings.Transport==Transport.Tun)LastTunnelIssue=null;
            LastConnectionIssue=null;
            if(!editing)ReportPort(settings.Port,live.Port);
            return live;
        }
        catch(UserError e) when(settings.Transport==Transport.Tun)
        {
            if(e.Message==DnsStatus.RepairNotice)_dnsNeedsRepair=true;
            var issue=TunHealth.Summary(e.Message)??TunHealth.Unknown;
            LastConnectionIssue=LastTunnelIssue=issue;
            throw;
        }
        catch(Exception e) when(e is not OperationCanceledException)
        {
            if(settings.Transport==Transport.Tun)LastTunnelIssue=TunHealth.Unknown;
            LastConnectionIssue=Journal.Friendly(e);throw;
        }
        finally {_starting=null;Connecting=false;}
    }
    async Task<Preferences> OpenCore(Profile p,Preferences settings,CancellationToken ct,
        ProxyValues? expectedProxy,bool editing)
    {
        bool tun=settings.Transport==Transport.Tun;
        if(tun&&NeedsTunnelSetup)throw new UserError("请先在设置中安装虚拟网卡服务。");
        IEngineSession session;
        int requested=settings.Port;
        ClientState? pending=null,restore=null;
        var original=p;
        if(ExternalInputs.Missing(p))p=await ExternalInputs.First(p,ct,Fetch(p,settings));
        settings=WindowsIntegration.AvailablePort(settings);
        for(int attempt=0;;attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if(tun)session=await OpenTunnel(p,settings,ct);
                else session=await CoreSession.Start(new EngineStore(Vault),Engines.For(p).Artifact,p,settings,ct,Log);
                if(session is TunSession pipe)
                {
                    try
                    {
                        await pipe.ConfigureDns(State.AutoTunDns,ct);
                        if(pipe.PolicyState==DnsState.Repair)throw new UserError(DnsStatus.RepairNotice);
                        _dnsNeedsRepair=false;
                    }
                    catch{await session.DisposeAsync();throw;}
                }
                break;
            }
            // The v1 service returns the same fixed diagnostic as the local
            // core. Never retry a proxy lease, profile, permission or TUN error.
            catch(UserError e) when(!settings.FixedPort&&attempt<2&&!ct.IsCancellationRequested&&
                (e.Message==WindowsIntegration.PortBusy(settings.Port)||
                 e.Message.StartsWith("内核未能监听混合端口",StringComparison.Ordinal)&&
                 !WindowsIntegration.PortAvailable(settings.Port,settings.AllowLan)))
            {
                settings=settings with{Port=WindowsIntegration.FreePort(settings.AllowLan,settings.Port)};
            }
        }
        try
        {
            void RequireRunning()
            {
                ct.ThrowIfCancellationRequested();
                if(!session.Alive)throw new UserError("启动时内核已退出。");
            }
            RequireRunning();
            if(_sandbox&&BeforeConnectionCommit!=null)await BeforeConnectionCommit(session,ct);
            RequireRunning();
            if(settings.Transport==Transport.SystemProxy)
                Proxy.Apply(settings.Port,settings.Bypass,expectedProxy);
            // A port reservation can survive a locked rollback. It must never
            // promote a trial or replace the last confirmed visit. Preserve the
            // verified source snapshot and the original .bak across both writes.
            var bound=session.Catalog.BindSources(p);
            var baseline=!ReferenceEquals(original,bound)&&Active==original?State.Put(bound):State;
            var next=baseline;
            if(!editing&&settings.Port!=Prefs.Port)
            {
                var candidate=baseline.WithSettings(Prefs with{Port=settings.Port},requested);
                await Task.Run(()=>Vault.SaveConnection(candidate,false,RequireRunning));
                pending=next=candidate;
                restore=baseline;
                if(_sandbox&&AfterPortSave!=null)await AfterPortSave(session);
            }
            RequireRunning();
            if(RunningPackage(session) is {} verified)next=ConfirmEngine(next,p,verified,tun);
            else if(Engines.Choice(p,settings).Pending)throw new UserError(TunProtocol.UpgradeService);
            if(!editing)next=next with{LastEngine=EngineVisit.Seen(settings.Transport,tun&&session is CoreSession,RunningPackage(session))};
            if(next!=(pending??State))
            {
                await Task.Run(()=>Vault.SaveConnection(next,pending!=null,RequireRunning));
                pending=next;
                restore=baseline;
            }
            RequireRunning();
            Runtime=session;
            Runtime.Exited+=UnexpectedExit;
            RequireRunning();
            if(pending!=null)State=pending;
            Catalog=session.Catalog;
            Counts[p.Id]=Catalog.Count;
            StartedAt=DateTimeOffset.Now;
            ResetStats();
            CheckMissingChoice();
            _probeUsed=DateTimeOffset.Now;
            Log.Add("已启动 · "+Describe(settings.Transport));
            return settings;
        }
        catch
        {
            session.Exited-=UnexpectedExit;
            Runtime=null;
            StartedAt=null;
            try
            {
                try { if(Proxy.Active)Proxy.Restore(); }
                finally { await session.DisposeAsync(); }
            }
            finally
            {
                if(restore!=null)
                {
                    try
                    {
                        await Task.Run(()=>Vault.SaveConnection(restore,true));
                        State=restore;
                    }
                    catch(Exception error)
                    {
                        State=pending!;
                        var message=restore.Settings.Port!=Prefs.Port?
                            $"启动未完成，未能恢复端口 {restore.Settings.Port}。当前保存的混合端口为 {Prefs.Port}。":
                            "启动未完成，无法恢复上次的运行记录。请确认配置文件未被占用后重新核对内核版本。";
                        Log.Add(message,"error");
                        throw new UserError(message,error);
                    }
                }
            }
            throw;
        }
    }

    public static string Describe(Transport transport)=>transport switch {
        Transport.SystemProxy=>"系统代理",Transport.Tun=>"虚拟网卡",_=>"仅本地端口"
    };
    async Task StopInternal(bool cancelMeasurement=true)
    {
        if(cancelMeasurement)CancelTests(TestHandle,"连接已断开");
        var old=Runtime;
        // Keep a working listener if Windows temporarily refuses to release
        // our endpoint. Closing it first would leave a dead system proxy.
        try
        {
            if(Proxy.Active&&!Proxy.Restore())
                Log.Add("系统代理已在其他应用中修改，保留当前设置。","warning");
        }
        catch when(_stopping||old is not {Alive:true})
        {
            Log.Add("系统代理暂时无法恢复，已保留恢复记录。","warning");
        }
        if(old is {Probe:false})await SettleUsage(old);
        Runtime=null;
        StartedAt=null;
        CheckMissingChoice();
        if(old!=null)
        {
            old.Exited-=UnexpectedExit;
            await old.DisposeAsync();
            if(old is TunSession{PolicyState:DnsState.Repair})
            {
                _dnsNeedsRepair=true;
                Alert?.Invoke(DnsStatus.RepairNotice,true);
            }
            if(!old.Probe) { IdleState="已断开";ResetStats();Log.Add("已断开连接。"); }
            else
            {
                var folder=_previewRoot;_previewRoot=null;
                if(folder!=null)await Task.Run(()=>Bootstrap.CleanupTemp(folder));
                Log.Add("集合预览已释放。");
            }
        }
    }
    public Task Connect(CancellationToken ct=default)=>ConnectWithPolicy(false,ct);
    public Task ConnectAutomatically(CancellationToken ct=default)=>ConnectWithPolicy(true,ct);
    Task ConnectWithPolicy(bool silent,CancellationToken ct)
    {
        var owner=Active?.Id;
        var transport=Prefs.Transport;
        return Exclusive(async token=>
        {
            if(StopRequested||owner!=Active?.Id||transport!=Prefs.Transport)throw new OperationCanceledException();
            if(Connected)return;
            var p=Active??throw new UserError("请先添加订阅或导入配置。");
            var expected=Prefs.Transport==Transport.SystemProxy?Proxy.Current():null;
            if(silent&&expected!=null&&(expected.Flags&6)!=0)
                throw new UserError("检测到已有系统代理，已暂缓自动连接。请打开 OneClash 确认后连接。");
            if(ProviderLoading)Interrupt(_previewLoad);
            if(ChangingTestPath)throw new UserError("开启虚拟网卡将改变测速路径，请先确认停止本轮测速。");
            if(Runtime!=null)await StopInternal(cancelMeasurement:!Runtime.Probe);
            _failures=0;
            await StartInternal(p,Prefs,token,expected);
        },ct);
    }
    public async Task Disconnect()
    {
        Interlocked.Increment(ref _disconnects);
        Interlocked.Increment(ref _stopIntent);
        try
        {
            CancelTests(TestHandle,"已断开连接");
            Interrupt(_previewLoad);
            Interrupt(_recovery);
            Interrupt(_starting);
            await Exclusive(async _=>{await StopInternal();});
        }
        finally
        {
            Interlocked.Decrement(ref _disconnects);
            if(!_stopping)Changed?.Invoke();
        }
    }
    // Only the explicit service-update confirmation can request a brief
    // interruption. A stale dialog must never take down a newer connection.
    internal Task UpdateTunnel(IEngineSession? expected,CancellationToken ct,Func<Task>? simulate=null,AccessIntent? shown=null)
    {
        int intent=Volatile.Read(ref _stopIntent);
        return Exclusive(async token=>
        {
            if(_sandbox!=(simulate!=null))throw new InvalidOperationException();
            if(shown is {} stamp&&!stamp.Current(this)||Testing||Recovering||Runtime!=expected||intent!=Volatile.Read(ref _stopIntent))
                throw new UserError("连接状态已变化或正在测速，请稍后重试。");
            var resume=Connected&&Prefs.Transport==Transport.Tun?Active:null;
            if(resume!=null)await StopInternal();
            try
            {
                token.ThrowIfCancellationRequested();
                if(simulate!=null)await simulate();
                else await TunService.Manage(false);
                _dnsNeedsRepair=false;
            }
            finally
            {
                // Also recover after a declined UAC prompt, but always respect
                // a newer disconnect, cancellation or application shutdown.
                if(resume!=null&&!token.IsCancellationRequested&&!_stopping&&intent==Volatile.Read(ref _stopIntent))
                    await StartInternal(resume,Prefs,token);
            }
            token.ThrowIfCancellationRequested();
        },ct);
    }
    public Task Restart(CancellationToken ct=default)=>Exclusive(async token=>
    {
        if(StopRequested)throw new OperationCanceledException();
        var profile=Active??throw new UserError("请先添加订阅或导入配置。");
        var expected=Prefs.Transport==Transport.SystemProxy ? Proxy.Previous??Proxy.Current() : null;
        if(Proxy.Active&&!Proxy.OwnsCurrent())
        {
            await StopInternal();
            throw new UserError("系统代理已由其他应用修改，已停止重启并保留外部设置。");
        }
        int intent=Volatile.Read(ref _stopIntent);
        await StopInternal();
        if(intent!=Volatile.Read(ref _stopIntent))return;
        _failures=0;
        try { await StartInternal(profile,Prefs,token,expected); }
        catch(ProxyChangedException ex){throw new UserError(ex.Message,ex);}
    },ct);
    void UnexpectedExit(IEngineSession session)
    {
        if(_ui!=null)_ui.Post(state=>{_=HandleExit(session);},null);
        else _=Task.Run(()=>HandleExit(session));
    }
    async Task HandleExit(IEngineSession session,int? stalledRevision=null)
    {
        if(_stopping)return;
        var intent=Volatile.Read(ref _stopIntent);
        try
        {
            await Exclusive(async ct=>
            {
                if(Runtime!=session||_stopping)return;
                if(stalledRevision is {} saved&&_revision!=unchecked(saved+1))return;
                var reconnect=!session.Probe && Prefs.Reconnect && Active!=null;
                var expectedProxy=Proxy.Previous;
                if(Proxy.Active)
                {
                    try { reconnect&=Proxy.OwnsCurrent(); } catch { reconnect=false; }
                }
                if(StartedAt!=null && DateTimeOffset.Now-StartedAt>TimeSpan.FromMinutes(3))_failures=0;
                await StopInternal(!session.Probe);
                if(session.Probe)return;
                string reason=stalledRevision.HasValue?"本机内核或网络接入连续三次检查异常":"Mihomo 意外退出";
                LastConnectionIssue=reason;
                Log.Add(reason+"。","error");
                if(intent!=Volatile.Read(ref _stopIntent)||_stopping)return;
                if(reconnect && _failures<3)
                {
                    using var retry=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    _recovery=retry;
                    if(intent!=Volatile.Read(ref _stopIntent))retry.Cancel();
                    Changed?.Invoke();
                    try
                    {
                        while(_failures<3)
                        {
                            int attempt=++_failures;
                            Changed?.Invoke();
                            Log.Add($"将在 {attempt} 秒后重试连接（{attempt}/3）。","warning");
                            await Task.Delay(1000*attempt,retry.Token);
                            try
                            {
                                Proxy.CheckUnchanged(expectedProxy);
                                int priorPort=Prefs.Port;
                                await StartInternal(Active!,Prefs,retry.Token,expectedProxy);
                                if(priorPort==Prefs.Port)Alert?.Invoke("内核已重新连接。",false);
                                return;
                            }
                            catch(ProxyChangedException e)
                            {
                                LastConnectionIssue=e.Message;
                                Log.Add(e.Message,"warning");
                                Alert?.Invoke(e.Message,true);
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
                else Alert?.Invoke(reason+"，已停止连接。",true);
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
    // An offline editor can outlive a tray connection or recovery. Re-evaluate
    // its default under the same gate that commits the validated profile.
    // Adding another subscription never replaces the current one by default;
    // the first import remains the deliberate one-step onboarding exception.
    internal sealed record ImportTarget(string? Profile,IEngineSession? Session,int Version,bool DefaultUse);
    internal ImportTarget NewTarget()=>new(Active?.Id,Connected?Runtime:null,StopVersion,State.Profiles.Count==0&&!CanStop&&!Disconnecting);
    internal bool UseNew(ImportTarget target,bool requested,bool explicitChoice)
    {
        if(!requested)return false;
        bool same=target.Profile==Active?.Id&&target.Session==(Connected?Runtime:null)&&target.Version==StopVersion;
        if(!explicitChoice)return same&&target.DefaultUse&&!CanStop&&!Disconnecting;
        if(!same||Connecting||Recovering||Disconnecting)
            throw new UserError("连接或当前订阅已变化。请仅添加，或重新确认切换。");
        return true;
    }
    public Task Import(Profile profile,bool use,CancellationToken ct=default,Profile? original=null,bool editingBody=false,
        ImportTarget? target=null,bool explicitChoice=false)=>Exclusive(async token=>
    {
        if(original==null&&target!=null)use=UseNew(target,use,explicitChoice);
        // A scheduled refresh or tray action can finish while an editor is open.
        if(original!=null)
        {
            var current=State.Profiles.FirstOrDefault(x=>x.Id==original.Id);
            if(current==null || original.Id!=profile.Id)throw new UserError("此配置已移除，请重新打开编辑器。");
            bool metadataOnly=original.Remote && !editingBody && profile.Url==original.Url && profile.UserAgent==original.UserAgent;
            // Only an explicit subscription switch can change the active ID.
            // The editor may have been opened before a tray switch or refresh.
            use=false;
            if(current.Url!=original.Url || current.UserAgent!=original.UserAgent || (!metadataOnly && current.Body!=original.Body) ||
               (current.Title!=original.Title&&profile.Title!=original.Title&&profile.Title!=current.Title) ||
               (current.UpdateMinutes!=original.UpdateMinutes&&profile.UpdateMinutes!=original.UpdateMinutes&&profile.UpdateMinutes!=current.UpdateMinutes))
                throw new UserError("编辑期间配置已更新。已保留本次修改，未覆盖新版。");
            profile=profile with {Family=current.Family,Title=profile.Title==original.Title?current.Title:profile.Title,
                UpdateMinutes=profile.UpdateMinutes==original.UpdateMinutes?current.UpdateMinutes:profile.UpdateMinutes};
            if(metadataOnly)
                profile=current with {Title=profile.Title,UpdateMinutes=profile.UpdateMinutes};
            else
                profile=profile with {Selection=current.Selection,Stars=current.Stars,Overrides=current.Overrides,
                    Quota=editingBody?current.Quota:profile.Quota};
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
    public Task SetFamily(Profile expected,TunFamily family,CancellationToken ct=default)=>Edit(expected.Id,current=>
    {
        if(current.Id!=Active?.Id||current.Family!=expected.Family||current.Body!=expected.Body||current.Url!=expected.Url)
            throw new UserError("当前订阅已变化，请重新选择。");
        if(!_sandbox&&TunService.Installed)TunProtocol.Verb(false,family,TunService.InspectHost().SupportsFamily);
        return current with{Family=family};
    },ct);
    public Task RestoreProfile(Profile expected,CancellationToken ct=default)=>Edit(expected.Id,current=>
    {
        if(current.Url!=expected.Url||current.UserAgent!=expected.UserAgent||current.Body!=expected.Body||
            current.Previous.Length==0||current.Previous!=expected.Previous)
            throw new UserError("订阅版本已变化，请重新选择要恢复的配置。");
        return current with {Body=current.Previous,Previous=current.Body,Error="",ConsecutiveFailures=0,
            LastAttempt=null,Updated=DateTimeOffset.Now,ETag="",LastModified=null};
    },ct);
    async Task CommitProfile(Profile p,bool activate,CancellationToken ct)
    {
        p.Check();
        var prior=State.Profiles.FirstOrDefault(x=>x.Id==p.Id);
        bool replaced=prior!=null&&prior.Url!=p.Url;
        if(prior?.ProxySnapshot!=null&&(prior.Body!=p.Body||replaced))
            p=await Task.Run(()=>ProviderSnapshot.Rebind(prior,p),ct);
        if(p.RuleSnapshot is {} cache&&cache.Revision!=EngineRules.Fingerprint(p))p=p with{RuleSnapshot=null};
        if(replaced)p=p with {Previous="",Family=TunFamily.Auto};
        bool current=activate||Active==null||State.ActiveId==p.Id;
        bool runtimeChange=current && (p.Id!=Active?.Id||p.Body!=Active?.Body||p.Overrides!=Active?.Overrides||
            Prefs.Transport==Transport.Tun&&p.Family!=Active?.Family);
        if(Connected&&runtimeChange&&Engines.Choice(p,Prefs).RequiresConfirmation)throw new UserError(ReviewMessage);
        if(runtimeChange&&Prefs.Transport==Transport.Tun&&Runtime is TunSession pipe)
            TunProtocol.Verb(true,p.Family,pipe.SupportsFamily);
        if(Connected&&runtimeChange&&ExternalInputs.Missing(p))
        {
            if(prior?.ProxySnapshot!=null||prior?.RuleSnapshot!=null)
                throw new UserError("集合来源已变化，当前连接仍用原快照。请断开后编辑并确认新的资源。");
            p=await ExternalInputs.First(p,ct,Fetch(p));
        }
        Catalog? parsed=null;
        if(runtimeChange || prior==null || prior.Body!=p.Body || prior.Overrides!=p.Overrides)
            parsed=await ValidateProfile(p,Prefs,ct,continuing:runtimeChange&&Connected);
        if(prior!=null&&prior.Body!=p.Body&&(p.Selection.Count!=0||p.Stars.Count!=0))
        {
            Catalog? previous;
            try{previous=await Task.Run(()=>Configuration.Build(prior,Prefs).Catalog,ct);}
            catch(UserError){previous=null;} // Keep damaged imports editable without guessing old identities.
            var kept=parsed!.PreserveSources(previous,prior,p);
            if(kept!=p)
            {
                p=kept;
                parsed=await Task.Run(()=>Configuration.Build(p,Prefs).Catalog,ct);
            }
        }
        var before=Active;
        var priorProxy=Proxy.Previous;
        var next=State.Put(p,activate);
        bool reloaded=false,saved=false;
        try
        {
            if(runtimeChange)
            {
                if(Connected&&before!=null&&EngineFor(before)!=EngineFor(p))
                    throw new UserError("订阅使用不同的内核，请先断开连接再切换。");
                CancelTests();
                if(Probing)await StopInternal();
                if(Connected)
                {
                    await SettleUsage(Runtime!);
                    if(Runtime is CoreSession local)
                    {
                        await local.Change(local.Package,p,Prefs,ct,bound=>Save(next.Put(bound),forget:replaced),
                            ()=>RestoredChanges++);
                        saved=true;
                        parsed=local.Catalog;
                    }
                    else
                    {
                        reloaded=true;
                        await Runtime!.Reload(p,Prefs,ct);
                        parsed=Runtime.Catalog;
                        next=next.Put(parsed.BindSources(p));
                    }
                }
            }
            if(!saved)await Save(next,forget:replaced);
        }
        catch
        {
            if(reloaded && before!=null) await Rollback(before,Prefs,priorProxy);
            throw;
        }
        if(parsed!=null)IndexProfile(p.Id,parsed);
        if(runtimeChange)
        {
            Catalog=parsed!;
            CheckMissingChoice();
            ResetMeasurements(keepReport:before?.Id==p.Id&&!replaced);
        }
        else if(current&&replaced)ResetMeasurements();
        if(parsed is {Skipped:>0}) Alert?.Invoke($"有 {parsed.Skipped} 个不支持的分享链接已跳过。",true);
        Log.Add(prior==null?"配置已导入并通过校验。":activate?"已切换配置。":"配置已保存。");
    }
    async Task Rollback(Profile prior,Preferences prefs,ProxyValues? expectedProxy)
    {
        if(StopRequested){await StopInternal();return;}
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
                await StartInternal(prior,prefs,timeout.Token,expectedProxy);
            }
            RestoredChanges++;
            Log.Add("已恢复原有运行配置。","warning");
        }
        catch
        {
            await StopInternal();
            if(!StopRequested)Alert?.Invoke("原有配置仍已保留，恢复失败。断线期间可能直连，请手动重新连接。",true);
        }
    }
    public Task Delete(string id)=>Exclusive(async ct=>
    {
        if(id==State.ActiveId && Connected) throw new UserError("请切换配置或断开连接后再删除当前配置。");
        var next=State.Remove(id);
        if(next.Engines is {} engines)
            next=next with{Engines=engines with{Profiles=engines.Profiles.Where(k=>k.Key!=id).ToDictionary()}};
        if(State.ActiveId==id)
        {
            if(Runtime!=null)await StopInternal();
            var replacement=next.Active is {} p ? await Task.Run(()=>Configuration.Build(p,Prefs).Catalog,ct) : Catalog.Empty;
            await Save(next,true);
            Catalog=replacement;ResetMeasurements();
        }
        else await Save(next,true);
        _storageRetry.TryRemove(id,out _);
        Counts.Remove(id);
        _ruleBooks.Remove(id);
        Log.Add("已删除配置。");
    });

    public async Task Maintenance()
    {
        if(_maintaining || _stopping || Changing) return;
        _maintaining=true;
        try
        {
            if(Probing && !Testing && DateTimeOffset.Now-_probeUsed>TimeSpan.FromSeconds(75))
                await Exclusive(async _=>{ if(Probing&&!Testing&&!ProviderLoading)await StopInternal(false); });
            var due=State.Profiles.Where(p=>p.NextUpdate<=DateTimeOffset.Now&&RetryAllowed(p.Id)&&
                !Engines.Choice(p,Prefs).RequiresConfirmation).Select(p=>p.Id).ToArray();
            if(due.Length>0)await RefreshMany(due,false,null,_close.Token);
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
        await Task.WhenAll(PendingTest??Task.CompletedTask,_previewDone?.Task??Task.CompletedTask);
        await _gate.WaitAsync();
        try { await StopInternal(); }
        finally { _gate.Release(); }
    }
}
