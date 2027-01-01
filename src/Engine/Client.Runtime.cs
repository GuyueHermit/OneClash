namespace OneClash.Engine;

internal sealed partial class Client
{
    bool _dnsNeedsRepair;
    internal (int Connection,int Resume) DnsRevision=>(Volatile.Read(ref _revision),Volatile.Read(ref _resumeGeneration));
    internal DnsState DnsPolicy=>_dnsNeedsRepair?DnsState.Repair:Runtime is TunSession pipe?pipe.PolicyState:
        State.AutoTunDns&&Prefs.Transport==Transport.Tun&&Connected?DnsState.Direct:DnsState.Off;
    internal Task SetAutoDns(bool value)=>Exclusive(async ct=>
    {
        await Save(State with{AutoTunDns=value});
        if(Runtime is TunSession pipe)
        {
            await pipe.ConfigureDns(value,ct);
            if(pipe.PolicyState==DnsState.Repair)Alert?.Invoke(DnsStatus.RepairNotice,true);
        }
    });
    public Task Display(bool? cards=null,bool? illustration=null,bool? systemHeadings=null)=>Exclusive(_=>Save(State with
    {
        NodeCards=cards??State.NodeCards,ShowIllustration=illustration??State.ShowIllustration,
        SystemHeadings=systemHeadings??State.SystemHeadings
    }));
    public Task SetShortcuts(IReadOnlyDictionary<string,ShortcutKey> changes,CancellationToken ct=default)
        =>Exclusive(_=>Save(State with{Shortcuts=new Dictionary<string,ShortcutKey>(changes)}),ct);

    public bool StartupMoved=>!_sandbox&&Prefs.Autostart&&!WindowsIntegration.StartupMatches(WindowsIntegration.RegisteredStartup,Prefs.Silent);
    public Task RepairStartup()=>Exclusive(_=>
    {
        if(StartupMoved)WindowsIntegration.SetStartup(true,Prefs.Silent);
        return Task.CompletedTask;
    });

    public Task Customize(Preferences draft,CancellationToken ct=default,Preferences? original=null)
        =>CustomizeCore(original??Prefs,draft,ct);

