using static OneClash.UI.Ui;

namespace OneClash.UI;

// A projection of a single read of the client. No timers or state transitions.
// The power button consumes the operation it displayed, never the opposite
// operation when a different session happens to appear between press and click.
internal enum PowerAction { Add, Start, Cancel, Stop, Wait }
internal sealed record AccessView(string Title,string Scope,string Action,PowerAction Power,LinkState Mark,string Busy="")
{
    internal static AccessView Read(Client c)=>Map(c.Active!=null,c.Prefs.Transport,c.Connected,c.Connecting,
        c.Recovering,c.RecoveryAttempt,c.Disconnecting,c.CanStop,c.Testing,c.IdleState);

    internal static AccessView Map(bool configured,Transport transport,bool online,bool starting,bool recovering,
        int attempt,bool ending,bool canStop,bool testing,string idle)
    {
        if(ending)return new("正在断开","正在释放连接","正在断开",PowerAction.Wait,LinkState.Idle,"正在断开");
        if(recovering)return new("正在重连",attempt is >=1 and <=3?$"第 {attempt} 次，共 3 次":"正在恢复接入",
            "取消重连",PowerAction.Cancel,LinkState.Linking,"等待重连");
        if(starting)return new("正在连接","正在准备"+Client.Describe(transport),"取消连接",PowerAction.Cancel,LinkState.Linking,"正在连接");
        if(online)
        {
            var (title,scope)=transport switch{
                Transport.Tun=>("虚拟网卡已就绪","仅接管路由到此网卡的流量"),
                Transport.Local=>("本地端口已开启","应用需手动配置代理"),
                _=>("系统代理已开启","仅对遵循系统代理的应用生效")
            };
            return new(title,scope,"断开连接",PowerAction.Stop,LinkState.Online);
        }
        if(canStop)return new("正在切换","正在更新接入方式","取消并断开",PowerAction.Cancel,LinkState.Linking,"正在切换");
        if(!configured)return new("添加第一份订阅","也可以导入本地配置","添加订阅",PowerAction.Add,LinkState.Idle);
        return new(idle,"下次使用"+Client.Describe(transport),testing?"离线测速中":"开始连接",
            testing?PowerAction.Wait:PowerAction.Start,LinkState.Idle,testing?"请先停止离线测速":"");
    }
}

internal sealed record AffectedGroup(string ProfileId,string Name,string? Destination,bool OnPath,bool CanReset);

