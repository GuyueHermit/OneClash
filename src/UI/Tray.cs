using System.Runtime.InteropServices;
using System.Windows.Interop;
using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    Forms.NotifyIcon? _tray;
    System.Drawing.Icon? _appIcon;
    Window? _flyout;
    Action? _trayReadout;

    void SetupTray()
    {
        using var stream=Application.GetResourceStream(new Uri("pack://application:,,,/OneClash;component/Art/OneClash.ico"))!.Stream;
        _appIcon=new System.Drawing.Icon(stream,32,32);
        _tray=new Forms.NotifyIcon{Icon=_appIcon,Text="OneClash",Visible=true};
        _tray.MouseClick+=(_,e)=>
        {
            if(_exiting)return;
            if(e.Button==Forms.MouseButtons.Left)BringBack();
            if(e.Button==Forms.MouseButtons.Right)Dispatcher.BeginInvoke(DispatcherPriority.Input,OpenTray);
        };
        _tray.BalloonTipClicked+=(_,_)=>BringBack();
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
        popup.Closed+=(_,_)=>{if(_flyout==popup){_flyout=null;_trayReadout=null;}};
        popup.PreviewKeyDown+=(_,e)=>{if(CancelKey(new(e.Key==Key.System?e.SystemKey:e.Key,Keyboard.Modifiers))){e.Handled=true;popup.Close();}};
        popup.Deactivated+=(_,_)=>{if(popup.IsVisible)popup.Close();};
        popup.MouseDown+=(_,e)=>{if(e.OriginalSource==popup)popup.Close();};
        void Position()
        {
            if(!popup.IsVisible)return;
            var dpi=VisualTreeHelper.GetDpi(popup);
            ui.MaxHeight=Math.Max(230,area.Height/dpi.DpiScaleY-4);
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
        var holder=new Border();
        var body=new Grid{Width=317};
        var hero=new Grid{Height=102};
        hero.Children.Add(new Breeze{Mini=true,Radius=13});
        string title=C.Recovering?"取消重连":C.Connected?"断开连接":C.Active==null?"添加订阅":"开始连接";
        var subtitle=T("",12.3,"HeroSub");
        void Finish(Action act){close();act();}
        var power=PowerCircle(()=>Finish(()=>{if(C.Active==null)BringBack();ToggleConnection();}),title,C.Connected,55);
        _trayReadout=()=>subtitle.Text=C.Connected&&C.StartedAt is {} t?Duration(DateTimeOffset.Now-t):Client.Describe(C.Prefs.Transport);
        _trayReadout();
        var status=T(C.Connected?(C.Prefs.Transport==Transport.Local?"本地代理":"已连接"):C.Recovering?"重连中":"未连接",18,"Ink",true);
        var details=Click(VStack(status,subtitle.M(top:4)).At(),()=>Finish(BringBack),tip:"打开 OneClash");
        hero.Children.Add(HStack(power,details.M(left:10)).M(left:13));
        Button Entry(string text,string glyph,Action act,string? value=null,bool next=false,bool selected=false,string? hint=null)
        {
            string ink=selected?"Accent":"Ink";
            var item=Columns("auto * auto auto",Icon(glyph,21,selected?"Accent":"Sub",fill:glyph=="star").M(right:12),T(text,13.7,ink,selected),
                value==null?null:T(value,12.6,"Muted").M(left:9),
                selected?Icon("check",16,"Accent").M(left:8):next?Icon("chevron",14,"Muted").M(left:8):null);
            if(value!=null&&item.Children[2] is TextBlock val)val.MaxWidth=129;
            var button=Click(item,act,selected?"Selected":"Clear",height:39,padding:Pad(11),tip:hint);
            System.Windows.Automation.AutomationProperties.SetName(button,text);
            return button;
        }
        void PageInto(int page)
        {
            if(page==0)
            {
                var rows=VStack(Segment(Modes,C.Prefs.Mode,m=>Finish(()=>SelectMode(m)),37).M(2,0,2,9),
                    Entry("接入方式","device",()=>PageInto(1),Client.Describe(C.Prefs.Transport),true));
                if(C.Active is {} p)
                {
                    var current=C.Catalog.CurrentNode(C.Prefs.Mode)??"查看节点";
                    rows.Children.Add(Entry("代理节点","nodes",()=>PageInto(2),current,true,hint:current));
                    rows.Children.Add(Entry(p.Remote?"当前订阅":"当前配置","link",()=>PageInto(3),p.Title,true,hint:p.Title));
                }
                else rows.Children.Add(Entry("添加订阅","link",()=>Finish(()=>{BringBack();ProfileDialog();}),"导入配置",true));
                rows.Children.Add(Line().M(10,6,10,6));
                if(C.State.Profiles.Any(x=>x.Remote))
                    rows.Children.Add(Entry("更新全部订阅","refresh",()=>Finish(RefreshAll)));
                rows.Children.Add(Entry("复制代理地址","copy",()=>Finish(()=>Copy("http://127.0.0.1:"+C.Prefs.Port)),"127.0.0.1:"+C.Prefs.Port));
                holder.Child=rows;
                return;
            }
            var all=VStack();
            var back=Entry(page switch{1=>"接入方式",2=>"切换节点",_=>"切换配置"},"back",()=>PageInto(0),"返回");
            all.Children.Add(back);all.Children.Add(Line().M(9,2,9,6));
            if(page==1)
            {
                foreach(var mode in Transports)
                    all.Children.Add(Entry(mode.Label,mode.Key==Transport.Tun?"shield":mode.Key==Transport.SystemProxy?"nodes":"terminal",
                        ()=>Finish(()=>{if(C.Connected)BringBack();SelectTransport(mode.Key);}),selected:mode.Key==C.Prefs.Transport));
            }
            if(page==2)
            {
                if(C.Active is {} prof && C.Catalog.PreferredGroup(C.Prefs.Mode) is {} group &&
                   C.Catalog.Nodes.TryGetValue(group,out var g)&&g.Selectable)
                {
                    foreach(var n in g.Members.OrderByDescending(prof.Stars.Contains).Take(24))
                        all.Children.Add(Entry(n,prof.Stars.Contains(n)?"star":"nodes",()=>Finish(()=>Run(t=>C.Choose(group,n,t))),
                            C.Delay(n) is {} latency?Ping(latency):null,selected:g.Now==n,hint:n));
                }
                all.Children.Add(Entry("查看所有节点","list",()=>Finish(()=>{BringBack();GoNodes();}),next:true));
            }
            if(page==3)
            {
                foreach(var p in C.State.Profiles.Take(30))
                    all.Children.Add(Entry(p.Title,p.Remote?"link":"folder",()=>Finish(()=>Run(t=>C.Use(p.Id,t),"正在切换配置")),selected:p.Id==C.Active?.Id,hint:p.Title));
                all.Children.Add(Entry("订阅管理","list",()=>Finish(()=>{BringBack();Go(Section.Profiles);}),next:true));
            }
            holder.Child=all;
            if(!_preview)Dispatcher.BeginInvoke(DispatcherPriority.Input,()=>back.Focus());
        }
        PageInto(start);
        var bottom=Columns("auto * auto auto",
            Click(HStack(new Image{Source=Bitmap("mark.png"),Width=22,Height=22}.M(right:8),T("OneClash",14.5,"Ink",true)),
                ()=>Finish(BringBack),height:34,padding:Pad(7),tip:"打开 OneClash"),
            null,IBtn("adjust","设置",()=>Finish(()=>{BringBack();Go(Section.Settings);}),iconSize:21),
            IBtn("exit","退出 OneClash",()=>Finish(Quit),"Bad",iconSize:18).M(left:4));
        var pane=Scroll(holder);pane.MaxHeight=292;
        var panel=Card(Rows("auto * auto auto",hero.M(bottom:12),pane,Line().M(8,6,8,6),bottom),new Thickness(11),19);
        panel.Effect=Shadow();
        body.Children.Add(panel);
        var outer=new Grid{Width=349};
        outer.Children.Add(body.M(16,16,16,16));
        return outer;
    }

    void UpdateTrayText()
    {
        _trayReadout?.Invoke();
        if(_tray==null)return;
        string status=C.Connected?Client.Describe(C.Prefs.Transport)+" · "+Ui.RouteName(C.Prefs.Mode):"未连接";
        var node=C.Connected?C.Catalog.CurrentNode(C.Prefs.Mode):"";
        var sample=C.History.LastOrDefault();
        var speed=sample==null?"":$"\n↓ {Ui.Size(sample.Down,true)}   ↑ {Ui.Size(sample.Up,true)}";
        _tray.Text=Ui.Limit("OneClash · "+status+(string.IsNullOrEmpty(node)?"":"\n"+Ui.Limit(node,42))+speed,120);
    }
    void DisposeTray()
    {
        _flyout?.Close();
        if(_tray!=null)
        {
            _tray.Visible=false;_tray.Dispose();_tray=null;
        }
        _appIcon?.Dispose();_appIcon=null;
    }
}
