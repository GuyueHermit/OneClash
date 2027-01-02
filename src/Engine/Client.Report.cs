using System.Net.NetworkInformation;

namespace OneClash.Engine;

// Build the shareable report from fixed messages, booleans and numbers only.
// Never include exception text, logs, links, interface names, paths or labels.
internal enum CheckTopic { Other, Network, Port, Proxy, Tunnel, Shortcuts, Core, Profile, Control }
internal sealed record ReportItem(string Test,bool? Passed,string Detail,CheckTopic Topic);
internal sealed record LocalReport(List<ReportItem> Items,bool PortConflict)
{
    public string Text=>string.Join(Environment.NewLine,Items.Select(row=>
        row.Test+"    "+(row.Passed==false?"需检查 · ":"")+row.Detail));

    internal static async Task<LocalReport> Inspect(Client client,bool? keysOk,CancellationToken ct)
    {
        var rows=new List<ReportItem>();
        void Item(string test,bool? status,string detail,CheckTopic topic=CheckTopic.Other)=>rows.Add(new(test,status,detail,topic));
        var session=client.Connected?client.Runtime:null;
        var settings=client.Prefs;
        var profile=client.Active;
        string mode=settings.Mode switch {Routing.Global=>"全局",Routing.Direct=>"直连",_=>"规则"};
        var artifact=client.KnownEngineFor(profile);
        var identity=(session as CoreSession)?.Identity??(session as TunSession)?.Identity;
        bool review=client.Engines.Choice(profile,settings).RequiresConfirmation;
        bool known=(artifact!=null&&client.ProbeMatches(artifact));
        string role=(session==null?"下次连接":"运行中")+" · "+(artifact?.Release.Tag??"未知");
        Item("OneClash",null,$"{ProductInfo.Version}  ·  Windows {Environment.OSVersion.Version.Build}  ·  {ProductInfo.Platform}");
        if(session==null&&client.State.LastEngine is {} last)Item("上次运行",null,last.Summary);
        Item("独立测速",null,client.ProbeSummary);
        if(client.Runtime is TunSession tun)
            Item("服务内核",null,(tun.Negotiated?"协议 v2":"协议 v1")+" · "+
                (tun.VerifiedPackage is {} package?package.Release.Tag+" · "+package.Digest[..12]:"版本未核实"));
        Item("接入方式",null,$"{Client.Describe(settings.Transport)}  ·  {mode}  ·  "+(session==null?"未连接":"已连接"));
        try
        {
            bool link=NetworkInterface.GetIsNetworkAvailable();
            Item("网络接口",link,link?"存在可用网络接口":"未发现可用网络，请先检查 Wi-Fi 或网线",CheckTopic.Network);
        }
        catch(NetworkInformationException){ Item("网络接口",null,"无法读取网络状态",CheckTopic.Network); }
        bool free=session is CoreSession?await session.Healthy(settings.Port,ct):session!=null?
            WindowsIntegration.OwnsMixedPort(settings.Port,session.ProcessId):WindowsIntegration.PortAvailable(settings.Port,settings.AllowLan);
        bool recoverable=session==null&&!settings.FixedPort&&!free;
        Item("混合端口",recoverable?null:free,free?(session!=null?"监听正常":"端口可用"):
            recoverable?"端口被占用，连接时自动切换":"端口被占用或无法监听",CheckTopic.Port);
        if(settings.Transport==Transport.SystemProxy)
        {
            try
            {
                if(session!=null)
                {
                    bool owned=client.Proxy.OwnsCurrent();
                    Item("系统代理",owned,owned?"当前由 OneClash 管理":"设置已更改，建议检查其他代理软件",CheckTopic.Proxy);
                }
                else Item("系统代理",null,client.Proxy.HasExternalProxy?"已有其他代理设置":"未启用",CheckTopic.Proxy);
            }
            catch(Exception e) when(e is not OutOfMemoryException){Item("系统代理",false,"无法读取 Windows 代理状态",CheckTopic.Proxy);}
        }
        if(settings.Transport==Transport.Tun||client.DnsPolicy==DnsState.Repair)
            Item("Windows DNS 优化",client.DnsPolicy==DnsState.Repair?false:null,client.DnsPolicy.Describe(),CheckTopic.Tunnel);
        bool installed=TunService.Installed,admin=WindowsIntegration.IsAdministrator;
        var host=TunService.InspectHost();
        string state=installed?host.Summary+(host.Disabled?"，请检查系统限制或修复服务":
            !host.Supported?"，请修复服务":host.UpdateAvailable?"，有可用的服务更新":" · 服务可用"):
            TunService.Conflict?"同名服务由其他账户或应用占用，未改动":
            admin?"未安装服务，当前具备管理员权限":"尚未安装按需服务";
        Item("虚拟网卡服务",settings.Transport==Transport.Tun?
            (installed?host.Supported&&!host.Disabled:admin):null,state,CheckTopic.Tunnel);
        if(settings.Transport==Transport.Tun||client.LastTunnelIssue!=null)
        {
            var link=TunHealth.Inspect();
            bool usingTun=session!=null&&settings.Transport==Transport.Tun;
            Item("网卡状态",usingTun?link==TunLink.Ready:null,link switch
            {
                TunLink.Ready=>usingTun?"已启用":"仍有活动网卡，请等待释放",
                TunLink.Absent=>usingTun?"未检测到对应网卡":"未启用",
                TunLink.Pending=>"网卡尚未就绪",
                _=>"无法读取网卡状态"
            },CheckTopic.Tunnel);
            if(client.LastTunnelIssue is {} error)Item("上次网卡启动",false,TunHealth.Summary(error)??"上次网卡未能启动",CheckTopic.Tunnel);
        }
        Item("全局快捷键",keysOk,keysOk switch {true=>"已注册",false=>"存在冲突或注册失败，请在设置中调整",null=>"未启用"},CheckTopic.Shortcuts);
        if(review)Item(client.EngineName,false,Client.ReviewMessage,CheckTopic.Core);
        else if(!known||artifact==null)Item(client.EngineName,null,"服务未提供可核验的身份，未运行桌面检查",CheckTopic.Core);
        else try
        {
            using var files=await new EngineStore(client.Vault).Lock(artifact,ct);
            Item(client.EngineName,true,role+" · 同版桌面文件 SHA-256 一致",CheckTopic.Core);
        }
        catch(Exception e) when(!ct.IsCancellationRequested&&e is not OutOfMemoryException)
        {Item(client.EngineName,false,role+" · 无法校验同版桌面文件，建议修复安装",CheckTopic.Core);}
        if(profile==null)Item("当前配置",false,"尚未导入配置",CheckTopic.Profile);
        else
        {
            var q=profile.Quota;
            string? issue=q.Expired?"服务商上次上报的有效期已过":q.HasUsed&&q.Total>0&&q.Used>=q.Total?"上次上报的订阅流量已用完":
                profile.Error.Length>0?"上次更新失败，正在沿用原配置":null;
            Item("当前配置",issue==null,issue??(profile.Remote?"远程订阅":"本地配置"),CheckTopic.Profile);
            if(review||!known)Item("配置检查",null,"请先确认内核版本",CheckTopic.Profile);
            else try
            {
                var validated=await client.ValidateProfile(profile,settings,ct,continuing:session!=null);
                Item("配置检查",true,role+" · Mihomo 校验通过",CheckTopic.Profile);
                Item("网络协议",null,validated.AddressSummary);
                if(settings.Transport==Transport.Tun)
                {
                    foreach(var line in await TunSummary.Describe(profile,settings,session,ct))
                        Item("TUN IPv6",null,line,CheckTopic.Tunnel);
                }
            }
            catch(Exception e) when(!ct.IsCancellationRequested&&e is not OutOfMemoryException)
            { Item("配置检查",false,"未能通过校验，请检查订阅与自定义规则",CheckTopic.Profile); }
        }
        if(session!=null)
        {
            Item("网络切换",null,$"本次连接尝试重载 {client.LinkReloads} 次"+(client.SkippedLinkReload?" · 已跳过相同配置":""));
            try
            {
                if(session is CoreSession)
                {
                    bool healthy=await session.Healthy(settings.Port,ct);
                    Item("本地入口",healthy,healthy?"认证正常，进程与监听端口一致":"认证、进程或监听端口检查未通过",CheckTopic.Control);
                }
                else {await session.Stats(false,ct);Item("本地控制器",true,"认证正常",CheckTopic.Control);}
            }
            catch(Exception e) when(!ct.IsCancellationRequested&&e is not OutOfMemoryException)
            {Item("本地控制器",false,"未能读取状态，请检查内核运行情况",CheckTopic.Control);}
        }
        ct.ThrowIfCancellationRequested();
        if(client.Active!=profile||client.Prefs!=settings||session!=(client.Connected?client.Runtime:null)||
            client.KnownEngineFor(profile)!=artifact||identity!=((session as CoreSession)?.Identity??(session as TunSession)?.Identity)||
            review!=client.Engines.Choice(profile,settings).RequiresConfirmation||known!=(artifact!=null&&client.ProbeMatches(artifact)))
            throw new UserError("检查期间连接或配置有变化，请重新运行诊断。");
        return new(rows,!free&&session==null);
    }
}
