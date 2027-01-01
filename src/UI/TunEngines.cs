using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    FrameworkElement TunnelSummary(bool local)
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
        var next=C.Engines.Tunnel;
        if(location!=null)
        {
            note+=!C.CanStageTunnel?" · 请先更新服务":
                "\n下次使用 · "+(next.RequiresConfirmation?"待确认":next.Artifact.Release.Tag)+(next.Pending?" · 待生效":"");
            if(!next.RequiresConfirmation&&next.Artifact!=C.Engines.For(C.Active).Artifact)
                note+="\n桌面与虚拟网卡选择不同，测速需使用与业务同版的桌面文件。";
        }
        if(C.Engines.Tunnel.RequiresConfirmation)note+=" · 旧版记录已备份，请确认版本";
        return Setting(title,note,Btn("管理",()=>TunnelCopies(local),height:32,style:"outline"));
    }
    void TunnelCopies(bool local)
    {
        var root=C.TunnelLocation;
        bool direct=root is {Direct:true};
        string title=direct?"管理员直启":"服务副本";
        var panel=VStack();
        void Show()=>Modal(title,panel,width:580,leftFooter:Btn("返回内核更新",()=>EnginesPanel(local),style:"ghost"));
        if(!C.CanStageTunnel)
        {
            panel.Children.Add(P(root==null?"当前没有可用的绑定服务。桌面内核可独立使用。需要虚拟网卡时，请在「设置 → 网络与恢复」安装服务。":
                TunProtocol.UpgradeService,14));
            Show();return;
        }
        var state=C.TunnelInventory;
        panel.Children.Add(P(direct?"管理员专用目录与服务、桌面分开。此操作不会注册系统服务。":
            "每个受保护版本均从官方源独立下载，需要管理员授权。移除桌面版不会移除这里的副本。",14));
        panel.Children.Add(P("服务程序和内核独立维护。"+TunSafety.UdpRisk,13,"Muted").M(top:6));
        if(state==null)panel.Children.Add(P("尚未建立清单或目录不可读。可尝试准备副本或修复服务。",13).M(top:9));
        var active=C.Active;
        bool allowed=active!=null&&C.Prefs.Transport==Transport.Tun;

        if(!allowed)panel.Children.Add(P("选中订阅并设为虚拟网卡后，可预检、切换和回滚。",13).M(top:9));
        if(state is {Pending:{} queued,Trial:null})
            panel.Children.Add(Setting("待应用",queued,Btn("取消待应用",()=>Run(t=>C.CancelTunnel(queued,t),
                "正在取消",completed:()=>TunnelCopies(local)),style:"ghost",height:32)).M(top:6));
        var live=Client.TunnelPackage(C.Runtime);
        if(live!=null)
        {
            var id=C.Runtime is TunSession service?service.Identity:(C.Runtime as CoreSession)?.Identity;
            if(id!=null)panel.Children.Add(P($"运行中 · {live.Label} · PID {id.Pid} · 第 {id.Generation} 代\nSHA-256  {id.Digest}",13).M(top:10));
        }
        void Row(EnginePackage? package)
        {
            string key=TunInventory.Key(package),label=package?.Label??"随附 Mihomo "+ProductInfo.CoreVersion;
            bool prepared=package==null||state?.Installed.Contains(package)==true;
            bool desktop=package==null||C.Engines.Installed.Contains(package);
            string note=!prepared?"仅桌面":!desktop?"缺少同版桌面包":state?.Trial!=null&&state.Pending==key?"接管验证中":
                state?.Interrupted==key?"上次未完成":state?.Pending==key?"待应用":state?.Selected==key?"上次确认":state?.Previous==key?"可回滚":"已准备";
            var actions=HStack();
            if(!prepared&&package!=null)
                actions.Children.Add(Btn("准备副本",()=>Ask("准备 "+label,
                    package.Release.Repo+" · 重新下载 "+Size(package.Release.Size)+"\nSHA-256  "+package.Release.Sha256+
                    "\n内核将以高权限运行。校验官方摘要，不验证发布者签名。不会在准备时接管网络。","继续",()=>
                    Run(t=>C.StageTunnel(package,false,t),"正在独立下载并自检","副本已准备",completed:()=>TunnelCopies(local))),height:32));
            else if(prepared&&desktop&&allowed&&state?.Trial==null)
            {
                bool rollback=state?.Previous==key;
                string action=state?.Interrupted==key?"重试":rollback?"回滚":package==null?"切回随附版":"切换";
                actions.Children.Add(Btn(action,()=>ApplyEngine(package,false,tunnelRollback:rollback,tunnel:true),height:32));
            }
            if(package!=null&&prepared&&state!=null&&state.Trial==null&&state.Selected!=key&&state.Pending!=key&&state.Previous!=key&&live!=package)
                actions.Children.Add(Btn("移除",()=>Ask("移除 "+label,"只移除此受保护副本。保留桌面安装和配置。","移除",
                    ()=>Run(t=>C.StageTunnel(package,true,t),"正在移除","已移除",completed:()=>TunnelCopies(local)),true),height:32,style:"ghost"));
            panel.Children.Add(Line().M(top:8));
            panel.Children.Add(Setting(label,note,actions));
        }
        Row(null);
        foreach(var package in C.Engines.Installed
            .Concat(state?.Installed??[]).Distinct())Row(package);
        if(C.Engines.Installed.Count==0)
            panel.Children.Add(P("先在普通窗口下载官方桌面包，再准备受保护副本。",13,"Muted").M(top:8));
        panel.Children.Add(P("服务与桌面会核对同版摘要，版本不符会停止切换。服务选择与桌面默认版本分开保存。",13,"Muted").M(top:9));
        Show();
    }
}
