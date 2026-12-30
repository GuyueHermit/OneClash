using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Automation;
using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    Forms.NotifyIcon? _tray;
    System.Drawing.Icon? _appIcon;
    Window? _flyout;
    Action? _trayReadout;
    Func<bool>? _trayBack;

    internal Forms.NotifyIcon SetupTray()
    {
        if(_tray!=null)return _tray;
        _tray=new Forms.NotifyIcon();
        SyncStatus();
        _tray.MouseClick+=(_,e)=>
        {
            if(_exiting)return;
            if(e.Button==Forms.MouseButtons.Left)BringBack();
            if(e.Button==Forms.MouseButtons.Right)Dispatcher.BeginInvoke(DispatcherPriority.Input,OpenTray);
        };
        _tray.BalloonTipClicked+=(_,_)=>BringBack();
        return _tray;
    }

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int cx,int cy,uint flags);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    internal static (int X,int Y) TrayAnchor(System.Drawing.Rectangle area,System.Drawing.Point cursor,int w,int h,int inset)
    {
        int x=cursor.X-w+inset;
        int y=cursor.Y-h+inset;
        if(x<area.Left&&cursor.X+w-inset<=area.Right)x=cursor.X-inset;
        if(y<area.Top&&cursor.Y+h-inset<=area.Bottom)y=cursor.Y-inset;
        return (Math.Clamp(x,area.Left,Math.Max(area.Left,area.Right-w)),Math.Clamp(y,area.Top,Math.Max(area.Top,area.Bottom-h)));
    }
    void OpenTray()
    {
        if(_exiting)return;
        if(_flyout!=null){_flyout.Close();return;}
        var cursor=Forms.Cursor.Position;
        var area=Forms.Screen.FromPoint(cursor).WorkingArea;
        var popup=_flyout=new Window
        {
            Title="OneClash · 快捷面板",ShowInTaskbar=false,ShowActivated=true,Topmost=true,
            WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,AllowsTransparency=true,
            Background=Brushes.Transparent,SizeToContent=SizeToContent.WidthAndHeight,WindowStartupLocation=WindowStartupLocation.Manual,
            FontFamily=Ui.Font,UseLayoutRounding=true,SnapsToDevicePixels=true,Opacity=0
        };
        var ui=TrayPanel(()=>popup.Close());
        popup.Content=ui;
        popup.Closed+=(_,_)=>{if(_flyout==popup){_flyout=null;_trayReadout=null;_trayBack=null;}};
        popup.PreviewKeyDown+=(_,e)=>
        {
            if(!CancelKey(new(e.Key==Key.System?e.SystemKey:e.Key,Keyboard.Modifiers)))return;
            e.Handled=true;
            if(!e.IsRepeat&&_trayBack?.Invoke()!=true)popup.Close();
        };
        popup.Deactivated+=(_,_)=>{if(popup.IsVisible)popup.Close();};
        popup.MouseDown+=(_,e)=>{if(e.OriginalSource==popup)popup.Close();};
        void Position()
        {
            if(!popup.IsVisible)return;
            var dpi=VisualTreeHelper.GetDpi(popup);
            area=Forms.Screen.FromPoint(cursor).WorkingArea;
            ui.MaxHeight=Math.Max(230,area.Height/dpi.DpiScaleY-4);
            ui.MaxWidth=Math.Max(260,area.Width/dpi.DpiScaleX-4);
            var corner=TrayAnchor(area,cursor,(int)Math.Ceiling(popup.ActualWidth*dpi.DpiScaleX),(int)Math.Ceiling(popup.ActualHeight*dpi.DpiScaleY),(int)(15*dpi.DpiScaleX));
            SetWindowPos(new WindowInteropHelper(popup).Handle,IntPtr.Zero,corner.X,corner.Y,0,0,0x0015);
        }
        popup.DpiChanged+=(_,_)=>popup.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,Position);
        popup.SizeChanged+=(_,_)=>Position();
        popup.Loaded+=(_,_)=>
        {
            Position();popup.Opacity=1;
            SetForegroundWindow(new WindowInteropHelper(popup).Handle);
            popup.Activate();
            popup.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        };
        try {popup.Show();}
        catch {popup.Close();_flyout=null;throw;}
    }

    internal FrameworkElement TrayPanel(Action close,int start=0)
    {
        if(Covered)return CoveredTray(close);
        var outer=new Grid{Width=349};
        FocusManager.SetIsFocusScope(outer,true);
        var holder=new Border();
        var pane=Scroll(holder);
        pane.MaxHeight=396;
        var hero=new Grid{Height=98};
        hero.Children.Add(new Breeze{Mini=true,Radius=13,Compact=true});
        var powerSlot=new Border{Width=50,Height=50};
        var status=T("",16,"Title",true);
        var subtitle=T("",13,"HeroSub");
        void Finish(Action act){close();act();}
        var info=Click(VStack(status,subtitle.M(top:4)).At(Horizontal.Stretch),()=>Finish(BringBack),tip:"打开 OneClash");
        hero.Children.Add(Columns("50 *",powerSlot,info.M(left:10)).M(12,0,98));
        int page=-1;
        bool closed=false;
        var version=C.StopVersion;
        var state=C.State;
        var current=C.Catalog;
        var operation=C.Runtime;
        AccessView? previous=null;
        Button Entry(string text,string glyph,Action act,string? value=null,bool next=false,bool selected=false,
            string? hint=null,string? id=null,string? detail=null)
        {
            bool issue=glyph=="info"&&detail!=null;
            string ink=issue?"Warn":selected?"Accent":"Ink";
            var title=id?.StartsWith("member.")==true||id?.StartsWith("profile.")==true?LineName(text,14,ink,selected):T(text,14,ink,selected);
            var description=detail==null?null:(issue?P(detail,13,"Warn"):T(detail,13,"Sub")).M(top:2);
            FrameworkElement label=description==null?title:VStack(title,description).At(Horizontal.Stretch);
            var field=value==null?null:(next&&glyph is "nodes" or "link"?LineName(value,13,"Sub"):T(value,13,"Sub")).M(left:8);
            if(field!=null)field.MaxWidth=124;
            var item=Columns("auto * auto auto",Icon(glyph,19,selected?"Accent":"Sub",fill:glyph=="star").M(right:10),
                label,field,selected?Icon("check",16,"Accent").M(left:8):next?Icon("chevron",15,"Sub").M(left:8):null);
            var button=Click(item,act,issue?"Peach":selected?"Selected":"Clear",height:issue?double.NaN:detail==null?40:52,
                padding:Pad(10,issue?8:0),tip:hint);
            Identify(button,"tray."+(id??glyph),text);
            AutomationProperties.SetItemStatus(button,selected?"已选中":value??"");
            AutomationProperties.SetHelpText(button,hint??detail??"");
            return button;
        }
        void FocusEntry(Button? target)
        {
            if(target==null)return;
            FocusManager.SetFocusedElement(outer,target);
            Dispatcher.BeginInvoke(DispatcherPriority.Input,()=>
            {
                if(outer.IsVisible&&outer.IsAncestorOf(target)&&target.IsEnabled)
                {
                    target.Focus();target.BringIntoView();
                }
            });
        }
        void PageInto(int next,bool refresh=false)
        {
            int origin=page;
            page=next;
            var offset=pane.VerticalOffset;
            string? focus=refresh&&FocusManager.GetFocusedElement(outer) is Button old?AutomationProperties.GetAutomationId(old):null;
            var rows=VStack();
            Button? fallback=null;
            var owner=C.State;
            var runtime=C.Runtime;
            var ticket=C.StopVersion;
            var scope=C.Samples;
            void Apply(Action action,string? node=null)
            {
                if(closed)return;
                if(owner!=C.State||ticket!=C.StopVersion||runtime!=C.Runtime||!scope.Matches(C)||
                    node!=null&&!scope.Matches(C,node))
                {
                    Finish(()=>{BringBack();Notify("订阅、节点或连接已变化，请重新选择。",true);});return;
                }
                Finish(action);
            }
            if(page==0)
            {
                rows.Children.Add(Segment(Modes,C.Prefs.Mode,m=>Apply(()=>SelectMode(m)),40).M(2,0,2,6));
                Button Branch(int to,string name,string icon,string value,string? detail=null)
                {
                    var entry=Entry(name,icon,()=>PageInto(to),value,true,
                        hint:(detail==null?"":detail+" · ")+value,id:"open."+to,detail:detail);
                    rows.Children.Add(entry);
                    if(origin==to)fallback=entry;
                    return entry;
                }
                Branch(1,"接入方式","device",Client.Describe(C.Prefs.Transport));
                if(C.Active is {} p)
                {
                    var route=Route();
                    if(route.Affected.Count>0)
                        rows.Children.Add(Entry("重选节点","info",()=>Apply(()=>{BringBack();RepairChoice();}),null,true,
                            hint:route.Warning(C.Connected),detail:route.Warning(C.Connected,actionInTitle:true)));
                    Branch(2,"代理节点","nodes",route.Choice,route.Label);
                    Branch(3,p.Remote?"当前订阅":"当前配置","link",p.Title);
                }
                else rows.Children.Add(Entry("添加订阅","add",()=>Finish(()=>{BringBack();ProfileDialog();}),next:true));
                rows.Children.Add(Line().M(10,6,10,6));
                if(C.State.Profiles.Any(x=>x.Remote))
                {
                    var refreshAction=BindRefreshAll();
                    rows.Children.Add(Entry(_batchRefresh==null?"更新全部订阅":BatchAction,"refresh",()=>Finish(refreshAction)));
                }
                rows.Children.Add(Entry(C.Connected?"复制 HTTP 地址":"复制预设 HTTP 地址","copy",()=>Finish(()=>CopyAddress()),MixedAddress("主机和端口")));
                rows.Children.Add(Entry("运行诊断","diagnostics",()=>Finish(()=>{BringBack();Diagnostics();})));
            }
            else
            {
                fallback=Entry(page switch{1=>"接入方式",2=>"切换节点",_=>"切换配置"},"back",()=>PageInto(0),"返回",hint:"返回快捷面板");
                AutomationProperties.SetName(fallback,"返回快捷面板");
                rows.Children.Add(fallback);rows.Children.Add(Line().M(9,2,9,6));
                if(page==1)
                {
                    foreach(var mode in Transports)
                        rows.Children.Add(Entry(mode.Label,mode.Key==Transport.Tun?"shield":mode.Key==Transport.SystemProxy?"nodes":"terminal",
                            ()=>Apply(()=>{if(C.Connected)BringBack();SelectTransport(mode.Key);}),selected:mode.Key==C.Prefs.Transport));
                }
                if(page==2)
                {
                    var route=Route();
                    if(C.Active is {} prof&&C.Prefs.Mode!=Routing.Direct&&
                        C.Catalog.PreferredGroup(C.Prefs.Mode) is {} group&&C.Catalog.Nodes.TryGetValue(group,out var g)&&!g.Hidden&&g.Selectable)
                    {
                        rows.Children.Add(T(route.Label,13,"Sub").Tip(route.Label).M(10,2,10,6));
                        if(g.Automatic&&prof.Selection.ContainsKey(group))
                            rows.Children.Add(Entry("恢复自动","refresh",()=>Apply(()=>Run(t=>C.Choose(group,"",t)))));
                        bool held=C.Catalog.IsHeld(g,prof);
                        bool Star(string name)=>prof.Stars.Contains(C.Catalog.StoreKey(name));
                        int i=0;
                        int total=g.Members.Distinct().Count();
                        if(total>24)rows.Children.Add(T($"显示 24 / {total} · 当前与收藏优先",12,"Muted").M(10,2,10,6));
                        foreach(var n in g.Members.Distinct().OrderByDescending(name=>!held&&name==g.Now).ThenByDescending(Star).Take(24))
                            rows.Children.Add(Entry(n,Star(n)?"star":"nodes",()=>Apply(()=>SelectNode(group,n),n),
                                C.Delay(n) is {} latency?Ping(latency):null,selected:!held&&g.Now==n,hint:n,id:"member."+i++));
                    }
                    else rows.Children.Add(P(C.Prefs.Mode==Routing.Direct?"直连模式 · 流量不经代理":"此组无法在托盘中手选。",13,"Sub").M(10,6,10,10));
                    rows.Children.Add(Entry("查看所有节点","list",()=>Finish(()=>{BringBack();GoNodes();}),next:true));
                }
                if(page==3)
                {
                    int i=0;
                    if(C.State.Profiles.Count>30)rows.Children.Add(T($"显示 30 / {C.State.Profiles.Count} 份配置",12,"Muted").M(10,2,10,6));
                    foreach(var p in C.State.Profiles.OrderByDescending(x=>x.Id==C.Active?.Id).Take(30))
                        rows.Children.Add(Entry(p.Title,p.Remote?"link":"folder",()=>Apply(()=>
                        {
                            if(C.Active?.Id!=p.Id)Run(t=>ApplySwitch(ct=>C.Use(p.Id,ct),t),"正在切换配置");
                        }),selected:p.Id==C.Active?.Id,hint:p.Title,id:"profile."+i++));
                    rows.Children.Add(Entry("订阅管理","list",()=>Finish(()=>{BringBack();Go(Section.Profiles);}),next:true));
                }
            }
            holder.Child=rows;
            pane.ScrollToVerticalOffset(refresh?offset:0);
            var prior=focus==null?null:rows.Children.OfType<Button>().FirstOrDefault(b=>AutomationProperties.GetAutomationId(b)==focus);
            FocusEntry(prior??fallback);
        }
        _trayBack=()=>{
            if(page==0)return false;
            PageInto(0);return true;
        };
        _trayReadout=()=>
        {
            if(closed)return;
            var view=AccessView.Read(C);
            status.Text=view.Title;
            subtitle.Text=C.Connected&&C.StartedAt is {} t?Duration(DisplayNow-t):
                view.Power is PowerAction.Cancel or PowerAction.Wait?view.Action:"";
            subtitle.Visibility=subtitle.Text.Length==0||subtitle.Text==status.Text?Visibility.Collapsed:Visibility.Visible;
            info.Tip(view.Title+" · "+view.Scope+" · 打开 OneClash");
            if(outer.IsMouseCaptureWithin||outer.IsStylusCaptureWithin||
                outer.IsKeyboardFocusWithin&&Keyboard.FocusedElement is ButtonBase {IsPressed:true})return;
            bool identity=state!=C.State||operation!=C.Runtime||version!=C.StopVersion;
            if(previous!=view||identity)
            {
                var action=BindPower(view);
                var power=PowerCircle(()=>Finish(()=>{if(C.Active==null)BringBack();action();}),view.Action,C.Connected,50);
                Available(power,view.Power!=PowerAction.Wait,view.Busy);
                bool focused=powerSlot.IsKeyboardFocusWithin;
                powerSlot.Child=power;
                if(focused&&power is Viewbox {Child:Button button})FocusEntry(button);
            }
            bool redraw=identity||!SameDirectory(current,C.Catalog)||previous!=view;
            current=C.Catalog;state=C.State;operation=C.Runtime;version=C.StopVersion;previous=view;
            if(page<0)PageInto(start);
            else if(redraw)PageInto(page,true);
        };
        _trayReadout();
        var bottom=Columns("auto * auto auto auto",
            Click(HStack(ConnectionMark(22).M(right:8),T("OneClash",14,"Ink",true)),
                ()=>Finish(BringBack),height:36,padding:Pad(6),tip:"打开 OneClash"),
            null,Identify(IBtn("adjust","设置",()=>Finish(()=>{BringBack();Go(Section.Settings);}),iconSize:20),"tray.adjust"),
            Line(true).M(12,6,10,6),Btn("退出",()=>Finish(Quit),"exit","danger",36,9).Tip("退出 OneClash"));
        var panel=Card(Rows("auto * auto auto",hero.M(bottom:12),pane,Line().M(8,8,8,8),bottom),new Thickness(12),18);
        panel.Effect=Shadow();
        outer.Children.Add(panel.M(16,16,16,16));
        outer.Unloaded+=(_,_)=>closed=true;
        return outer;
    }

    void UpdateTrayText()
    {
        _trayReadout?.Invoke();
        SyncStatus();
    }
    internal void DisposeTray()
    {
        C.Changed-=SyncStatus;
        _flyout?.Close();_trayReadout=null;_trayBack=null;
        if(_tray!=null)
        {
            _tray.Visible=false;_tray.Dispose();_tray=null;
        }
        _appIcon?.Dispose();_appIcon=null;
    }
}
