using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    void EnginesPanel(bool local=false,EngineRelease? available=null,bool latest=false)
    {
        var engines=C.Engines;
        var choice=local?engines.For(C.Active):engines.Default;
        var panel=VStack();
        var scope=Btn(local?"仅此订阅":"全局默认",()=>EnginesPanel(!local,available,latest),style:"soft",height:32);
        scope.IsEnabled=C.Active!=null;
        var running=C.Connected&&C.Runtime is CoreSession {IsTunnel:false} active?active.Package:null;
        string current=running!=null?"桌面运行中 · "+running.Release.Tag+" · PID "+C.Runtime!.ProcessId:"桌面未运行";
        string planned=choice.RequiresConfirmation?"待确认":choice.Artifact.Release.Tag+(choice.Pending?" · 待生效":"");
        panel.Children.Add(Columns("* auto",VStack(Heading(current,17),
            P((local?"此订阅下次使用 · ":"全局下次使用 · ")+planned+"    出厂 · "+ProductInfo.CoreVersion,13).M(top:5)),scope));
        if(!local&&C.Active!=null&&engines.Profiles.TryGetValue(C.Active.Id,out var own))
            panel.Children.Add(P("当前订阅已单独指定 · "+(own.RequiresConfirmation?"待确认":own.Artifact.Release.Tag)+
                (own.Pending?" · 待生效":""),13).M(top:4));
        if(!C.Connected)panel.Children.Add(P("上次运行 · "+(C.State.LastEngine?.Summary??"暂无已核验记录"),13).M(top:4));
        panel.Children.Add(P("独立测速 · "+C.ProbeSummary,13).M(top:4));
        panel.Children.Add(P(TunSafety.RuleRisk,13,"Warn").M(top:8));
        if(choice.RequiresConfirmation)panel.Children.Add(P("已备份旧版记录，请确认此范围使用的 Mihomo 版本后再连接。",14).M(top:9));
        else if(!local&&engines.For(C.Active).RequiresConfirmation)
            panel.Children.Add(P("当前订阅的旧版记录已备份。请切换到「仅此订阅」确认版本。",14).M(top:9));
        if(choice.Pending||choice.CanRevert)
            panel.Children.Add(P((choice.Pending?"取消待应用后 · ":"可回滚 · ")+
                choice.RollbackArtifact.Release.Tag,13,"Muted").M(top:5));
        panel.Children.Add(Line().M(top:10));
        panel.Children.Add(Setting("MetaCubeX / Mihomo","Windows "+ProductInfo.Platform+" · 官方稳定版",
            HStack(Btn("指定版本",()=>PickVersion(local),style:"ghost",height:32),
                Btn("检查更新",()=>EngineUpdate(local),"refresh",height:32))));
        if(available!=null)
        {
            bool installed=engines.Installed.Any(p=>p.Release==available)||available==MihomoLock.Factory.Release;
            var action=HStack(Btn("发布说明",()=>OpenPath(available.Page),"corner","ghost",height:32));
            if(!installed)action.Children.Add(Btn("下载",()=>FetchEngine(available,local),"download",height:32));
            panel.Children.Add(Setting((latest?"上游最新 · ":"指定版本 · ")+available.Tag,
                (installed?"本机已有":"可下载")+" · "+Size(available.Size),action));
        }
        void Row(EnginePackage item)
        {
            var buttons=HStack();
            bool factory=item==MihomoLock.Factory;
            bool selected=choice.Artifact==item;
            string status=running==item?"使用中":selected?(choice.RequiresConfirmation?"待确认":choice.Pending?"待验证":"已选"):
                choice.CanRevert&&choice.RollbackArtifact==item?"可回滚":"已安装";
            if(!selected||choice.RequiresConfirmation||choice.Pending&&running!=null)
            {
                string title=selected&&choice.RequiresConfirmation?"确认使用":
                    choice.Pending&&choice.RollbackArtifact==item?"取消待应用":status=="可回滚"?"回滚":factory?"恢复出厂":"使用";
                buttons.Children.Add(Btn(title,()=>ApplyEngine(factory?null:item,local),height:32));
            }
            else buttons.Children.Add(Btn("查看影响",()=>ApplyEngine(factory?null:item,local,viewOnly:true),height:32,style:"ghost"));
            if(factory)
                buttons.Children.Add(Identify(Btn("修复文件",()=>Ask("修复桌面出厂文件",
                    "请先断开连接。使用程序内置副本离线核对桌面文件，确认归属后仅修复损坏项。保留订阅、版本选择和服务副本。",
                    "核对并修复",()=>Run(C.RepairFactory,"正在核对出厂文件","出厂文件校验及自检通过",completed:()=>EnginesPanel(local))),
                    style:"ghost",height:32,inset:8),"core.factory.repair","离线修复桌面出厂文件"));
            else buttons.Children.Add(IBtn("download","重新下载并核对桌面文件",()=>FetchEngine(item.Release,local)).M(left:6));
            buttons.Children.Add(IBtn("copy","复制版本与 SHA-256",()=>
                Copy(item.Label+" · "+item.Release.Arch+"\nZIP  "+item.Release.Sha256+"\nEXE  "+item.Digest,"已复制版本信息")).M(left:8));
            if(!C.Referenced(item))buttons.Children.Add(IBtn("trash","移除此版本",()=>Ask("移除 "+item.Label,
                "仅清理未使用的桌面内核文件，保留服务副本和配置。","移除",()=>
                Run(t=>C.RemoveEngine(item,t),"正在移除","已移除",completed:()=>EnginesPanel(local)),true)).M(left:6));
            panel.Children.Add(Setting(item.Release.Tag+(factory?" · 出厂":""),status+" · SHA-256  "+item.Digest[..12],buttons));
        }
        panel.Children.Add(Line().M(top:6));
        Row(MihomoLock.Factory);
        foreach(var item in engines.Installed.Where(p=>p!=MihomoLock.Factory).OrderByDescending(p=>Version.Parse(p.Release.Tag[1..])))Row(item);
        var actions=HStack(Btn("导入官方 ZIP",()=>ImportEngine(local),"folder","ghost",inset:8),
            Btn("上游版本",()=>OpenPath("https://github.com/MetaCubeX/mihomo/releases"),"corner","ghost",inset:8));
        if(local&&C.Active!=null&&engines.Profiles.ContainsKey(C.Active.Id))
            actions.Children.Add(Btn("跟随全局",()=>ApplyEngine(engines.Default.Selected,true,follow:true),style:"ghost",inset:8));
        panel.Children.Add(actions.M(top:7));
        if(C.Active is {} subject&&(EngineRules.Needed(subject)||ProviderSnapshot.Needed(subject)))
            panel.Children.Add(Btn(ExternalInputs.Missing(subject)?"缓存规则与代理集合":"更新本地快照",()=>
                Ask("更新本地快照","按订阅声明的来源更新集合。全部校验通过后保存，连接中的线路可能短暂中断。","继续",()=>
                    Run(t=>C.CacheRules(subject,t),"正在核对规则与代理集合","快照已保存",completed:()=>EnginesPanel(local))),style:"ghost"));
        panel.Children.Add(Line().M(top:8));
        panel.Children.Add(TunnelSummary(local));
        Modal("内核更新",panel,width:590);
    }

    void PickVersion(bool local)
    {
        var input=Identify(EditBox(),"core.tag","Mihomo 正式版本号");
        Modal("指定正式版本",VStack(P("输入上游正式标签，例如 "+ProductInfo.CoreVersion+"。检查成功后也可离线导入同名 ZIP。",14),
            input.M(top:12)),()=>EngineUpdate(local,input.Text.Trim()),"检查版本",width:480);
    }
    void EngineUpdate(bool local=false,string? tag=null)
    {
        Run(async token=>EnginesPanel(local,await new EngineStore(C.Vault).Discover(tag,token),tag==null),"正在检查官方版本");
    }
    void ImportEngine(bool local)
    {
        var picker=new Microsoft.Win32.OpenFileDialog{Title="选择官方内核压缩包",Filter="官方 ZIP 包|*.zip",CheckFileExists=true};
        if(picker.ShowDialog(this)!=true)return;
        Run(t=>
        {
            var release=new EngineStore(C.Vault).IdentifyArchive(picker.FileName);
            if(new FileInfo(picker.FileName).Length!=release.Size)throw new UserError("压缩包大小与官方记录不符。");
            FetchEngine(release,local,picker.FileName);
            return Task.CompletedTask;
        },"正在检查离线包");
    }
    void FetchEngine(EngineRelease r,bool local,string? path=null)
    {
        bool repair=C.Engines.Installed.Any(p=>p.Release==r)||r==MihomoLock.Factory.Release;
        bool sync=!repair&&C.CanStageTunnel&&C.TunnelLocation is {Direct:false};
        var details=VStack(P(r.Repo+" · Windows "+r.Arch+"\nSHA-256  "+r.Sha256+
            "\n压缩包 "+Size(r.Size)+" · 请预留 300 MB 临时空间\n核对官方 SHA-256 并在本机自检。"+(repair?"":"安装后需手动选择版本。"),14));
        if(repair)details.Children.Add(P("仅核对并修复同版桌面文件。不会变更版本选择或服务副本。",13).M(top:10));
        else if(sync)
            details.Children.Add(Setting("同步到服务副本","管理员授权后另从官方源下载 "+Size(r.Size)+"。关闭后仅安装到桌面。",
                Switch(true,value=>sync=value,"同步到服务副本")).M(top:12));
        else details.Children.Add(P("本次只安装桌面版，不会自动安装或更新虚拟网卡服务。",13).M(top:10));
        Modal((repair?"核对 ":"安装 ")+r.Name+" "+r.Tag,details,()=>
            Run(async t=>
            {
                var store=new EngineStore(C.Vault);
                var pkg=path!=null?await store.Import(r,path,t):
                    await store.Download(r,new Progress<double>(v=>_busyProgress?.Invoke(v*100)),t);
                await C.AddEngine(pkg,t);
                if(sync)
                {
                    try{await C.StageTunnel(pkg,false,t);}
                    catch(Exception error) when(error is not OutOfMemoryException)
                    {
                        throw new UserError("桌面版已安装，服务副本未确认同步。可在「服务副本」重试。\n"+Journal.Friendly(error),error);
                    }
                }
            },repair?"正在核对并修复":"正在校验并安装",completed:()=>EnginesPanel(local)),repair?(path==null?"重新下载":"核对并修复"):path==null?"下载并安装":"安装",width:520);
    }
    void ApplyEngine(EnginePackage? pkg,bool local,Dictionary<string,string>? selected=null,bool tunnelRollback=false,
        bool tunnel=false,bool follow=false,bool viewOnly=false)
    {
        Run(async ct=>
        {
            var review=await C.ReviewEngine(pkg,local,tunnel,selected,ct);
            var settings=review.Settings;
            var panel=VStack();
            bool now=false;
            void SwitchVersion()=>Run(async token=>
            {
                if(follow)await C.ClearEngineOverride(token,review);
                else await C.UseEngine(pkg,now,token,local,review,tunnelRollback,tunnel);
                RenderFrame();
            },"正在核验内核与配置",follow?"已跟随全局":now?"已切换运行版本":"已保存下次连接版本",
                completed:()=>EnginesPanel(local));
            string scope=tunnel?"虚拟网卡":follow?"跟随全局":local?"仅此订阅":"桌面全局默认";
            string mode=settings.Mode switch{Routing.Direct=>"直连",Routing.Global=>"全局",_=>"规则"};
            string title=(viewOnly?"检查 ":"使用 ")+review.Artifact.Label;
            var back=Btn("返回内核更新",()=>EnginesPanel(local),style:"ghost");
            void Show()=>Modal(title,panel,width:560,leftFooter:back);
            panel.Children.Add(Heading(scope+" · "+Client.Describe(settings.Transport)+" · "+mode,16));
            panel.Children.Add(P("仅读取本地存档，不刷新订阅。预检通过后仍需在连接时验证。",13).M(top:4));
            if(review.Active is {} current)
            {
                panel.Children.Add(Line().M(top:12));
                panel.Children.Add(Columns("* auto",T(current.Title,14,"Ink",true),
                    Badge(current.Label,current.Status==EngineStatus.Checked?"Accent":"Warn")).M(top:10));
                if(current.Summary.Length>0)panel.Children.Add(P(current.Summary,13,"Ink").M(top:5));
                panel.Children.Add(P(current.Detail,13).M(top:4));
                if(review.Directory is {} catalog)
                {
                    var reasons=catalog.Nodes.Values.Where(n=>n.Restriction!=null).Select(n=>n.Name+" · "+n.Restriction);
                    foreach(string detail in reasons.Take(5))panel.Children.Add(P(detail,13,"Warn").M(top:4));
                    int more=reasons.Skip(5).Count();
                    if(more>0)panel.Children.Add(P($"另有 {more} 个节点受限，可在节点列表查看。",13).M(top:4));
                    if(catalog.Skipped>0)panel.Children.Add(P($"导入时跳过了 {catalog.Skipped} 项。",13).M(top:4));
                }
            }
            else if(review.State.Active!=null)panel.Children.Add(P("当前订阅使用独立版本，这次操作不会更改它的内核或连接。",13).M(top:10));
            if(review.Independent>0)panel.Children.Add(P($"已跳过 {review.Independent} 份使用独立版本的订阅。",13,"Muted").M(top:4));
            var others=review.Profiles.Where(x=>x.Id!=review.State.ActiveId).ToArray();
            if(others.Length>0)
            {
                panel.Children.Add(Label($"其他受影响的订阅 · {others.Length}").M(top:14,bottom:6));
                var lines=others.OrderByDescending(row=>row.Status)
                    .Select(row=>row.Title+" · "+row.Label+"\n"+(row.Summary.Length>0?row.Summary+" · ":"")+row.Detail);
                var details=Identify(EditBox(string.Join("\n\n",lines),true,others.Length==1?85:156),
                    "engine.impact.others","其他受影响的订阅");
                details.IsReadOnly=true;
                details.FontSize=13;
                panel.Children.Add(details);
                if(others.Any(row=>row.Status is EngineStatus.Unknown or EngineStatus.Blocked))
                    panel.Children.Add(P("其他订阅的配置会保留。缺少快照或不兼容的订阅需要单独处理。",13,"Warn").M(top:6));
                if(tunnel)panel.Children.Add(P("其他订阅仅在桌面核验，尚未交给服务。",13).M(top:4));
            }
            if(settings.Mode==Routing.Rule)panel.Children.Add(P(TunSafety.RuleRisk,13,"Warn").M(top:9));
            if(tunnel)panel.Children.Add(P("网络栈 · "+settings.TunStack,13).M(top:5));
            if(viewOnly){Show();return;}
            if(review.Reselect is {} group&&review.Directory is {} directory)
            {
                if(tunnel!=(C.Prefs.Transport==Transport.Tun))
                {
                    panel.Children.Add(P("请先切换到对应的接入方式，再重选线路。",13,"Warn").M(top:8));
                    Show();return;
                }
                // Reconfirm only the selected member. Never clear the other
                // groups' saved source proofs or offer implicit direct routes.
                var options=group.Members.Where(key=>directory.Nodes.GetValueOrDefault(key) is
                    {Restriction:null,BuiltIn:false} node&&!directory.DirectAlias(key)&&
                    node.Type.ToLowerInvariant() is not ("reject" or "reject-drop")).ToArray();
                var filter=Identify(EditBox(),"engine.impact.search","搜索可用成员");
                var choices=VStack();
                void Refresh()
                {
                    choices.Children.Clear();
                    string term=filter.Text.Trim();
                    var matches=options.Where(key=>key.Contains(term,StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(key=>key==term).Take(9).ToArray();
                    foreach(string member in matches.Take(8))
                        choices.Children.Add(Btn(member,()=>
                        {
                            if(!ReferenceEquals(review.State,C.State)){Notify("订阅已变化，请重新预检。",true);return;}
                            var pins=new Dictionary<string,string>(review.Changes){[group.Name]=directory.StoreKey(member)};
                            ApplyEngine(pkg,local,pins,tunnelRollback,tunnel,follow);
                        },style:"ghost"));
                    if(matches.Length==0)choices.Children.Add(P("没有匹配的可用成员。请保留原版本。",13));
                    else if(matches.Length>8)choices.Children.Add(P("显示前 8 项，可输入名称筛选。",13));
                }
                filter.TextChanged+=(_,_)=>Refresh();
                panel.Children.Add(InputWithHint(filter,"搜索可用成员",true).M(top:10));
                panel.Children.Add(choices.M(top:4));
                Refresh();Show();return;
            }
            if(!review.Ready||follow&&(C.Connected||C.Engines.Default.RequiresConfirmation))
            {
                if(follow&&C.Connected)panel.Children.Add(P("请断开后恢复默认内核。",13,"Warn").M(top:10));
                if(follow&&C.Engines.Default.RequiresConfirmation)panel.Children.Add(P("请先确认全局默认版本。",13,"Warn").M(top:10));
                Show();return;
            }
            if(!follow&&review.CanSwitchNow)
                panel.Children.Add(Setting("立即切换","会短暂断开并重新连接。关闭时在下次连接生效。",
                    Switch(false,value=>now=value,"立即切换内核")).M(top:10));
            Modal(title,panel,SwitchVersion,follow?"跟随全局":"保存选择",width:560);
        },"正在核对本地订阅与内核");
    }
}
