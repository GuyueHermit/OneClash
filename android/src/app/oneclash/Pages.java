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
    private Config.Index index;
    private Config.Node group;
    private LinearLayout cards;
    private TextView count;
    private final LinkedHashMap<String,TextView> delay=new LinkedHashMap<>();
    private final List<String> filtered=new ArrayList<>();
    Pages(MainActivity activity,LinearLayout panel){
        a=activity;app=a.app;root=panel;d=a.ui;dialogs=a.dialogs;
    }
    void show(){
        if(a.page==0){home=new Home(a);home.draw(root);return;}
        if(a.page==4){settings();return;}
        if(app.state.active()==null){empty();return;}
        if(a.page==1)nodes();
        else if(a.page==2)profiles();
        else if(a.page==3)rules();
    }
    void tick(){
        if(home!=null)home.tick();
        if(a.page==1&&count!=null){
            count.setText(app.testing?"测速 "+app.tested+" / "+app.total+
                (app.benchmarkProgress.isEmpty()?"":"  ·  "+app.benchmarkProgress):"共 "+filtered.size()+" 项");
            for(Map.Entry<String,TextView> row:delay.entrySet()){
                Integer value=app.delay(row.getKey());TextView v=row.getValue();
                v.setText(value==null?"未测":value>0?value+" ms":value<0?"超时":"失败");
                v.setTextColor(value==null?d.sub:value>0?d.accent:d.bad);
            }
        }
    }
    void empty(){
        LinearLayout box=d.panel();box.setGravity(Gravity.CENTER_HORIZONTAL);d.pad(box,22,31,22,28);
        d.add(box,d.mark(),64,64);d.space(box,17);d.add(box,d.header("先添加一份订阅"),WRAP,WRAP);
        d.space(box,9);TextView tips=d.body("支持 Clash / Mihomo 订阅、YAML 文件和常见节点链接。",d.sub);tips.setGravity(Gravity.CENTER);
        d.add(box,tips,MATCH,WRAP);d.space(box,20);
        d.add(box,d.button("添加订阅",true,()->dialogs.addProfile(0)),187,46);
        d.space(box,10);d.add(box,d.button("导入文件",false,a::pick),187,46);d.put(root,box,0);
    }
    private void filter(LinearLayout parent,String hint,String text,Consumer<String> handler){
        EditText search=d.input(hint,text,false);d.round(search,d.card,12,d.line);
        search.addTextChangedListener(new TextWatcher(){
            public void beforeTextChanged(CharSequence s,int b,int n,int r){}
            public void afterTextChanged(Editable s){}
            public void onTextChanged(CharSequence s,int start,int before,int count){handler.accept(s.toString());}
        });
        d.stretch(parent,search,46);
    }
    private void pages(LinearLayout parent,int start,int length,int step,java.util.function.IntConsumer click){
        if(length<=step)return;
        LinearLayout controls=d.row();controls.setGravity(Gravity.CENTER);
        if(start>0)d.add(controls,d.button("上一页",false,()->click.accept(start-step)),91,42);
        d.gap(controls,12);d.add(controls,d.label((start/step+1)+" / "+((length+step-1)/step),13,d.sub,false),WRAP,WRAP);d.gap(controls,12);
        if(start+step<length)d.add(controls,d.button("下一页",false,()->click.accept(start+step)),91,42);
        d.put(parent,controls,14);
    }
    void nodes(){
        index=app.index();if(index==null||index.groups.isEmpty()){empty();return;}
        if(!index.groups.contains(a.group))a.group=index.preferred(app.state.mode);
        group=index.nodes.get(a.group);
        LinearLayout bar=d.round(d.row(),d.card,13,d.line);d.pad(bar,13,0,12,0);
        d.add(bar,d.symbol("globe",d.accent),22,22);d.gap(bar,8);
        d.stretch(bar,d.label(group.name,15,d.ink,true),WRAP);
        String saved=app.state.active().selected.get(group.name);
        boolean pinned=group.automatic&&saved!=null;
        boolean missing=saved!=null&&(index.restore(saved,group)==null||index.held(group,app.state.active().selected));
        String label=missing?"已失效，请重选":group.manual?"手动选择":group.automatic?(pinned?"已指定":"自动选择"):"订阅策略";
        d.add(bar,d.chip(label,d.accent,d.mint),WRAP,WRAP);d.gap(bar,6);d.add(bar,d.symbol("next",d.sub),16,16);
        d.add(root,d.click(bar,()->dialogs.pick("选择分组",index.groups,a.group,name->{
            a.group=name;a.offset=0;a.filter="";a.render(false);}),"选择分组"),MATCH,54);
        LinearLayout tools=d.row();
        filter(tools,"搜索名称或协议",a.filter,s->{a.filter=s;a.offset=0;nodeList();});
        d.gap(tools,9);
        FrameLayout favorite=d.round(new FrameLayout(a),a.starred?d.mint:d.card,12,d.line);
        favorite.addView(d.symbol(a.starred?"starred":"star",a.starred?d.accent:d.sub),new FrameLayout.LayoutParams(d.dp(21),d.dp(21),Gravity.CENTER));
        d.add(tools,d.click(favorite,()->{a.starred=!a.starred;a.offset=0;a.render(false);},"仅收藏"),46,46);
        d.put(root,tools,10);
        if(!app.testing){
            LinearLayout advanced=d.row();
            d.stretch(advanced,d.button("综合测速",false,()->prepare(false)),44);
            d.gap(advanced,7);d.stretch(advanced,d.button("单项下载",false,()->prepare(true)),44);
            Benchmark.Report report=app.lastReport();
            if(report!=null&&report.profile.equals(app.state.activeId)){
                d.gap(advanced,7);d.stretch(advanced,d.button("查看结果",false,()->dialogs.report(report,0)),44);
            }
            d.put(root,advanced,10);
        }
        LinearLayout caption=d.row();
        count=d.stretch(caption,d.label("",12,d.sub,false),WRAP);
        if(pinned)d.add(caption,d.button("恢复自动",false,()->app.task("正在恢复自动选择",
            ()->app.choose(group.name,""),"已恢复自动选择")),100,42);
        else d.add(caption,d.label(group.manual?"测速不切换节点":group.automatic?"点选可指定节点":"由订阅策略管理",12,d.muted,false),WRAP,WRAP);
        d.put(root,caption,11);cards=d.put(root,d.col(),0);nodeList();
    }
    private void nodeList(){
        filtered.clear();delay.clear();cards.removeAllViews();
        Profile p=app.state.active();if(p==null)return;
        String match=a.filter.trim().toLowerCase(Locale.ROOT);
        for(String name:group.members){
            Config.Node n=index.nodes.get(name);
            if(a.starred&&!p.favorites.contains(index.storeKey(name)))continue;
            if(!(name+" "+(n==null?"":n.type)).toLowerCase(Locale.ROOT).contains(match))continue;
            filtered.add(name);
        }
        if(filtered.isEmpty()){
            d.put(cards,d.body(group.members.isEmpty()?"连接后会载入远程节点集合。":"没有符合条件的节点。",d.muted),20);
        }
        int columns=a.bodyWidth>=914?3:a.bodyWidth>=615?2:1;
        int step=columns*18;
        if(a.offset>=filtered.size())a.offset=0;
        for(int i=a.offset;i<Math.min(a.offset+step,filtered.size());i+=columns){
            LinearLayout row=d.row();
            for(int j=0;j<columns;j++){
                if(j!=0)d.gap(row,10);
                if(i+j>=filtered.size()){d.stretch(row,new Space(a),1);continue;}
                String name=filtered.get(i+j);Config.Node node=index.nodes.get(name);
                boolean active=name.equals(group.now),isGroup=node!=null&&node.group;
                LinearLayout card=d.round(d.row(),active?d.mint:d.card,14,active?d.solid:d.line);d.pad(card,12,0,6,0);
                FrameLayout check=d.round(new FrameLayout(a),active?d.solid:Color.TRANSPARENT,12,active?0:d.muted);
                if(active)check.addView(d.symbol("check",d.white),new FrameLayout.LayoutParams(d.dp(14),d.dp(14),Gravity.CENTER));
                d.add(card,check,18,18);d.gap(card,10);
                LinearLayout desc=d.stretch(card,d.col(),WRAP);
                d.put(desc,d.label(name,14,active?d.accent:d.ink,true),0);
                String secondary=node==null?name:node.type+(isGroup&&!node.now.isEmpty()?"  ·  "+node.now:"");
                d.put(desc,d.label(secondary,12,d.sub,false),3);d.gap(card,6);
                if(isGroup){
                    TextView next=d.chip("查看",d.accent,Color.TRANSPARENT);
                    d.add(card,d.click(next,()->{a.group=name;a.filter="";a.starred=false;a.offset=0;a.render(false);},"查看 "+name),59,48);
                }else if(!name.startsWith("REJECT")&&!name.startsWith("PASS")){
                    TextView ms=d.label("测速",12,d.accent,true);ms.setGravity(Gravity.CENTER);delay.put(name,ms);
                    d.add(card,d.click(ms,()->app.measure(Collections.singletonList(name)),"测速 "+name),62,50);
                }
                boolean star=p.favorites.contains(index.storeKey(name));
                FrameLayout mark=new FrameLayout(a);
                mark.addView(d.symbol(star?"starred":"star",star?d.accent:d.muted),new FrameLayout.LayoutParams(d.dp(18),d.dp(18),Gravity.CENTER));
                d.add(card,d.click(mark,()->app.task("正在保存收藏",()->app.favorite(name),""),"收藏 "+name),38,52);
                d.click(card,()->{
                    if(!group.selectable()){a.notice("此分组由订阅策略管理，不支持手动指定节点");return;}
                    boolean direct=index.directAlias(name);
                    Runnable select=()->app.task("正在选择节点",()->app.choose(group.name,name,direct),"已选择 "+name);
                    if(direct)dialogs.confirm("确认使用直连别名？","「"+name+"」将绕过代理直接连接，并为此组保存选择。","允许直连",select);
                    else select.run();
                },null);card.setSelected(active);
                d.stretch(row,card,75);
            }
            d.put(cards,row,9);
        }
        pages(cards,a.offset,filtered.size(),step,start->{a.offset=start;nodeList();a.scroll.scrollTo(0,0);});tick();
    }
    void batch(){
        if(app.testing){app.cancelMeasurements();a.notice("正在停止测速");return;}
        List<String> list=targets();
        if(!list.isEmpty())app.measure(list);
    }
    private List<String> targets(){
        Set<String> list=new LinkedHashSet<>();
        for(String n:filtered){
            Config.Node item=index.nodes.get(n);
            if(!Config.BUILT_INS.contains(n)&&item!=null&&!item.group)list.add(n);
        }
        if(list.isEmpty())a.notice("请进入有可测速节点的分组");
        return new ArrayList<>(list);
    }
    private void prepare(boolean single){
        List<String> list=targets();
        if(list.isEmpty())return;
        if(list.size()>256){a.notice("请先搜索或筛选收藏，将范围缩小至 256 项内");return;}
        Profile profile=app.state.active();
        if(single&&list.size()>1)dialogs.choose("选择下载节点",list,-1,i->
            dialogs.benchmark(profile,Collections.singletonList(list.get(i)),true));
        else dialogs.benchmark(profile,list,single);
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
        d.add(root,d.button("从文件导入",false,a::pick),MATCH,46);
        d.put(root,d.body("每份订阅独立保存节点选择、收藏和规则。连接中的订阅会先校验并暂存更新，当前连接不受影响。",d.muted),13);
    }
    Profile ruleOwner(){
        Profile chosen=app.state.profile(a.owner);
        return chosen==null?app.state.active():chosen;
    }
    private void rules(){
        Profile p=ruleOwner();if(p==null)return;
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
        LinearLayout line=d.row();filter(line,"搜索订阅规则",a.rulesFilter,q->{a.rulesFilter=q;a.ruleOffset=0;ruleList(p);});
        d.put(root,line,14);cards=d.put(root,d.col(),0);ruleList(p);
    }
    private void ruleList(Profile p){
        cards.removeAllViews();if(p.index==null)return;
        List<String> matches=new ArrayList<>();String q=a.rulesFilter.toLowerCase(Locale.ROOT);
        for(String line:p.index.rules)if(line.toLowerCase(Locale.ROOT).contains(q))matches.add(line);
        d.put(cards,d.label("订阅规则  ·  "+matches.size()+" 条",13,d.sub,true),14);
        if(a.ruleOffset>=matches.size())a.ruleOffset=0;
        int step=32;
        LinearLayout table=d.panel();d.pad(table,14,5,14,5);
        for(int i=a.ruleOffset;i<Math.min(matches.size(),a.ruleOffset+step);i++){
            String rule=matches.get(i);int pos=rule.lastIndexOf(',');
            String target=pos<0?"":rule.substring(pos+1);
            if("no-resolve".equals(target)){pos=rule.lastIndexOf(',',pos-1);target=rule.substring(pos+1,rule.lastIndexOf(','));}
            if(i>a.ruleOffset)d.divider(table);
            LinearLayout r=d.row();d.stretch(r,d.label(pos>0?rule.substring(0,pos):rule,13,d.ink,false),WRAP);
            TextView dest=d.label(target,12,d.accent,true);dest.setMaxWidth(d.dp(129));d.gap(r,9);d.add(r,dest,WRAP,WRAP);
            d.add(table,d.click(r,()->dialogs.text("订阅规则",rule),null),MATCH,49);
        }
        if(!matches.isEmpty())d.put(cards,table,8);
        pages(cards,a.ruleOffset,matches.size(),step,start->{a.ruleOffset=start;ruleList(p);a.scroll.scrollTo(0,0);});
    }
    private void settings(){
        Store.State s=app.state;
        LinearLayout prefs=d.panel();d.put(prefs,d.caption("外观",d.dark?"moon":"sun"),0);
        String[] themes={"system","light","dark"};
        d.put(prefs,d.segment(new String[]{"跟随系统","浅色","深色"},Arrays.asList(themes).indexOf(s.theme),
            i->a.setPrefs(themes[i],s.test)),13);
        d.put(root,prefs,0);
        LinearLayout network=d.panel();d.pad(network,16,4,16,4);
        d.put(network,d.action("网络协议","根据网络使用 IPv4 或 IPv6，保留所选节点","自动",null,"globe"),0);
        d.divider(network);d.put(network,d.action("测速地址","单节点与批量测速共用",null,dialogs::testUrl,"gauge"),0);
        d.divider(network);d.put(network,d.action("快捷开关","从系统快捷设置连接或断开",QuickTile.added(a)?"已添加":"添加",()->QuickTile.add(a),"headset"),0);
        Tunnel owner=app.service;
        String recovery=owner!=null&&owner.lockdown()?"系统已阻止绕过 VPN":owner!=null&&owner.alwaysOn()?
            "系统常开 VPN":s.reconnect?"自动重连 · 系统保护设置":"普通恢复 · 系统保护设置";
        d.divider(network);d.put(network,d.action("断线恢复与严格保护",recovery,null,dialogs::recovery,"power"),0);
        d.divider(network);d.put(network,d.action("流量统计","今日、本月与本机流量提醒",null,dialogs::usage,"wave"),0);
        d.divider(network);d.put(network,d.action("活动连接","查看流量与匹配规则",null,dialogs::flows,"mic"),0);
        d.divider(network);d.put(network,d.action("运行诊断","检查 VPN 授权与系统限制",null,dialogs::diagnostics,"gauge"),0);
        d.divider(network);d.put(network,d.action("运行日志","仅记录本机操作和状态",null,dialogs::logs,"journal"),0);
        d.put(root,network,14);
        LinearLayout about=d.panel();d.pad(about,16,5,16,6);
        d.put(about,d.action("检查软件更新","OneClash "+version(a)+"   ·   Android","检查",app::checkUpdate,"refresh"),0);
        d.divider(about);d.put(about,d.action("开源组件","Mihomo "+Util.CORE_BUILD+" · SnakeYAML 2.7",null,dialogs::licenses,"score"),0);
        d.divider(about);d.put(about,d.action("使用帮助",null,null,dialogs::help,"headset"),0);
        d.put(root,about,14);
    }
}
