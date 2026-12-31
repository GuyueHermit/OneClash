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
        panel.Children.Add(Line());
        var actions=HStack(Btn("导入内核包",()=>ImportEngine(local),"folder","ghost",inset:8));
        if(choice.Selected!=choice.Previous)
            actions.Children.Add(Btn("回滚",()=>ApplyEngine(choice.Previous,local),style:"ghost",inset:9));
        if(choice.Selected!=null)
            actions.Children.Add(Btn("切回原版配置",()=>ApplyEngine(null,local),style:"ghost",inset:9));
        if(local&&C.Active!=null&&engines.Profiles.ContainsKey(C.Active.Id))
            actions.Children.Add(Btn("跟随全局",()=>Run(t=>C.ClearEngineOverride(t),"正在恢复","已跟随全局",true),style:"ghost",inset:8));
        panel.Children.Add(actions.M(top:11));
        panel.Children.Add(P("官方包仅用于桌面 TCP。虚拟网卡、UDP 和局域网共享请保留随附版。",13).M(top:8));
        Modal("内核管理",panel,width:564);
    }

    void EngineVersions(string id,bool local,EngineRelease? latest=null)
    {
        var source=EngineRelease.Sources[id];
        var list=C.Engines.Installed.Where(p=>p.Release.Id==id).ToArray();
        var pins=EngineStore.Pinned().Where(p=>p.Id==id).ToList();
        if(latest!=null)pins.Insert(0,latest);
        var panel=VStack();
        foreach(var item in list.Select(x=>x.Release).Concat(pins).Distinct())
        {
            var installed=list.SingleOrDefault(p=>p.Release==item);
            var choice=local?C.Engines.For(C.Active):C.Engines.Default;
            bool active=installed!=null&&choice.Selected==installed;
            var buttons=HStack();
            if(active)buttons.Children.Add(Badge(choice.Pending?"待验证":"已选"));
            else if(installed!=null)
            {
                buttons.Children.Add(Btn("切换",()=>ApplyEngine(installed,local),height:32));
                if(!C.Referenced(installed))buttons.Children.Add(Btn("移除",()=>Ask("移除 "+installed.Label,"保留订阅和其他内核。","移除",
                    ()=>Run(t=>C.RemoveEngine(installed,t),"正在移除","已移除",completed:()=>EngineVersions(id,local)),true),style:"ghost",height:32));
            }
            else buttons.Children.Add(Btn("下载",()=>FetchEngine(item,local),"download",height:32));
            var detail=(installed==null?Size(item.Size):"已安装")+" · "+item.Arch+" · "+item.Sha256[..10];
            panel.Children.Add(Setting(item.Tag+(latest==item?" · 最新稳定版":""),detail,buttons));
        }
        panel.Children.Add(Line().M(0,4,0,12));
        panel.Children.Add(HStack(Btn("返回",()=>EnginesPanel(local),style:"ghost"),
            Btn("上游发布记录",()=>OpenPath("https://github.com/"+source.Repo+"/releases"),"corner","ghost"),
            Btn("检查更新",()=>EngineUpdate(id,local),"refresh","ghost")));
        Modal(source.Name+" · 版本",panel,width:520);
    }
    void EngineUpdate(string id,bool local=false)
    {
        Run(async token=>EngineVersions(id,local,await EngineStore.Latest(id,token)),"正在检查官方版本");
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
            "\n\n核对 GitHub 归档和文件摘要。启用后内核会读取当前订阅的运行配置。",path==null?"下载并安装":"安装",()=>
            Run(async t=>
            {
                var store=new EngineStore(C.Vault);
                var pkg=path!=null?await store.Import(r,path,t):
                    await store.Download(r,new Progress<double>(v=>_busyProgress?.Invoke(v*100)),t);
                await C.AddEngine(pkg,t);
            },"正在校验并安装",completed:()=>EngineVersions(r.Id,local)));
    }
    void ApplyEngine(EnginePackage? pkg,bool local)
    {
        var profile=C.Active;
        var title=pkg?.Label??"Mihomo "+C.Package.Version;
        var message=(local?"仅此订阅":"全局默认")+" · "+C.Catalog.Count+" 个节点";
        if(C.Connected)message+="\n将短暂断开现有连接。";
        if(pkg!=null)message+="\n桌面 TCP · 无 TUN、UDP 或局域网共享。";
        Ask("切换到 "+title,message,"预检并切换",()=>
            Run(async t=>
            {
                if(profile!=C.Active)throw new UserError("订阅已变化，请重新选择。");
                await C.UseEngine(pkg,true,t,local);
                RenderFrame();
            },"正在核验内核与配置","已保存内核选择",completed:()=>EnginesPanel(local)));
    }
}
