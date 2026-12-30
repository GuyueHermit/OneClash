package app.oneclash;

import java.util.*;

// Read-only description of a service snapshot. No phase is inferred from the
// wording in a notification, a foreground icon, or an offline measurement.
final class ConnectionView {
    enum Phase {
        IDLE("未连接"), STARTING("正在连接"), ONLINE("已连接"), CHANGING("正在切换"), ADJUSTING("正在调整网络"),
        RETRY("正在重连"), BLOCKED("已阻止流量"), ENDING("正在断开"), STOPPED("已断开");
        final String title;
        Phase(String text){title=text;}
        @Override public String toString(){return title;}
    }
    enum Action { ADD, START, CANCEL, STOP, MANAGE, WAIT }
    final String title,scope,button;
    final Action action;
    final Phase phase;
    final int mark;
    final boolean online;
    private ConnectionView(String title,String scope,String button,Action action,Phase phase){
        this.title=title;this.scope=scope;this.button=button;this.action=action;this.phase=phase;
        online=phase==Phase.ONLINE;
        boolean linking=phase==Phase.STARTING||phase==Phase.RETRY||phase==Phase.CHANGING||phase==Phase.ADJUSTING;
        mark=online?R.drawable.mark:linking?R.drawable.mark_linking:R.drawable.mark_idle;
    }
    boolean resultAfter(Phase previous){
        if(previous==null||phase==previous)return false;
        if(phase==Phase.ONLINE||phase==Phase.BLOCKED)return true;
        return (phase==Phase.IDLE||phase==Phase.STOPPED)&&previous!=Phase.IDLE&&previous!=Phase.STOPPED;
    }
    static ConnectionView read(OneClash app){
        Tunnel t=app.service;
        return map(app.state.active()!=null,app.phase,app.state.mode,t!=null,app.connected!=null,
            t!=null&&t.stopping(),t!=null&&t.alwaysOn(),t!=null&&t.blocked(),t==null?0:t.attempt(),
            app.pendingStart(),app.awaitingPermission,app.failed,app.loading,app.working,app.testing);
    }
    static ConnectionView map(boolean configured,Phase phase,String mode,boolean service,boolean engine,
            boolean stopping,boolean always,boolean blocked,int attempt,boolean pending,boolean prompt,
            boolean failed,boolean loading,String busy,boolean testing){
        if(stopping||service&&phase==Phase.ENDING)
            return new ConnectionView("正在断开","正在释放 VPN","正在断开",Action.WAIT,Phase.ENDING);
        if(service){
            if(blocked)return new ConnectionView("已阻止流量","VPN 尚未恢复","管理系统 VPN",Action.MANAGE,Phase.BLOCKED);
            Action stop=always?Action.MANAGE:Action.CANCEL;
            if(phase==Phase.ONLINE&&engine)
                return new ConnectionView("VPN 已连接","direct".equals(mode)?"直连模式 · 流量不经代理":
                    "global".equals(mode)?"全局模式 · 使用 GLOBAL":"按规则分流",always?"管理系统 VPN":"断开连接",
                    always?Action.MANAGE:Action.STOP,Phase.ONLINE);
            if(phase==Phase.ADJUSTING)return new ConnectionView("正在调整网络","正在重建 VPN 内核",
                always?"管理系统 VPN":"停止连接",stop,Phase.ADJUSTING);
            if(phase==Phase.RETRY)return new ConnectionView("正在重连",
                attempt>0&&attempt<=3?"第 "+attempt+" 次，共 3 次":"正在恢复 VPN",always?"管理系统 VPN":"取消重连",stop,Phase.RETRY);
            return new ConnectionView(phase==Phase.CHANGING?"正在切换":"正在连接","正在准备 VPN",
                always?"管理系统 VPN":"取消连接",stop,phase==Phase.CHANGING?phase:Phase.STARTING);
        }
        if(pending)return new ConnectionView("正在连接",prompt?"等待系统授权":"正在启动 VPN","取消连接",Action.CANCEL,Phase.STARTING);
        if(loading||failed)return new ConnectionView(loading?"正在读取配置":"配置未就绪",loading?"请稍候":"请查看诊断",
            loading?"正在读取配置":"查看诊断",Action.WAIT,Phase.IDLE);
        if(!configured)return new ConnectionView("添加第一份订阅","也可以导入本地配置","添加订阅",Action.ADD,Phase.IDLE);
        boolean wait=!busy.isEmpty();
        String why=busy;
        return new ConnectionView(phase==Phase.STOPPED?"已断开":"未连接",wait?why:"下次使用系统 VPN",
            wait?why:"开始连接",wait?Action.WAIT:Action.START,phase==Phase.STOPPED?Phase.STOPPED:Phase.IDLE);
    }

