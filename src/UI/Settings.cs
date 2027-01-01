using System.Security.Cryptography;
using static OneClash.UI.Ui;

namespace OneClash.UI;

internal enum SettingsGroup { Common, Network, Measure, Appearance, Maintenance }

internal sealed partial class MainShell
{
    static readonly (string Label,Appearance Key)[] ThemeOptions=[("跟随系统",Appearance.Auto),("浅色",Appearance.Light),("深色",Appearance.Dark)];
    static readonly (string Label,SettingsGroup Key)[] TabOptions=[
        ("常用",SettingsGroup.Common),("网络与恢复",SettingsGroup.Network),("测速与统计",SettingsGroup.Measure),
        ("外观与快捷操作",SettingsGroup.Appearance),("维护与关于",SettingsGroup.Maintenance)];
    SettingsGroup _settingsTab;
    string? _settingsFocus;
    readonly Dictionary<SettingsGroup,ReadingPosition> _settingsPlaces=Enum.GetValues<SettingsGroup>().ToDictionary(key=>key,_=>new ReadingPosition());
    static readonly (string Label,string Key)[] StackOptions=[("Mixed","mixed"),("System","system"),("gVisor","gvisor")];
    static readonly (string Label,string Key)[] LogOptions=[("日志 · 信息","info"),("日志 · 警告","warning"),("日志 · 错误","error"),("日志 · 调试","debug"),("关闭日志","silent")];
    internal void SettingsTab(SettingsGroup tab,string? anchor=null)
    {
        _settingsTab=tab;_settingsFocus=anchor;
        if(_current==Section.Settings)Page(true);else Go(Section.Settings);
    }
    void ApplySettings(Preferences settings,bool dismiss=false,Preferences? original=null)
        =>Run(t=>C.Customize(settings,t,original),"正在应用设置",dismiss?"设置已保存":null,dismiss);
    static FrameworkElement Setting(string title,string description,FrameworkElement control)
    {
        var desc=VStack(T(title,14.2,"Ink",true),description.Length==0?null:P(description,13,"Sub").M(top:3));
        return Columns("* auto",desc.At(Horizontal.Stretch).M(right:20),control.At(Horizontal.Right)).M(0,15,0,15);
    }
    FrameworkElement ToggleSetting(string title,string help,bool value,Func<bool,Preferences> change)
    {
        var control=Switch(value,v=>ApplySettings(change(v)),title);
        var row=Setting(title,"",control);
        if(help.Length>0)
        {
            row.ToolTip=help;
            System.Windows.Automation.AutomationProperties.SetHelpText(control,help);
        }
        return row;
    }
    static Border PanelCard(params FrameworkElement[] options)
    {
        var stack=VStack();
        foreach(var option in options)
        {
            if(stack.Children.Count>0)stack.Children.Add(Line());
            stack.Children.Add(option);
        }
        return Card(stack,new Thickness(21,2,21,2)).M(0,0,2,15);
    }

    internal void ProtectionDialog()
    {
        Modal("断线保护范围",VStack(
            P("普通恢复会在内核意外停止后断开。自动重连会尝试恢复原订阅和节点，重试期间可能直连。主动断开或退出会取消重试。",13.5,"Sub"),
            P("系统代理只影响遵循代理设置的程序。外部接管后保留新设置，异常退出后会尝试还原原代理。仅本地端口只处理发到该端口的连接。",13.5,"Sub").M(top:13),
            P("虚拟网卡只接管已路由到它的流量。更新服务、切换订阅或网卡失联可能中断接入。三种方式都无法保证断线期间全设备阻断。",13.5,"Sub").M(top:13),
            P("恢复网络时先断开 OneClash，再检查系统和应用的代理设置。",13.5,"Ink").M(top:13)),width:470);
    }

