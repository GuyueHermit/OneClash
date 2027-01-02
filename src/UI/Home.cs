using System.Windows.Automation;
using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    static FrameworkElement PowerCircle(Action click,string label,bool on,double size=84)
    {
        var glyph=Icon("power",size*.44,"OnSolid",2.15).At(Horizontal.Center);
        var power=Click(Painted(glyph,on?"powerOn":"powerOff"),click,radius:size/2,tip:label);
        power.Width=power.Height=size;
        return new Viewbox{Width=size,Height=size,Child=power};
    }

    Grid AccessSwitch(double height=42)
    {
        return Segment(Transports.Select(o=>(o.Key==Transport.Local?"本地端口":o.Label,o.Key)),C.Prefs.Transport,SelectTransport,height);
    }

    FrameworkElement HomeView()
    {
        var view=AccessView.Read(C);
        bool online=view.Mark==LinkState.Online,configured=C.Active!=null;
        bool hasArt=C.State.ShowIllustration;
        var art=new Breeze{Illustration=hasArt,Radius=20};
        var status=Identify(Heading(view.Title,28,"Title"),"home.status");
        status.TextWrapping=TextWrapping.Wrap;
        AutomationProperties.SetHelpText(status,view.Scope);
        var elapsed=Identify(T("",15,"HeroSub"),"home.detail");
        elapsed.Typography.NumeralAlignment=FontNumeralAlignment.Tabular;
        // Ordinary states need only a title and the live timer. Keep a second
        // line for progress, cancellation or the reason a command is disabled.
        string progress=view.Mark==LinkState.Linking?view.Scope+" · "+view.Action:
            view.Power==PowerAction.Wait&&view.Busy!=view.Title?view.Busy:
            view.Power==PowerAction.Cancel?view.Action:"";
        var power=PowerCircle(BindPower(view),view.Action,online,74);
        if(power is Viewbox {Child:Button trigger})
        {
            Identify(trigger,"home.power");
            trigger.IsEnabled=view.Power!=PowerAction.Wait;
            if(!trigger.IsEnabled)
            {
                trigger.ToolTip=view.Busy;
                AutomationProperties.SetHelpText(trigger,view.Busy);ToolTipService.SetShowOnDisabled(trigger,true);
            }
        }
        var words=VStack(status,elapsed.M(top:4)).At(Horizontal.Stretch);
        var heading=Columns("auto *",view.Power==PowerAction.Add?null:power.M(right:18),words);
        var picked=LineName("",17,"Ink",true);
        var delay=Identify(T("",14,"Accent",true),"home.delay");
        var nodeRow=Columns("auto * auto auto",Tile("nodes",size:36,iconSize:21).M(right:12),
            picked.At(Horizontal.Stretch),delay.M(left:8),Icon("chevron",17,"Sub").M(left:10));
        var choose=Identify(Click(nodeRow,GoNodes,"Card","Line",14,70,Pad(14),"切换节点"),"home.route");
        var actions=Columns("* 8 * 8 *",Identify(Btn("添加订阅",()=>ProfileDialog(),"add","primary",44,6),"home.add"),null,
            Identify(Btn("导入文件",PickLocal,"folder","white",44,6),"home.file"),null,
            Identify(Btn("粘贴配置",()=>ProfileDialog(initial:2),"clipboard","white",44,6),"home.paste"));
        var second=configured?(FrameworkElement)choose:actions;
        var group=Columns("* 0 *",heading,null,second);
        group.RowDefinitions.Add(new());group.RowDefinitions.Add(new());
        group.At(Horizontal.Left);
        var hero=Identify(new Grid(),"home.hero");
        hero.Children.Add(art);hero.Children.Add(group);

        var issue=T("",14,"Warn",true);
        var warning=Identify(Click(Columns("auto * auto",Icon("info",19,"Warn").M(right:10),issue,
            HStack(T("重选节点",14,"Warn",true),Icon("chevron",16,"Warn").M(left:6)).M(left:12)),
            ()=>RepairChoice(),"Peach",radius:12,height:44,padding:Pad(16)),"home.repair");
        var issues=VStack(warning.M(top:12));
        bool troubleshoot=configured&&!online&&view.Power==PowerAction.Start;
        if(troubleshoot&&C.LastConnectionIssue is {} reason)
        {
            bool tun=C.Prefs.Transport==Transport.Tun&&C.LastTunnelIssue!=null;
            var check=Btn(tun?"网卡未就绪 · 诊断":"运行诊断",Diagnostics,"diagnostics","link",36,8);
            var problem=T(reason,13,"Bad").Tip(reason);
            issues.Children.Add(Card(Columns("auto * auto",Icon("info",18,"Bad").M(right:8),problem,check.M(left:8)),Pad(12,4),12).M(top:12));
        }
        var graph=HomeTraffic(online,out var tick);
        var controls=HomeControls();
        var lower=Columns("1.5* 16 *",graph,null,controls);
        lower.RowDefinitions.Add(new());lower.RowDefinitions.Add(new());
        var title=LineName(C.Active?.Title??"订阅管理",14,"Ink",true);
        var count=T("",13,"Sub");
        var profile=Identify(Click(Columns("auto * auto auto",Sticker("bow",22).M(right:10),
            title,count.M(left:8),Icon("chevron",16,"Sub").M(left:10)),()=>Go(Section.Profiles),
            height:40,padding:Pad(6),tip:"查看订阅管理"),"home.profile");
        if(configured)profile.Tip((C.Active!.Remote?"当前订阅":"当前配置")+" · "+C.Active.Title+" · 查看订阅管理");
        var summary=T("",15,"Ink",true);
        var flows=Identify(Click(HStack(Icon("connections",19,"Sub"),ControlText("活动连接",14,"Ink").M(left:8),summary.M(left:8),
            Icon("chevron",16,"Sub").M(left:8)),()=>Go(Section.Flows),height:40,padding:Pad(8),tip:"查看活动连接"),"home.flows");
        var diagnostics=Identify(Btn("运行诊断",Diagnostics,"diagnostics","link",40,6),"home.diagnostics");
        var footer=Card(Columns("* auto auto auto",profile,flows.M(left:16),Line(true).M(12,10,12,10),diagnostics),Pad(12,6));
        var body=Rows("auto auto * auto",hero,issues,lower,footer);
        var scroller=Scroll(body);
        void Fit()
        {
            double w=scroller.ViewportWidth,h=scroller.ViewportHeight;
            if(w<=1||h<=1||!double.IsFinite(w+h))return;
            bool compact=h<590,side=w>=SplitWidth,illustrated=hasArt&&w>=696;
            bool inline=!illustrated&&w>=696;
            double gap=compact?10:16;
            bool shortView=h<500;
            double heroHeight=illustrated?(shortView?158:compact?176:Math.Clamp(h*.37,208,288)):inline?120:166;
            // A tall but narrow window shouldn't leave a large void above the ponytails.
            if(illustrated)heroHeight=Math.Min(heroHeight,(w*.5-16)/1.85+24);
            power.Width=power.Height=compact?62:74;
            choose.Height=compact?60:70;
            hero.Height=heroHeight;
            double inset=compact?20:24;
            group.Margin=new(inset,0,0,0);
            group.Width=inline?w-2*inset:illustrated?
                Math.Min(480,w-Breeze.ArtWidth(w,heroHeight)-inset-4):Math.Max(0,w-2*inset);
            group.ColumnDefinitions[1].Width=new(inline?gap:0);
            group.RowDefinitions[0].Height=GridLength.Auto;
            group.RowDefinitions[1].Height=inline?new(0):GridLength.Auto;
            Grid.SetColumn(second,inline?2:0);Grid.SetRow(second,inline?0:1);
            Grid.SetColumnSpan(heading,inline?1:3);Grid.SetColumnSpan(second,inline?1:3);
            second.Margin=new(0,inline?0:illustrated&&!compact?18:10,0,0);
            second.VerticalAlignment=Vertical.Center;
            status.FontSize=group.Width<(inline?700:332)?24:28;
            lower.Margin=new(0,gap,0,gap);
            lower.ColumnDefinitions[1].Width=new(side?16:0);
            lower.ColumnDefinitions[0].MinWidth=side?420:0;
            lower.ColumnDefinitions[2].MinWidth=side?300:0;
            lower.RowDefinitions[0].Height=side?new(1,GridUnitType.Star):GridLength.Auto;
            lower.RowDefinitions[1].Height=side?new(0):new(1,GridUnitType.Star);
            Grid.SetColumn(controls,side?2:0);Grid.SetColumnSpan(controls,side?1:3);
            Grid.SetColumnSpan(graph,side?1:3);Grid.SetRow(graph,side?0:1);
            graph.Margin=new(0,side?0:gap,0,0);
            controls.Padding=compact?new(16,6,16,4):new(18,12,18,8);
            controls.MinHeight=compact?208:232;
            graph.MinHeight=online?compact?214:254:156;
            footer.Padding=Pad(12,compact?1:6);
            count.Visibility=w>=720?Visibility.Visible:Visibility.Collapsed;
            body.MinHeight=online?h:Math.Min(h,heroHeight+352);
            body.VerticalAlignment=Vertical.Top;
        }
        scroller.SizeChanged+=(_,_)=>Fit();
        scroller.ScrollChanged+=(_,args)=>{if(args.ViewportHeightChange!=0||args.ViewportWidthChange!=0)Fit();};
        _tick=()=>
        {
            elapsed.Text=online&&C.StartedAt is {} t?Duration(DisplayNow-t):progress;
            elapsed.Visibility=elapsed.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
            if(configured)
            {
                var route=Route();
                SetLineName(picked,route.Choice);
                choose.Tip(route.Label+" · "+route.Choice+" · 查看节点");
                issue.Text=route.Warning(online,actionInTitle:true);
                warning.Visibility=route.Affected.Count>0?Visibility.Visible:Visibility.Collapsed;
                if(route.Affected.Count>0)warning.Tip(route.Warning(online)+" · 重选节点");
                var sample=C.PreviousDelay(route.Leaf);
                bool old=sample?.Historical(online,DisplayNow)??false;
                delay.Text=sample is {} read?Ping(read.Value):"";
                delay.ToolTip=sample is {At:{} at}?$"{at:MM-dd HH:mm:ss}"+(old?" · 历史测量":""):null;
                delay.Foreground=B(PingColor(sample?.Value));
                AutomationProperties.SetName(choose,string.Join(" · ",new[]{route.Label,route.Choice,delay.Text,"查看节点"}
                    .Where(x=>x.Length>0)));
                count.Text=C.Catalog.Count>0?C.Catalog.Count+" 个节点":"";
            }
            else warning.Visibility=Visibility.Collapsed;
            summary.Text=online&&C.History.Count>0?C.Traffic.Count.ToString():"";
            summary.Visibility=summary.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
            AutomationProperties.SetName(flows,"活动连接 · "+(summary.Text.Length==0?"暂未获取":summary.Text+" 个"));
            tick();
        };
        return scroller;
    }
    void GoNodes()
    {
        if(C.Active==null){ProfileDialog();return;}
        var route=Route();
        JumpToGroup(route.Group,route.Member);
    }
    FrameworkElement Empty(string icon,string title,string subtitle,string? action=null,Action? execute=null)
    {
        var image=Tile(icon,"Accent","Selected",58,27).M(bottom:16);
        var heading=Heading(title,19).At(Horizontal.Center);
        var desc=P(subtitle,13.5,"Muted").M(0,8,0,0);
        if(subtitle.Length==0)desc.Visibility=Visibility.Collapsed;
        desc.TextAlignment=TextAlignment.Center;desc.MaxWidth=410;
        var wrapper=VStack(image,heading,desc,
            action==null?null:Btn(action,execute??(()=>{}),action.Contains("订阅")?"add":null,"primary",39,18)
                .At(Horizontal.Center).M(top:22)).At(Horizontal.Center);
        return Card(wrapper);
    }
    FrameworkElement NoProfile()=>Empty("subscriptions","还没有订阅","","添加订阅",()=>ProfileDialog());
}