    Task CustomizeCore(Preferences original,Preferences draft,CancellationToken ct)=>Exclusive(async token=>
    {
        var old=Prefs;
        if(!original.AllowLan&&!draft.AllowLan)
            draft=draft with{LanPassword=original.LanPassword,LanUser=original.LanUser};
        var settings=old.Merge(original,draft);
        settings.Validate();
        if(old==settings)return;
        int requestedPort=settings.Port;
        // Resolve a requested replacement before touching the live session.
        if(settings.Port!=old.Port)settings=WindowsIntegration.AvailablePort(settings);
        bool startup=settings.Autostart!=old.Autostart || (settings.Silent!=old.Silent && settings.Autostart);
        bool restart=old.Transport!=settings.Transport || old.AllowLan!=settings.AllowLan || old.Port!=settings.Port ||
            (old.Transport==Transport.SystemProxy && old.Bypass!=settings.Bypass) ||
            settings.AllowLan&&(old.LanUser!=settings.LanUser||old.LanPassword!=settings.LanPassword);
        bool tun=old.Transport==Transport.Tun&&
            (settings.StrictRoute!=old.StrictRoute||settings.TunStack!=old.TunStack||settings.Mtu!=old.Mtu);
        bool path=tun||settings.DnsServers!=old.DnsServers||settings.TcpConcurrent!=old.TcpConcurrent||
            settings.Sniff!=old.Sniff||settings.UnifiedDelay!=old.UnifiedDelay||
            old.Transport!=settings.Transport&&(old.Transport==Transport.Tun||settings.Transport==Transport.Tun);
        bool reload=restart||path||settings.IdentifyProcesses!=old.IdentifyProcesses||settings.AutoGeo!=old.AutoGeo;
        bool target=settings.TestUrl!=old.TestUrl||settings.Timeout!=old.Timeout;
        if(reload&&StopRequested)throw new OperationCanceledException();
        bool wasConnected=Connected, attempted=false;
        var priorProxy=wasConnected && old.Transport==Transport.SystemProxy ? Proxy.Previous : null;
        var expectedProxy=wasConnected && restart && settings.Transport==Transport.SystemProxy
            ? priorProxy??Proxy.Current() : null;
        if(settings.Transport==Transport.Tun && wasConnected && NeedsTunnelSetup)
            throw new UserError("请先在设置中安装虚拟网卡服务。");
        if(reload&&settings.Transport==Transport.Tun&&wasConnected&&Active!=null&&!_sandbox&&TunService.Installed)
            TunProtocol.Verb(!restart,Active.Family,TunService.InspectHost().SupportsFamily);
        if(reload && Active!=null) await CoreSession.Validate(Package,Vault,Active,settings,token);
        try
        {
            if(reload&&Probing)await StopInternal(path);
            if(path)CancelTests(TestHandle,"网络设置已变化");
            if(wasConnected && Active!=null)
            {
                if(restart)
                {
                    if(priorProxy!=null && settings.Transport==Transport.SystemProxy && !Proxy.OwnsCurrent())
                        throw new UserError("其他应用已更改系统代理。请先断开，再确认新的接入设置。");
                    attempted=true;
                    await StopInternal(path);
                    settings=await StartInternal(Active,settings,token,expectedProxy,editing:true);
                }
                else if(reload)
                {
                    attempted=true;
                    await Runtime!.Reload(Active,settings,token);
                    Catalog=Runtime.Catalog;
                }
                else if(settings.Mode!=old.Mode)
                {
                    if(settings.Mode==Routing.Global)
                    {
                        await CoreSession.EnsureGlobal(Runtime!,Active,settings.Mode,Log,token);
                        Catalog=Runtime!.Catalog;
                    }
                    attempted=true;
                    await Runtime!.ChangeMode(settings.Mode,token);
                }
            }
            if(!reload&&wasConnected&&settings.Level!=old.Level&&Runtime is CoreSession local)
                await local.SetLogLevel(settings.Level,token);
            if(startup&&!_sandbox) WindowsIntegration.SetStartup(settings.Autostart,settings.Silent);
            await Save(State.WithSettings(settings,requestedPort));
            ReportPort(requestedPort,settings.Port);
            if(path)ResetMeasurements(keepReport:true);
            else if(target)
            {
                // The accepted batch keeps its own address and timeout.
                // Only future tests should inherit the newly saved values.
                if(!Testing)ResetMeasurements(keepReport:true);
                else _newParameters=true;
            }
            if(old.Mode!=settings.Mode) Log.Add("策略模式已更改 · "+settings.Mode.ToString().ToLowerInvariant());
        }
        catch
        {
            if(!reload&&wasConnected&&settings.Level!=old.Level&&Runtime is CoreSession prior)
                try {await prior.SetLogLevel(old.Level,_close.Token);}catch{Log.Add("日志级别将在重连后恢复。","warning");}
            if(startup&&!_sandbox)
                try { WindowsIntegration.SetStartup(old.Autostart,old.Silent); } catch { Log.Add("无法恢复开机启动设置。","error"); }
            if(wasConnected && attempted && Active!=null)
            {
                if(restart)await StopInternal();
                await Rollback(Active,old,priorProxy);
            }
            throw;
        }
    },ct);

    internal void CheckChannel(CoreChannel next)
    {
        next.CheckNewer(State.LatestCoreTicket is {} current?CoreChannel.Read(current):null);
    }
    public Task SwitchCore(InstalledCore? installed,CancellationToken ct=default)=>Exclusive(async token=>
    {
        if(Connected||Testing)throw new UserError("请先断开连接并结束测速，再切换内核。");
        if(Runtime!=null)await StopInternal();
        if(installed==State.Upgrade)return;
        var latest=State.LatestCoreTicket;
        bool rollback=installed!=null&&installed==State.PreviousCore;
        try
        {
            Package.Choose(installed);
            if(Package.Channel is {} selected&&!rollback)
            {
                CheckChannel(selected);
                latest=selected.Ticket;
            }
            await Package.Verify(token);
            if(Active!=null&&installed!=null)
            {
                if(!Package.SupportsRoute4)Configuration.CheckLegacy(Active,Prefs,false);
                await CoreSession.Validate(Package,Vault,Active,Prefs,token);
            }
            token.ThrowIfCancellationRequested();
            await Save(State with { Upgrade=installed,LatestCoreTicket=latest,
                PreviousCore=State.CoreTrial&&!rollback?State.PreviousCore:State.Upgrade,
                CoreTrial=installed!=null,CoreStarting=false });
            ResetMeasurements();
            Log.Add("已切换至 Mihomo "+Package.Label);
        }
        catch { Package.Choose(State.Upgrade); throw; }
    },ct);

