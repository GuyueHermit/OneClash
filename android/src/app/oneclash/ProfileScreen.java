package app.oneclash;

import android.view.*;
import android.widget.*;
import java.util.*;
import static app.oneclash.Design.MATCH;
import static app.oneclash.Design.WRAP;
import static app.oneclash.Util.*;

final class ProfileScreen {
    private final MainActivity a;
    private final OneClash app;
    private final Design d;
    final Navigation.Position position;
    final Map<String,View> rows=new LinkedHashMap<>();
    ProfileScreen(MainActivity activity){
        a=activity;app=a.app;d=a.ui;position=a.nav.profile.subscriptions;
    }
    static void pin(MainActivity a,LinearLayout content){
        Design d=a.ui;Profile p=a.app.state.active();
        if(p==null||a.app.state.profiles.size()<2)return;
        LinearLayout pin=d.row();d.pad(pin,a.layout.margin,0,a.layout.margin,8);
        TextView current=d.label("使用中  "+p.title,15,d.accent,true);
        float width=current.getPaint().measureText(current.getText().toString());
        boolean icon=width<=d.dp(a.bodyWidth-88);
        current.setCompoundDrawables(icon?d.drawing("bow",22):null,null,d.actionIcon("up",18,d.accent),null);
        current.setCompoundDrawablePadding(d.dp(10));current.setTooltipText(p.title);
        if(width>d.dp(a.bodyWidth-56))current.setMaxLines(2);
        current.setTag("profiles.current");
        d.pad(current,14,6,14,6);d.round(current,d.mint,10,0);
        d.stretch(pin,d.click(current,()->a.scroll.smoothScrollTo(0,0),"回到使用中的订阅 · "+p.title),WRAP);
        d.put(content,pin,0);
    }
    void show(LinearLayout root){
        Profile active=app.state.active();
        Capacity space=app.state.capacity;
        if(space!=null&&space.near()){
            d.put(root,d.button(space.brief(),false,()->capacity(a.dialogs)),0);d.space(root,10);
        }
        if(active!=null)card(root,active,true);
        for(Profile p:app.state.profiles)if(p!=active)card(root,p,false);
        d.put(root,d.button("从文件导入",false,"folder",a::pick),0);
    }
    private void card(LinearLayout root,Profile p,boolean active){
        LinearLayout item=d.panel(),head=d.row();
        item.setTag("profile.card."+p.id);
        if(active)d.round(item,d.card,16,d.accent);
        rows.put(p.id,item);
        TextView name=d.caption(p.title,p.remote()?"bow":"journal");name.setTooltipText(p.title);
        name.setMaxLines(2);name.setAccessibilityHeading(true);
        d.stretch(head,name,WRAP);d.gap(head,8);
        if(active)d.add(head,d.chip("使用中",d.accent,d.mint),WRAP,WRAP);
        boolean pinned=active&&app.state.profiles.size()>1;
        if(!pinned)d.put(item,head,0);
        Config.Index catalog=active?app.index():p.index;
        String type=p.remote()?"远程订阅":"本地配置";
        String count=catalog==null?" · 目录未就绪":(catalog.count>0?" · "+catalog.count+" 个节点":"")+
            (catalog.sets.isEmpty()?"":" · "+catalog.sets.size()+" 个规则集");
        d.put(item,d.body(type+count,d.sub),pinned?0:8);
        if(!p.issue.isEmpty())d.put(item,d.body("更新失败 · 保留上次可用配置",d.bad),8);
        d.put(item,d.body((p.remote()?"最近成功   ":"保存时间   ")+since(p.refreshed),d.sub),4);
        if(p.remote()){
            String next=p.next()==0?"仅手动更新":(p.issue.isEmpty()?"下次更新   ":"下次重试   ")+since(p.next());
            d.put(item,d.body(next,d.sub),4);
            quota(item,p);
        }
        if(!p.staged&&p.feeds.first()!=Long.MAX_VALUE){
            String deadline=p.feedRetry>0?"集合更新失败 · 保留当前版本，稍后重试":
                active&&app.online()?"下次检查集合   "+since(p.feeds.first()):"连接时按各集合的间隔检查";
            d.put(item,d.body(deadline,p.feedRetry>0?d.bad:d.sub),4);
        }
        if(p.staged){
            TextView update=d.body("有新配置 · 下次主动连接生效",d.accent);
            if(update.getPaint().measureText(update.getText().toString())>d.dp(a.bodyWidth-32))
                update.setText("有新配置\n下次主动连接生效");
            d.put(item,update,8);
            if(!p.alternate.isEmpty()){
                TextView apply=d.button("立即应用",true,()->swap(a.dialogs,p));
                apply.setContentDescription("立即应用新配置 · "+p.title);d.put(item,apply,8);
            }
        }
        boolean stacked=a.bodyWidth<420&&a.getResources().getConfiguration().fontScale>1.3f;
        LinearLayout actions=d.box(!stacked);
        if(p.remote()||!p.snapshot.isEmpty()){
            boolean busy=app.subscriptions.busy(p.id);
            String label=busy?"更新中":!p.remote()?"更新集合":p.issue.isEmpty()?"更新":"重试";
            TextView update=d.button(label,false,()->app.subscriptions.refresh(p.id));
            d.available(update,!busy,"这份订阅正在更新");update.setContentDescription(label+(p.remote()?"订阅 · ":" · ")+p.title);
            if(stacked)d.put(actions,update,0);
            else{d.stretch(actions,update,WRAP);d.gap(actions,8);}
        }
        TextView rules=d.button("规则",false,()->a.rulesFor(p.id));
        rules.setContentDescription("管理规则 · "+p.title);
        TextView more=d.button("更多",false,()->more(a.dialogs,p));
        more.setContentDescription("更多操作 · "+p.title);
        if(stacked){d.put(actions,rules,8);d.put(actions,more,8);}
        else{d.stretch(actions,rules,WRAP);d.gap(actions,8);d.stretch(actions,more,WRAP);}
        d.put(item,actions,12);
        if(!active)d.click(item,()->use(a.dialogs,p),"切换到订阅 · "+p.title);
        d.put(root,item,0);d.space(root,12);
    }
    private void quota(LinearLayout item,Profile p){
        String details=p.quantity();
        if(details.isEmpty())return;
        if(p.expires>0){
            String date=new java.text.SimpleDateFormat("yyyy-MM-dd",Locale.CHINA).format(new Date(p.expires*1000));
            details+=(details.isEmpty()?"":" · ")+date+(p.expired()?" 已过期":" 到期");
        }
        d.put(item,d.body(details,p.expired()||p.exhausted()?d.bad:d.sub),6);
        if(p.total<=0||!p.hasUsed())return;
        float fraction=Math.min(1f,Math.max(0f,(float)p.used/p.total));
        LinearLayout track=d.round(d.row(),d.well,3,0);
        if(fraction>0)d.add(track,d.round(new View(a),fraction>.93f?d.warn:d.solid,3,0),0,MATCH,fraction,0);
        if(fraction<1)d.add(track,new Space(a),0,MATCH,1-fraction,0);
        d.add(item,track,MATCH,5,0,8);
    }
    private static void use(Dialogs dialogs,Profile p){
        OneClash app=dialogs.app;
        ApplyIntent shown=new ApplyIntent(app);
        Runnable apply=()->app.task("switch/"+p.id,"正在切换订阅",()->app.use(p,shown),"已切换订阅");
        if(!shown.online){apply.run();return;}
        dialogs.confirm("切换到「"+p.title+"」？","将重启内核，正在传输的连接会中断。","切换订阅",apply);
        dialogs.reopen=next->{if(next.app.online())use(next,p);else next.text("连接已变化","请重新选择订阅。");};
    }
    private static void more(Dialogs dialogs,Profile p){
        Design d=dialogs.a.ui;LinearLayout list=d.col();
        d.put(list,d.body(p.title,d.sub),0);
        d.put(list,d.action("编辑订阅",null,null,()->dialogs.edit(p)),4);
        if(p.index!=null&&p.index.steamBlock>0)
            d.put(list,d.action("忽略桌面 Steam 进程规则",p.ignoredSteamRules==0?"关":"开",null,()->steam(dialogs,p)),0);
        d.put(list,d.action("内核更新",p.review?"待确认":p.updated()?"更新组件":"内置版",null,()->{
            dialogs.dismiss();new CoreUpdates(dialogs.a).list(p);
        }),0);
        if(dialogs.app.state.capacity!=null){
            d.divider(list);
            d.put(list,d.action("配置空间",null,null,()->capacity(dialogs)),0);
        }
        if(!p.staged&&!p.alternate.isEmpty()){
            d.divider(list);
            d.put(list,d.action("恢复上一版",null,null,()->swap(dialogs,p),"refresh"),0);
        }
        d.divider(list);
        TextView remove=d.button("移除这份订阅",false,"trash",()->remove(dialogs,p));
        remove.setTextColor(d.bad);d.put(list,remove,12);
        dialogs.sheet("更多操作",list);
        dialogs.reopen=next->{if(next.app.state.profile(p.id)==p)more(next,p);};
    }
    private static void steam(Dialogs dialogs,Profile p){
        OneClash app=dialogs.app;
        ApplyIntent shown=new ApplyIntent(app);
        int grant=p.ignoredSteamRules==0?p.index.steamBlock:0;
        String effect=grant==0?
            "恢复 "+p.index.steamBlock+" 条桌面 Steam 进程规则；Android 会跳过可确认的桌面进程规则，无法核实来源的 Android 应用拒绝或代理规则会暂停规则模式，其他规则按原策略检查。":
            "仅在本订阅运行时跳过 "+grant+" 条桌面进程规则；Android 也会跳过可确认的桌面进程规则，个人规则和原订阅保留。";
        dialogs.confirm(grant==0?"恢复 Steam 进程规则？":"忽略桌面 Steam 进程规则？",
            effect+(shown.interrupts(p.id)?"将重连 VPN。":""),grant==0?"恢复":"忽略",()->
                app.submit(app.network,"steam/"+p.id,"正在校验规则",()->app.rules(p,p.rules,grant,shown),"已保存",null));
        dialogs.reopen=next->{if(next.app.state.profile(p.id)==p)steam(next,p);};
    }
    static void capacity(Dialogs dialogs){
        OneClash app=dialogs.app;
        Capacity space=app.state.capacity;
        if(space==null)return;
        Design d=dialogs.a.ui;
        LinearLayout list=d.col();
        d.put(list,d.body(space.brief()+" · 剩余 "+size(Capacity.LIMIT-space.total),space.near()?d.warn:d.ink),0);
        d.put(list,d.body(space.breakdown(),d.sub),8);
        d.put(list,d.body(space.candidates.isEmpty()?"没有可清理的回退版本":"可清理的回退版本",d.ink),16);
        for(Map.Entry<String,Long> entry:space.candidates.entrySet()){
            Profile row=app.state.profile(entry.getKey());
            if(row==null||row.staged||row.alternate.isEmpty())continue;
            d.put(list,d.action(row.title,size(entry.getValue()),"清理",()->forget(dialogs,row)),6);
        }
        dialogs.dialog("配置空间",list,null,null);
        dialogs.reopen=ProfileScreen::capacity;
    }
    private static void forget(Dialogs dialogs,Profile p){
        OneClash app=dialogs.app;
        dialogs.confirm("清理回退版本？","「"+p.title+"」将无法恢复到上一版。当前配置、规则、选择和收藏保留。","清理回退版本",
            ()->app.task("forget/"+p.id,"正在清理",()->app.forgetRollback(p),"回退版本已清理"));
        dialogs.reopen=next->forget(next,p);
    }
    private static void remove(Dialogs dialogs,Profile p){
        OneClash app=dialogs.app;boolean active=p.id.equals(app.state.activeId);
        if(active&&(app.service!=null||app.pendingStart())){
            dialogs.text("正在使用这份订阅","请先断开连接或切换订阅，再移除。");return;
        }
        Profile replacement=null;
        if(active)for(Profile next:app.state.profiles)if(!next.id.equals(p.id)){replacement=next;break;}
        String effect=active?(replacement==null?"移除后需要重新添加订阅。":"将自动使用「"+replacement.title+"」，不会主动连接。"):"当前订阅与连接保持不变。";
        dialogs.confirm("移除订阅？","「"+p.title+"」及本机保存的规则、节点选择与收藏将一并移除。"+effect,"确认移除",()->
            app.task("remove/"+p.id,"正在移除订阅",()->{
                if(app.state.profile(p.id)!=p||active!=p.id.equals(app.state.activeId))
                    throw new Problem("配置已变化，请重新确认");
                app.remove(p.id);
            },"已移除"));
        dialogs.reopen=next->{if(next.app.state.profile(p.id)==p)remove(next,p);};
    }
    private static void swap(Dialogs dialogs,Profile p){
        OneClash app=dialogs.app;boolean active=p.id.equals(app.state.activeId);
        String act=p.staged?"立即应用":"恢复上一版";
        ApplyIntent shown=new ApplyIntent(app);
        dialogs.confirm(act+" · "+p.title,(p.staged?"使用已下载的新配置。":"恢复上次可用内容。下次更新时仍会与服务商同步。")+
            (active&&app.service!=null?"当前连接可能短暂中断。":"")+"保留个人规则与节点偏好。",
            act,()->app.submit(app.network,"swap/"+p.id,"正在校验配置",()->app.subscriptions.swap(p,shown),"配置已保存",null));
        dialogs.reopen=next->{if(next.app.state.profile(p.id)==p)swap(next,p);};
    }
}
