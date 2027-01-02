using System.Windows.Media.Effects;
using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    void AddDisclosure(Panel data,FrameworkElement details,string id,string title,bool expanded,Action<bool> changed)
    {
        var turn=new RotateTransform();
        var arrow=Icon("chevron",17,"Accent");
        arrow.RenderTransformOrigin=new Point(.5,.5);arrow.RenderTransform=turn;
        var label=T("",14,"Accent",true);
        Button fold=null!;
        fold=Identify(Click(HStack(arrow.M(right:6),label).At(Horizontal.Center),
            ()=>Expand(!expanded,true),height:38,padding:Pad(6)).At(),id);
        void Expand(bool open,bool animate)
        {
            expanded=open;changed(open);details.Visibility=open?Visibility.Visible:Visibility.Collapsed;
            label.Text=open?"收起"+title:title=="详情"?"展开详情":title;
            System.Windows.Automation.AutomationProperties.SetName(fold,label.Text);
            System.Windows.Automation.AutomationProperties.SetItemStatus(fold,open?"已展开":"已收起");
            double from=turn.Angle;
            turn.BeginAnimation(RotateTransform.AngleProperty,null);
            turn.Angle=open?90:0;
            if(animate&&!_preview&&IsVisible&&WindowState!=WindowState.Minimized&&SystemParameters.ClientAreaAnimation)
                turn.BeginAnimation(RotateTransform.AngleProperty,new System.Windows.Media.Animation.DoubleAnimation(
                    from,turn.Angle,TimeSpan.FromMilliseconds(180)){FillBehavior=System.Windows.Media.Animation.FillBehavior.Stop});
        }
        data.Children.Add(fold.M(top:8));data.Children.Add(details);Expand(expanded,false);
    }

    internal void Report(Exception error)
    {
        if(_exiting)return;
        if(error is OperationCanceledException){Notify("操作已取消");return;}
        string text=Journal.Friendly(error);
        C.Log.Add(text,"error");Notify(text,true);
    }
    internal void Notify(string text,bool problem=false)=>ShowNotice(text,problem,IssueSource.General);
    void ShowNotice(string text,bool problem,IssueSource source)
    {
        if(_exiting)return;
        if(problem)KeepIssue(text,source);
        if(Covered)return;
        if(!IsVisible&&!_preview && _tray!=null)
        {
            if(C.Prefs.ShowNotifications)
                _tray.ShowBalloonTip(3500,"OneClash",Limit(Journal.Clean(text),180),problem?Forms.ToolTipIcon.Warning:Forms.ToolTipIcon.Info);
            return;
        }
        if(problem){_message.Visibility=Visibility.Collapsed;return;}
        _message.Background=B("Toast");
        _message.Child=Columns("auto *",Icon("check",18,Dark?"Good":"#79E1CE").M(right:10),
            P(Limit(text,300),13.2,"ToastInk"));
        _message.Visibility=Visibility.Visible;
        _toastTimer.Stop();_toastTimer.Interval=TimeSpan.FromSeconds(3);
        if(!_preview)_toastTimer.Start();
    }
    void Copy(string text,string message="已复制")
    {
        if(Covered)return;
        try {Clipboard.SetText(text);Notify(message);}
        catch { Notify("剪贴板正在使用，请稍后重试。",true); }
    }
    Action<double>? _busyProgress;
    async void Run(Func<CancellationToken,Task> work,string label="",string? success=null,bool dismiss=false,
        Action<Exception>? failed=null,Action? completed=null)
        =>await RunAsync(work,label,success,dismiss,failed,completed);
    async Task RunAsync(Func<CancellationToken,Task> work,string label="",string? success=null,bool dismiss=false,
        Action<Exception>? failed=null,Action? completed=null)
    {
        if(_operation!=null||_exiting)return;
        int portChanges=C.PortChanges;
        var origin=Origin();
        var editor=Keyboard.FocusedElement as FrameworkElement;
        if(editor!=null&&!_dialog.IsAncestorOf(editor))editor=null;
        using var cts=new CancellationTokenSource();_operation=cts;
        _shell.IsEnabled=false;_dialog.IsEnabled=false;
        var wait=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(200)};
        wait.Tick+=(_,_)=>
        {
            wait.Stop();
            if(_operation!=cts || label.Length==0)return;
            var title=T(label,15,"Ink",true);
            var spinner=new ProgressBar {IsIndeterminate=true,Height=3,BorderThickness=new(0),Foreground=B("Solid"),Background=B("Selected")};
            _busyProgress=p=>{spinner.IsIndeterminate=false;spinner.Value=p;title.Text=label+"   "+p.ToString("0")+"%";};
            var stop=C.CanStop&&label!="正在断开连接"
                ?Btn("断开连接",StopDuringOperation,style:"link",height:30,inset:6):null;
            var panel=VStack(Columns("* auto auto",title,stop,IBtn("close","取消操作",cts.Cancel).M(left:14)),spinner.M(0,16,0));
            _busy.Children.Clear();
            var container=Card(panel,new Thickness(24),16).At(Horizontal.Center);
            container.Width=365;container.Effect=Shadow();
            _busy.Children.Add(container);_busy.Background=B("Shade");_busy.Visibility=Visibility.Visible;
        };
        if(!_preview && label.Length>0)wait.Start();
        try
        {
            await work(cts.Token);
            if(dismiss)Dismiss();
            if(success!=null&&portChanges==C.PortChanges)Notify(success);
            completed?.Invoke();
        }
        catch(Exception e) {if(failed!=null)failed(e);else Report(e);}
        finally
        {
            wait.Stop();_busy.Visibility=Visibility.Collapsed;_busy.Children.Clear();_operation=null;_busyProgress=null;
            _shell.IsEnabled=true;_dialog.IsEnabled=true;
            if(_dialog.Visibility==Visibility.Visible)
            {
                _dialogOrigin??=origin;
                if(editor is {IsVisible:true,IsEnabled:true}&&_dialog.IsAncestorOf(editor))editor.Focus();
            }
            else ReturnFocus(origin);
        }
    }
    static DropShadowEffect Shadow()=>new(){Color=Dark?Colors.Black:Color.FromRgb(46,68,105),Opacity=.15,BlurRadius=30,ShadowDepth=7};
    FocusReturn? _dialogOrigin;
    void Modal(string title,FrameworkElement contents,Action? submit=null,string accept="确定",double width=480,
        string? subtitle=null,bool danger=false,Action? closing=null,UIElement? leftFooter=null,FrameworkElement? focus=null,string cancel="取消",
        Func<bool>? dirty=null,Action? back=null)
    {
        if(AskToLeave(()=>Modal(title,contents,submit,accept,width,subtitle,danger,closing,leftFooter,focus,cancel,dirty,back)))return;
        if(_dialog.Visibility==Visibility.Visible)Dismiss(replacing:true);
        _dirtyEditor=dirty;
        _dialogOrigin=Origin()??_dialogOrigin;
        _message.Visibility=Visibility.Collapsed;
        _dialog.Children.Clear();
        _dialog.Background=B("Shade");
        _dialog.Visibility=Visibility.Visible;
        _dialogDefault=submit;
        _onDismiss=closing;
        var motif=!danger?title switch {
            "添加订阅" or "编辑订阅"=>"bow","键盘快捷键"=>"keys","添加规则" or "编辑规则"=>"score",
            "节点测速" or "下载测速"=>"gauge",_=>null
        }:null;
        var close=Identify(IBtn("close","关闭",CancelDialog),"dialog.close");
        var mask=Identify(IBtn("privacy","遮盖当前弹窗和主窗口",Cover),"privacy.dialog");
        FrameworkElement? leading=back!=null?Identify(IBtn("back","返回上一级",back),"dialog.back").M(left:-7,right:5):
            motif==null?null:Sticker(motif,23).M(right:9);
        var heading=Columns("auto * auto auto",leading,
            T(title,18,"Ink",true),mask.M(right:3),close.M(right:-6));
        _dialogNumber++;
        _inDialog=new Border{Margin=new(0,12,0,0),Visibility=Visibility.Collapsed};
        var top=VStack(heading,subtitle==null?null:P(subtitle,12.8,"Muted").M(top:5),_inDialog).M(bottom:18);
        Grid? actions=null;
        if(submit!=null)
        {
            var dismiss=Identify(Btn(cancel,CancelDialog,style:"ghost",inset:18),"dialog.cancel");
            var ok=Identify(Btn(accept,submit,style:danger?"danger":"primary",inset:20),"dialog.accept");
            actions=Columns("* auto",leftFooter,HStack(dismiss.M(right:8),ok)).M(top:22);
            focus??=dismiss;
        }
        else if(leftFooter!=null)actions=Columns("*",leftFooter).M(top:14);
        var body=Scroll(contents);
        body.Focusable=false;
        body.ScrollChanged+=(_,e)=>
        {
            if(e.OriginalSource==body)body.Focusable=body.ScrollableHeight>0;
        };
        var frame=Identify(Card(Rows("auto * auto",top,body,actions),new Thickness(25,19,25,23),18).At(Horizontal.Center),
            "dialog.frame",title);
        frame.Width=width;
        frame.MaxWidth=Math.Max(400,(ActualWidth>0?ActualWidth:Width)-60);
        frame.MaxHeight=Math.Max(340,(ActualHeight>0?ActualHeight:Height)-58);
        frame.Effect=Shadow();
        _dialog.Children.Add(frame);
        // Title-bar and footer buttons take focus on mouse-down. Remember
        // the last field in the editor itself for the return path.
        if(dirty!=null)contents.GotKeyboardFocus+=(_,e)=>_editorFocus=e.NewFocus as UIElement;
        KeyboardNavigation.SetTabNavigation(frame,KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(frame,KeyboardNavigationMode.Cycle);
        _shell.IsHitTestVisible=false;
        KeyboardNavigation.SetTabNavigation(_shell,KeyboardNavigationMode.None);
        KeyboardNavigation.SetControlTabNavigation(_shell,KeyboardNavigationMode.None);
        FocusDialog(frame,focus??close,close);
    }
    void Dismiss()=>Dismiss(false);
    void Dismiss(bool replacing)
    {
        _dirtyEditor=null;_resumeEditor=null;_editorFocus=null;_collapseRuleTarget=null;
        _inDialog=null;_dialogDefault=null;_dialog.Visibility=Visibility.Collapsed;
        _dialog.Children.Clear();_shell.IsHitTestVisible=true;
        _shell.ClearValue(KeyboardNavigation.TabNavigationProperty);
        _shell.ClearValue(KeyboardNavigation.ControlTabNavigationProperty);
        var close=_onDismiss;_onDismiss=null;close?.Invoke();
        if(replacing)return;
        if(_themePending)SyncSystemTheme();
        var origin=_dialogOrigin;
        _dialogOrigin=null;
        ReturnFocus(origin);
    }
    void Ask(string title,string body,string accept,Action execute,bool danger=false)
        =>Modal(title,P(body,14,"Sub"),()=>{Dismiss();execute();},accept,430,danger:danger);

    async void StopDuringOperation()
    {
        try
        {
            var stop=C.Disconnect();
            _operation?.Cancel();
            await stop;
        }
        catch(Exception error){Report(error);}
    }
    Action BindPower(AccessView view)
    {
        var session=C.Runtime;
        var owner=C.Active?.Id;
        var version=C.StopVersion;
        return ()=>
        {
            if(version!=C.StopVersion||owner!=C.Active?.Id||AccessView.Read(C).Power!=view.Power||
                view.Power==PowerAction.Stop&&session!=C.Runtime)return;
            ToggleConnection();
        };
    }
    void ToggleConnection()
    {
        if(!_ready||_exiting||C.Disconnecting)return;
        var view=AccessView.Read(C);
        if(view.Power==PowerAction.Wait){Notify(view.Busy);return;}
        if(_operation!=null){if(C.CanStop)StopDuringOperation();return;}
        if(view.Power is PowerAction.Stop or PowerAction.Cancel)Run(_=>C.Disconnect(),"正在断开连接");
        else _=ConnectFlow(true);
    }
    async Task ConnectFlow(bool interactive)
    {
        if(C.Active==null)
        {
            if(interactive){BringBack();ProfileDialog();}
            return;
        }
        var owner=C.Active.Id;
        var transport=C.Prefs.Transport;
        var version=C.StopVersion;
        var source=C.Samples;
        var conflict=C.ChangingTestPath?C.TestHandle:null;
        void Check()
        {
            if(C.StopVersion!=version||C.Active?.Id!=owner||transport!=C.Prefs.Transport||C.CanStop||!source.Matches(C))
                throw new UserError("连接状态已变化，请重新确认。");
        }
        async Task Start(CancellationToken token)
        {
            Check();
            if(conflict!=null)await C.StopForConnection(conflict,token);
            Check();
            if(interactive)await C.Connect(token);else await C.ConnectAutomatically(token);
        }
        if(conflict!=null)
        {
            if(!interactive){Notify("测速进行中，已暂缓开启虚拟网卡。");return;}
            BringBack();
            var details=P("",14,"Sub");
            void Update()
            {
                if(conflict!=C.TestHandle)return;
                details.Text=C.Probes is {} probes?ProbeText(probes,stopping:true):
                    $"已测 {C.Tested}/{C.TestCount} 项 · 已结算 {BinaryBytes(C.TestBytes)}，在途上限 {BinaryBytes(C.TestAllowance)}。";
            }
            Update();
            Modal("虚拟网卡会改变测速路径",details,()=>
            {
                Dismiss();
                if(C.Testing&&C.TestHandle!=conflict){Notify("测速批次已变化，请重新确认。");return;}
                if(C.NeedsTunnelSetup)ServiceDialog(false,Start);
                else Run(Start,"正在准备连接");
            },"停止测速并连接",446,cancel:"继续测速",closing:()=>_testDetails=null);
            _testDetails=Update;
            return;
        }
        if(C.Prefs.Transport==Transport.Tun&&C.NeedsTunnelSetup)
        {
            if(!interactive){ Notify("首次使用虚拟网卡请先安装服务，已暂缓自动连接。",true);return; }
            BringBack();
            ServiceDialog(false,Start);
            return;
        }
        if(interactive&&C.Prefs.Transport==Transport.SystemProxy)
        {
            try
            {
                if(C.Proxy.HasExternalProxy)
                {
                    BringBack();
                    Ask("切换系统代理","系统当前已有代理或自动配置脚本。连接时将临时切换到 OneClash，断开时会尝试恢复原设置。","继续连接",
                        ()=>Run(Start,"正在启动 Mihomo"));
                    return;
                }
            }
            catch(Exception e){Report(e);return;}
        }
        await RunAsync(Start,"正在启动 Mihomo");
    }
    async Task ApplySwitch(Func<CancellationToken,Task> change,CancellationToken token)
    {
        bool wasOnline=C.Connected;
        var version=C.StopVersion;
        var restored=C.RestoredChanges;
        try { await change(token); }
        catch(Exception e) when(e is not OperationCanceledException&&wasOnline)
        {
            string result=!C.Connected?"当前未连接":C.RestoredChanges!=restored&&version==C.StopVersion
                ?"已恢复原设置":"请检查当前设置";
            throw new UserError("切换失败，"+result+"。"+Journal.Friendly(e),e);
        }
    }
    void SelectTransport(Transport transport)
    {
        if(C.Prefs.Transport==transport||_operation!=null)return;
        var owner=C.Active?.Id;var session=C.Runtime;var version=C.StopVersion;
        Task Change(CancellationToken t)
        {
            if(owner!=C.Active?.Id||session!=C.Runtime||version!=C.StopVersion)throw new UserError("连接已变化，请重新选择接入方式。");
            return ApplySwitch(ct=>C.Customize(C.Prefs with{Transport=transport},ct),t);
        }
        void Apply()=>Run(Change,"正在切换接入方式");
        if(C.Connected&&transport==Transport.Tun&&C.NeedsTunnelSetup)
        {
            BringBack();
            ServiceDialog(false,Change);
            return;
        }
        if(C.Connected&&transport==Transport.SystemProxy)
        {
            try
            {
                if(C.Proxy.HasExternalProxy)
                {
                    BringBack();
                    Ask("切换系统代理","Windows 已配置其他代理。继续后将暂时替换，断开时尝试还原。","继续切换",Apply);
                    return;
                }
            }
            catch(Exception e){Report(e);return;}
        }
        Apply();
    }
    void SelectMode(Routing mode)
    {
        if(C.Prefs.Mode==mode)return;
        Run(t=>ApplySwitch(ct=>C.Customize(C.Prefs with {Mode=mode},ct),t),"切换代理模式");
    }
    void CommandPalette()
    {
        var filter=Identify(EditBox(),"palette.search");
        var results=VStack();Button? first=null;
        var session=C.Runtime;var owner=C.Active?.Id;var version=C.StopVersion;
        void WithSession(Action apply)
        {
            if(C.Runtime!=session||C.Active?.Id!=owner||version!=C.StopVersion)
            {Notify("会话已变更，请重新打开快捷操作。",true);return;}
            apply();
        }
        bool allowTest=!C.Testing;
        var commands=new List<(string Name,string Icon,string Hint,Action Action)>{
            (AccessView.Read(C).Action,"power",Hint(ShortcutAction.Toggle),BindPower(AccessView.Read(C))),
            ("添加订阅","add",Hint(ShortcutAction.Add),()=>ProfileDialog()),("导入文件","folder",Hint(ShortcutAction.Import),PickLocal),
            (_batchRefresh==null?"更新全部订阅":BatchAction,"refresh",PageHint(ShortcutAction.Refresh),BindRefreshAll()),
            ("测试当前组延迟","speed",allowTest?PageHint(ShortcutAction.Test):"测速进行中",()=>{if(!allowTest||C.Testing)return;Go(Section.Nodes);TestGroup();}),
            ("复制 HTTP 代理地址","copy",Hint(ShortcutAction.CopyAddress),()=>CopyAddress()),
            ("复制 SOCKS5 代理地址","copy","",()=>CopyAddress("SOCKS5")),
            ("复制主机和端口","copy","",()=>CopyAddress("主机和端口")),
            ("复制终端代理命令","terminal","",CopyTerminal),
            ("切换明暗主题",Dark?"sun":"moon",Hint(ShortcutAction.Theme),()=>ChangeTheme(Dark?Appearance.Light:Appearance.Dark)),
            ("键盘快捷键","command",Hint(ShortcutAction.EditKeys),Shortcuts),
            ("虚拟网卡 · TUN 选项","shield","定位设置",()=>SettingsTab(SettingsGroup.Network,"tun")),
            ("更新服务 · 虚拟网卡","shield","定位设置",()=>SettingsTab(SettingsGroup.Network,"service")),
            ("运行诊断","diagnostics","本机检查",Diagnostics),
            ("开启临时遮罩","privacy","隐藏反馈中的敏感信息",Cover),
            ("流量统计","wave","今日与本月",()=>UsageDialog()),
            ("流量提醒","wave","定位设置",()=>SettingsTab(SettingsGroup.Measure,"usage")),
            ("断线恢复与保护范围","shield","定位设置",()=>SettingsTab(SettingsGroup.Network,"recovery")),
            ("TUN IPv6 接管","shield","定位设置",()=>SettingsTab(SettingsGroup.Network,"tun-ipv6")),
            ("严格路由","shield","定位设置",()=>SettingsTab(SettingsGroup.Network,"strict-route")),
            ("DNS 服务器","nodes","定位设置",()=>SettingsTab(SettingsGroup.Network,"dns")),
            ("TUN DNS 优化与只读诊断","diagnostics","定位设置",()=>SettingsTab(SettingsGroup.Network,"nrpt")),
            ("测速选项","speed","定位设置",()=>SettingsTab(SettingsGroup.Measure,"test")),
            ("检查软件更新","download","定位设置",()=>SettingsTab(SettingsGroup.Maintenance,"software")),
            ("Mihomo · 检查内核更新","refresh","桌面与虚拟网卡版本",()=>EnginesPanel())
        };
        commands.AddRange(Areas.Select(a=>("前往"+a.Label,a.Icon,NavigationHint(a.Key),(Action)(()=>Go(a.Key)))));
        commands.AddRange(Modes.Select(m=>("切换到"+m.Label+"模式","rules",Hint(ShortcutMap.ForMode(m.Key)),(Action)(()=>WithSession(()=>SelectMode(m.Key))))));
        commands.AddRange(Transports.Select(m=>("使用"+m.Label,"device",Hint(ShortcutMap.ForTransport(m.Key)),(Action)(()=>WithSession(()=>SelectTransport(m.Key))))));
        void Draw()
        {
            string q=filter.Text.Trim();
            results.Children.Clear();first=null;
            var options=commands.Where(x=>x.Name.Contains(q,StringComparison.OrdinalIgnoreCase)).ToList();
            if(q.Length>0 && C.Catalog.PreferredGroup(C.Prefs.Mode) is {} group && C.Catalog.Nodes.TryGetValue(group,out var g)&&g.Selectable)
            {
                var scope=C.Samples;
                options.AddRange(g.Members.Where(n=>n.Contains(q,StringComparison.OrdinalIgnoreCase)).Take(12)
                    .Select(n=>(n,"nodes","切换节点",(Action)(()=>WithSession(()=>
                    {
                        if(!scope.Matches(C,n)||group!=C.Catalog.PreferredGroup(C.Prefs.Mode))
                        {Notify("策略组或节点已更改，请重新搜索。",true);return;}
                        SelectNode(group,n);
                    })))));
            }
            foreach(var option in options)
            {
                bool enabled=allowTest||option.Name!="测试当前组延迟";
                var active=enabled&&first==null;
                var btn=Click(Columns("auto * auto",Icon(option.Icon,17,active?"Accent":"Muted").M(right:10),
                    T(option.Name,13.5,active?"Accent":"Ink"),T(option.Hint,12,"Muted")),
                    ()=>{Dismiss();option.Action();},active?"Selected":"Clear",height:38,padding:Pad(10));
                Identify(btn,"palette.option."+results.Children.Count,option.Name+" · "+option.Hint);
                btn.PreviewKeyDown+=(_,args)=>
                {
                    if(args.Key==Key.Up&&btn==first){args.Handled=filter.Focus();return;}
                    if(args.Key is Key.Up or Key.Down)
                        args.Handled=btn.MoveFocus(new TraversalRequest(args.Key==Key.Up?FocusNavigationDirection.Previous:FocusNavigationDirection.Next));
                };
                if(!enabled)Available(btn,false,"已有测速任务正在进行");
                results.Children.Add(btn);if(enabled)first??=btn;
            }
            if(options.Count==0)results.Children.Add(T("没有匹配的操作或节点",13,"Muted").M(10,14,0,14));
        }
        filter.TextChanged+=(_,_)=>Draw();
        filter.PreviewKeyDown+=(_,e)=>
        {
            if(_composing||e.Key is Key.ImeProcessed or Key.DeadCharProcessed)return;
            if(e.Key==Key.Enter&&first!=null){if(!e.IsRepeat)first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));e.Handled=true;}
            else if(e.Key==Key.Down){first?.Focus();e.Handled=true;}
        };
        Draw();
        var list=Scroll(results);list.Height=300;
        Modal("快捷操作",VStack(InputWithHint(filter,"搜索功能或当前组节点",true).M(bottom:12),list),width:490,focus:filter);
    }
    void CopyTerminal()
    {
        var url="http://127.0.0.1:"+C.Prefs.Port;
        Copy($"$env:HTTP_PROXY='{url}'; $env:HTTPS_PROXY='{url}'; $env:ALL_PROXY='socks5://127.0.0.1:{C.Prefs.Port}'","已复制 PowerShell 代理命令");
    }
}