    async Task RestoreCore()
    {
        var previous=State.PreviousCore;
        try
        {
            Package.Choose(previous);
            await Package.Verify(_close.Token);
        }
        catch(Exception e) when(e is not OperationCanceledException)
        {
            previous=null;
            Package.Choose(null);
        }
        await Save(State with{Upgrade=previous,PreviousCore=null,CoreTrial=false,CoreStarting=false});
        ResetMeasurements();
        string note="内核校验或首次连接未完成，已恢复 "+Package.Label+"。";
        Log.Add(note,"warning");
        Alert?.Invoke(note,true);
    }

    // This signal is about a saved choice only. The current mode and
    // selected chain determine whether any traffic actually reaches it.
    internal const string ChoiceReminder="有手选节点需重选。可查看对应组，或等待原来源恢复。";
    internal event Action<bool>? ChoiceChanged;
    bool _choiceAlert;
    internal void CheckMissingChoice()
    {
        bool held=Connected&&Active is {} p&&Catalog.NeedsChoice(p);
        if(held==_choiceAlert)return;
        _choiceAlert=held;
        if(held)Log.Add(ChoiceReminder,"warning");
        if(ChoiceChanged is {} changed)changed(held);
        else if(held)Alert?.Invoke(ChoiceReminder,true);
    }

    Task ForMember(string name,Func<CancellationToken,Task> change,CancellationToken ct=default)
    {
        var owner=Samples;
        int stop=StopVersion;
        return Exclusive(token=>
        {
            if(stop!=StopVersion||!owner.Matches(this)||name.Length>0&&!owner.Matches(this,name))
                throw new UserError("订阅、来源或连接已变化，请重新选择。");
            return change(token);
        },ct);
    }
    public Task Star(string node)=>ForMember(node,async _=>
    {
        if(Active is not {} p)return;
        node=Catalog.StoreKey(node);
        var favorites=p.Stars.ToList();
        if(!favorites.Remove(node)) favorites.Add(node);
        await Save(State.Put(p with { Stars=favorites }));
    });
    // Controller health samples may be from a different URL or a selector's
    // periodic check. The comparison table only shows an explicit measurement.
    public int? Delay(string name)=>PreviousDelay(name) is {} value&&
        !value.Historical(Connected,DateTimeOffset.Now)?value.Value:null;
    public Task Choose(string group,string name,CancellationToken ct=default,bool confirmAlias=false)=>ForMember(name,async token=>
    {
        if(Active is not {} p || !Catalog.Nodes.TryGetValue(group,out var g) || !g.Accepts(name))
            throw new UserError("此组不支持选择该节点。");
        var selection=new Dictionary<string,string>(p.Selection);
        bool direct=Catalog.DirectAlias(name);
        if(direct!=confirmAlias)throw new UserError("该节点的直连类型已变化，请重新选择并确认。");
        if(name.Length==0)selection.Remove(group);
        else selection[group]=direct?Catalog.AllowAlias(Catalog.StoreKey(name)):Catalog.StoreKey(name);
        // An automatic winner is not a pin. Only suppress an exact repeat
        // of a persisted choice that is still active (and has the same grant).
        if(name.Length!=0&&g.Now==name&&p.Selection.TryGetValue(group,out var saved)&&
            Catalog.RestoreKey(saved,g)==name&&Catalog.Granted(saved)==direct)return;
        if(name.Length==0&&!p.Selection.ContainsKey(group))return;
        var after=p with {Selection=selection};
        if(Runtime is {Alive:true} session)
        {
            token.ThrowIfCancellationRequested();
            // Reject unsupported pins before touching the old service. No
            // compensating selection should run if there was no first write.
            session.ValidateSelection(group,selection.GetValueOrDefault(group,""));
            try
            {
                // Cancellation may arrive after the controller accepted a switch.
                await session.Select(group,direct?Catalog.AllowAlias(name):name,token);
                var updated=await session.Nodes(token);
                await Save(State.Put(after));
                Catalog=updated;
                CheckMissingChoice();
            }
            catch
            {
                try
                {
                    using var undo=new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    // Restore automatic groups to their policy, not a frozen snapshot
                    // of whichever member happened to be active before the switch.
                    var prior=g.Automatic?Catalog.RestoreKey(p.Selection.GetValueOrDefault(group,""),g)??"":g.Now;
                    if(g.Automatic&&!g.Accepts(prior))prior="";
                    if(Catalog.IsHeld(g,p))await session.Reload(p,Prefs,undo.Token);
                    else await session.Select(group,Catalog.Command(p.Selection.GetValueOrDefault(group),prior),undo.Token);
                    Catalog=await session.Nodes(undo.Token);
                    RestoredChanges++;
                }
                catch
                {
                    if(session.Probe)await StopInternal();
                    else await Rollback(p,Prefs,Proxy.Previous);
                }
                throw;
            }
            if(Prefs.DisconnectOnSwitch&&Connected)
                try { await session.Drop(null,token); } catch(Exception e){Log.Add(Journal.Friendly(e),"warning");}
        }
        else
        {
            await Save(State.Put(after));
            var nodes=new Dictionary<string,Node>(Catalog.Nodes) {
                [group]=g with {Now=name}
            };
            Catalog=Catalog with {Nodes=nodes};
        }
        Log.Add(name.Length==0?"已恢复策略组自动选择。":"已更改策略组选择。");
    },ct);

