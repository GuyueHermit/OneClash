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
        if(!online)return HomeHistory(out tick);
        var down=new HomeMetric("下载","down","Accent");
        var up=new HomeMetric("上传","up","Up");
        var total=new HomeMetric("本次总流量","repeat","Sub");
        var speed=Columns("* * *",down.Element,up.Element,total.Element);
        var interval=Identify(Choice(new (string,int)[]{("最近 60 秒",60),("最近 5 分钟",300),("最近 15 分钟",900)},_interval,
            n=>{_interval=n;Page(false);},122),"traffic.range","曲线范围");
        interval.Height=34;interval.Margin=new(0,0,-6,0);
        var stale=Identify(P("",13,"Bad"),"traffic.stale");
        var title=VStack(Columns("* auto",T("实时流量",16,"Ink",true),interval),stale);
        var plot=new TrafficPlot{History=C.History,Seconds=_interval};
        var plotArea=new Grid();
        plotArea.Children.Add(plot);
        var wait=T("等待首次采样",13,"Sub").At(Horizontal.Center);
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
            var last=C.History.LastOrDefault();
            bool sampled=last!=null;
            bool failed=C.TrafficReadFailed;
            stale.Visibility=failed?Visibility.Visible:Visibility.Collapsed;
            if(failed)stale.Text=last==null?"读取失败，正在重试，可运行诊断":$"读取失败 · 上次采样 {last.When:HH:mm:ss} · 正在重试";
            down.Update(last?.Down);up.Update(last?.Up);
            total.Update(sampled?(double)C.Traffic.Down+C.Traffic.Up:null,false);
            wait.Visibility=sampled||failed?Visibility.Collapsed:Visibility.Visible;
            plot.Visibility=sampled?Visibility.Visible:Visibility.Collapsed;
            if(sampled)plot.InvalidateVisual();
            var sums=C.Usage.Summary(DisplayNow);
            today.Text=C.Usage.Unreadable?"未知":Size(sums.Today);
            month.Text=C.Usage.Unreadable?"未知":Size(sums.Month);
        };
        return Card(body,new(20,14,20,10));
    }

    Border HomeHistory(out Action tick)
    {
        var today=T("",24,"Ink",true);
        var month=T("",24,"Ink",true);
        var open=Identify(Click(Columns("auto * auto",Icon("wave",19,"Accent").M(right:8),
            T("流量统计",16,"Ink",true),Icon("chevron",16,"Sub")),()=>UsageDialog(),height:36,tip:"流量统计"),"traffic.details");
        var body=Rows("auto * auto *",open,
            Columns("* auto",T("今日",14,"Sub"),today),Line(),
            Columns("* auto",T("本月",14,"Sub"),month));
        tick=()=>
        {
            var totals=C.Usage.Summary(DisplayNow);
            today.Text=C.Usage.Unreadable?"未知":Size(totals.Today);
            month.Text=C.Usage.Unreadable?"未知":Size(totals.Month);
        };
        return Card(body,new(20,12,20,8));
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
        var body=Rows("auto auto * auto auto * auto auto",
            heading,AccessSwitch(40).M(top:6),null,
            T("代理模式",16,"Ink",true).M(top:8),Segment(Modes,prefs.Mode,SelectMode,40).M(top:8),
            null,Line().M(top:10),copy.M(top:4));
        return Card(body,new(18,12,18,8));
    }
}