internal sealed record RouteView(string Label,string Choice,string? Group,string? Member,string? Leaf,
    IReadOnlyList<AffectedGroup> Affected,Routing Mode)
{
    internal string Warning(bool online,bool actionInTitle=false)
    {
        if(Affected.Count==0)return "";
        var first=Affected[0];
        string action=Affected.Count>1?$"{Affected.Count} 个组":$"「{first.Name}」组";
        if(!actionInTitle)action+="需重选";
        // Keep inactive pins repairable. They cannot affect a direct connection
        // or a different GLOBAL selection.
        if(!online||Mode==Routing.Direct)return action;
        if(Mode==Routing.Global)return action+(first.OnPath?" · GLOBAL 的新连接受阻":"");
        return action+(Affected.Count>1?" · 相关组的新连接受阻":" · 仅此组的新连接受阻");
    }

    // Follow only controller-reported selections. In particular, never infer the
    // failed group from the last word in the chain or from an unrelated pin.
    internal static RouteView Map(Catalog catalog,Profile? profile,Routing mode)
    {
        bool direct=mode==Routing.Direct;
        string title=direct?"直连模式":mode==Routing.Global?"全局策略 · GLOBAL":"主策略组";
        var primary=direct?null:catalog.PreferredGroup(mode);
        var nodes=catalog.Nodes;
        var visited=new HashSet<string>(StringComparer.Ordinal);
        string? current=primary,group=null,member=null,leaf=null;
        string choice=direct?"流量不经代理":"目录未就绪";
        if(profile==null)return new(title,"添加订阅",null,null,null,[],mode);
        if(primary!=null&&mode==Routing.Rule)title+=" · "+primary;
        for(int i=0;i<16&&current!=null;i++)
        {
            if(!visited.Add(current)||!nodes.TryGetValue(current,out var item)){choice="暂无法确认选择";break;}
            if(!item.Group)break;
            if(!item.Hidden){group=item.Name;member=item.Now;}
            if(catalog.IsHeld(item,profile)){if(!item.Hidden)member=null;choice="需重选 · "+item.Name;break;}
            var next=item.Now;
            if(next.Length==0){choice=item.Selectable?"尚未确定节点":item.Name+" · 按策略分配";break;}
            if(!item.Members.Contains(next)&&next is not ("DIRECT" or "REJECT")){choice="暂无法确认选择";break;}
            if(nodes.TryGetValue(next,out var child)&&child.Group){current=next;choice="暂无法确认选择";continue;}
            if(child==null&&next is not ("DIRECT" or "REJECT" or "REJECT-DROP")){choice="目录尚未载入";break;}
            leaf=next;
            choice=next switch{
                "DIRECT"=>"本组直连 · DIRECT",
                "REJECT" or "REJECT-DROP"=>"本组已选择拒绝 · "+next,
                _ when catalog.DirectAlias(next)=>next+" · 直连别名",
                _=>next
            };
            break;
        }
        var issues=new List<AffectedGroup>();
        // A pin belongs to a profile and a group, not to a display name shared
        // by several providers. Scanning pins also avoids scanning all proxies.
        foreach(var key in profile.Selection.Keys)
        {
            if(!nodes.TryGetValue(key,out var n)||!n.Group||!catalog.IsHeld(n,profile))continue;
            string? target=n.Hidden||!n.Selectable?VisibleParent(key):key;
            issues.Add(new(profile.Id,key,target,visited.Contains(key),target==key&&n.Automatic));
        }
        return new(title,choice,group,member,leaf,issues.OrderByDescending(i=>i.OnPath).ToArray(),mode);

        string? VisibleParent(string name)
        {
            var seen=new HashSet<string>{name};
            for(int i=0;i<16;i++)
            {
                var parents=nodes.Values.Where(n=>n.Group&&!seen.Contains(n.Name)&&n.Members.Any(seen.Contains)).ToList();
                if(parents.Count==0)break;
                if(parents.FirstOrDefault(p=>!p.Hidden&&p.Selectable) is {} p)return p.Name;
                foreach(var parent in parents)seen.Add(parent.Name);
            }
            return null;
        }
    }
}

internal sealed partial class MainShell
{
    RouteView Route()=>RouteView.Map(C.Catalog,C.Active,C.Prefs.Mode);
    void RepairChoice(AffectedGroup? target=null)
    {
        // A repair can start on Home, in the tray or from another page.
        // Acknowledge the same reminder before navigating in every case.
        Resolve(IssueSource.Choice);
        var live=Route().Affected;
        if(live.Count==0){Notify("策略组已更新，无需重选");return;}
        if(target==null&&live.Count>1)
        {
            var choices=VStack();
            foreach(var issue in live)
            {
                var action=issue.Destination==null?"查看诊断":issue.CanReset?"选择节点或恢复自动":"重选节点";
                var row=Columns("* auto",LineName(issue.Name,14,"Ink",true),T(action,13,"Accent").M(left:10));
                choices.Children.Add(Identify(Click(row,()=>{Dismiss();RepairChoice(issue);},height:44,
                    padding:Pad(10),tip:issue.Name+" · "+action),"repair.group."+choices.Children.Count));
            }
            Modal("选择需要处理的组",choices);return;
        }
        var match=target==null?live[0]:live.FirstOrDefault(x=>x.ProfileId==target.ProfileId&&x.Name==target.Name);
        if(match==null){Notify("该组已更新，请检查最新选择");return;}
        if(match.Destination is not {} group){Diagnostics();return;}
        JumpToGroup(group,null);
    }
}