    CancellationTokenSource? _previewLoad;
    TaskCompletionSource? _previewDone;
    string? _previewRoot;
    internal bool ProviderLoading=>_previewLoad!=null;
    public Task LoadLiveNodes(CancellationToken ct=default)=>ReadDirectory(null,false,null,ct);
    public Task RefreshProvider(string name,bool rules,CancellationToken ct=default,string? profileId=null)
        =>ReadDirectory(name,rules,profileId,ct);

    async Task ReadDirectory(string? feed,bool rules,string? owner,CancellationToken ct)
    {
        var profile=Active??throw new UserError("请先导入一份配置。");
        if(owner!=null&&profile.Id!=owner)throw new UserError("当前订阅已变化，请重新打开集合列表。");
        var snapshot=Samples;
        var settings=Prefs;
        var prior=Runtime;
        int intent=StopVersion;
        using var load=CancellationTokenSource.CreateLinkedTokenSource(_close.Token,ct);
        if(Interlocked.CompareExchange(ref _previewLoad,load,null)!=null)throw new UserError("正在读取集合。");
        _previewDone=new(TaskCreationOptions.RunContinuationsAsynchronously);
        string? folder=null;
        CoreSession? child=null;
        try
        {
            Changed?.Invoke();
            IEngineSession session;
            if(prior is {Alive:true})session=prior;
            else
            {
                if(_sandbox&&BeforePreview!=null)await BeforePreview(load.Token);
                load.Token.ThrowIfCancellationRequested();
                folder=Bootstrap.CheckDirectory();
                session=child=await CoreSession.Start(Package,new Vault(folder),Log,profile,settings,true,load.Token);
            }
            if(feed!=null)await session.RefreshProvider(feed,rules,load.Token);
            var catalog=await session.Nodes(load.Token);
            await Exclusive(async token=>
            {
                token.ThrowIfCancellationRequested();
                if(intent!=StopVersion||prior!=Runtime||!snapshot.Matches(this)||!session.Alive||
                    settings.Mode!=Prefs.Mode||Active?.Selection!=profile.Selection)throw new OperationCanceledException();
                if(child!=null)
                {
                    if(prior!=null)await StopInternal(false);
                    if(Active is not {} current)throw new OperationCanceledException();
                    var bound=catalog.BindSources(current);
                    if(!ReferenceEquals(current,bound))await Save(State.Put(bound));
                    token.ThrowIfCancellationRequested();
                    if(!session.Alive)throw new UserError("读取集合时内核已退出。");
                    Runtime=child;child.Exited+=UnexpectedExit;
                    _previewRoot=folder;child=null;folder=null;
                }
                _probeUsed=DateTimeOffset.Now;
                Catalog=catalog;
                Counts[profile.Id]=catalog.Count;
                CheckMissingChoice();
                if(feed!=null)Log.Add(rules?"规则集合已更新。":"代理集合已更新。");
            },load.Token);
        }
        finally
        {
            try
            {
                if(child!=null)await child.DisposeAsync();
                if(folder!=null)await Task.Run(()=>Bootstrap.CleanupTemp(folder));
            }
            finally
            {
                var finished=_previewDone;_previewDone=null;
                Interlocked.CompareExchange(ref _previewLoad,null,load);
                finished.TrySetResult();
                if(!_stopping)Changed?.Invoke();
            }
        }
    }
    internal Func<CancellationToken,Task>? BeforePreview {get;set;}

