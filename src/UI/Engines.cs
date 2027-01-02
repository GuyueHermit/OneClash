using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    static Button EngineLink(string id,string icon,string title,string status,Action open)
    {
        var note=P(status,13);
        note.TextAlignment=TextAlignment.Right;
        var row=Columns("auto auto * auto",Sticker(icon,21).M(right:11),T(title,15,"Ink",true),
            note.At(Horizontal.Stretch).M(left:12,right:9),Icon("chevron",16));
        return Identify(Click(row,open,padding:Pad(7,12)),id,title+(status.Length>0?"，"+status:""));
    }

    void EnginesPanel(bool local=false,EngineRelease? available=null,bool latest=false)
    {
        local&=C.Active!=null;
        var engines=C.Engines;
        var choice=local?engines.For(C.Active):engines.Default;
        var running=C.Connected&&C.Runtime is CoreSession {IsTunnel:false} active?active.Package:null;
        string scope=local?"仅此订阅":"全局默认";
        void Back()=>EnginesPanel(local,available,latest);
        void Versions()=>EngineVersions(local,available,latest);
        var selected=choice.Artifact.Release;
        bool same=available!=null&&!choice.RequiresConfirmation&&selected.SameArtifact(available);
        var subtitle=HStack();
        if(same)
        {
            subtitle.Children.Add(Icon("check",15,"Good").M(right:4));
            bool current=latest&&!choice.Pending&&(running==null||running==choice.Artifact)&&
                (!C.Connected||C.KnownEngineFor(C.Active)==choice.Artifact);
            subtitle.Children.Add(T(current?"已是最新":"已安装",13,"Good"));
            subtitle.Children.Add(Btn("发布说明",()=>OpenPath(available!.Page),"corner","ghost",32,7).M(left:5));
        }
        else subtitle.Children.Add(T("官方稳定版 · Windows "+ProductInfo.Platform,13,"Sub"));
        var product=VStack(HStack(Heading("Mihomo",19),T(choice.RequiresConfirmation?"待确认":selected.Tag,16,"Ink").M(left:9)),
            subtitle.M(top:same?0:4));
        product.MinHeight=52;
        var check=Identify(Btn("检查更新",()=>EngineUpdate(local),"refresh","primary"),"core.check");
        var panel=VStack(Box(Columns("auto * auto",Sticker("corecat",45).M(right:12),
            product.At(Horizontal.Stretch),check.At(Horizontal.Right)),"Mint",15,Pad(15,14)).M(bottom:8));
        if(available!=null&&!same)
        {
            var installed=MihomoLock.Factory.Release.SameArtifact(available)?MihomoLock.Factory:
                engines.Installed.FirstOrDefault(p=>p.Release.SameArtifact(available));
            var action=installed==null?
                Btn("下载",()=>FetchEngine(available,local),"download","soft"):
                Btn(choice.RequiresConfirmation?"确认使用":"使用",()=>ApplyEngine(installed==MihomoLock.Factory?null:installed,local),style:"soft");
            var notes=Btn("发布说明",()=>OpenPath(available.Page),"corner","ghost",32,7);
            var release=VStack(T((latest?"官方最新":"指定版本")+" · "+available.Tag,15,"Ink",true),
                T((installed==null?"可下载":"已安装")+" · "+Size(available.Size),13,"Sub").M(top:4));
            panel.Children.Add(Columns("* auto auto",release.At(Horizontal.Stretch),notes.M(right:7),action.At(Horizontal.Right)).M(8,9,7,12));
            panel.Children.Add(Line().M(bottom:5));
        }
        if(choice.RequiresConfirmation)
            panel.Children.Add(P("旧版记录已备份，请先在「版本管理」确认桌面内核。",13,"Warn").M(7,6,7,6));
        if(!local&&C.Active!=null&&engines.Profiles.TryGetValue(C.Active.Id,out var own))
            panel.Children.Add(P(own.RequiresConfirmation?"请在「版本管理 → 仅此订阅」确认旧版选择。":
                "当前订阅单独使用 "+own.Artifact.Release.Tag+(own.Pending?" · 待生效":""),13,own.RequiresConfirmation?"Warn":"Sub").M(7,6,7,6));
        if(running!=null&&running!=choice.Artifact)
            panel.Children.Add(P("桌面正在使用 "+running.Release.Tag,13).M(7,2,7,5));
        string state=choice.RequiresConfirmation?" · 待确认":choice.Pending?" · 待生效":choice.CanRevert?" · 可回滚":"";
        panel.Children.Add(EngineLink("core.versions","mixer","版本管理",scope+state,Versions));

        var details=VStack(Heading("桌面内核",16),
            P("MetaCubeX / Mihomo · Windows "+ProductInfo.Platform,13).M(top:5),
            P(scope+" · "+(choice.RequiresConfirmation?"待确认":selected.Tag)+(choice.Pending?" · 待生效":""),13),
            P(running!=null?$"运行中 · {running.Release.Tag} · PID {C.Runtime!.ProcessId}":"未运行",13));
        if(!C.Connected&&C.State.LastEngine is {} last)details.Children.Add(P("上次运行 · "+last.Summary,13));
        details.Children.Add(P("独立测速 · "+C.ProbeSummary,13));
        panel.Children.Add(TunnelSummary(details,Back));
        if(C.Active is {} subject&&(EngineRules.Needed(subject)||ProviderSnapshot.Needed(subject)))
        {
            bool missing=ExternalInputs.Missing(subject);
            var snapshot=EngineLink("core.snapshot","folder","订阅快照",missing?"缓存集合":"更新本地快照",()=>
                    Ask("更新本地快照","按订阅来源更新集合。全部校验通过后保存，当前连接可能短暂中断。","继续",()=>
                        Run(t=>C.CacheRules(subject,t),"正在核对规则与代理集合","快照已保存",completed:Back)));
            (missing?panel:details).Children.Add(snapshot);
        }
        details.Children.Add(P(TunSafety.RuleRisk,13,"Warn").M(top:12));
        panel.Children.Add(EngineLink("core.details","pulse","运行详情",C.Testing?"测速中":Client.Describe(C.Prefs.Transport),
            ()=>Modal("运行详情",details,width:490,back:Back)));
        Modal("内核更新",panel,width:490);
    }

    void EngineVersions(bool local,EngineRelease? available,bool latest)
    {
        var engines=C.Engines;
        var choice=local?engines.For(C.Active):engines.Default;
        var running=C.Connected&&C.Runtime is CoreSession {IsTunnel:false} active?active.Package:null;
        void Back()=>EnginesPanel(local,available,latest);
        void Reload()=>EngineVersions(local,available,latest);
        var panel=VStack();
        if(C.Active!=null)
        {
            var scope=Segment(new[]{("全局默认",false),("仅此订阅",true)},local,
                next=>{if(next!=local)EngineVersions(next,available,latest);},id:"core.scope");
            panel.Children.Add(scope.M(bottom:6));
            if(engines.Profiles.TryGetValue(C.Active.Id,out var own))
            {
                if(local)panel.Children.Add(Columns("* auto",T("此订阅已单独指定",13,"Sub"),
                    Btn("跟随全局",()=>ApplyEngine(engines.Default.Selected,true,follow:true),style:"link",height:32,inset:6)).M(top:4));
                else panel.Children.Add(P("当前订阅单独使用 "+(own.RequiresConfirmation?"待确认的版本":own.Artifact.Release.Tag),13).M(top:4));
            }
        }
        if(choice.RequiresConfirmation)panel.Children.Add(P("旧版记录已备份，请确认要使用的版本。",13,"Warn").M(top:6));
        void Row(EnginePackage item)
        {
            var buttons=HStack();
            bool factory=item==MihomoLock.Factory;
            bool selected=choice.Artifact==item;
            bool rollback=choice.CanRevert&&choice.RollbackArtifact==item;
            string status=running==item?"使用中":selected?(choice.RequiresConfirmation?"待确认":choice.Pending?"待验证":"已选"):
                rollback?"上个版本":"已安装";
            if(!selected||choice.RequiresConfirmation||choice.Pending&&running!=null)
            {
                string title=selected&&choice.RequiresConfirmation?"确认使用":
                    choice.Pending&&choice.RollbackArtifact==item?"取消待应用":rollback?"回滚":factory?"恢复出厂":"使用";
                buttons.Children.Add(Btn(title,()=>ApplyEngine(factory?null:item,local),height:32,style:"soft"));
            }
            else buttons.Children.Add(Btn("查看影响",()=>ApplyEngine(factory?null:item,local,viewOnly:true),height:32,style:"ghost"));
            if(factory)
                buttons.Children.Add(Identify(IBtn("refresh","离线修复桌面出厂文件",()=>Ask("修复桌面出厂文件",
                    "请先断开连接。使用程序内置副本离线核对桌面文件，确认归属后仅修复损坏项。保留订阅、版本选择和服务副本。",
                    "核对并修复",()=>Run(C.RepairFactory,"正在核对出厂文件","出厂文件校验及自检通过",completed:Reload))),"core.factory.repair").M(left:6));
            else buttons.Children.Add(IBtn("download","重新下载并核对桌面文件",()=>FetchEngine(item.Release,local)).M(left:6));
            buttons.Children.Add(IBtn("copy","复制版本与 SHA-256",()=>
                Copy(item.Label+" · "+item.Release.Arch+"\nZIP  "+item.Release.Sha256+"\nEXE  "+item.Digest,"已复制版本信息")).M(left:8));
            if(!C.Referenced(item))buttons.Children.Add(IBtn("trash","移除此版本",()=>Ask("移除 "+item.Label,
                "仅清理未使用的桌面内核文件，保留服务副本和配置。","移除",()=>
                Run(t=>C.RemoveEngine(item,t),"正在移除","已移除",completed:Reload),true)).M(left:6));
            var version=VStack(T(item.Release.Tag,16,"Ink",true),
                T((factory?"出厂 · ":"")+status,13,selected&&!choice.RequiresConfirmation?"Accent":"Sub").M(top:4));
            var row=Columns("* auto",version.At(Horizontal.Stretch),buttons).M(4,13,0,13);
            row.ToolTip="SHA-256  "+item.Digest;
            panel.Children.Add(row);
        }
        Row(MihomoLock.Factory);
        foreach(var item in engines.Installed.Where(p=>p!=MihomoLock.Factory).OrderByDescending(p=>Version.Parse(p.Release.Tag[1..])))
        {
            panel.Children.Add(Line());
            Row(item);
        }
        panel.Children.Add(Line().M(bottom:9));
        panel.Children.Add(Columns("auto auto * auto",
            Identify(Btn("指定版本",()=>PickVersion(local,Reload),"search","ghost",inset:8),"core.pick"),
            Btn("导入官方 ZIP",()=>ImportEngine(local),"folder","ghost",inset:8).M(left:6),null,
            Btn("官方发布页",()=>OpenPath("https://github.com/MetaCubeX/mihomo/releases"),"corner","ghost",inset:8)));
        Modal("版本管理",panel,width:490,back:Back);
    }

    void PickVersion(bool local,Action back)
    {
        var input=Identify(EditBox(),"core.tag","Mihomo 正式版本号");
        Modal("指定版本",VStack(P("官方正式版本号，例如 "+ProductInfo.CoreVersion+"。",14),
            input.M(top:9)),()=>EngineUpdate(local,input.Text.Trim()),"检查版本",width:440,focus:input,back:back);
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
            },repair?"正在核对并修复":"正在校验并安装",completed:()=>EngineVersions(local,repair?null:r,false)),
            repair?(path==null?"重新下载":"核对并修复"):path==null?"下载并安装":"安装",width:520);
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
            void Back()
            {
                if(tunnel)TunnelCopies(()=>EnginesPanel(local));
                else EngineVersions(local,null,false);
            }
            void Show()=>Modal(title,panel,width:560,back:Back);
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
            Modal(title,panel,SwitchVersion,follow?"跟随全局":"保存选择",width:560,back:Back);
        },"正在核对本地订阅与内核");
    }
}