    FrameworkElement SettingsView()
    {
        var prefs=C.Prefs;
        var group=_settingsTab;
        var tabs=Segment(TabOptions,group,next=>SettingsTab(next,"tab"),44,"settings.tab");
        var content=VStack();
        var view=Identify(Scroll(content),"settings.list");
        var anchors=new Dictionary<string,FrameworkElement>();
        var place=_settingsPlaces[group];
        var jump=_settingsFocus;
        _settingsFocus=null;
        FrameworkElement Row(string key,FrameworkElement row)
        {
            anchors.Add(key,row);
            return Identify(row,"settings."+key);
        }
        void Add(params FrameworkElement[] children)=>content.Children.Add(PanelCard(children));
        var reload=C.Connected?"保存后热重载。":"下次连接生效。";
        switch(group)
        {
            case SettingsGroup.Common:
                Add(Row("privacy",Setting("临时遮罩","",
                    Btn("开启遮罩",Cover,"privacy","soft"))));
                if(C.StartupMoved)Add(Setting("更新开机启动项","启动项仍指向其他版本或旧的启动参数。",Btn("使用当前版本",
                    ()=>Run(_=>C.RepairStartup(),success:"开机启动项已更新"),"refresh","soft")));
                Add(Row("startup",ToggleSetting("开机自启","",prefs.Autostart,v=>C.Prefs with {Autostart=v})),
                    ToggleSetting("静默启动","",prefs.Silent,v=>C.Prefs with{Silent=v}),
                    ToggleSetting("启动后自动连接",prefs.Transport==Transport.Tun&&!TunService.Installed?"需先安装虚拟网卡服务":"",prefs.AutoConnect,v=>C.Prefs with{AutoConnect=v}),
                    ToggleSetting("关闭时最小化到托盘","",prefs.KeepInTray,v=>C.Prefs with{KeepInTray=v}));
                Add(ToggleSetting("桌面通知","",prefs.ShowNotifications,v=>C.Prefs with{ShowNotifications=v}),
                    Row("links",Setting("网页一键导入","",Switch(!_preview&&ImportLink.Registered,
                        enabled=>{if(!_preview)ImportLink.Register(enabled);Page(true);},"网页一键导入"))));
                break;
            case SettingsGroup.Network:
                var access=AccessSwitch(38);access.Width=252;
                var recovery=Segment(new (string,bool)[]{("普通恢复",false),("自动重连",true)},prefs.Reconnect,
                    enabled=>ApplySettings(C.Prefs with {Reconnect=enabled}),38);
                recovery.Width=215;
                Add(Row("access",Setting("接入方式",C.Connected?"切换时将重连":"",access)),
                    Row("strict-route",ToggleSetting("严格路由","仅用于虚拟网卡。关闭后，DNS 或物理 IPv6 流量可能绕过虚拟网卡。",
                        prefs.StrictRoute,v=>C.Prefs with{StrictRoute=v})),
                    Row("port",Setting("HTTP / SOCKS5 混合端口","127.0.0.1:"+prefs.Port,HStack(
                        IBtn("copy","复制 HTTP 地址",()=>CopyAddress()),
                        IBtn("terminal","复制 PowerShell 环境变量",CopyTerminal).M(right:8),
                        Identify(Btn("更改",PortDialog),"settings.port.edit")))),
                    Setting("系统代理绕过列表","",Btn("编辑列表",BypassDialog)),
                    Setting("允许局域网连接",prefs.AllowLan?"已开启 · 需要认证":"",
                        Btn(prefs.AllowLan?"管理共享":"配置共享",LanDialog,"network")));
                Add(Row("recovery",Setting("断线恢复",prefs.Reconnect?"最多重试 3 次，期间可能直连":"",recovery)),
                    Setting("断线保护不可用",prefs.Reconnect?"":"断线后可能直连",Btn("保护范围",ProtectionDialog,"shield")),
                    ToggleSetting("切换节点后断开旧连接","切换时关闭全部活动连接",prefs.DisconnectOnSwitch,v=>C.Prefs with{DisconnectOnSwitch=v}));
                Add(Row("service",ServiceRow()),
                    Row("tun",Setting("TUN 虚拟网卡",$"{prefs.TunStack}  ·  MTU {prefs.Mtu}",Btn("网卡选项",TunDialog,"shield"))),
                    ToggleSetting("通过系统代理更新订阅","",prefs.UpdateViaProxy,v=>C.Prefs with{UpdateViaProxy=v}));
                Add(Row("tun-ipv6",Setting("TUN IPv6 接管","",HStack(T((C.Active?.Family??TunFamily.Auto).Label(),14,"Accent",true).M(right:12),
                        Btn("接管选项",FamilyDialog)))),
                    ToggleSetting("TCP 并发","同时尝试目标域名的多个 IP 地址。"+reload,prefs.TcpConcurrent,v=>C.Prefs with{TcpConcurrent=v}),
                    ToggleSetting("识别连接进程","关闭后仅在规则需要时查询。"+reload,prefs.IdentifyProcesses,v=>C.Prefs with{IdentifyProcesses=v}),
                    ToggleSetting("强制域名嗅探","识别 HTTP、TLS 和 QUIC，关闭时沿用订阅。"+reload,prefs.Sniff,v=>C.Prefs with{Sniff=v}));
                var optimize=Segment(new[]{("关闭",false),("自动",true)},C.State.AutoTunDns,
                    v=>Run(_=>C.SetAutoDns(v),completed:()=>SettingsTab(SettingsGroup.Network,"nrpt")),38);
                optimize.Width=176;
                string dnsStatus=C.DnsPolicy!=DnsState.Off?C.DnsPolicy.Describe():C.State.AutoTunDns?"仅限隔离实验":"";
                Add(Row("nrpt",Setting("TUN DNS 优化",dnsStatus,optimize)),
                    Setting("解析路径","",Btn("只读诊断",DnsPaths,"diagnostics")));
                Add(Row("dns",Setting("DNS 服务器",string.IsNullOrWhiteSpace(prefs.DnsServers)?"":"自定义",Btn("设置 DNS",DnsDialog,"nodes"))),
                    Setting("DNS 查询","",Btn("查询",ResolveDialog,"search")),
                    Setting("清理缓存","",HStack(
                        Btn("DNS",()=>RuntimeWork((s,t)=>s.Flush(false,t),"清理 DNS 缓存")),
                        Btn("Fake IP",()=>RuntimeWork((s,t)=>s.Flush(true,t),"清理 Fake IP 缓存")).M(left:8))));
                break;
            case SettingsGroup.Measure:
                Add(Row("test",Setting("节点测速",$"延迟 {prefs.Timeout/1000d:0.#} 秒 · 并发 {prefs.Parallelism} 项{(C.Testing?" · 下批生效":"")}",Btn("测速选项",TestDialog,"speed"))),
                    ToggleSetting("统一延迟","使用第二次请求估算实际使用延迟。"+reload,prefs.UnifiedDelay,v=>C.Prefs with{UnifiedDelay=v}));
                string limit=C.Usage.Unreadable?"历史读取失败，保留原文件":C.Usage.LimitMiB==0?"":$"每月提醒 {C.Usage.LimitMiB:N0} MiB";
                Add(Row("usage",Setting("流量统计",limit,Btn("查看统计",()=>UsageDialog(),"wave","soft"))),
                    Setting("活动连接","",Btn("查看连接",()=>Go(Section.Flows),"connections")));
                break;
            case SettingsGroup.Appearance:
                var appearance=Segment(ThemeOptions,prefs.Theme,ChangeTheme,38);appearance.Width=245;
                var cards=Segment(new[]{("列表",false),("卡片",true)},C.State.NodeCards,v=>Run(_=>C.Display(cards:v)),38);
                cards.Width=176;
                var headings=Segment(new[]{("系统",true),("手写",false)},C.State.SystemHeadings,
                    value=>Run(async _=>{await C.Display(systemHeadings:value);RenderFrame();}),38);
                headings.Width=176;
                Add(Row("theme",Setting("界面外观","",appearance)),
                    Row("headings",Setting("界面字体","",headings)),
                    Row("art",Setting("显示首页插画","",
                        Switch(C.State.ShowIllustration,v=>Run(_=>C.Display(illustration:v)),"显示首页插画"))),
                    Setting("节点布局","",cards));
                Add(Row("keys",Setting("键盘快捷键",ShortcutSummary(),Btn("快捷键",Shortcuts,"command"))));
                break;
            case SettingsGroup.Maintenance:
                var mark=new Image{Source=Bitmap("mark.png"),Width=48,Height=48};
                RenderOptions.SetBitmapScalingMode(mark,BitmapScalingMode.HighQuality);
                var name=VStack(Heading("OneClash",22),T($"版本 {ProductInfo.Version}   ·   Windows {ProductInfo.Platform}",13,"Sub").M(top:4));
                content.Children.Add(Card(Columns("auto * auto",mark.M(right:15),name.At(Horizontal.Stretch),Badge(C.Connected?"运行中":"待机",C.Connected?"Good":"Muted",C.Connected?"Mint":"Well"))).M(0,0,2,15));
                Add(Row("software",Setting("软件更新","",Btn("检查软件更新",CheckClientUpdates,"download","primary"))),
                    Row("core",Setting("Mihomo  "+C.Package.Label,C.State.CoreTrial?"首次连接失败将自动回退":C.Connected?"断开后可切换内核":"独立更新，无需升级客户端",Btn("检查内核更新",CheckUpdates,"refresh"))),
                    Setting("上游原版 · 仅桌面","适用于简单静态订阅，虚拟网卡服务使用随附版",Btn("选择版本",UpstreamDialog,"download")),
                    Setting("随附内核  "+ProductInfo.CoreBuild,"",C.State.Upgrade==null?Badge("使用中","Accent","Selected"):Btn("切回随附版",()=>Run(t=>C.SwitchCore(null,t),"正在切换内核","已切回随附版"))),
                    Setting("虚拟网卡服务",TunService.Conflict?"同名服务不可用":TunService.Installed?TunService.InspectHost().Summary:"未安装",
                        Btn("查看服务",()=>SettingsTab(SettingsGroup.Network,"service"),"shield")));
                if(C.State.PreviousCore is {} previous&&previous!=C.State.Upgrade)
                    Add(Setting("上一内核  "+previous.Version,previous.Ticket==null?"上游原版":"独立版 Route4",
                        Btn("回退",()=>Run(t=>C.SwitchCore(previous,t),"正在验证上一内核","已回退"))));
                Add(Row("diagnostics",Setting("运行诊断","",Btn("运行检查",Diagnostics,"diagnostics"))),
                    Setting("重启内核",C.Connected?"将断开当前连接":"",Btn("重启",()=>{if(!C.Connected){Notify("当前尚未连接");return;}Run(C.Restart,"正在重启内核","内核已重新启动");},"power")),
                    Setting("内核日志级别",(prefs.Level=="debug"?"调试日志可能包含访问记录。":"")+(C.Runtime is TunSession?"下次连接生效":""),Choice(LogOptions,prefs.Level,value=>ApplySettings(C.Prefs with{Level=value}),145)));
                Add(ToggleSetting("自动更新 GEO 数据","连接时启用内核的 GeoIP 与 GeoSite 定期更新。"+reload,prefs.AutoGeo,v=>C.Prefs with{AutoGeo=v}),
                    Setting("手动更新 GEO","",Btn("立即更新",()=>RuntimeWork((s,t)=>s.UpdateGeo(t),"更新 GEO 数据"),"refresh")));
                Add(Row("backup",Setting("订阅与配置备份","仅本机同一 Windows 账户可恢复",HStack(
                        Btn("备份",SaveBackup,"download"),Btn("恢复",RestoreBackup,"refresh").M(left:8)))),
                    Setting("本机数据","",Btn("打开目录",()=>OpenPath(C.Vault.Root),"folder")),
                    Setting("开源组件","",Btn("查看许可",()=>ShowLicense("MihomoLicense"),"logs")),
                    Setting("官方内核仓库","github.com/MetaCubeX/mihomo",Btn("访问",()=>OpenPath("https://github.com/MetaCubeX/mihomo"),"corner")));
                break;
        }
        KeepPlace(place,view,anchors);
        if(jump!=null)Dispatcher.BeginInvoke(DispatcherPriority.Loaded,()=>
        {
            if(_current!=Section.Settings||!_body.IsAncestorOf(view)||_dialog.Visibility==Visibility.Visible)return;
            if(jump=="tab")
            {
                int index=Array.FindIndex(TabOptions,o=>o.Key==group);
                if(tabs.Children[1] is Grid buttons&&buttons.Children[index] is Button tab)tab.Focus();
            }
            else if(anchors.TryGetValue(jump,out var row))
            {
                view.ScrollToVerticalOffset(view.VerticalOffset+row.TranslatePoint(new(),view).Y-12);
                if(!row.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)))
                {
                    row.Focusable=true;row.Focus();
                }
            }
        });
        return Rows("auto 16 *",tabs,null,view);
    }
    void OpenPath(string file)
    {
        try { Process.Start(new ProcessStartInfo(file){UseShellExecute=true})?.Dispose(); }
        catch(Exception ex){Report(ex);}
    }
    void SaveBackup()
    {
        if(C.State.Profiles.Count==0){Notify("还没有可备份的配置");return;}
        var save=new Microsoft.Win32.SaveFileDialog{Title="保存加密备份",Filter="OneClash 本机备份|*.oneclash",FileName="OneClash-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")};
        if(save.ShowDialog(this)==true)Run(_=>C.Backup(save.FileName),"正在生成本机加密备份","已保存加密备份");
    }
    void RestoreBackup()
    {
        var open=new Microsoft.Win32.OpenFileDialog{Title="选择本机备份",Filter="OneClash 本机备份|*.oneclash",CheckFileExists=true};
        if(open.ShowDialog(this)!=true)return;
        Run(async token=>
        {
            var archive=await Task.Run(()=>ProfileBackup.Open(open.FileName),token);
            Ask("合并备份中的配置？",$"此备份创建于 {archive.Created.LocalDateTime:yyyy-MM-dd HH:mm}，包含 {archive.Profiles.Count} 份配置。仅添加新配置，跳过重复的订阅地址和本地内容。","合并",()=>Run(t=>C.Merge(archive,t),"正在逐项校验备份"));
        },"正在读取备份");
    }
    void ShowLicense(string component)
    {
        var body=Identify(EditBox(CorePackage.License(component),true,370),"settings.field.license","开源许可");
        body.FontFamily=Mono;body.IsReadOnly=true;body.FontSize=12.5;
        var tabs=Segment(new[]{("Mihomo · GPL-3.0","MihomoLicense"),("gVisor 许可","GVisorLicense"),("GEO 数据","GeoNotices"),("YamlDotNet · MIT","YamlLicense"),(".NET · MIT","Runtime"),("字体 · OFL","Fonts")},component,ShowLicense).M(bottom:15);
        Modal("开源许可",VStack(tabs,body),width:794);
    }
    static int Number(TextBox input)=>int.TryParse(input.Text.Trim(),out int value)?value:-1;
    void PortDialog()
    {
        var opened=C.Prefs;
        var input=Identify(EditBox(C.Prefs.Port.ToString()),"settings.field.port","混合端口，1024 至 65535");
        input.FontFamily=Mono;
        var random=Btn("查找可用端口",()=>
        {
            try{input.Text=WindowsIntegration.FreePort(C.Prefs.AllowLan).ToString();}
            catch(UserError ex){Report(ex);}
        },"refresh","soft",39);
        var row=Columns("* auto",input,random.M(left:10));
        const string label="端口被占用时自动切换";
        var auto=Identify(Switch(!opened.FixedPort,_=>{},label),"settings.port.auto");
        var choice=Columns("* auto",T(label,14,"Ink",true),auto).M(top:16);
        Modal("混合端口",VStack(Label("本地端口  ·  1024–65535"),row,choice),()=>
        {
            int port=Number(input);
            if(port is <1024 or >65535){Notify("端口应在 1024–65535 之间。",true);return;}
            ApplySettings(opened with {Port=port,FixedPort=auto.IsChecked!=true},true,opened);
        },"保存",450,subtitle:C.Connected?"更改端口后将重新连接。":null,focus:input);
    }
    void BypassDialog()
    {
        var opened=C.Prefs;
        var entries=Identify(EditBox(C.Prefs.Bypass.Replace(";",Environment.NewLine),true,215),"settings.field.bypass","系统代理绕过列表，每行一项");
        Modal("系统代理绕过列表",entries,()=>
        {
            string bypass=string.Join(';',entries.Text.Split(['\r','\n',';'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Distinct());
            ApplySettings(opened with {Bypass=bypass},true,opened);
        },"保存",480,"每行一项，支持通配符和 <local>。"+(C.Connected&&opened.Transport==Transport.SystemProxy?"更改后将重连。":""),
        leftFooter:Btn("恢复默认",()=>entries.Text=ProductInfo.DefaultBypass.Replace(";",Environment.NewLine),style:"ghost"));
    }
    void LanDialog()
    {
        var prefs=C.Prefs;
        bool enabled=prefs.AllowLan;
        var name=Identify(EditBox(prefs.LanUser),"settings.field.user","局域网用户名");
        var password=new PasswordBox{Password=prefs.LanPassword};
        Identify(password,"settings.field.password","局域网密码（至少 12 位）");
        var toggle=Switch(enabled,v=>
        {
            enabled=v;
            if(v&&password.Password.Length==0)password.Password=Convert.ToHexString(RandomNumberGenerator.GetBytes(10));
        },"允许局域网访问");
        var fields=VStack(Columns("* auto",T("允许私有网段的设备连接",14,"Ink",true),toggle).M(bottom:17),Label("用户名"),name,
            Label("密码（至少 12 位）").M(top:14,bottom:7),Columns("* auto auto",password,IBtn("refresh","生成随机密码",()=>password.Password=Convert.ToHexString(RandomNumberGenerator.GetBytes(10))).M(left:7),
            IBtn("copy","复制密码",()=>Copy(password.Password,"密码已复制，请妥善保管"))),
            P("端口 "+prefs.Port+" · 仅在可信网络启用。"+(C.Connected?"更改共享设置可能重连。":""),12.5,"Muted").M(top:14));
        Modal("局域网共享",fields,()=>ApplySettings(prefs with{ AllowLan=enabled,LanUser=name.Text.Trim(),LanPassword=password.Password},true,prefs),"保存",470);
    }
    FrameworkElement ServiceRow()
    {
        if(TunService.Conflict)
            return Setting("虚拟网卡服务","同名服务归属不符或无法读取，请联系这台电脑的管理员。",Badge("不可用","Bad","Rose"));
        bool installed=TunService.Installed;
        var host=TunService.InspectHost();
        string tip=!installed?"首次安装需要管理员授权":
            host.Summary+(host.UpdateAvailable?"。更新时虚拟网卡将短暂断开并尝试重连":
            host.Disabled?"。请检查系统限制或修复服务":
            !host.Supported?"。请点「修复」更新服务":"");
        return Setting("虚拟网卡服务",tip,HStack(
            host.UpdateAvailable?Btn("更新服务",UpdateServiceDialog,"shield","soft"):
                Btn(installed?"修复":"安装服务",()=>ServiceDialog(false),installed?null:"shield",installed?"outline":"soft"),
            installed?Btn("卸载",()=>ServiceDialog(true),style:"ghost").M(left:5):null));
    }
    void UpdateServiceDialog()
    {
        if(!TunService.InspectHost().UpdateAvailable){Page(false);return;}
        var session=C.Runtime;var stamp=C.Access;
        bool resume=C.Connected&&C.Prefs.Transport==Transport.Tun;
        Ask("更新虚拟网卡服务","更新后，全局模式会先恢复节点选择，避免启动时短暂直连。"+
            "Windows 将请求一次管理员授权。"+(resume?"虚拟网卡会短暂断开，完成后将用当前节点重新连接。":"保留订阅、节点选择和设置。"),
            resume?"更新并重连":"更新服务",()=>Run(ct=>C.UpdateTunnel(session,ct,shown:stamp),"正在更新虚拟网卡服务","虚拟网卡服务已更新"));
    }
    internal static (string Title,string Text,string Accept) ServicePrompt(bool installed,bool remove,bool connect)
    {
        if(remove)return ("卸载虚拟网卡服务","将请求 Windows 管理员授权，移除服务及其专用缓存。订阅、收藏和应用设置都会保留。","卸载");
        string action=installed?"修复":"安装";
        string text=installed
            ?"Windows 将请求一次管理员授权，用当前版本修复虚拟网卡服务，更新网卡检测和退出清理。保留订阅、收藏和应用设置。"
            :"Windows 将请求一次管理员授权，把 OneClash 服务安装到 Program Files。服务绑定当前账户，使用随附或通过 OneClash 签名验证的独立内核。";
        text+="服务按需启动，日常连接无需重复授权或重启。";
        if(connect)text+="完成后将接管网络路由与 DNS。";
        return (action+"虚拟网卡服务",text,action+(connect?"并连接":""));
    }
    void ServiceDialog(bool remove,Func<CancellationToken,Task>? after=null)
    {
        if(C.Runtime is TunSession || C.Connected&&C.Prefs.Transport==Transport.Tun){Notify("请先断开当前虚拟网卡连接。");return;}
        if(TunService.Conflict){Notify("同名服务归属不符或无法读取。",true);return;}
        var shown=C.Access;
        var installed=TunService.Installed;
        var prompt=ServicePrompt(installed,remove,after!=null);
        Ask(prompt.Title,prompt.Text,prompt.Accept,()=>
        {
            Run(async ct=>
            {
                if(installed!=TunService.Installed||!shown.Current(C))throw new UserError("服务或连接状态已变化，请重新确认。");
                await C.ManageTunnel(shown,remove,ct);
                if(_current==Section.Settings)Page(false);
                ct.ThrowIfCancellationRequested();
                if(after!=null)await after(ct);
            },remove?"正在卸载服务":"正在配置虚拟网卡服务",remove?"虚拟网卡服务已卸载":after==null?"虚拟网卡服务已就绪":null);
        },remove);
    }
    internal void FamilyDialog()
    {
        if(C.Active is not {} p){Notify("请先添加订阅");return;}
        var selected=p.Family;
        var prefs=C.Prefs;
        var runtime=C.Connected?C.Runtime:null;
        var choice=new Border();
        var note=P("",13.5,"Sub");
        var details=P("正在读取本机状态…",14,"Ink");
        var status=Scroll(details.M(right:8));
        status.MaxHeight=236;
        void Select(TunFamily mode)
        {
            selected=mode;
            choice.Child=Segment(Enum.GetValues<TunFamily>().Select(f=>(f.Label(),f)),mode,Select,40);
            note.Text=mode switch
            {
                TunFamily.Dual=>"需底层 IPv6。覆盖此订阅的 IPv6 和 DNS 禁用设置，可能影响直连和节点拨号。验证用的随机 .invalid 查询可能发往上游。",
                TunFamily.V4=>"仅关闭此订阅的虚拟 IPv6 和地址池。"+(prefs.StrictRoute?"严格路由保持开启。":"严格路由已关，物理 IPv6 可能绕过代理。"),
                _=>"沿用订阅与 Windows 联网提示。选回自动可清除此订阅的覆盖。"
            };
        }
        Select(selected);
        var cancel=new CancellationTokenSource();
        bool reading=true;
        async void Read()
        {
            try
            {
                var lines=await TunSummary.Describe(p,prefs,runtime,cancel.Token);
                if(!cancel.IsCancellationRequested)details.Text=C.Active?.Id!=p.Id||C.Runtime!=runtime&&C.Connected?
                    "连接已变化，请重新打开。":string.Join(Environment.NewLine,lines);
            }
            catch(Exception e) when(e is not OutOfMemoryException){details.Text="未能读取当前状态。";}
            finally{reading=false;cancel.Dispose();}
        }
        Modal("TUN IPv6 接管",VStack(choice,note.M(top:12),Line().M(0,16,0,12),Label("当前状态"),status.M(top:6)),()=>
        {
            if(selected==p.Family){Dismiss();return;}
            Run(ct=>C.SetFamily(p,selected,ct),"正在应用接管设置","接管设置已保存",true,
                completed:()=>SettingsTab(SettingsGroup.Network,"tun-ipv6"));
        },"保存",528,closing:()=>{if(reading)cancel.Cancel();});
        Read();
    }

    void TunDialog()
    {
        var prefs=C.Prefs;
        string stack=prefs.TunStack;
        var mtu=Identify(EditBox(prefs.Mtu.ToString()),"settings.field.mtu","MTU");
        var row=Columns("* 12 *",VStack(Label("协议栈"),Choice(StackOptions,stack,v=>stack=v,selfUpdate:true)),null,VStack(Label("MTU"),mtu));
        Modal("虚拟网卡选项",row,
            ()=>ApplySettings(prefs with{TunStack=stack,Mtu=Number(mtu)},true,prefs),"保存",480);
    }
    void TestDialog()
    {
        var prefs=C.Prefs;
        var url=Identify(EditBox(prefs.TestUrl),"settings.field.test","HTTP 测速地址");var timeout=Identify(EditBox(prefs.Timeout.ToString()),"settings.field.timeout","超时（毫秒）");var workers=Identify(EditBox(prefs.Parallelism.ToString()),"settings.field.workers","并发数，1 至 24");
        var fields=VStack(Label("HTTP(S) 测速地址"),url,Columns("* 14 *",VStack(Label("延迟超时（毫秒）"),timeout),null,VStack(Label("延迟并发 · 1–24"),workers)).M(top:16));
        Modal("测速选项",fields,()=>ApplySettings(prefs with{TestUrl=url.Text.Trim(),Timeout=Number(timeout),Parallelism=Number(workers)},true,prefs),"保存",515,
            leftFooter:Btn("恢复默认",()=>{url.Text=ProductInfo.DefaultTestUrl;timeout.Text="5000";workers.Text="6";},style:"ghost"));
    }
    void DnsDialog()
    {
        var opened=C.Prefs;
        var dns=Identify(EditBox(C.Prefs.DnsServers,true,144),"settings.field.dns","DNS 服务器，每行一项");
        var body=InputWithHint(dns,"例如 https://dns.alidns.com/dns-query");
        Modal("自定义 DNS",body,()=>ApplySettings(opened with {DnsServers=dns.Text.Trim()},true,opened),"保存",510,
            "每行一个地址，覆盖订阅 DNS。留空恢复默认。",leftFooter:Btn("清空",dns.Clear,style:"ghost"),focus:dns);
    }
    internal void ResolveDialog()
    {
        var name=Identify(EditBox(),"dns.query","查询域名");
        var result=Identify(P("",13,"Sub"),"dns.result");
        result.Visibility=Visibility.Collapsed;
        int type=0,generation=0;
        CancellationTokenSource? pending=null;
        void Invalidate()
        {
            generation++;pending?.Cancel();pending=null;
            result.Visibility=Visibility.Collapsed;result.Text="";
        }
        name.TextChanged+=(_,_)=>Invalidate();
        var types=new Border();
        void Types()=>types.Child=Segment(new[]{("A",0),("AAAA",1),("两者",2)},type,i=>
        {
            if(type==i)return;
            type=i;Invalidate();Types();
        },36,"dns.type");
        Types();
        void Show(string value)
        {
            result.Text=value;result.Visibility=Visibility.Visible;
        }
        async void Query()
        {
            if(pending!=null)return;
            var domain=name.Text.Trim();
            if(domain.Length>253||Uri.CheckHostName(domain)!=UriHostNameType.Dns){Show("请输入有效的域名。");return;}
            if(C.Runtime is not {} runtime||!C.Connected){Show("未连接，无法查询。");return;}
            var version=C.StopVersion;var profile=C.Active;
            var settings=C.Prefs.DnsServers;
            int ticket=++generation;
            using var cancel=new CancellationTokenSource();
            pending=cancel;
            Show(domain+" · 查询中…");
            try
            {
                bool[] families=type==2?[false,true]:[type==1];
                var answers=await Task.WhenAll(families.Select(v6=>DnsAnswer(runtime,domain,v6,cancel.Token)));
                if(ticket!=generation||cancel.IsCancellationRequested)return;
                if(runtime!=C.Runtime||!C.Connected||version!=C.StopVersion||profile?.Id!=C.Active?.Id||
                   profile?.Body!=C.Active?.Body||profile?.Url!=C.Active?.Url||settings!=C.Prefs.DnsServers)
                {Show("会话已变化，请重新查询。");return;}
                Show(domain+Environment.NewLine+string.Join(Environment.NewLine,answers));
            }
            finally{if(pending==cancel)pending=null;}
        }
        Modal("DNS 查询",VStack(InputWithHint(name,"example.com"),types.M(top:12),result.M(top:12)),Query,
            "查询",475,focus:name,closing:Invalidate);
    }
    void DnsPaths()
    {
        var box=EditBox("",true,320);
        box.IsReadOnly=true;
        CancellationTokenSource? pending=null;
        async void Measure()
        {
            if(pending!=null)return;
            if(C.Runtime is not {} runtime||!C.Connected||C.Prefs.Transport!=Transport.Tun)
            {box.Text="请先连接虚拟网卡。";return;}
            var shown=C.Access;
            var revision=C.DnsRevision;
            bool Current()=>shown.Current(C)&&revision==C.DnsRevision&&runtime==C.Runtime&&C.Connected;
            using var timer=new CancellationTokenSource(20000);
            pending=timer;
            box.Text="检查中…";
            try
            {
                var ct=timer.Token;
                bool legacy=runtime is TunSession {SupportsFamily:false};
                var current=legacy?default:await TunSummary.Observe(runtime,ct);
                var target=legacy?await Task.Run(()=>DnsTarget.Find(),ct).WaitAsync(ct):current.View?.Primary;
                if(!Current()){box.Text="连接已变化，请重新检查。";return;}
                var rows=await Task.Run(()=>DnsProbe.Run("example.com",target,ct,runtime),ct).WaitAsync(ct);
                var after=legacy?default:await TunSummary.Observe(runtime,ct);
                var latest=legacy?await Task.Run(()=>DnsTarget.Find(),ct).WaitAsync(ct):after.View?.Primary;
                ct.ThrowIfCancellationRequested();
                if(!Current()||target!=latest||current!=after)
                {box.Text="连接已变化，请重新检查。";return;}
                box.Text=C.DnsPolicy.Describe()+" · "+(target==null?"无法确认虚拟 DNS，跳过定向查询":"已核对虚拟 DNS")
                    +Environment.NewLine+string.Join(Environment.NewLine,rows.Select(s=>s.ToString()));
            }
            catch(OperationCanceledException){box.Text="检查已取消或超时。";}
            catch(Exception){box.Text="无法读取解析路径。";}
            finally{pending=null;}
        }
        Modal("TUN DNS 诊断",VStack(P("随机 example.com 子域可能发往上游。Windows 查系统，TUN 限定接口，UDP / TCP 直查虚拟 DNS。Mihomo 结果可能与应用收到的 Fake-IP 不同。",14,"Sub"),box.M(top:12)),
            Measure,"开始检查",580,closing:()=>pending?.Cancel());
    }
    internal static async Task<string> DnsAnswer(IEngineSession runtime,string domain,bool ipv6,CancellationToken ct)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(9));
        string type=ipv6?"AAAA":"A";
        try
        {
            var ips=await runtime.Resolve(domain,limit.Token,ipv6).WaitAsync(limit.Token);
            return type+"   "+(ips.Length==0?"无此类记录":string.Join("、",ips));
        }
        catch(Exception e) when(e is TimeoutException or OperationCanceledException){return type+"   查询超时";}
        catch(NotSupportedException){return type+"   需要更新虚拟网卡服务";}
        catch(Exception e) when(e is not OutOfMemoryException){return type+"   查询失败";}
    }
    void RuntimeWork(Func<IEngineSession,CancellationToken,Task> call,string task)
    {
        if(!C.Connected){Notify("请先连接再操作");return;}
        Run(t=>call(C.Runtime!,t),"正在"+task,task+"完成");
    }
    void UpstreamDialog()
    {
        var input=Identify(EditBox(),"settings.core.version","官方 Mihomo 稳定版本号，留空获取最新版");
        Modal("MetaCubeX 官方原版",VStack(P("仅用于系统代理和本地端口。原版不含 Route4 选线保护，无法安全恢复手选节点时会拒绝切换。原版可能在多个 UDP 目标间复用出口，建议日常使用独立版。",14,"Sub"),
            Label("稳定版本号 · 例如 v1.19.36，留空获取最新版").M(top:15),input),()=>
        {
            var tag=input.Text.Trim();
            if(tag.Length>0&&!tag.StartsWith('v'))tag="v"+tag;
            if(tag.Length>0&&!CorePackage.IsVersion(tag)){Notify("请填写完整的稳定版本号。",true);return;}
            Dismiss();
            Run(async token=>
            {
                var release=await CorePackage.Latest(token,tag.Length==0?null:tag);
                if(new Version(release.Version[1..])<new Version(ProductInfo.CoreVersion[1..]))
                    throw new UserError("当前最低支持 "+ProductInfo.CoreVersion+"。");
                if(!C.Package.SupportsRoute4&&release.Version==C.Package.Version){Notify("已使用该官方版本。");return;}
                OfferCore(release);
            },"正在查询官方稳定版");
        },"查询版本",460,focus:input);
    }
    void CheckUpdates()
    {
        Run(async token=>
        {
            var channel=await CorePackage.Compatible(token);
            C.CheckChannel(channel);
            if(C.Package.Channel?.Digest==channel.Digest){Notify("已是最新独立版 · "+channel.Label);return;}
            OfferCore(channel.Asset);
        },"正在检查 Mihomo 独立更新");
    }
    void OfferCore(ReleaseInfo release)
    {
        var name=release.Channel?.Label??release.Version+" · 上游原版";
        if(C.Connected||C.Testing){Notify("可用 "+name+"。请先断开连接并结束测速。");return;}
        string note=release.Channel==null?"从 MetaCubeX 发布页下载并核对摘要。仅更换桌面内核。":
            "从 OneClash 发布页下载签名验证的独立包，供桌面和 2.0.0 虚拟网卡服务使用。";
        if(release.Version==C.Package.Version)note+="与当前内核的上游版本相同。";
        else if(new Version(release.Version[1..])<new Version(C.Package.Version[1..]))note+="所选版本低于当前版本。";
        Ask("切换至 "+name,note+"下载量 "+Size(release.Size)+"。可随时切回随附版。","下载并切换",
            ()=>Run(async t=>
            {
                if(release.Channel!=null)C.CheckChannel(release.Channel);
                var pkg=await C.Package.Fetch(release,null,t);
                await C.SwitchCore(pkg,t);
            },"正在下载并校验内核","已切换至 "+name));
    }
}