    public async Task Poll(bool details)
    {
        if(_stopping||_polling||!Connected||Changing)return;
        var session=Runtime!;
        int revision=Volatile.Read(ref _revision);
        int resumed=Volatile.Read(ref _resumeGeneration);
        bool Stale()=>_stopping||Runtime!=session||Changing||revision!=Volatile.Read(ref _revision)||
            resumed!=Volatile.Read(ref _resumeGeneration);
        bool readingStats=false;
        _polling=true;
        try
        {
            // Ownership is independent of successful traffic/catalog reads.
            if(Proxy.Active && DateTimeOffset.Now-_lastProxyCheck>=TimeSpan.FromSeconds(5))
            {
                _lastProxyCheck=DateTimeOffset.Now;
                if(!Proxy.OwnsCurrent())
                {
                    Log.Add("系统代理已被外部更改，停止当前连接。","warning");
                    await Disconnect();
                    Alert?.Invoke("系统代理已由其他应用修改，连接已停止。",true);
                    return;
                }
            }
            if(!await CheckSession(session,revision,Stale)||Stale())return;
            await CheckLinks(session,revision,Stale);
            if(Stale())return;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(_close.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            readingStats=true;
            var snapshot=await session.Stats(details,timeout.Token);
            readingStats=false;
            if(Stale())return;
            var now=DateTimeOffset.Now;
            var seconds=Math.Max(.25,(now-_lastStats).TotalSeconds);
            var down=Math.Max(0,snapshot.Down-Traffic.Down)/seconds;var up=Math.Max(0,snapshot.Up-Traffic.Up)/seconds;
            if(seconds>20){down=up=0;}
            _lastStats=now;Traffic=snapshot;TrafficReadFailed=false;
            if(details){FlowDetails=snapshot;FlowTime=now;}
            ObserveUsage(session,snapshot,now);
            History.Add(new(down,up,now));
            while(History.Count>905) History.RemoveAt(0);
            if(now-_lastCatalog>TimeSpan.FromSeconds(session.CompactDirectory?5:20))
            {
                _lastCatalog=now;
                var catalog=await session.Observe(timeout.Token);
                if(!Stale()&&!ReferenceEquals(Catalog,catalog))
                {
                    Catalog=catalog;
                    if(Active!=null)Counts[Active.Id]=catalog.Count;
                    CheckMissingChoice();
                    if(session.CompactDirectory)Changed?.Invoke();
                }
            }
            if(!_stopping)Tick?.Invoke();
            await FlushUsage(false);
        }
        catch(Exception e) when(e is OperationCanceledException or ObjectDisposedException or HttpRequestException or UserError or IOException or JsonException)
        {
            if(!Stale()&&readingStats)
            {
                TrafficReadFailed=true;
                _checks.Suspect(Environment.TickCount64);
                Tick?.Invoke();
            }
            if(!Stale()&&e is not OperationCanceledException)Log.Add("状态读取失败 · "+Journal.Friendly(e),"warning");
        }
        finally { _polling=false; }
    }
}