    static final class Affected {
        final String owner,name,destination;
        final boolean onPath,canReset;
        Affected(String owner,String name,String destination,boolean onPath,boolean canReset){
            this.owner=owner;this.name=name;this.destination=destination;this.onPath=onPath;this.canReset=canReset;
        }
    }
    static final class Route {
        final String label,choice,group,member,leaf,mode;
        final List<Affected> affected;
        Route(String label,String choice,String group,String member,String leaf,List<Affected> issues,String mode){
            this.label=label;this.choice=choice;this.group=group;this.member=member;this.leaf=leaf;
            affected=Collections.unmodifiableList(issues);this.mode=mode;
        }
        String warning(boolean live){return warning(live,false);}
        String warning(boolean live,boolean actionInTitle){
            if(affected.isEmpty())return "";
            Affected first=affected.get(0);
            String action=affected.size()>1?affected.size()+" 个组":"「"+first.name+"」组";
            if(!actionInTitle)action+="需重选";
            if(!live||"direct".equals(mode))return action;
            if("global".equals(mode))return action+(first.onPath?" · GLOBAL 的新连接受阻":"");
            return action+(affected.size()>1?" · 相关组的新连接受阻":" · 仅此组的新连接受阻");
        }
    }
    static Route route(Config.Index index,Profile p,String mode){
        boolean direct="direct".equals(mode);
        String label=direct?"直连模式":"global".equals(mode)?"全局策略 · GLOBAL":"主策略组";
        String choice=direct?"流量不经代理":"目录未就绪",group="",member="",leaf="";
        List<Affected> issues=new ArrayList<>();
        if(index==null||p==null)return new Route(label,choice,group,member,leaf,issues,mode);
        String key=direct?"":index.preferred(mode);
        if("rule".equals(mode)&&!key.isEmpty())label+=" · "+key;
        Set<String> path=new HashSet<>();
        for(int i=0;i<16&&!key.isEmpty();i++){
            Config.Node n=index.nodes.get(key);
            if(n==null||!path.add(key)){choice="暂无法确认选择";break;}
            if(!n.group)break;
            String next=n.now;
            if(!n.hidden){group=n.name;member=next;}
            if(index.held(n,p.selected)){if(!n.hidden)member="";choice="需重选 · "+n.name;break;}
            if(next.isEmpty()){choice=n.selectable()?"尚未确定节点":n.name+" · 按策略分配";break;}
            if(!n.members.contains(next)&&!Config.BUILT_INS.contains(next)){choice="暂无法确认选择";break;}
            Config.Node child=index.nodes.get(next);
            if(child!=null&&child.group){key=next;choice="暂无法确认选择";continue;}
            if(child==null&&!Config.BUILT_INS.contains(next)){choice="目录尚未载入";break;}
            leaf=next;
            choice="DIRECT".equals(next)?"本组直连 · DIRECT":
                "REJECT".equals(next)||"REJECT-DROP".equals(next)?"本组已选择拒绝 · "+next:
                index.directAlias(next)?next+" · 直连别名":next;
            break;
        }
        for(String name:p.selected.keySet()){
            Config.Node n=index.nodes.get(name);
            if(n==null||!n.group||!index.held(n,p.selected))continue;
            String target=n.hidden||!n.selectable()?parent(index,name):name;
            issues.add(new Affected(p.id,name,target,path.contains(name),name.equals(target)&&n.automatic));
        }
        issues.sort((left,right)->Boolean.compare(right.onPath,left.onPath));
        return new Route(label,choice,group,member,leaf,issues,mode);
    }
    private static String parent(Config.Index index,String key){
        Set<String> seen=new HashSet<>();seen.add(key);
        for(int i=0;i<16;i++){
            List<String> next=new ArrayList<>();
            for(String name:index.groups){
                Config.Node n=index.nodes.get(name);
                if(n==null||seen.contains(name)||Collections.disjoint(seen,n.members))continue;
                if(!n.hidden&&n.selectable())return name;
                next.add(name);
            }
            if(next.isEmpty())break;
            seen.addAll(next);
        }
        return "";
    }
}
