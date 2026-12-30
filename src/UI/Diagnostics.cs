using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    static (string Impact,string Next) Advice(CheckTopic topic)=>topic switch
    {
        CheckTopic.Network=>("可能无法更新订阅或建立连接。","检查 Wi-Fi 或网线，再运行诊断。"),
        CheckTopic.Port=>("应用可能无法接入本地端口。","检查占用端口的应用，或选择可用端口。"),
        CheckTopic.Proxy=>("使用系统代理的应用可能未经过 OneClash。","检查其它代理程序和系统代理设置。"),
        CheckTopic.Tunnel=>("虚拟网卡可能无法接管路由到它的流量。","查看网卡状态和服务版本，处理冲突后再连接。"),
        CheckTopic.Shortcuts=>("全局组合键可能无法触发。","在快捷键设置中调整冲突的组合。"),
        CheckTopic.Core=>("内核可能无法启动。","核对安装来源，恢复随附版或重新安装。"),
        CheckTopic.Profile=>("配置可能无法连接或更新。","在订阅页添加或更新有效配置，并核对个人规则。"),
        CheckTopic.Control=>("无法确认当前连接状态。","检查内核运行情况，必要时断开后重新连接。"),
        _=>("这项状态尚未确认。","处理提示后重新检查。")
    };
    bool? ShortcutStatus()=>_shortcutWarning!=null?false:ShortcutMap.Specs.Any(spec=>
        ShortcutMap.Lookup(C.State.Shortcuts,spec.Action) is {Global:true,Key:not Key.None})?_globalKeys!=null:null;
    void Diagnostics()
    {
        if(AskToLeave(Diagnostics))return;
        if(_dialog.Visibility==Visibility.Visible){Notify("请先完成当前编辑，再运行诊断");return;}
        Run(async token=>
        {
            var result=await LocalReport.Inspect(C,ShortcutStatus(),token);
            ShowReport(result,DateTimeOffset.Now);
        },"正在检查本机状态");
    }
    void ShowReport(LocalReport result,DateTimeOffset when,bool expanded=false)
    {
        var issues=result.Items.Where(r=>r.Passed==false).ToList();
        bool problem=issues.Count!=0;
        var data=VStack(T(problem?$"{issues.Count} 项需要检查":"本机检查未发现明确异常",16,problem?"Warn":"Accent",true),
            P("检查仅反映本机状态，无法据此判断全部网站是否可达。",13,"Sub").M(top:4));
        foreach(var group in issues.GroupBy(r=>r.Topic))
        {
            var (impact,next)=Advice(group.Key);
            var block=VStack();
            foreach(var row in group)
            {
                block.Children.Add(T(row.Test,14,"Ink",true));
                block.Children.Add(P(row.Detail,13,"Sub").M(0,2,0,6));
            }
            block.Children.Add(P("影响 · "+impact,13,"Ink"));
            block.Children.Add(P("下一步 · "+next,13,"Accent").M(top:3));
            data.Children.Add(Box(block,"Well",11,Pad(13,10)).M(top:11));
        }
        var details=VStack();
        foreach(var row in result.Items)
        {
            var mark=row.Passed switch
            {
                true=>Tile("check","Good","Mint",25,15),
                false=>Tile("info","Warn","Peach",25,15),
                null=>Tile("info","Muted","Well",25,15)
            };
            details.Children.Add(Columns("auto 110 *",mark.M(right:10),T(row.Test,13,"Ink",true),
                P(row.Detail,13,"Sub")).M(0,5,0,5));
        }
        var turn=new RotateTransform();
        var arrow=Icon("chevron",17,"Accent");
        arrow.RenderTransformOrigin=new Point(.5,.5);arrow.RenderTransform=turn;
        var label=T("",14,"Accent",true);
        Button fold=null!;
        fold=Identify(Click(HStack(arrow.M(right:6),label).At(Horizontal.Center),
            ()=>Expand(!expanded,true),height:38,padding:Pad(6)).At(),"diagnostics.expand");
        void Expand(bool open,bool animate)
        {
            expanded=open;details.Visibility=open?Visibility.Visible:Visibility.Collapsed;
            label.Text=open?"收起详情":"展开详情";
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
        var host=TunService.InspectHost();
        bool repair=C.Runtime is not TunSession&&TunService.Installed&&!TunService.Conflict&&
            (C.LastTunnelIssue!=null||C.Prefs.Transport==Transport.Tun&&(!host.Supported||host.Disabled));
        void Consent()
        {
            var summary=result.Text;
            var preview=VStack(P("只复制下列脱敏检查结果。不会附加原始日志、节点名、进程、地址、订阅或密钥。",13,"Sub"),
                Box(P(summary,13,"Ink"),"Well",10,Pad(14,12)).M(top:12));
            Modal("确认复制诊断摘要",preview,()=>{Dismiss();Copy(summary,"已复制诊断摘要");},"确认复制",560,
                leftFooter:Btn("返回诊断",()=>ShowReport(result,when,expanded),style:"link"));
        }
        Modal("运行诊断",data,Consent,"复制诊断摘要",566,
            subtitle:$"{when:HH:mm:ss}",
            leftFooter:result.PortConflict?Btn("调整端口",()=>{Dismiss();PortDialog();},"settings","soft"):
                host.UpdateAvailable?Btn("更新服务",()=>{Dismiss();UpdateServiceDialog();},"shield","soft"):
                repair?Btn("修复服务",()=>{Dismiss();ServiceDialog(false);},"shield","soft"):
                issues.Any(item=>item.Topic==CheckTopic.Profile)?Btn("查看订阅",()=>Go(Section.Profiles),"subscriptions","soft"):null);
    }
}
