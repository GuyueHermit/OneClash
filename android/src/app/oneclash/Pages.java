package app.oneclash;

import android.graphics.*;
import android.text.*;
import android.view.*;
import android.widget.*;
import java.util.*;
import java.util.List;
import java.util.function.Consumer;
import static app.oneclash.Design.MATCH;
import static app.oneclash.Design.WRAP;
import static app.oneclash.Util.*;

final class Pages {
    private final MainActivity a;
    private final OneClash app;
    private final Design d;
    private final LinearLayout root;
    private final Dialogs dialogs;
    private Home home;
    NodeScreen nodes;
    private LinearLayout cards;
    private EditText ruleSearch;
    private Navigation.Position rules;
    private final Map<String,View> ruleRows=new LinkedHashMap<>();
    Pages(MainActivity activity,LinearLayout panel){
        a=activity;app=a.app;root=panel;d=a.ui;dialogs=a.dialogs;
    }
    void show(){
        if(a.page==0){home=new Home(a);home.draw(root);return;}
        if(a.page==4){settings();return;}
        if(app.state.active()==null){empty();return;}
        if(a.page==1){nodes=new NodeScreen(a,root);nodes.show();}
        else if(a.page==2)profiles();
        else if(a.page==3)rules();
    }
    void tick(){
        if(home!=null)home.tick();
        if(nodes!=null)nodes.tick();
    }
    void capture(){
        if(nodes!=null)nodes.capture();
        if(rules!=null)capture(rules,ruleRows,ruleSearch);
    }
    boolean restore(){
        if(nodes!=null)return nodes.restore();
        if(rules!=null){restore(rules,ruleRows,ruleSearch);return true;}
        return false;
    }
    void capture(Navigation.Position position,Map<String,View> rows,EditText field){
        position.scroll=a.scroll.getScrollY();
        position.first="";position.focused="";
        if(field!=null){
            position.editing=field.isFocused();
            position.start=field.getSelectionStart();position.end=field.getSelectionEnd();
        }
        for(Map.Entry<String,View> entry:rows.entrySet()){
            View v=entry.getValue();
            if(v.hasFocus())position.focused=entry.getKey();
            if(!position.first.isEmpty()||!v.isLaidOut())continue;
            Rect r=new Rect();v.getDrawingRect(r);a.scroll.offsetDescendantRectToMyCoords(v,r);
            if(r.bottom>position.scroll){
                position.first=entry.getKey();position.inset=r.top-position.scroll;
            }
        }
    }
    void restore(Navigation.Position position,Map<String,View> rows,EditText field){
        if(position.editing&&field!=null){
            field.requestFocus();
            field.setSelection(Math.max(0,Math.min(position.start,field.length())),Math.max(0,Math.min(position.end,field.length())));
        }else if(rows.containsKey(position.focused))rows.get(position.focused).requestFocus();
        View anchor=rows.get(position.first);
        int y=position.scroll;
        if(anchor!=null){
            Rect r=new Rect();anchor.getDrawingRect(r);a.scroll.offsetDescendantRectToMyCoords(anchor,r);
            y=Math.max(0,r.top-position.inset);
        }
        a.scroll.scrollTo(0,y);
    }
    void empty(){
        LinearLayout box=d.panel();box.setGravity(Gravity.CENTER_HORIZONTAL);d.pad(box,22,31,22,28);
        d.add(box,d.mark(),64,64);d.space(box,17);d.add(box,d.header("先添加一份订阅"),WRAP,WRAP);
        d.space(box,9);TextView tips=d.body("支持 Clash / Mihomo 订阅、YAML 文件和常见节点链接。",d.sub);tips.setGravity(Gravity.CENTER);
        d.add(box,tips,MATCH,WRAP);d.space(box,20);
        d.add(box,d.button("添加订阅",true,"add",()->dialogs.addProfile(0)),187,46);
        d.space(box,10);d.add(box,d.button("导入文件",false,"folder",a::pick),187,46);d.put(root,box,0);
    }
    private void filter(LinearLayout parent,String hint,String text,Consumer<String> handler){
        EditText search=ruleSearch=d.input(hint,text,false);d.round(search,d.card,12,d.line);
        search.addTextChangedListener(new TextWatcher(){
            public void beforeTextChanged(CharSequence s,int b,int n,int r){}
            public void afterTextChanged(Editable s){}
            public void onTextChanged(CharSequence s,int start,int before,int count){handler.accept(s.toString());}
        });
        d.stretch(parent,search,46);
    }
    void pages(LinearLayout parent,int start,int length,int step,java.util.function.IntConsumer click){
        if(length<=step)return;
        LinearLayout controls=d.row();controls.setGravity(Gravity.CENTER);
        if(start>0)d.add(controls,d.button("上一页",false,()->click.accept(start-step)),91,42);
        d.gap(controls,12);d.add(controls,d.label((start/step+1)+" / "+((length+step-1)/step),13,d.sub,false),WRAP,WRAP);d.gap(controls,12);
        if(start+step<length)d.add(controls,d.button("下一页",false,()->click.accept(start+step)),91,42);
        d.put(parent,controls,14);
    }
    private void profiles(){
        List<Profile> profiles=new ArrayList<>(app.state.profiles);
        String current=app.state.activeId;
        profiles.sort((x,y)->Boolean.compare(y.id.equals(current),x.id.equals(current)));
        for(Profile p:profiles){
            boolean active=p.id.equals(app.state.activeId);
            LinearLayout item=d.panel(),head=d.row();
            d.stretch(head,d.caption(p.title,p.remote()?"bow":"journal"),WRAP);d.gap(head,6);
            if(active)d.add(head,d.chip("使用中",d.accent,d.mint),WRAP,WRAP);
            else d.add(head,d.button("使用",false,()->app.task("正在切换订阅",()->app.use(p.id),"已切换订阅")),WRAP,38);
            d.put(item,head,0);
            Config.Index catalog=active?app.index():p.index;
            String info=(p.remote()?"远程订阅":"本地配置")+(catalog==null?" · 需修复":"   ·   "+catalog.count+" 个节点   ·   "+catalog.sets.size()+" 个规则集");
            d.put(item,d.body(info,d.sub),10);
            d.put(item,d.body("最近成功  "+since(p.refreshed)+(p.remote()?(p.hours==0?"   ·   仅手动":"   ·   每 "+p.hours+" 小时"):""),d.muted),4);
            if(p.total>0||p.expires>0){
                String usage=p.total>0?"已用 "+size(p.used)+" / "+size(p.total):"";
                if(p.expires>0){
                    String date=new java.text.SimpleDateFormat("yyyy-MM-dd",Locale.CHINA).format(new Date(p.expires*1000));
                    usage+=(usage.isEmpty()?"":"   ·   ")+date+(p.expired()?" 已过期":" 到期");
                }
                d.put(item,d.body(usage,p.expired()||p.exhausted()?d.bad:d.sub),6);
                if(p.total>0){
                    float fraction=Math.min(1f,Math.max(0f,(float)p.used/p.total));
                    LinearLayout track=d.round(d.row(),d.well,3,0);
                    if(fraction>0)d.add(track,d.round(new View(a),fraction>.93f?d.pink:d.solid,3,0),0,MATCH,fraction,0);
                    if(fraction<1)d.add(track,new Space(a),0,MATCH,1-fraction,0);
                    d.add(item,track,MATCH,5,0,8);
                }
            }
            if(!p.issue.isEmpty())d.put(item,d.body(p.issue+(p.next()>0?" · "+since(p.next())+" 后重试":""),d.bad),6);
            if(p.staged)d.put(item,d.body("有新配置 · 下次连接生效。自动重连仍使用当前版本。",d.accent),7);
            LinearLayout controls=d.row();
            if(p.remote()){
                d.stretch(controls,d.button(app.subscriptions.busy(p.id)?"更新中":"更新",false,()->app.subscriptions.refresh(p.id)),42);d.gap(controls,9);
            }
            d.stretch(controls,d.button("规则",false,()->a.rulesFor(p.id)),42);d.gap(controls,9);
            d.stretch(controls,d.button("管理",false,()->dialogs.edit(p)),42);
            d.put(item,controls,16);
            if(!p.alternate.isEmpty()){
                String act=p.staged?"立即应用":"恢复上一版";
                d.add(item,d.button(act,p.staged,()->dialogs.confirm(act,
                    (p.staged?"使用已下载的新配置。":"恢复上次可用的订阅内容。下次更新时仍会与服务器同步。")+
                    (active&&app.service!=null?"当前连接会短暂中断。":"")+"保留自定义规则与节点偏好。",
                    act,()->app.remote("正在校验配置",()->app.subscriptions.swap(p),"配置已生效"))),MATCH,42,0,9);
            }
            d.put(root,item,0);d.space(root,13);
        }
        d.add(root,d.button("从文件导入",false,"folder",a::pick),MATCH,46);
        d.put(root,d.body("每份订阅独立保存节点选择、收藏和规则。连接中的订阅会先校验并暂存更新，当前连接不受影响。",d.muted),13);
    }
    Profile ruleOwner(){
        Profile chosen=app.state.profile(a.nav.profile.ruleId);
        return chosen==null?app.state.active():chosen;
    }
    private void rules(){
        Profile p=ruleOwner();if(p==null)return;
        rules=a.nav.rules();
        LinearLayout info=d.panel();
        d.pad(info,14,3,14,8);
        d.put(info,d.action(p.title,"仅编辑这份订阅",p.id.equals(app.state.activeId)?"使用中":"未启用",()->{
            List<String> names=new ArrayList<>();
            for(Profile item:app.state.profiles)names.add(item.title);
            dialogs.choose("规则归属",names,app.state.profiles.indexOf(p),i->a.rulesFor(app.state.profiles.get(i).id));
        }),0);
        if(p.index!=null&&!p.index.sets.isEmpty()){
            d.divider(info);d.put(info,d.action("规则集合",null,p.index.sets.size()+" 个",
                ()->dialogs.text("规则集合",TextUtils.join("\n",p.index.sets))),0);
        }
        d.put(root,info,0);
        if(!p.rules.isEmpty()){
            d.put(root,d.caption("自定义规则","score"),17);
            for(int i=0;i<p.rules.size();i++){
                int at=i;
                LinearLayout v=d.panel();d.pad(v,13,1,12,1);
                String[] parts=p.rules.get(i).split(",",3);
                d.put(v,d.action(parts[1],parts[0]+"   ·   "+parts[2],null,()->dialogs.rule(p,at)),0);
                d.put(root,v,8);
            }
        }
        LinearLayout line=d.row();filter(line,"搜索订阅规则",rules.filter,q->{rules.filter=q;rules.top();ruleList(p);});
        d.put(root,line,14);cards=d.put(root,d.col(),0);ruleList(p);
    }
    private void ruleList(Profile p){
        ruleRows.clear();cards.removeAllViews();if(p.index==null)return;
        List<String> matches=new ArrayList<>();String q=rules.filter.toLowerCase(Locale.ROOT);
        for(String line:p.index.rules)if(line.toLowerCase(Locale.ROOT).contains(q))matches.add(line);
        d.put(cards,d.label("订阅规则  ·  "+matches.size()+" 条",13,d.sub,true),14);
        int step=32;
        rules.locate(matches,step);
        LinearLayout table=d.panel();d.pad(table,14,5,14,5);
        for(int i=rules.offset;i<Math.min(matches.size(),rules.offset+step);i++){
            String rule=matches.get(i);int pos=rule.lastIndexOf(',');
            String target=pos<0?"":rule.substring(pos+1);
            if("no-resolve".equals(target)){pos=rule.lastIndexOf(',',pos-1);target=rule.substring(pos+1,rule.lastIndexOf(','));}
            if(i>rules.offset)d.divider(table);
            LinearLayout r=d.row();d.stretch(r,d.label(pos>0?rule.substring(0,pos):rule,13,d.ink,false),WRAP);
            TextView dest=d.label(target,12,d.accent,true);dest.setMaxWidth(d.dp(129));d.gap(r,9);d.add(r,dest,WRAP,WRAP);
            d.add(table,d.click(r,()->dialogs.text("订阅规则",rule),rule),MATCH,49);
            ruleRows.putIfAbsent(rule,r);
        }
        if(!matches.isEmpty())d.put(cards,table,8);
        pages(cards,rules.offset,matches.size(),step,start->{rules.top();rules.offset=start;ruleList(p);a.scroll.scrollTo(0,0);});
    }
    private void settings(){
        Store.State s=app.state;
        LinearLayout prefs=d.panel();d.put(prefs,d.caption("外观",d.dark?"moon":"sun"),0);
        String[] themes={"system","light","dark"};
        d.put(prefs,d.segment(new String[]{"跟随系统","浅色","深色"},Arrays.asList(themes).indexOf(s.theme),
            i->a.setPrefs(themes[i],s.test)),13);
        d.put(prefs,d.action("显示首页插画","立即生效，紧凑屏和大字时自动收起",s.illustration?"已开启":"已关闭",
            ()->app.task("正在保存外观",()->app.illustrate(!s.illustration),"")),8);
        d.put(root,prefs,0);
        LinearLayout network=d.panel();d.pad(network,16,4,16,4);
        d.put(network,d.action("网络协议","根据网络使用 IPv4 或 IPv6，保留所选节点","自动",null,"network"),0);
        d.divider(network);d.put(network,d.action("测速地址","单节点与批量测速共用",null,dialogs::testUrl,"speed"),0);
        d.divider(network);d.put(network,d.action("快捷开关","从系统快捷设置连接或断开",QuickTile.added(a)?"已添加":"添加",()->QuickTile.add(a),"power"),0);
        Tunnel owner=app.service;
        String recovery=owner!=null&&owner.lockdown()?"系统已阻止绕过 VPN":owner!=null&&owner.alwaysOn()?
            "系统常开 VPN":s.reconnect?"自动重连 · 系统保护设置":"普通恢复 · 系统保护设置";
        d.divider(network);d.put(network,d.action("断线恢复与严格保护",recovery,null,dialogs::recovery,"power"),0);
        d.divider(network);d.put(network,d.action("流量统计","今日、本月与本机流量提醒",null,dialogs::usage,"wave"),0);
        d.divider(network);d.put(network,d.action("活动连接","查看流量与匹配规则",null,dialogs::flows,"connections"),0);
        d.divider(network);d.put(network,d.action("运行诊断","检查 VPN 授权与系统限制",null,dialogs::diagnostics,"diagnostics"),0);
        d.divider(network);d.put(network,d.action("运行日志","仅记录本机操作和状态",null,dialogs::logs,"terminal"),0);
        d.put(root,network,14);
        LinearLayout about=d.panel();d.pad(about,16,5,16,6);
        d.put(about,d.action("检查软件更新","OneClash "+version(a)+"   ·   Android","检查",app::checkUpdate,"refresh"),0);
        d.divider(about);d.put(about,d.action("开源组件","Mihomo "+Util.CORE_BUILD+" · SnakeYAML 2.7",null,dialogs::licenses,"list"),0);
        d.divider(about);d.put(about,d.action("使用帮助",null,null,dialogs::help,"info"),0);
        d.put(root,about,14);
    }
}
