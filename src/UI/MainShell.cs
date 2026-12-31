using System.ComponentModel;
using System.Windows.Shell;
using System.Windows.Media.Animation;
using System.Windows.Interop;
using Microsoft.Win32;
using static OneClash.UI.Ui;

namespace OneClash.UI;

internal enum Section { Home, Nodes, Profiles, Flows, Rules, Logs, Settings }

internal sealed partial class MainShell : Window
{
    internal readonly Client C;
    readonly bool _preview;
    // Local benchmark boundary, unset in the desktop client.
    internal Action? AfterSearchFilter {get;set;}
    // Freeze only the visual snapshot. Session and retry clocks stay live.
    readonly DateTimeOffset? _snapshotAt;
    DateTimeOffset DisplayNow=>_snapshotAt??DateTimeOffset.Now;
    internal readonly Grid Root=new();
    Grid _shell=null!;
    Border _body=null!,_header=null!,_side=null!;
    readonly DispatcherTimer _timer=new(){Interval=TimeSpan.FromSeconds(1)};
    readonly DispatcherTimer _toastTimer=new(){Interval=TimeSpan.FromSeconds(3.5)};
    readonly DispatcherTimer _maintenance=new(){Interval=TimeSpan.FromSeconds(25)};
    readonly Border _message=new() { IsHitTestVisible=false, HorizontalAlignment=Horizontal.Center,VerticalAlignment=Vertical.Bottom,
        Margin=new Thickness(20,0,20,28), CornerRadius=new(12),Padding=Pad(18,12), MaxWidth=560, Visibility=Visibility.Collapsed };
    readonly Grid _dialog=new(){Visibility=Visibility.Collapsed};
    readonly Grid _busy=new(){Visibility=Visibility.Collapsed};
    CancellationTokenSource? _operation;
    Section _current;
    bool _exiting,_renderPending,_ready,_watchingTheme,_watchingPower;
    long _lastHiddenPoll;
    internal bool TrayReady=>_tray is {Visible:true,Icon:not null};
    int _interval=60;
    Action? _tick,_remember;
    bool _redrawAfterInput,_composing;
    Func<bool>? _refreshNodes;
    TextBlock? _headerProgress;
    bool HoldingInput=>IsMouseCaptureWithin||IsStylusCaptureWithin||
        (IsKeyboardFocusWithin&&Keyboard.FocusedElement is ButtonBase {IsPressed:true});
    Action? _dialogDefault;
    Action? _onDismiss;
    TextBlock? _kernelState;
    readonly Dictionary<Section,double> _offsets=[];
    internal static readonly (Section Key,string Label,string Icon)[] Areas=[
        (Section.Home,"概览","house"),(Section.Nodes,"节点","nodes"),(Section.Profiles,"订阅","link"),
        (Section.Flows,"活动连接","connections"),(Section.Rules,"规则","list"),(Section.Logs,"日志","prompt"),(Section.Settings,"设置","adjust")
    ];
    static readonly string[] NavArt=["headset","globe","bow","mic","score","journal","mixer"];
    static readonly (string Label,Routing Key)[] Modes=[("规则",Routing.Rule),("全局",Routing.Global),("直连",Routing.Direct)];
    static readonly (string Label,Transport Key)[] Transports=[("系统代理",Transport.SystemProxy),("虚拟网卡",Transport.Tun),("仅本地端口",Transport.Local)];

