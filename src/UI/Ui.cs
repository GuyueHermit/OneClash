using System.Windows.Automation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace OneClash.UI;

internal static partial class Ui
{
    static readonly FontFamily BodyFace=new(new Uri("pack://application:,,,/OneClash;component/Art/fonts/"),
        "./#KN Maiyuan, ./#OneClash Pebble, Microsoft YaHei UI, Segoe UI Emoji, Segoe UI");
    public static FontFamily Font=>SystemLettering?SystemFace:BodyFace;
    static readonly FontFamily SystemFace=new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI, Segoe UI Emoji");
    public static FontFamily Mono=>SystemLettering?CodeFace:BodyFace;
    static readonly FontFamily CodeFace=new("Cascadia Mono, Consolas, Microsoft YaHei UI");
    public static bool Dark {get;private set;}
    static readonly Dictionary<string,SolidColorBrush> Cached=new();
    public static bool SystemDark()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is int i&&i==0; }
        catch {return false;}
    }
    public static void Palette(Appearance theme)
    {
        Dark=theme==Appearance.Dark||theme==Appearance.Auto&&SystemDark();
        void Set(string name,string light,string dark)
        {
            var ink=new SolidColorBrush((Color)ColorConverter.ConvertFromString("#"+(Dark?dark:light)));
            ink.Freeze();
            Cached[name]=ink;Application.Current.Resources[name]=ink;
        }
        foreach(var tone in Sheet.Value.Element("interface")!.Elements("tone"))
            Set(tone.Attribute("name")!.Value,tone.Attribute("day")!.Value[1..],tone.Attribute("night")!.Value[1..]);
        Set("Clear","00000000","00000000");Set("Over","10006E67","1664E1CA");Set("Shade","57193036","99050F12");
    }
    public static SolidColorBrush B(string key)
    {
        if(Cached.TryGetValue(key,out var ink))return ink;
        var result=new SolidColorBrush((Color)ColorConverter.ConvertFromString(key));
        result.Freeze(); return Cached[key]=result;
    }
    public static SolidColorBrush Tint(string key,double opacity)
    {
        var b=B(key).Clone(); b.Opacity=opacity;return b;
    }
    public static LinearGradientBrush Gradient(string left,string right,double angle=0)=>new(B(left).Color,B(right).Color,angle);
    public static Thickness Pad(double x=0,double y=0)=>new(x,y,x,y);
    public static T M<T>(this T obj,double left=0,double top=0,double right=0,double bottom=0) where T:FrameworkElement
    {obj.Margin=new Thickness(left,top,right,bottom);return obj;}
    public static T At<T>(this T obj,Horizontal h=Horizontal.Left,Vertical v=Vertical.Center) where T:FrameworkElement
    {obj.HorizontalAlignment=h;obj.VerticalAlignment=v;return obj;}
    public static T Tip<T>(this T obj,string? tip) where T:FrameworkElement
    {
        if(tip!=null&&tip.Length>0)
        {
            obj.ToolTip=tip;
            ToolTipService.SetInitialShowDelay(obj,450);
            ToolTipService.SetShowDuration(obj,10000);
            AutomationProperties.SetName(obj,tip);
        }
        return obj;
    }
    public static T Span<T>(this T obj,int cols=1,int rows=1) where T:FrameworkElement
    {Grid.SetColumnSpan(obj,cols);Grid.SetRowSpan(obj,rows);return obj;}
    // The bundled handwriting has one weight. WPF's simulated bold fills the
    // gaps in small glyphs, so use size for emphasis and keep the original ink.
    public static TextBlock T(string value,double size=14,string color="Ink",bool bold=false)=>new()
    {
        Text=value,FontFamily=Font,Foreground=B(color),
        FontSize=SystemLettering?Math.Max(13,size):Math.Max(bold?16:15,Math.Ceiling(size)),
        FontWeight=SystemLettering&&bold?FontWeights.SemiBold:FontWeights.Normal,
        VerticalAlignment=Vertical.Center,
        TextTrimming=TextTrimming.CharacterEllipsis
    };
    public static TextBlock P(string value,double size=13,string color="Sub")
    {
        var t=T(value,size,color);
        t.TextWrapping=TextWrapping.Wrap;t.LineHeight=Math.Round(size*1.64);
        t.TextTrimming=TextTrimming.None;
        return t;
    }
    public static TextBlock Label(string s)=>T(s,12.5,"Sub",true).M(bottom:7);
    static GridLength Len(string text)
    {
        if(text=="auto")return GridLength.Auto;
        if(text.EndsWith('*'))return new(text=="*"?1:double.Parse(text[..^1],CultureInfo.InvariantCulture),GridUnitType.Star);
        return new(double.Parse(text,CultureInfo.InvariantCulture));
    }
    public static Grid Columns(string widths, params UIElement?[] elements)
    {
        var grid=new Grid();
        foreach(string s in widths.Split(' ',StringSplitOptions.RemoveEmptyEntries))grid.ColumnDefinitions.Add(new(){Width=Len(s)});
        int i=0;
        foreach(var el in elements)
        {
            if(el!=null){Grid.SetColumn(el,i);grid.Children.Add(el);}
            i++;
        }
        return grid;
    }
    public static Grid Rows(string heights,params UIElement?[] elements)
    {
        var grid=new Grid();
        foreach(string s in heights.Split(' ',StringSplitOptions.RemoveEmptyEntries))grid.RowDefinitions.Add(new(){Height=Len(s)});
        int i=0;
        foreach(var el in elements)
        {
            if(el!=null){Grid.SetRow(el,i);grid.Children.Add(el);}
            i++;
        }
        return grid;
    }
    public static StackPanel VStack(params UIElement?[] elements)
    {
        var s=new StackPanel();
        foreach(var x in elements)if(x!=null)s.Children.Add(x);
        return s;
    }
    public static StackPanel HStack(params UIElement?[] elements)
    {
        var s=VStack(elements);s.Orientation=Orientation.Horizontal;s.VerticalAlignment=Vertical.Center;
        return s;
    }
    public static Border Box(UIElement child,string bg="Card",double radius=13,Thickness? padding=null,string? border=null)
        =>new(){Child=child,Background=B(bg),CornerRadius=new(radius),Padding=padding??new(),
            BorderBrush=border==null?null:B(border),BorderThickness=new(border==null?0:1)};
    public static Border Card(UIElement child,Thickness? padding=null,double radius=16)
        =>Box(child,"Card",radius,padding??new Thickness(20),"Edge");
    public static Border Line(bool v=false)=>new() {
        Width=v?1:double.NaN,Height=v?double.NaN:1,Background=B("Line"),SnapsToDevicePixels=true };
    public static Border Tile(string icon,string fg="Accent",string bg="Selected",double size=38,double iconSize=19)
    {
        var x=Box(Icon(icon,iconSize,fg),bg,Math.Round(size*.33));
        x.Width=x.Height=size;
        return x.At(Horizontal.Center);
    }
    public static Border Badge(string text,string fg="Accent",string bg="Selected")=>Box(T(text,11.8,fg,true),bg,7,Pad(8,3)).At();
    public static ScrollViewer Scroll(UIElement content)=>new() {
        Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
        PanningMode=PanningMode.VerticalOnly, CanContentScroll=false, IsDeferredScrollingEnabled=false
    };

    public static Button Click(UIElement content, Action action, string bg="Clear",string? border=null,
        double radius=9,double height=double.NaN,Thickness? padding=null,string? tip=null)
    {
        var b=new Button { Content=content,MinHeight=32,MinWidth=32,Background=B(bg),BorderBrush=border==null?null:B(border),
            BorderThickness=new(border==null?0:1),Padding=padding??new Thickness(0),Height=height,
            HorizontalContentAlignment=Horizontal.Stretch,VerticalContentAlignment=Vertical.Stretch,Tag=new CornerRadius(radius) };
        b.Click+=(_,_)=>action();
        b.MouseEnter+=HoverMotion;b.MouseLeave+=HoverMotion;
        return b.Tip(tip);
    }
    static void HoverMotion(object sender,MouseEventArgs args)
    {
        if(sender is not Button b||!SystemParameters.ClientAreaAnimation||!b.IsVisible||
            b.Template?.FindName("Over",b) is not Border over)return;
        over.BeginAnimation(UIElement.OpacityProperty,new System.Windows.Media.Animation.DoubleAnimation(
            b.IsMouseOver?0:1,b.IsMouseOver?1:0,TimeSpan.FromMilliseconds(120))
            {FillBehavior=System.Windows.Media.Animation.FillBehavior.Stop});
    }
    public static Button Btn(string label,Action onClick,string? icon=null,string style="outline",double height=37,double inset=14,
        UIElement? suffix=null)
    {
        var fg=style switch {
            "primary"=>"OnSolid","soft" or "link"=>"Accent","danger"=>"Bad","white"=>"Ink",_=>"Sub"
        };
        bool painted=style is not ("ghost" or "link");
        var row=HStack(icon==null?null:Icon(icon,painted?18:17,fg).M(right:7),ControlText(label,14,fg,style is "primary" or "danger",boldFallback:true),suffix).At(Horizontal.Center);
        var b=painted?Click(Painted(row,style,new Thickness(inset,0,inset,style=="primary"?1:0)),onClick,radius:12,height:height)
            :Click(row,onClick,radius:10,height:height,padding:Pad(inset));
        AutomationProperties.SetName(b,label);
        return b;
    }
    public static void Available(FrameworkElement control,bool enabled,string reason)
    {
        if(control.IsEnabled!=enabled||!enabled&&control.ReadLocalValue(UIElement.IsEnabledProperty)==DependencyProperty.UnsetValue)
            control.IsEnabled=enabled;
        string help=enabled?"":reason;
        if(AutomationProperties.GetHelpText(control)!=help)AutomationProperties.SetHelpText(control,help);
        if(!enabled)ToolTipService.SetShowOnDisabled(control,true);
    }
    public static Button IBtn(string name,string tip,Action onClick,string fg="Sub",double size=34,double iconSize=17,bool filled=false)
    {
        size=Math.Max(32,size);
        var b=Click(Icon(name,iconSize,fg,fill:filled).At(Horizontal.Center),onClick,height:size,tip:tip,radius:9);
        b.Width=size;return b;
    }
    public static Grid Segment<TValue>(IEnumerable<(string Label,TValue Key)> list,TValue current,Action<TValue> action,double height=36,string? id=null)
    {
        var options=list.ToList();
        var root=new Grid {Height=Math.Max(38,height)};
        root.Children.Add(Box(new Grid(),"Well",10));
        var buttons=new Grid {Margin=new(3)};
        int i=0;
        foreach(var option in options)
        {
            bool on=Equals(option.Key,current);
            var text=ControlText(option.Label,13,on?"Accent":"Sub",on).At(Horizontal.Center);
            var button=Click(on?Painted(text.M(bottom:2),"tab"):text,()=>action(option.Key),radius:9);
            AutomationProperties.SetName(button,option.Label+(on?"，已选中":""));
            AutomationProperties.SetItemStatus(button,on?"已选中":"未选中");
            if(id!=null)AutomationProperties.SetAutomationId(button,id+"."+option.Key);
            buttons.ColumnDefinitions.Add(new(){Width=new(1,GridUnitType.Star)});
            Grid.SetColumn(button,i++);buttons.Children.Add(button);
        }
        buttons.PreviewKeyDown+=(_,args)=>
        {
            if(args.Key is not (Key.Left or Key.Right)||Keyboard.FocusedElement is not Button from)return;
            int n=buttons.Children.IndexOf(from);
            if(n<0)return;
            int next=(n+(args.Key==Key.Right?1:options.Count-1))%options.Count;
            args.Handled=buttons.Children[next].Focus();
        };
        root.Children.Add(buttons);
        return root;
    }
    public static void Popup(FrameworkElement target,IEnumerable<(string Label,bool On,Action Click)> options)
    {
        var menu=new ContextMenu{PlacementTarget=target,Placement=PlacementMode.Bottom, VerticalOffset=5,MinWidth=Math.Max(target.ActualWidth,152),FontFamily=Font};
        foreach(var (label,active,onClick) in options)
        {
            var item=new MenuItem{Header=T(label,13.5,active?"Accent":"Ink",active),IsChecked=active,MaxWidth=460};
            AutomationProperties.SetName(item,label);
            AutomationProperties.SetItemStatus(item,active?"已选中":"");
            item.Click+=(_,_)=>onClick();
            menu.Items.Add(item);
        }
        menu.IsOpen=true;
    }
    public static Button Choice<TValue>(IEnumerable<(string Label,TValue Key)> options,TValue current, Action<TValue> change,double width=double.NaN, bool selfUpdate=false)
    {
        var all=options.ToList();
        var text=T(all.FirstOrDefault(o=>Equals(o.Key,current)).Label??"请选择",13.5);
        Button b=null!;
        b=Click(Columns("* auto",text,Icon("unfold",15,"Sub").M(left:10)),()=>
        {
            Popup(b,all.Select(it=>(it.Label,Equals(it.Key,current),(Action)(()=>
            {
                if(selfUpdate){current=it.Key;text.Text=it.Label;AutomationProperties.SetName(b,it.Label+"，展开选项");}
                change(it.Key);
            }))));
        },"Input","Border",9,37,Pad(12));
        AutomationProperties.SetName(b,text.Text+"，展开选项");
        b.Width=width;
        return b;
    }
    public static CheckBox Switch(bool value,Action<bool> click,string label="")
    {
        var check=new CheckBox{IsChecked=value,VerticalAlignment=Vertical.Center};
        KeyboardNavigation.SetAcceptsReturn(check,true);
        check.Click+=(_,_)=>click(check.IsChecked==true);
        AutomationProperties.SetName(check,label);return check;
    }
    public static TextBox EditBox(string value="",bool multi=false,double height=39)
    {
        var f=new TextBox{Text=value,Height=height,AcceptsReturn=multi,AcceptsTab=false,
            TextWrapping=multi?TextWrapping.Wrap:TextWrapping.NoWrap,
            VerticalContentAlignment=multi?Vertical.Top:Vertical.Center,
            VerticalScrollBarVisibility=multi?ScrollBarVisibility.Auto:ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Hidden,FontFamily=Font,
            MaxLength=multi?SubscriptionSource.Limit:8192};
        if(multi) f.Padding=Pad(10,9);
        return f;
    }
    public static Grid InputWithHint(TextBox f,string hint,bool search=false)
    {
        var root=new Grid();
        root.Children.Add(f);
        if(search)
        {
            f.Padding=new(36,6,10,6);
            root.Children.Add(Icon("search",17,"Muted").At().M(left:12));
        }
        if(AutomationProperties.GetName(f).Length==0)AutomationProperties.SetName(f,hint);
        var placeholder=T(hint,13,"Hint");
        placeholder.IsHitTestVisible=false;
        if(f.AcceptsReturn)placeholder.At(Horizontal.Left,Vertical.Top).M(12,11,10);
        else placeholder.M(search?37:13,0,12);
        root.Children.Add(placeholder);
        void Update()=>placeholder.Visibility=f.Text.Length>0?Visibility.Collapsed:Visibility.Visible;
        f.TextChanged+=(_,_)=>Update();Update();
        return root;
    }
    static readonly Dictionary<string,BitmapImage> Images=[];
    public static BitmapImage Bitmap(string asset)
    {
        if(Images.TryGetValue(asset,out var found))return found;
        var b=new BitmapImage();b.BeginInit();
        b.CacheOption=BitmapCacheOption.OnLoad;
        b.UriSource=new Uri("pack://application:,,,/OneClash;component/Art/"+asset,UriKind.Absolute);
        b.EndInit();b.Freeze();return Images[asset]=b;
    }
    public static Image Art(string asset,double size=40)
    {
        var image=new Image{Source=Bitmap(asset),Width=size,Height=size,Stretch=Stretch.Uniform,
            IsHitTestVisible=false,VerticalAlignment=Vertical.Center};
        RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
        return image;
    }
    public static string Size(double value,bool rate=false)
    {
        string[] units=["B","KiB","MiB","GiB","TiB","PiB"];
        int u=0;double d=Math.Max(0,value);
        while(d>=1024&&u<units.Length-1){ d/=1024;u++; }
        return d.ToString(u==0?"0":rate?d>=100?"0":d>=10?"0.0":"0.00":d>=100?"0.#":"0.##",CultureInfo.InvariantCulture)+" "+units[u]+(rate?"/s":"");
    }
    public static string Duration(TimeSpan value)=>$"{Math.Max(0,(int)value.TotalHours):00}:{Math.Max(0,value.Minutes):00}:{Math.Max(0,value.Seconds):00}";
    public static string TimeAgo(DateTimeOffset date,DateTimeOffset? now=null)
    {
        var diff=(now??DateTimeOffset.Now)-date;
        return diff.TotalMinutes<1?"刚刚":diff.TotalHours<1?$"{(int)diff.TotalMinutes} 分钟前":diff.TotalDays<1?$"{(int)diff.TotalHours} 小时前":date.ToLocalTime().ToString("MM-dd HH:mm");
    }
    public static string RouteName(Routing m)=>m switch { Routing.Rule=>"规则",Routing.Global=>"全局",_=>"直连" };
    public static string Ping(int? ms)=>ms switch {null=>"未测",<0=>"超时",0=>"失败",_=>ms+" ms"};
    public static string PingColor(int? ms)=>ms switch {null=>"Muted",<=0=>"DelaySlow",<200=>"DelayFast",<450=>"DelayMedium",_=>"DelaySlow"};
    public static string Limit(string s,int n=70)=>s.Length>n?s[..n]+"…":s;
}
