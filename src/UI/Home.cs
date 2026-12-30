using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    static FrameworkElement PowerCircle(Action click,string label,bool on,double size=84)
    {
        var glyph=Icon("power",size*.44,"White",2.15).At(Horizontal.Center);
        var power=Click(Painted(glyph,on?"powerOn":"powerOff"),click,radius:size/2,tip:label);
        power.Width=power.Height=size;
        return new Viewbox{Width=size,Height=size,Child=power};
    }

    static FrameworkElement NodeSymbol(string? name)
    {
        var shell=Box(Icon(name=="DIRECT"?"arrow":"nodes",18,"Accent").At(Horizontal.Center),"Card",16,border:"Line");
        shell.Width=shell.Height=31;
        return shell;
    }

    Grid AccessSwitch(double height=42)
    {
        var access=Segment(Transports.Select(o=>(o.Key==Transport.Local?"本地端口":o.Label,o.Key)),C.Prefs.Transport,SelectTransport,height);
        access.ToolTip="一次仅使用一种接入方式。本地端口模式需要在应用中指定代理。";
        return access;
    }

    FrameworkElement HomeView()
    {
        var prefs=C.Prefs;
        var accessView=AccessView.Read(C);
        bool connected=accessView.Mark==LinkState.Online,configured=C.Active!=null;
        var status=T(accessView.Title,24,"Title",true);
        status.FontWeight=FontWeights.Bold;
        var elapsed=T("",13,"HeroSub");
        var power=PowerCircle(BindPower(accessView),accessView.Action,connected,78);
        power.IsEnabled=accessView.Power!=PowerAction.Wait;
        var scope=T(configured?accessView.Scope:C.IdleState,13,"HeroSub");
        scope.ToolTip=accessView.Scope;
        bool troubleshoot=configured&&!connected&&!C.Connecting&&!C.Recovering&&
            prefs.Transport==Transport.Tun&&C.LastTunnelIssue!=null;
        var detail=troubleshoot
            ? (FrameworkElement)Btn("网卡未就绪 · 诊断",Diagnostics,"info","link",26,0).At(Horizontal.Left)
            : elapsed.M(top:4);
        if(troubleshoot)detail.ToolTip=C.LastTunnelIssue;
        var text=VStack(status,scope.M(top:3),detail).At(Horizontal.Stretch);
        var heroHeading=Columns("auto *",power.M(right:18),text).M(left:0);
        var picked=T("",14.8,"Ink",true);
        var nodeDetail=T("",12.6,"Muted").M(top:6);
        var rate=T("",13.7,"Good");
        var signal=Icon("bars",16,"Good",2).M(right:4);
        var nodePlace=new Border();
        var nodeRow=Columns("auto * auto auto",nodePlace.M(right:11),
            VStack(picked,nodeDetail).At(Horizontal.Stretch),HStack(signal,rate).M(left:8),Icon("chevron",16,"Ink").M(left:11));
        var choose=Click(nodeRow,GoNodes,"Card",radius:14,height:70,padding:Pad(16),tip:"切换节点");
        choose.Background=Tint("Card",.955);
        var add=Btn("添加订阅",()=>ProfileDialog(),"link","primary",45,13);
        var file=Btn("导入文件",PickLocal,"folder","white",45,13);
        var actions=Columns("* 10 *",add,null,file);
        var left=VStack(heroHeading,configured?choose.M(top:25):actions.M(top:22));
        left.At(Horizontal.Left);
        var repair=Btn("",()=>RepairChoice(),"info","link",32,0).At(Horizontal.Left);
        var warning=T("",13,"Bad",true);
        repair.Content=warning;
        var hero=new Grid();
        hero.Children.Add(new Breeze());
        hero.Children.Add(left);

        var down=T("0",24,"Ink",true);var up=T("0",24,"Ink",true);
        var downUnit=T("B/s",12.5,"Muted");var upUnit=T("B/s",12.5,"Muted");
        var total=T("0",24,"Ink",true);var totalUnit=T("B",12.5,"Muted");
        var summary=T("",12,"Muted");
        void SetRate(TextBlock value,TextBlock unit,double v,bool rate=true)
        {
            var parts=Size(v,rate).Split(' ');value.Text=parts[0];unit.Text=parts[1];
        }
        var interval=Choice(new (string,int)[]{("最近 60 秒",60),("最近 5 分钟",300),("最近 15 分钟",900)},_interval,
            n=>{_interval=n;Page(false);},120);
        interval.Height=30;interval.BorderThickness=new(0);interval.Background=B("Clear");interval.Margin=new(0,0,-9,0);
        var graphTitle=Columns("* auto auto",Heading("实时流量","wave"),
            Btn("流量统计",()=>UsageDialog(),style:"link",height:30,inset:6),interval);
        FrameworkElement Metric(string label,string icon,string color,TextBlock number,TextBlock unit)
        {
            var value=new Viewbox{Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,
                HorizontalAlignment=Horizontal.Left,Child=HStack(number,unit.M(5,5))};
            return VStack(HStack(Icon(icon,16,color).M(right:4),T(label,13.5,color)),value.M(top:3,right:6));
        }
        var speed=Columns("* * *",Metric("下载","down","Good",down,downUnit),Metric("上传","up","Up",up,upUnit),
            Metric("本次总流量","repeat","Sub",total,totalUnit));
        var plot=new TrafficPlot{History=C.History,Seconds=_interval};
        var graph=Card(Rows("auto auto *",graphTitle,speed,plot),new Thickness(22,19,22,21),18);
        var modes=Segment(Modes,prefs.Mode,SelectMode,42);
        var access=AccessSwitch();
        var net=IBtn("adjust","网络设置",()=>SettingsTab("网络"),"Muted",27,17).M(right:-3);
        var update=prefs.Transport==Transport.Tun&&!_preview&&TunService.InspectHost().UpdateAvailable
            ?Btn("更新服务",UpdateServiceDialog,style:"link",height:27,inset:5):null;
        var heading=Columns("* auto",Heading("接入方式","plug"),HStack(update,net));
        var port=Click(Columns("auto * auto",Icon("terminal",16,"Muted").M(right:9),
            T("127.0.0.1:"+prefs.Port,13,"Sub"),Icon("copy",16,"Muted").M(left:6)),
            ()=>Copy("http://127.0.0.1:"+prefs.Port,"已复制 HTTP 代理地址"),height:31,padding:Pad(2),tip:"复制 HTTP 代理地址  ·  SOCKS5 也使用此端口");
        var stack=Rows("auto 1* auto 1.6* auto 1* auto 1.6* auto 0.8* auto",
            Heading("代理模式","deck"),null,modes,null,heading,null,access,null,Line(),null,port);
        var options=Card(stack,new Thickness(22,22,22,11),18);
        var lower=Columns("1.74* 18 1*",graph,null,options);
        var profile=T("",13.2,"Muted");
        var openProfile=Click(Columns("auto *",Icon("link",20,"Muted").M(right:9),profile),()=>Go(Section.Profiles),tip:"查看订阅管理");
        var time=T("",12.8,"Muted");
        var footer=Columns("* auto auto",openProfile,Click(summary,()=>Go(Section.Flows),padding:Pad(7),tip:"查看活动连接"),time.M(left:12));
        var area=Rows("* 18 * 47",hero,null,lower,footer.M(3,10,3,0));
        hero.Children.Add(repair.M(left:24));repair.VerticalAlignment=Vertical.Bottom;
        var scroller=Scroll(area);
        void Fit()
        {
            var height=scroller.ViewportHeight;
            if(height<=1 || double.IsInfinity(height))return;
            bool compact=height<560;
            double w=scroller.ViewportWidth;
            double h=Math.Max(height,486);
            area.Height=h;
            double top=Math.Clamp((h-(compact?52:66))*.496,193,392);
            area.RowDefinitions[0].Height=new(top);
            area.RowDefinitions[1].Height=new(compact?13:18);
            area.RowDefinitions[3].Height=new(compact?39:48);
            lower.ColumnDefinitions[1].Width=new(compact?13:18);
            var narrow=w<785;
            left.Margin=new Thickness(narrow?21:34,0,0,0);
            left.Width=Math.Clamp(w*.401,288,420);
            power.Width=power.Height=compact?73:86;
            choose.Height=compact?60:70;choose.Margin=new(0,compact?14:25,0,0);
            speed.Margin=new(0,compact?7:19,0,compact?7:18);
            graph.Padding=compact?new(17,13,17,14):new(22,18,22,21);
            down.FontSize=up.FontSize=total.FontSize=narrow?21:24;
            options.Padding=compact||narrow?new(16,17,16,6):new(22,22,22,10);
            modes.Height=access.Height=compact?36:42;
            summary.Visibility=connected&&w>=793?Visibility.Visible:Visibility.Collapsed;
        }
        scroller.SizeChanged+=(_,_)=>Fit();
        scroller.ScrollChanged+=(_,e)=>{if(e.ViewportHeightChange!=0||e.ViewportWidthChange!=0)Fit();};
        string? lastNode=null;
        _tick=()=>
        {
            elapsed.Text=connected&&C.StartedAt is {} t?"连接时长    "+Duration(DateTimeOffset.Now-t):
                !configured?accessView.Scope:C.Testing?"离线测速中":accessView.Action;
            var route=Route();
            var name=route.Leaf;
            if(lastNode!=name||nodePlace.Child==null)
            {
                nodePlace.Child=NodeSymbol(name);lastNode=name;
            }
            picked.Text=route.Choice;
            picked.ToolTip=picked.Text;
            nodeDetail.Text=route.Label;
            warning.Text=route.Warning(connected)+"  ·  重选节点";
            repair.Visibility=route.Affected.Count>0?Visibility.Visible:Visibility.Collapsed;
            System.Windows.Automation.AutomationProperties.SetName(repair,warning.Text);
            var delay=name==null?null:C.Delay(name);
            rate.Text=delay.HasValue?Ping(delay):"";
            rate.Foreground=B(PingColor(delay));
            signal.Visibility=delay>0?Visibility.Visible:Visibility.Collapsed;
            var latest=C.History.LastOrDefault();
            SetRate(down,downUnit,latest?.Down??0);SetRate(up,upUnit,latest?.Up??0);
            SetRate(total,totalUnit,(double)C.Traffic.Down+C.Traffic.Up,false);
            summary.Text=connected?C.Traffic.Count+" 个连接":"";
            if(C.Active is {} selected)
            {
                profile.Text=(selected.Remote?"当前订阅":"当前配置")+"   "+selected.Title+"   ·   "+C.Catalog.Count+" 个节点";
                time.Text=(selected.Remote?"上次更新   ":"上次保存   ")+selected.Updated.ToLocalTime().ToString(selected.Updated.LocalDateTime.Date==DateTime.Today?"HH:mm":"MM-dd HH:mm");
            }
            else {profile.Text="尚未添加订阅";time.Text="支持拖入 YAML 配置";}
            plot.InvalidateVisual();
        };
        return scroller;
    }
    void GoNodes()
    {
        if(C.Active==null){ProfileDialog();return;}
        var route=Route();
        JumpToGroup(route.Group,route.Member);
    }
    void JumpToGroup(string? group,string? member)
    {
        _group=group;
        _filter="";_onlyStars=false;_nodesPage=0;
        if(group!=null&&member!=null&&C.Catalog.Nodes.TryGetValue(group,out var g))
            _nodesPage=Math.Max(0,Array.IndexOf(g.Members,member))/36;
        Go(Section.Nodes);
    }

    FrameworkElement Empty(string icon,string title,string subtitle,string? action=null,Action? execute=null)
    {
        var image=Tile(icon,"Accent","Selected",58,27).M(bottom:16);
        var heading=T(title,17,"Ink",true).At(Horizontal.Center);
        var desc=P(subtitle,13.5,"Muted").M(0,8,0,0);
        desc.TextAlignment=TextAlignment.Center;desc.MaxWidth=410;
        var wrapper=VStack(image,heading,desc,
            action==null?null:Btn(action,execute??(()=>{}),action.Contains("订阅")?"add":null,"primary",39,18)
                .At(Horizontal.Center).M(top:22)).At(Horizontal.Center);
        return Card(wrapper);
    }
    FrameworkElement NoProfile()=>Empty("subscriptions","还没有订阅","添加订阅链接，或将本地 YAML 文件拖入窗口。","添加订阅",()=>ProfileDialog());
}
