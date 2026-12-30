using System.Windows.Media.Imaging;
using System.Windows.Shell;

namespace OneClash.UI;

internal enum LinkState { Idle, Linking, Online }

// Window.Icon accepts a frame with its original ICO decoder. This lets WPF
// pick the right HICON for both the taskbar and Alt+Tab, even after a DPI change.
internal static class StatusArt
{
    static readonly Dictionary<LinkState,BitmapFrame> Windows=[];
    static readonly Dictionary<LinkState,ImageSource> Badges=[];
    internal static LinkState Resolve(bool connected,bool starting,bool recovering)=>
        connected?LinkState.Online:starting||recovering?LinkState.Linking:LinkState.Idle;

    static Stream Open(LinkState state)
    {
        string name=state switch {LinkState.Online=>"OneClash", LinkState.Linking=>"Linking", _=>"Idle"};
        return Application.GetResourceStream(new Uri("pack://application:,,,/OneClash;component/Art/"+name+".ico"))!.Stream;
    }
    internal static BitmapFrame WindowIcon(LinkState state)
    {
        if(Windows.TryGetValue(state,out var prior))return prior;
        using var stream=Open(state);
        var decoder=new IconBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
        var frame=decoder.Frames.First(f=>f.PixelWidth==32);
        frame.Freeze();
        return Windows[state]=frame;
    }
    internal static System.Drawing.Icon TrayIcon(LinkState state,int pixels)
    {
        using var stream=Open(state);
        return new System.Drawing.Icon(stream,pixels,pixels);
    }
    // Grouped taskbar buttons can keep the pinned executable's primary
    // artwork. Mark only transient and idle states with a small matching pin.
    internal static ImageSource? Badge(LinkState state)
    {
        if(state==LinkState.Online)return null;
        if(Badges.TryGetValue(state,out var badge))return badge;
        var art=new DrawingGroup();
        using(var g=art.Open())
        {
            bool idle=state==LinkState.Idle;
            var shape=Geometry.Parse(idle
                ?"M 9,3 C 3.1,3.8 2.5,12.3 8.1,14.4 Q 13.8,16.2 15.1,10.1 C 10.5,11.8 7.1,7.6 9,3 Z"
                :"M 9,2.8 L 5.1,9.6 8.7,9.2 7.2,15.1 15,6.9 11,7.2 13.5,2.5 Z");
            var outline=new SolidColorBrush(Color.FromRgb(22,38,73));
            var fill=idle?Color.FromRgb(255,225,130):Color.FromRgb(255,133,88);
            g.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,16,16));
            g.PushTransform(new ScaleTransform(.72,.72,15,15));
            g.DrawGeometry(null,new Pen(Brushes.Ivory,2.7){LineJoin=PenLineJoin.Round},shape);
            g.DrawGeometry(new SolidColorBrush(fill),new Pen(outline,1.5){LineJoin=PenLineJoin.Round},shape);
            g.Pop();
        }
        art.Freeze();
        var image=new DrawingImage(art);image.Freeze();
        return Badges[state]=image;
    }
}

internal sealed partial class MainShell
{
    internal LinkState Status=>AccessView.Read(C).Mark;
    LinkState? _trayState;
    int _trayPixels;

    void SyncStatus()
    {
        if(_exiting)return;
        if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(DispatcherPriority.Normal,SyncStatus);return;}
        var state=Status;
        if(!_artUnavailable)
        {
            try { UpdateTaskbar(state); }
            catch(Exception error) when(!DesktopStartup.Probe && error is not OutOfMemoryException)
            {
                _artUnavailable=true;
                _markBrush.ImageSource=Ui.Bitmap("mark.png");
                C.Log.Add("任务栏图标不可用，已保留窗口标题。","warning");
            }
        }
        AnnounceConnection(state);
        UpdateNotification(state);
        _feedbackTick?.Invoke();
    }
    // The sidebar and tray popup may already be visible when a connection
    // changes. Share the current large frame, without adding event listeners.
    readonly ImageBrush _markBrush=new(){Stretch=Stretch.Uniform};
    internal FrameworkElement ConnectionMark(double size)
    {
        var mark=new System.Windows.Shapes.Rectangle{Fill=_markBrush,Width=size,Height=size};
        RenderOptions.SetBitmapScalingMode(mark,BitmapScalingMode.HighQuality);
        return mark;
    }
    bool _artUnavailable;
    void UpdateTaskbar(LinkState state)
    {
        var icon=StatusArt.WindowIcon(state);
        if(!ReferenceEquals(Icon,icon))
        {
            _markBrush.ImageSource=icon.Decoder!.Frames.First(f=>f.PixelWidth==256);
            Icon=icon;
            TaskbarItemInfo??=new TaskbarItemInfo();
            TaskbarItemInfo.Overlay=StatusArt.Badge(state);
        }
    }
    void UpdateNotification(LinkState state)
    {
        var view=AccessView.Read(C);
        string label=state==LinkState.Online?(C.Prefs.Transport==Transport.Local?"仅本地端口已开启":view.Title)+" · "+Ui.RouteName(C.Prefs.Mode):
            C.Active==null?C.IdleState+" · "+view.Title:C.Testing?view.Title+" · 测速中":view.Title;
        string title="OneClash · "+label;
        if(!_artUnavailable&&TaskbarItemInfo!=null&&TaskbarItemInfo.Description!=title)TaskbarItemInfo.Description=title;
        if(_artUnavailable&&Title!=title)Title=title;
        if(_tray==null)return;
        int pixels=Forms.SystemInformation.SmallIconSize.Width;
        if(_trayState!=state||pixels!=_trayPixels)
        {
            var next=StatusArt.TrayIcon(state,pixels);
            try {_tray.Icon=next;}
            catch {next.Dispose();throw;}
            _appIcon?.Dispose();
            _appIcon=next;_trayState=state;_trayPixels=pixels;
        }
        string? node=state==LinkState.Online?C.Catalog.CurrentNode(C.Prefs.Mode):null;
        var sample=state==LinkState.Online?C.History.LastOrDefault():null;
        var speed=sample==null?"":$"\n↓ {Ui.Size(sample.Down,true)}   ↑ {Ui.Size(sample.Up,true)}";
        string text=Ui.Limit(title+(string.IsNullOrEmpty(node)?"":"\n"+Ui.Limit(node,42))+speed,120);
        if(_tray.Text!=text)_tray.Text=text;
    }
}