    internal MainShell(Client client,bool preview=false,DateTimeOffset? snapshotAt=null)
    {
        C=client;_preview=preview;_snapshotAt=preview?snapshotAt:null;
        Title="OneClash";FontFamily=Ui.Font;
        SyncStatus();
        C.Changed+=SyncStatus;
        WindowStyle=WindowStyle.None; ResizeMode=ResizeMode.CanResize;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        SnapsToDevicePixels=true;UseLayoutRounding=true;
        void Format(DpiScale dpi)=>TextOptions.SetTextFormattingMode(this,
            SystemLettering&&dpi.DpiScaleX<=1?TextFormattingMode.Display:TextFormattingMode.Ideal);
        Format(VisualTreeHelper.GetDpi(this));
        DpiChanged+=(_,args)=>Format(args.NewDpi);
        TextOptions.SetTextRenderingMode(this,TextRenderingMode.Auto);
        System.Windows.Documents.Typography.SetNumeralAlignment(Root,FontNumeralAlignment.Tabular);
        double workWidth=SystemParameters.WorkArea.Width,workHeight=SystemParameters.WorkArea.Height;
        // Shell replacement or a display change during sign-in can briefly return an empty work area.
        if(workWidth<64)workWidth=Math.Max(640,SystemParameters.PrimaryScreenWidth);
        if(workHeight<64)workHeight=Math.Max(480,SystemParameters.PrimaryScreenHeight);
        MinWidth=preview?840:Math.Min(870,workWidth-12);MinHeight=preview?550:Math.Min(586,workHeight-12);
        Width=preview?1140:Math.Clamp(workWidth-64,MinWidth,1140);
        Height=preview?744:Math.Clamp(workHeight-56,MinHeight,744);
        WindowChrome.SetWindowChrome(this,new WindowChrome {
            CaptionHeight=0,ResizeBorderThickness=new(6), GlassFrameThickness=new(0), CornerRadius=new(12),
            UseAeroCaptionButtons=false
        });
        Content=Root;
        _shell=new Grid();
        Root.Children.Add(_shell);Root.Children.Add(_dialog);Root.Children.Add(_busy);Root.Children.Add(_message);
        RenderFrame();
        _toastTimer.Tick+=(_,_)=>{ _toastTimer.Stop();_message.Visibility=Visibility.Collapsed; };
        C.TestProgress+=TestChanged;
        AddHandler(Mouse.LostMouseCaptureEvent,new MouseEventHandler((_,_)=>AfterRelease()),true);
        AddHandler(Keyboard.KeyUpEvent,new KeyEventHandler((_,_)=>AfterRelease()),true);
        AddHandler(Stylus.LostStylusCaptureEvent,new StylusEventHandler((_,_)=>AfterRelease()),true);
        TextCompositionManager.AddPreviewTextInputStartHandler(this,(_,_)=>_composing=true);
        TextCompositionManager.AddPreviewTextInputHandler(this,(_,_)=>_composing=false);
        LostKeyboardFocus+=(_,_)=>_composing=false;
        PreviewKeyDown+=Keys;
        if(preview){_ready=true;return;}
        SourceInitialized+=(_,_)=>{UpdateNativeTitle();};
        StateChanged+=(_,_)=>{AdjustBounds();AdjustSidebar();Header();ReadTick();};
        IsVisibleChanged+=(_,_)=>ReadTick();
        SizeChanged+=(_,_)=>{AdjustSidebar();};
        Closing+=BeforeClose;
        AllowDrop=true;
        PreviewDragOver+=CheckDrop;PreviewDrop+=CheckDrop;
        PreviewDragLeave+=(_,_)=>_dropHint="";
        ObserveClient();
        try {SystemEvents.PowerModeChanged+=PowerChanged;_watchingPower=true;}
        catch(Exception e) when(e is InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        { C.Log.Add("系统电源事件不可用，将继续定期检查连接。","warning"); }
        try {SystemEvents.UserPreferenceChanged+=ThemeChanged;_watchingTheme=true;}
        catch(Exception ex) when(ex is InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        { C.Log.Add("无法订阅 Windows 外观变化，仍可手动切换主题。","warning"); }
        DesktopStartup.At(LaunchStep.Tray);
        try { SetupTray().Visible=!DesktopStartup.Probe; }
        catch(Exception error) when(!DesktopStartup.Probe && error is not OutOfMemoryException)
        {
            DisposeTray();
            C.Log.Add("系统托盘不可用，本次将保留主窗口。","warning");
        }
    }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd,int attr,ref int value,int size);
    void UpdateNativeTitle()
    {
        if(_preview||!IsInitialized)return;
        int dark=Dark?1:0, round=2;
        IntPtr handle=new WindowInteropHelper(this).Handle;
        if(handle==IntPtr.Zero)return;
        DwmSetWindowAttribute(handle,20,ref dark,sizeof(int));
        DwmSetWindowAttribute(handle,33,ref round,sizeof(int));
    }
    bool _themePending;
    void ThemeChanged(object sender,UserPreferenceChangedEventArgs args)
    {
        if(!_exiting&&!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(SyncSystemTheme);
    }
    internal void SyncSystemTheme()
    {
        _themePending=false;
        if(_exiting||C.Prefs.Theme!=Appearance.Auto||Dark==SystemDark())return;
        if(_dialog.Visibility==Visibility.Visible||Covered){_themePending=true;return;}
        Palette(Appearance.Auto);RenderFrame();
    }

    public async Task Initialize(bool silent,bool? resume=null)
    {
        await C.Initialize();
        if(_exiting)return;
        _ready=true;
        await StartShortcuts();
        RenderFrame();
        StartWatching();
        if(!_preview&&!DesktopStartup.Probe)_=RecoverUpdate();
        if((resume??C.Prefs.AutoConnect)&&C.Active!=null)
        {
            await ConnectFlow(!silent);
        }
        _=C.Maintenance();
    }

    internal void ObserveClient()
    {
        C.Changed+=RequestRedraw;
        C.Alert+=Notify;
        C.ChoiceChanged+=OnChoiceChanged;
        C.Tick+=ReadTick;
        _timer.Tick+=async (_,_)=>
        {
            if(_exiting||!_ready)return;
            try
            {
                if(C.Testing||IsVisible&&WindowState!=WindowState.Minimized)
                    await C.CheckMeasurementPath();
                if(IsVisible&&WindowState!=WindowState.Minimized)
                {
                    if(C.Connected)await C.Poll(_current==Section.Flows);
                    else ReadTick();
                }
                else if(C.Connected&&Environment.TickCount64-_lastHiddenPoll>=5000)
                {
                    _lastHiddenPoll=Environment.TickCount64;
                    await C.Poll(false);
                }
                UpdateTrayText();
            }
            catch(Exception e){C.Log.Add(Journal.Friendly(e),"warning");}
        };
        _maintenance.Tick+=async (_,_)=>await C.Maintenance();
    }
    internal void StartWatching(){_timer.Start();_maintenance.Start();}
    internal void ReadTick()
    {
        if(_preview||IsVisible&&WindowState!=WindowState.Minimized)
        {
            if(C.Testing)TestChanged();
            (_feedbackTick??_tick)?.Invoke();
        }
    }
    void AfterRelease()
    {
        if(!_redrawAfterInput)return;
        _redrawAfterInput=false;
        RequestRedraw();
    }
    void RequestRedraw()
    {
        if(_exiting||_renderPending)return;
        _renderPending=true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background,()=>
        {
            _renderPending=false;
            if(_exiting)return;
            if(HoldingInput){_redrawAfterInput=true;return;}
            if(!C.Testing)_delayOrder=null;
            foreach(var id in _visits.Keys.Where(id=>!C.State.Profiles.Any(p=>p.Id==id)).ToList())_visits.Remove(id);
            Sidebar();
            if(_headerRun!=C.TestHandle)Header();
            if(_refreshNodes?.Invoke()!=true)Page(false);
            _trayReadout?.Invoke();
        });
    }
    void RenderFrame()
    {
        if(SystemLettering!=C.State.SystemHeadings)
        {
            _message.Visibility=Visibility.Collapsed;
            _toastTimer.Stop();
        }
        SystemLettering=C.State.SystemHeadings;
        FontFamily=Ui.Font;
        TextOptions.SetTextFormattingMode(this,SystemLettering&&VisualTreeHelper.GetDpi(this).DpiScaleX<=1?TextFormattingMode.Display:TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(this,SystemLettering?TextRenderingMode.Auto:TextRenderingMode.Grayscale);
        RememberPage();
        Background=B("Canvas");Root.Background=Background;
        _shell.Children.Clear();
        _side=new Border{Background=B("Side"),BorderThickness=new(0,0,1,0),BorderBrush=B("Line"),Width=186};
        _body=new Border {Padding=new(29,0,29,26)};
        _header=new Border{Padding=new(30,0,18,0)};
        _attention=new Border{Margin=new(24,0,24,12)};
        DrawIssues();
        var right=Rows("64 auto *",_header,_attention,_body);
        var layout=Columns("auto *",_side,right);
        _shell.Children.Add(layout);
        AdjustBounds();AdjustSidebar();UpdateNativeTitle();
        Sidebar(); Header(); Page(false);
    }
    void AdjustBounds()=>Root.Margin=WindowState==WindowState.Maximized?new Thickness(SystemParameters.WindowResizeBorderThickness.Left+4):new Thickness(0);
    internal const double SplitWidth=420+16+300;
    internal static double SidebarWidth(double width)=>(width-48-SplitWidth) switch
    {
        >=184=>184,>=144=>144,_=>88
    };
    internal void AdjustSidebar(double? simulatedWidth=null)
    {
        double available=simulatedWidth??(ActualWidth>0?ActualWidth:Width)-Root.Margin.Left-Root.Margin.Right;
        double side=SidebarWidth(available);
        bool changed=_side.Width!=side;
        _side.Width=side;
        _body.Padding=new(24,0,24,16);
        _header.Padding=new(24,0,16,0);
        if(changed&&_side.Child!=null)Sidebar();
    }
    void DragArea(FrameworkElement element)
    {
        element.MouseLeftButtonDown+=(_,e)=>
        {
            if(e.ChangedButton!=MouseButton.Left||_preview)return;
            if(e.ClickCount==2){Maximize();return;}
            if(WindowState==WindowState.Maximized)
            {
                var p=PointToScreen(e.GetPosition(this));
                var scale=VisualTreeHelper.GetDpi(this);
                double t=e.GetPosition(this).X/Math.Max(1,ActualWidth);
                WindowState=WindowState.Normal;
                Left=p.X/scale.DpiScaleX-Width*t; Top=p.Y/scale.DpiScaleY-20;
            }
            if(Mouse.LeftButton==MouseButtonState.Pressed)DragMove();
        };
    }
    void Maximize()=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
    void Sidebar()
    {
        bool rail=_side.Width<120,compact=_side.Width<160;
        var mark=ConnectionMark(34);
        var brand=Heading("OneClash",compact?17:22);
        var heading=Box(HStack(mark.M(right:rail?0:compact?5:9),rail?null:brand).At(Horizontal.Center),"Clear",0);
        heading.ToolTip="OneClash";
        DragArea(heading);
        var items=new StackPanel();
        Button Nav((Section Key,string Label,string Icon) item)
        {
            bool active=_current==item.Key;
            string fg=active?"Accent":"Sub";
            var icon=Sticker(NavArt[(int)item.Key],rail?22:24);
            var label=ControlText(item.Label,rail?14:16.5,fg,active);
            var row=rail?VStack(icon.At(Horizontal.Center),label.At(Horizontal.Center).M(top:2)).At(Horizontal.Center):
                HStack(icon.M(right:12),label).M(left:compact?12:16);
            var btn=Identify(Click(active?Painted(row,"nav"):row,()=>
            {
                var focus=Origin();
                Go(item.Key);
                ReturnFocus(focus);
            },radius:12,height:rail?54:48),
                "page."+item.Key,item.Label).M(0,0,0,4);
            System.Windows.Automation.AutomationProperties.SetItemStatus(btn,active?"已选中":"");
            btn.ToolTip=item.Label+(NavigationHint(item.Key) is {Length:>0} hint?"   "+hint:"");
            return btn;
        }
        foreach(var item in Areas[..^1])
        {
            items.Children.Add(Nav(item));
        }
        _kernelState=T("Mihomo "+(C.Connected?"运行中":C.Testing?"测速中":C.ProviderLoading?"读取中":"待机"),15.5,"Sub");
        var footer=Click(rail?Icon("info",20,"Sub").At(Horizontal.Center):
            HStack(Dot(C.Connected?"Track":C.Testing?"Accent":"Switch",7).M(right:8),_kernelState),
            ()=>SettingsTab(SettingsGroup.Maintenance,"software"),height:40,padding:Pad(compact?4:10),tip:(C.Runtime is TunSession?ProductInfo.CoreVersion:C.Package.Version)+" · 版本与更新");
        var lower=VStack(Nav(Areas[^1]),Line().M(0,1,0,9),footer).M(0,0,0,13);
        double edge=rail?8:compact?8:12;
        _side.Child=Rows(rail?"64 * auto":"80 * auto",heading,Scroll(items.M(top:4)),lower).M(edge,0,edge);
    }

    CancellationTokenSource? _headerRun;
    void Header()
    {
        _headerRun=C.TestHandle;
        var h=Heading(Areas[(int)_current].Label,22);
        var title=Box(Painted(h,"marker").At(Horizontal.Left),"Clear",0); DragArea(title);
        var quick=Identify(IBtn("search","快捷操作",CommandPalette,iconSize:20),"palette.open");
        var cover=Identify(IBtn("privacy","开启临时遮罩",Cover,iconSize:19),"privacy.enter");
        quick.ToolTip=WithHint("快捷操作",ShortcutAction.Palette);
        _headerProgress=C.Testing?T(ProgressText(),13,"Accent",true):null;
        var test=_headerProgress==null?null:Identify(Click(HStack(_headerProgress,Icon("stop",16,"Bad").M(left:6)),
            C.BindStopTest(),height:36,padding:Pad(8),tip:"停止测速"),"test.stop","停止本批测速");
        (string Label,Appearance Value)[] themes=[("跟随系统",Appearance.Auto),("浅色",Appearance.Light),("深色",Appearance.Dark)];
        var selected=themes.First(x=>x.Value==C.Prefs.Theme);
        Button theme=null!;
        theme=Identify(IBtn(Dark?"sun":"moon","切换主题 · 当前"+selected.Label,()=>
            Popup(theme,themes.Select(x=>(x.Label,x.Value==C.Prefs.Theme,(Action)(()=>ChangeTheme(x.Value))))),iconSize:20),"theme.choose");
        var controls=HStack(test,DownloadIndicator(),quick.M(right:2),cover.M(right:2),theme,
            Line(true).M(11,8,11,8),
            IBtn("min","最小化",()=>WindowState=WindowState.Minimized,iconSize:16),
            IBtn(WindowState==WindowState.Maximized?"restore":"max","最大化 / 还原",Maximize,iconSize:16),
            IBtn("close",C.Prefs.KeepInTray?"隐藏到托盘":"退出",Close,iconSize:17));
        _header.Child=Columns("* auto",title,controls);
    }
    void ChangeTheme(Appearance newTheme)=>Run(async token=>
    {
        await C.Customize(C.Prefs with{Theme=newTheme},token);
        Palette(newTheme);RenderFrame();
    });
    internal void Go(Section destination)
    {
        if(AskToLeave(()=>Go(destination)))return;
        _message.Visibility=Visibility.Collapsed;
        if(_dialog.Visibility==Visibility.Visible)Dismiss();
        RememberPage();
        if(destination!=Section.Nodes)_temporary=null;
        _current=destination;
        if(_issues.Any(i=>i.Source==IssueSource.Choice))DrawIssues();
        Sidebar();Header();Page(true);
    }
    void RememberPage()
    {
        var save=_remember;
        _remember=null;save?.Invoke();
    }
    void Page(bool animate)
    {
        RememberPage();
        _tick=null;_nodeProgress=null;_nodeSearch=null;_refreshNodes=null;
        if(_flowMatches?.Scope.Current(C)==false)_flowMatches=null;
        FrameworkElement panel=_current switch
        {
            Section.Home=>HomeView(),Section.Nodes=>NodesView(),Section.Profiles=>ProfilesView(),Section.Rules=>RulesView(),
            Section.Flows=>FlowsView(),Section.Logs=>LogsView(), _=>SettingsView()
        };
        _body.Child=panel;
        if(panel is ScrollViewer viewer)
        {
            var page=_current;
            if(_offsets.TryGetValue(page,out double offset))viewer.ScrollToVerticalOffset(offset);
            _remember+=()=>_offsets[page]=viewer.VerticalOffset;
        }
        if(animate&&!_preview&&SystemParameters.ClientAreaAnimation)
        {
            panel.BeginAnimation(OpacityProperty,new DoubleAnimation(.67,1,TimeSpan.FromMilliseconds(140)){FillBehavior=FillBehavior.Stop});
        }
        _tick?.Invoke();
    }
    public void BringBack()
    {
        if(_exiting||_preview)return;
        Show();
        if(WindowState==WindowState.Minimized) WindowState=WindowState.Normal;
        Activate();
        if(_dialog.Visibility!=Visibility.Visible)Focus();
    }
    void Keys(object sender,KeyEventArgs e)
    {
        var key=e.Key==Key.System?e.SystemKey:e.Key;
        if(key is Key.ImeProcessed or Key.DeadCharProcessed||_composing&&key is Key.Enter or Key.Escape)return;
        if(e.IsRepeat&&key==Key.Enter&&Keyboard.FocusedElement is ButtonBase){e.Handled=true;return;}
        if(HandleKey(new(key,Keyboard.Modifiers),e.IsRepeat,Keyboard.FocusedElement is TextBoxBase or PasswordBox))
            e.Handled=true;
    }
    void BeforeClose(object? sender,CancelEventArgs e)
    {
        if(_exiting)return;
        e.Cancel=true;
        if(C.Prefs.KeepInTray&&TrayReady)Hide();else Quit();
    }
    internal void EmergencyClose()
    {
        _exiting=true;
        if(_dialog.Visibility==Visibility.Visible)Dismiss(replacing:true);
        _recovery?.Cancel();
        StopEvents();
        try { if(C.Proxy.Active)C.Proxy.Restore(); } catch { }
        DisposeTray();
    }
    void PowerChanged(object sender,PowerModeChangedEventArgs args)
    {
        if(args.Mode==PowerModes.Resume&&!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(()=>{if(_ready&&!_exiting)C.Resumed();});
    }
    void StopEvents()
    {
        if(_watchingPower){SystemEvents.PowerModeChanged-=PowerChanged;_watchingPower=false;}
        _feedback?.Cancel();_feedback?.Dispose();_feedback=null;_feedbackTick=null;
        _globalKeys?.Dispose();_globalKeys=null;
        if(_watchingTheme){SystemEvents.UserPreferenceChanged-=ThemeChanged;_watchingTheme=false;}
        C.Changed-=SyncStatus;C.Changed-=RequestRedraw;C.TestProgress-=TestChanged;
        C.Tick-=ReadTick;C.Alert-=Notify;C.ChoiceChanged-=OnChoiceChanged;
        _timer.Stop();_maintenance.Stop();_toastTimer.Stop();
    }
    async void Quit()
    {
        if(_exiting)return;
        _exiting=true;
        if(_dialog.Visibility==Visibility.Visible)Dismiss(replacing:true);
        _recovery?.Cancel();
        StopEvents();
        _operation?.Cancel();_batchRefresh?.Cancel();_download?.Cancel();
        // Release routes and the proxy immediately, even if HTTP cancellation stalls.
        try { await C.DisposeAsync(); }
        catch(Exception e){MessageBox.Show(Journal.Friendly(e),"OneClash",MessageBoxButton.OK,MessageBoxImage.Warning);}
        DisposeTray();
        await TunService.StopIfIdle();
        if(_downloadTask is {IsCompleted:false} download)
            await Task.WhenAny(download,Task.Delay(TimeSpan.FromSeconds(2)));
        Application.Current.Shutdown();
    }
}
