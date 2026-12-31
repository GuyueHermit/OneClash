using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    void EnginesPanel(bool local=false)
    {
        var engines=C.Engines;
        var choice=local?engines.For(C.Active):engines.Default;
        var panel=VStack();
        var scope=Btn(local?"仅此订阅":"全局默认",()=>EnginesPanel(!local),style:"soft",height:32);
        scope.IsEnabled=C.Active!=null;
        var current=choice.Selected?.Label??"Mihomo "+C.Package.Version;
        panel.Children.Add(Columns("* auto",VStack(Heading(current,18),P(choice.Pending?"待连接验证":
            local&&C.Active!=null&&!engines.Profiles.ContainsKey(C.Active.Id)?"跟随全局":C.Connected?"运行中 · "+C.EngineName+" "+C.EngineVersion:"未运行",13)),scope));
        foreach(var (id,source) in EngineRelease.Sources)
        {
            var list=engines.Installed.Where(p=>p.Release.Id==id).ToArray();
            string text=list.Length==0?(id=="mihomo"?"随附 · "+ProductInfo.CoreBuild:"未安装"):
                string.Join("  ·  ",list.Select(p=>p.Release.Tag).TakeLast(3));
            var pick=Btn("版本",()=>EngineVersions(id,local),style:"outline",height:32);
            panel.Children.Add(Line().M(top:7));
            panel.Children.Add(Setting(source.Name,text,HStack(pick,IBtn("refresh","检查 "+source.Name+" 更新",()=>EngineUpdate(id,local)).M(left:12))));
        }
        foreach(var group in engines.Installed.Where(p=>p.Release.Extension!=null).GroupBy(p=>p.Release.Id))
        {
            panel.Children.Add(Line());
            panel.Children.Add(Setting(group.Key,"本地扩展 · "+group.Count()+" 个版本",
                Btn("管理",()=>EngineVersions(group.Key,local),style:"outline",height:32)));
        }
        panel.Children.Add(Line());
        var actions=HStack(Btn("导入内核包",()=>ImportEngine(local),"folder","ghost",inset:8));
        if(choice.Selected!=choice.Previous)
            actions.Children.Add(Btn("回滚",()=>ApplyEngine(choice.Previous,local),style:"ghost",inset:9));
        if(choice.Selected!=null)
            actions.Children.Add(Btn("切回随附版",()=>ApplyEngine(null,local),style:"ghost",inset:9));
        if(local&&C.Active!=null&&engines.Profiles.ContainsKey(C.Active.Id))
            actions.Children.Add(Btn("跟随全局",()=>Run(t=>C.ClearEngineOverride(t),"正在恢复","已跟随全局",true),style:"ghost",inset:8));
        panel.Children.Add(actions.M(top:11));
        if(C.Active is {} subject&&EngineRules.Needed(subject))
            panel.Children.Add(Btn(subject.RuleSnapshot==null?"缓存远程规则":"更新规则快照",()=>
                Ask("缓存远程规则","将直连订阅中声明的规则源。校验通过后供下次切换使用。","继续",()=>
                    Run(t=>C.CacheRules(subject,t),"正在读取规则","规则已缓存",completed:()=>EnginesPanel(local))),style:"ghost"));
        panel.Children.Add(Btn("安装外部适配器",()=>ImportExtension(local),style:"ghost",height:32));
        if(engines.Endpoint is {} linked)
            panel.Children.Add(Setting("已关联",linked.Address,HStack(
                Btn("检测并复制",()=>Run(t=>linked.Test(t),"正在检测",completed:()=>Copy(linked.Address,"已复制本机端点")),height:32),
                Btn("解除",()=>Run(t=>C.Link(null,t),completed:()=>EnginesPanel(local)),style:"ghost",height:32))));
        else panel.Children.Add(Btn("关联本机端点",()=>EndpointDialog(local),style:"ghost",height:32));
        if(choice.Verified!=null&&choice.Verified!=choice.Selected)
            panel.Children.Add(P("上次可用 · "+choice.Verified.Label,13).M(top:6));
        if(C.Runtime is TunSession pipe)panel.Children.Add(P("服务内核 · "+(pipe.Identity?.Version??"未知"),13).M(top:6));
        panel.Children.Add(P("官方包仅用于桌面 TCP。虚拟网卡、UDP 和局域网共享请保留随附版。",13).M(top:8));
        Modal("内核管理",panel,width:564);
    }

    void EndpointDialog(bool local)
    {
        bool socks=false;
        var input=Identify(EditBox(),"engines.endpoint","本机代理端口");
        var choice=Switch(false,v=>socks=v,"SOCKS5");
        var panel=VStack(Label("127.0.0.1 · 端口"),input,Columns("* auto",T("使用 SOCKS5",14),choice).M(top:12),
            P("仅检测并复制本机代理地址。外部程序由你管理。",13,"Sub").M(top:10));
        Modal("关联本机端点",panel,()=>Run(t=>C.Link(new(Number(input),socks),t),"正在检测",completed:()=>EnginesPanel(local)),"检测并关联");
    }

    void EngineVersions(string id,bool local,EngineRelease? latest=null)
    {
        bool official=EngineRelease.Sources.TryGetValue(id,out var source);
        var list=C.Engines.Installed.Where(p=>p.Release.Id==id).ToArray();
        var pins=EngineStore.Pinned().Where(p=>p.Id==id).ToList();
        if(latest!=null)pins.Insert(0,latest);
        var panel=VStack();
        foreach(var item in list.Select(x=>x.Release).Concat(pins).Distinct())
        {
            var installed=list.SingleOrDefault(p=>p.Release==item);
            var choice=local?C.Engines.For(C.Active):C.Engines.Default;
            bool active=installed!=null&&choice.Selected==installed;
            bool disabled=C.Engines.Disabled.Contains(item.Key);
            var buttons=HStack();
            if(active)buttons.Children.Add(Badge(choice.Pending?"待验证":"已选"));
            else if(installed!=null)
            {
                if(!disabled)buttons.Children.Add(Btn("切换",()=>ApplyEngine(installed,local),height:32));
                if(!official&&!C.Referenced(installed))buttons.Children.Add(Btn(disabled?"启用":"停用",()=>
                    Run(t=>C.ToggleExtension(installed,t),completed:()=>EngineVersions(id,local)),height:32,style:"ghost"));
                if(!C.Referenced(installed))buttons.Children.Add(Btn("移除",()=>Ask("移除 "+installed.Label,"同时移除此版本的回滚副本。保留订阅、选线和其他内核。","移除",
                    ()=>Run(t=>C.RemoveEngine(installed,t),"正在移除","已移除",completed:()=>EnginesPanel(local)),true),style:"ghost",height:32));
            }
            else buttons.Children.Add(Btn("下载",()=>FetchEngine(item,local),"download",height:32));
            var detail=(installed==null?Size(item.Size):disabled?"已停用":"已安装")+" · "+item.Arch+" · "+item.Sha256[..10];
            panel.Children.Add(Setting(item.Tag+(latest==item?" · 最新稳定版":""),detail,buttons));
        }
        panel.Children.Add(Line().M(0,4,0,12));
        if(!official)
        {
            panel.Children.Add(Btn("导入新版本",()=>ImportExtension(local),style:"ghost"));
            Modal(id,panel,width:540);return;
        }
        panel.Children.Add(HStack(Btn("返回",()=>EnginesPanel(local),style:"ghost"),
            Btn("上游发布记录",()=>OpenPath("https://github.com/"+source.Repo+"/releases"),"corner","ghost"),
            Btn("检查更新",()=>EngineUpdate(id,local),"refresh","ghost")));
        Modal(source.Name+" · 版本",panel,width:520);
    }
    void EngineUpdate(string id,bool local=false)
    {
        Run(async token=>EngineVersions(id,local,await EngineStore.Latest(id,token)),"正在检查官方版本");
    }
    void ImportExtension(bool local)
    {
        var picker=new Microsoft.Win32.OpenFileDialog{Title="选择可信适配器",Filter="本地扩展包|*.zip",CheckFileExists=true};
        if(picker.ShowDialog(this)!=true)return;
        Run(async t=>
        {
            var r=await EngineStore.InspectExtension(picker.FileName,t);
            if(C.Engines.Installed.Any(p=>p.Release.Id==r.Id&&p.Release.Tag==r.Tag))
                throw new UserError("此扩展版本已注册。");
            Ask("信任并安装外部程序？",r.Name+" "+r.Tag+" · "+r.Repo+" "+r.Extension!.AdapterVersion+
                "\n本地文件 · Windows "+r.Arch+" · 未验证发布者\nSHA-256  "+r.Sha256+
                "\n仅向适配器传入本机端口。内核可读取所转发的流量。两个程序均以当前用户权限运行，没有沙箱。仅安装可信来源。",
                "信任并安装",()=>Run(async token=>
                {
                    var pkg=await new EngineStore(C.Vault).Import(r,picker.FileName,token);
                    await C.AddEngine(pkg,token);
                },"正在安装","已安装",completed:()=>EnginesPanel(local)),true);
        },"正在静态检查");
    }
    void ImportEngine(bool local)
    {
        var picker=new Microsoft.Win32.OpenFileDialog{Title="选择官方内核压缩包",Filter="官方 ZIP 包|*.zip",CheckFileExists=true};
        if(picker.ShowDialog(this)!=true)return;
        var name=Path.GetFileName(picker.FileName);
        Run(async t=>
        {
            await using var input=File.OpenRead(picker.FileName);
            if(input.Length>128_000_000)throw new UserError("内核包过大。");
            var digest=Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(input,t));
            var r=EngineStore.Pinned().SingleOrDefault(x=>x.Asset==name&&x.Sha256==digest)
                ??throw new UserError("文件名或摘要与本机架构的已核验版本不符。");
            FetchEngine(r,local,picker.FileName);
        },"正在检查离线包");
    }
    void FetchEngine(EngineRelease r,bool local,string? path=null)
    {
        Ask("安装 "+r.Name+" "+r.Tag,r.Repo+" · Windows "+r.Arch+"\nSHA-256  "+r.Sha256+
            "\n下载 "+Size(r.Size)+" · 解压和临时空间未知\n校验官方摘要，未验证发布者签名。启用后可读取当前运行配置。",path==null?"下载并安装":"安装",()=>
            Run(async t=>
            {
                var store=new EngineStore(C.Vault);
                var pkg=path!=null?await store.Import(r,path,t):
                    await store.Download(r,new Progress<double>(v=>_busyProgress?.Invoke(v*100)),t);
                await C.AddEngine(pkg,t);
            },"正在校验并安装",completed:()=>EngineVersions(r.Id,local)));
    }
    void ApplyEngine(EnginePackage? pkg,bool local,Dictionary<string,string>? selected=null)
    {
        if(pkg!=null&&C.Engines.Disabled.Contains(pkg.Release.Key)){EnginesPanel(local);return;}
        var profile=C.Active;
        var title=pkg?.Label??"Mihomo "+C.Package.Version;
        var settings=C.Prefs;
        void Switch()=>
            Run(async t=>
            {
                if(profile!=C.Active||settings!=C.Prefs)throw new UserError("订阅或设置已变化，请重新选择。");
                await C.UseEngine(pkg,true,t,local,selected);
                RenderFrame();
            },"正在核验内核与配置","已保存内核选择",completed:()=>EnginesPanel(local));
        if(profile==null||!local&&C.Engines.Profiles.ContainsKey(profile.Id))
        {Ask("设为全局默认",title+" · 当前订阅不受影响","确认",Switch);return;}
        var target=selected!=null?profile with{Selection=selected}:C.EngineFor(profile)?.Release.Id==pkg?.Release.Id?
            profile:C.Engines.Restore(profile,pkg);
        var panel=VStack();
        Run(async ct=>
        {
            var cat=await Task.Run(()=>Configuration.Build(target,settings).Catalog,ct);
            if(pkg!=null)EngineCompatibility.Assess(pkg.Release.Id,ShareLinks.Parse(target.Body),cat,target);
            panel.Children.Add(Heading($"{cat.Usable}/{cat.Count} 个可用节点 · {cat.Rules.Count} 条规则",16));
            panel.Children.Add(P((local?"仅此订阅":"全局默认")+(pkg!=null?" · 仅桌面 TCP":"")+
                (C.Connected?" · 现有连接将中断":""),13).M(top:6));
            foreach(var n in cat.Nodes.Values.Where(n=>n.Restriction!=null).Take(20))
                panel.Children.Add(P(n.Name+" · "+n.Restriction,13,"Muted").M(top:5));
            if(cat.Usable==0&&cat.Providers.Count==0)
            {panel.Children.Add(P("无可用路径，请保留原内核。",14).M(top:12));Modal(title,panel);return;}
            foreach(var group in cat.Nodes.Values.Where(g=>g.Selectable&&g.Restriction==null))
            {
                var pin=target.Selection.GetValueOrDefault(group.Name);
                var key=pin==null?group.Now:cat.RestoreKey(pin,group);
                if(pin==null&&(group.Automatic||string.IsNullOrEmpty(key)))continue;
                if(key!=null&&cat.Nodes.GetValueOrDefault(key) is {Restriction:null})continue;
                panel.Children.Add(P(group.Name+" · 请为此内核重选",14).M(top:14));
                foreach(var member in group.Members.Where(k=>cat.Nodes.GetValueOrDefault(k) is {Restriction:null,BuiltIn:false}))
                    panel.Children.Add(Btn(member,()=>ApplyEngine(pkg,local,new(target.Selection){[group.Name]=cat.StoreKey(member)}),style:"ghost"));
                Modal(title,panel);return;
            }
            if(pkg!=null)
            {
                await using var check=await EngineWorker.Prepare(new(C.Vault),pkg,target,settings,ct);
                await check.Start(ct);
            }
            else await CoreSession.Validate(C.Package,C.Vault,target,settings,ct);
            Modal("切换到 "+title,panel,Switch,"确认切换",width:520);
        },"正在预检当前订阅");
    }
}
