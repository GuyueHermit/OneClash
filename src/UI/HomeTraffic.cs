using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    // Widths of the three metric cells never depend on the latest sample.
    sealed class HomeMetric
    {
        readonly TextBlock _value=T("—",24,"Ink",true),_unit=T("",13,"Sub");
        internal readonly FrameworkElement Element;
        internal HomeMetric(string label,string icon,string color)
        {
            var number=new Viewbox{Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,
                HorizontalAlignment=Horizontal.Left,Child=HStack(_value,_unit.M(5,6))};
            Element=VStack(HStack(Icon(icon,16,color).M(right:4),T(label,14,color)),number.M(top:4,right:6));
        }
        internal void Update(double? sample,bool rate=true)
        {
            if(sample==null){_value.Text="—";_unit.Text="";return;}
            var parts=Size(sample.Value,rate).Split(' ');
            _value.Text=parts[0];_unit.Text=parts[1];
        }
    }
    Border HomeTraffic(bool online,out Action tick)
    {
        var down=new HomeMetric("下载","down","Accent");
        var up=new HomeMetric("上传","up","Up");
        var total=new HomeMetric("本次总流量","repeat","Sub");
        var speed=Columns("* * *",down.Element,up.Element,total.Element);
        var interval=Identify(Choice(new (string,int)[]{("最近 60 秒",60),("最近 5 分钟",300),("最近 15 分钟",900)},_interval,
            n=>{_interval=n;Page(false);},122),"traffic.range","曲线范围");
        interval.Height=34;interval.Margin=new(0,0,-6,0);
        var stale=Identify(P("",13,"Bad"),"traffic.stale");
        var title=VStack(Columns("* auto",T("实时流量",16,"Ink",true),online?interval:null),stale);
        var plot=new TrafficPlot{History=C.History,Seconds=_interval};
        var plotArea=new Grid();
        plotArea.Children.Add(plot);
        var wait=T(online?"等待首次采样":"连接后显示实时流量",13,"Sub").At(Horizontal.Center);
        plotArea.Children.Add(wait);
        var today=T("",14,"Ink",true);
        var month=T("",14,"Ink",true);
        var stats=Identify(Btn("流量统计",()=>UsageDialog(),"wave","link",36,4),"traffic.details");
        var summary=Columns("* * auto",HStack(T("今日",13,"Sub"),today.M(left:8)),
            HStack(T("本月",13,"Sub"),month.M(left:8)),stats);
        var body=Rows("auto auto * auto auto",title,speed.M(top:12,bottom:8),
            plotArea,Line().M(top:8),summary.M(top:6));
        tick=()=>
        {
            var last=online?C.History.LastOrDefault():null;
            bool sampled=last!=null;
            bool failed=online&&C.TrafficReadFailed;
            stale.Visibility=failed?Visibility.Visible:Visibility.Collapsed;
            if(failed)stale.Text=last==null?"读取失败，正在重试，可运行诊断":$"读取失败 · 上次采样 {last.When:HH:mm:ss} · 正在重试";
            down.Update(last?.Down);up.Update(last?.Up);
            total.Update(sampled?(double)C.Traffic.Down+C.Traffic.Up:null,false);
            wait.Visibility=sampled||failed?Visibility.Collapsed:Visibility.Visible;
            plot.Visibility=sampled?Visibility.Visible:Visibility.Collapsed;
            if(sampled)plot.InvalidateVisual();
            var sums=C.Usage.Summary(DateTimeOffset.Now);
            today.Text=C.Usage.Unreadable?"未知":Size(sums.Today);
            month.Text=C.Usage.Unreadable?"未知":Size(sums.Month);
        };
        return Card(body,new(20,14,20,10));
    }

    Border HomeControls()
    {
        var prefs=C.Prefs;
        var net=IBtn("adjust","网络设置",()=>SettingsTab(SettingsGroup.Network,"access"),"Sub",32,18);
        var update=prefs.Transport==Transport.Tun&&!_preview&&TunService.InspectHost().UpdateAvailable
            ?Btn("更新服务",UpdateServiceDialog,style:"link",height:32,inset:5):null;
        var heading=Columns("* auto",T("接入方式",16,"Ink",true),HStack(update,net));
        var local=prefs.Transport==Transport.Local;
        var address="127.0.0.1:"+prefs.Port;
        var copy=Identify(Click(Columns("auto * auto auto",T("混合端口",13,"Sub"),null,
            T(address,14,local?"Accent":"Ink",true),Icon("copy",17,"Accent").M(left:10)),
            ()=>Copy("http://"+address,"已复制 HTTP 代理地址"),height:36,padding:Pad(2),
            tip:"复制 HTTP 代理地址  ·  SOCKS5 也使用此端口"),"home.port");
        var explanation=prefs.Mode switch{
            Routing.Rule=>"按规则选择代理、直连或拒绝",
            Routing.Direct=>"直连模式下流量不经代理",
            _=>"所有接入流量使用 GLOBAL 组的选择"
        };
        var access=prefs.Transport switch{
            Transport.SystemProxy=>"遵循系统代理的应用使用此入口",
            Transport.Tun=>"仅接管路由到虚拟网卡的流量",
            _=>"应用需手动设置下方的代理地址"
        };
        var body=Rows("auto auto auto * auto auto auto * auto auto",
            heading,AccessSwitch(40).M(top:4),T(access,13,"Sub").M(top:4),
            null,T("代理模式",16,"Ink",true).M(top:8),Segment(Modes,prefs.Mode,SelectMode,40).M(top:6),
            T(explanation,13,"Sub").M(top:4),null,Line().M(top:8),copy.M(top:2));
        return Card(body,new(18,12,18,8));
    }
}
