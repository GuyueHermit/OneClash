using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    FrameworkElement TunnelSummary(Panel details,Action back)
    {
        var location=C.TunnelLocation;
        string title=location is {Direct:true}?"管理员直启":"服务副本";
        var host=TunService.InspectHost();
        string program=TunService.Installed?host.Summary: TunService.Conflict?"服务归属无法确认":"服务未安装";
        string protocol=C.Runtime is TunSession session?(session.Negotiated?"协议 v2":"协议 v1"):
            !TunService.Installed?"":host.HasV2?"支持 v2 · 尚未协商":host.Supported?"仅支持 v1":"协议未核实";
        string note=program+(protocol.Length==0?"":" · "+protocol);
        if(C.Connected&&C.Runtime is TunSession pipe)note+=pipe.VerifiedPackage is {} package?
            $"\n服务内核 · {package.Release.Tag} · PID {pipe.ProcessId}":"\n服务内核 · 版本未核实";
        else if(C.Connected&&C.Runtime is CoreSession {IsTunnel:true} run)note+=$"\n直启内核 · {run.Package.Label} · PID {run.ProcessId}";
        else note+="\n"+(location is {Direct:true}?"直启内核 · 未运行":
            host.State==4?"服务内核 · 本窗口未连接，状态未知":host.State==1||!TunService.Installed&&!TunService.Conflict?"服务内核 · 未运行":"服务内核 · 状态未知");
        details.Children.Add(Heading(title,16).M(top:15));
        details.Children.Add(P(note,13,"Sub").M(top:5));
        var next=C.Engines.Tunnel;
        var running=C.Connected?C.Runtime switch{
            TunSession service=>service.VerifiedPackage,CoreSession {IsTunnel:true} direct=>direct.Package,_=>null
        }:null;
        string status=running!=null?"运行中 · "+running.Release.Tag:
            C.Connected&&C.Runtime is TunSession?"运行版本未核实":
            location==null?TunService.Conflict?"服务归属无法确认":TunService.Installed?"已安装":"未安装":
            !C.CanStageTunnel?(TunService.Installed&&TunService.InspectHost().HasV2?"服务副本管理需更新服务":"请先更新服务"):
            location is not {Direct:true}&&host.State!=1?"本窗口未连接":"未运行";
        if(location!=null)
        {
            if(C.CanStageTunnel&&(running!=next.Artifact||next.Pending||next.RequiresConfirmation))
            {
                string planned=next.RequiresConfirmation?"待确认":next.Artifact.Release.Tag+(next.Pending?" · 待生效":"");
                details.Children.Add(P("下次使用 · "+planned,13));
                if(running!=null||next.Pending||next.RequiresConfirmation)status+=" · 下次 "+planned;
                else if(status=="未运行")status+=" · "+planned;
            }
            if(!next.RequiresConfirmation&&!C.Engines.HasDesktop(running??next.Artifact))
                status+="\n测速需安装同版桌面内核。";
        }
        return EngineLink("core.tunnel","shield",title,status,()=>TunnelCopies(back));
    }
    void TunnelCopies(Action back)
    {
        var root=C.TunnelLocation;
        bool direct=root is {Direct:true};
        string title=direct?"管理员直启":"服务副本";
        var panel=VStack();
        void Show()=>Modal(title,panel,width:510,back:back);
        var state=C.TunnelInventory;
        var choice=C.Engines.Tunnel;
        string? queued=state?.Pending??(choice.Pending?TunInventory.Key(choice.Selected):null);
        if(queued!=null&&state?.Trial==null&&!choice.Trial)
        {
            var tag=queued==TunInventory.Factory?ProductInfo.CoreVersion:TunInventory.Parse(queued).Tag;
            panel.Children.Add(Setting("待应用 · "+tag,"",Btn("取消待应用",()=>Run(t=>C.CancelTunnel(queued,t),
                "正在取消",completed:()=>TunnelCopies(back)),style:"ghost",height:32)).M(bottom:8));
        }
        if(!C.CanStageTunnel)
        {
            panel.Children.Add(P(TunService.Conflict?"无法确认同名服务的归属，请联系管理员。":
                root!=null?(TunService.Installed&&TunService.InspectHost().HasV2?
                    "当前旧服务仍可用于连接；管理服务副本需要安装与桌面一致的版本。请在「设置 → 网络与恢复」更新服务。":
                    TunProtocol.UpgradeService):TunService.Installed?"当前窗口无法管理已安装的服务。":
                "使用虚拟网卡需要先安装服务。桌面内核可独立使用。",14));
            panel.Children.Add(Btn("查看服务",()=>{Dismiss();SettingsTab(SettingsGroup.Network,"service");},
                "shield","soft").At().M(top:12));
            Show();return;
        }
        panel.Children.Add(P(direct?"管理员直启使用独立目录，不注册服务。":
            "服务副本由管理员授权后从官方独立下载，与桌面版分开保存。",14));
        if(state==null)panel.Children.Add(P("尚未建立清单或目录不可读。可尝试准备副本或修复服务。",13).M(top:9));
        var active=C.Active;
        bool allowed=active!=null&&C.Prefs.Transport==Transport.Tun;

        if(!allowed)panel.Children.Add(P("选中订阅并设为虚拟网卡后，可预检、切换和回滚。",13).M(top:9));
        var live=Client.TunnelPackage(C.Runtime);
        if(live!=null)
        {
            var id=C.Runtime is TunSession service?service.Identity:(C.Runtime as CoreSession)?.Identity;
            if(id!=null)panel.Children.Add(Columns("* auto",P($"运行中 · {live.Label} · PID {id.Pid}",13),
                IBtn("copy","复制进程信息与 SHA-256",()=>Copy($"{live.Label} · PID {id.Pid} · 第 {id.Generation} 代\nSHA-256  {id.Digest}","已复制进程信息"))).M(top:8));
        }
        void Row(EnginePackage? package)
        {
            string key=TunInventory.Key(package),label=package?.Label??"随附 Mihomo "+ProductInfo.CoreVersion;
            bool prepared=package==null||state?.Installed.Contains(package)==true;
            bool desktop=C.Engines.HasDesktop(package);
            string note=!prepared?"仅桌面":!desktop?"缺少同版桌面包":state?.Trial!=null&&state.Pending==key?"接管验证中":
                queued==key?"待应用":state?.Interrupted==key?"上次未完成":state?.Selected==key?"上次确认":state?.Previous==key?"可回滚":"已准备";
            var actions=HStack();
            if(!prepared&&package!=null)
                actions.Children.Add(Btn("准备副本",()=>Ask("准备 "+label,
                    package.Release.Repo+" · 重新下载 "+Size(package.Release.Size)+"\nSHA-256  "+package.Release.Sha256+
                    "\n内核将以高权限运行。校验官方摘要，不验证发布者签名。不会在准备时接管网络。","继续",()=>
                    Run(t=>C.StageTunnel(package,false,t),"正在独立下载并自检","副本已准备",completed:()=>TunnelCopies(back))),height:32));
            else if(prepared&&desktop&&allowed&&state?.Trial==null)
            {
                bool rollback=state?.Previous==key;
                string action=state?.Interrupted==key?"重试":rollback?"回滚":package==null?"切回随附版":"切换";
                actions.Children.Add(Btn(action,()=>ApplyEngine(package,false,tunnelRollback:rollback,tunnel:true),height:32));
            }
            if(package!=null&&prepared&&state!=null&&state.Trial==null&&state.Selected!=key&&queued!=key&&state.Previous!=key&&live!=package&&choice.Selected!=package)
                actions.Children.Add(Btn("移除",()=>Ask("移除 "+label,"只移除此受保护副本。保留桌面安装和配置。","移除",
                    ()=>Run(t=>C.StageTunnel(package,true,t),"正在移除","已移除",completed:()=>TunnelCopies(back)),true),height:32,style:"ghost"));
            panel.Children.Add(Line().M(top:8));
            panel.Children.Add(Setting(label,note,actions));
        }
        Row(null);
        foreach(var package in C.Engines.Installed
            .Concat(state?.Installed??[]).Distinct())Row(package);
        if(C.Engines.Installed.Count==0)
            panel.Children.Add(P("先在普通窗口下载官方桌面包，再准备受保护副本。",13,"Muted").M(top:8));
        panel.Children.Add(P("切换前会核对桌面版摘要，不一致时停止切换。",13,"Muted").M(top:7));
        Show();
    }
}
