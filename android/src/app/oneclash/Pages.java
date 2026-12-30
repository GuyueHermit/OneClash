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
    private ProfileScreen subscriptions;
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
        else if(a.page==2){subscriptions=new ProfileScreen(a);subscriptions.show(root);}
        else if(a.page==3)rules();
    }
    void tick(){
        if(home!=null)home.tick();
        if(nodes!=null)nodes.tick();
    }
    void capture(){
        if(nodes!=null)nodes.capture();
        if(subscriptions!=null)capture(subscriptions.position,subscriptions.rows,null);
        if(rules!=null)capture(rules,ruleRows,ruleSearch);
    }
    boolean restore(){
        if(nodes!=null)return nodes.restore();
        if(subscriptions!=null){restore(subscriptions.position,subscriptions.rows,null);return true;}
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
        d.space(box,10);d.add(box,d.button("导入文件",false,"folder",a::pick),187,46);
        d.space(box,10);d.add(box,d.button("粘贴配置",false,()->dialogs.addProfile(1)),187,WRAP);d.put(root,box,0);
    }
    private void filter(LinearLayout parent,String hint,String text,Consumer<String> handler){
        EditText search=ruleSearch=d.input(hint,text,false);
        search.addTextChangedListener(new TextWatcher(){
            public void beforeTextChanged(CharSequence s,int b,int n,int r){}
            public void afterTextChanged(Editable s){}
            public void onTextChanged(CharSequence s,int start,int before,int count){handler.accept(s.toString());}
        });
        d.stretch(parent,search,WRAP);
    }
    void pages(LinearLayout parent,int start,int length,int step,java.util.function.IntConsumer click){
        if(length<=step)return;
        LinearLayout controls=d.row();controls.setGravity(Gravity.CENTER);
        if(start>0)d.add(controls,d.button("上一页",false,()->click.accept(start-step)),WRAP,WRAP);
        TextView page=d.label((start/step+1)+" / "+((length+step-1)/step),13,d.sub,false);
        page.setGravity(Gravity.CENTER);page.setMaxLines(2);d.stretch(controls,page,WRAP);
        if(start+step<length)d.add(controls,d.button("下一页",false,()->click.accept(start+step)),WRAP,WRAP);
        d.put(parent,controls,14);
    }
    Profile ruleOwner(){
        Profile chosen=app.state.profile(a.nav.profile.ruleId);
        return chosen==null?app.state.active():chosen;
    }
    static void ruleHeader(MainActivity a,LinearLayout content){
        Profile chosen=a.app.state.profile(a.nav.profile.ruleId),active=a.app.state.active();
        if(chosen==null||active==null)return;
        Design d=a.ui;
        LinearLayout owner=d.round(d.row(),d.card,14,d.line);
        d.pad(owner,14,8,12,8);
        LinearLayout pair=d.stretch(owner,d.col(),WRAP);
        TextView first=d.label("正在编辑   "+chosen.title,15,d.accent,true);
        TextView second=d.label("当前使用   "+active.title,13,d.sub,false);
        first.setEllipsize(TextUtils.TruncateAt.MIDDLE);
        second.setEllipsize(TextUtils.TruncateAt.MIDDLE);
        d.put(pair,first,0);d.put(pair,second,2);
        d.gap(owner,6);d.add(owner,d.symbol("unfold",d.sub),18,18);
        String description="正在编辑 "+chosen.title+" · 当前使用 "+active.title+" · 选择编辑对象";
        d.click(owner,()->pickOwner(a.dialogs),description);
        owner.setTag("rules.owner");owner.setTooltipText(description);
        LinearLayout bar=d.col();d.pad(bar,a.layout.margin,0,a.layout.margin,8);
        d.put(bar,owner,0);d.put(content,bar,0);
    }
    private static void pickOwner(Dialogs dialogs){
        List<String> names=new ArrayList<>(),ids=new ArrayList<>();
        for(Profile item:dialogs.app.state.profiles){
            names.add(item.title+(item.id.equals(dialogs.app.state.activeId)?" · 使用中":""));
            ids.add(item.id);
        }
        dialogs.choose("仅选择编辑对象",names,ids.indexOf(dialogs.a.nav.profile.ruleId),i->dialogs.a.rulesFor(ids.get(i)));
        dialogs.reopen=Pages::pickOwner;
    }
    private void rules(){
        Profile p=ruleOwner();if(p==null)return;
        rules=a.nav.rules();
        boolean enabled="rule".equals(app.state.mode);
        String note=enabled?"个人规则优先，订阅规则按原顺序匹配。":
            ("global".equals(app.state.mode)?"全局":"直连")+"模式下不按规则分流，切换到规则模式后生效。";
        d.put(root,d.body(note,enabled?d.sub:d.warn),4);
        if(p.index!=null&&!p.index.sets.isEmpty()){
            LinearLayout sets=d.action("规则集合",null,p.index.sets.size()+" 个",
                ()->dialogs.text("规则集合",TextUtils.join("\n",p.index.sets)));
            d.put(root,sets,4);
        }
        LinearLayout line=d.row();
        filter(line,"搜索规则或策略",rules.filter,q->{rules.filter=q;rules.top();ruleList(p);});
        ruleSearch.setTag("rules.search");ruleSearch.setContentDescription("搜索当前编辑对象的规则");
        d.gap(line,8);
        ImageView clear=d.round(d.symbol("close",d.sub),d.card,10,d.line);
        d.pad(clear,14,14,14,14);
        d.add(line,d.click(clear,()->ruleSearch.setText(""),"清除规则搜索"),48,48);
        d.put(root,line,10);cards=d.put(root,d.col(),0);ruleList(p);
    }
    private void ruleList(Profile p){
        ruleRows.clear();cards.removeAllViews();
        if(p.index==null){
            d.put(cards,d.body("规则目录未就绪，请检查订阅内容。",d.bad),12);
            d.put(cards,d.button("查看订阅",false,()->a.go(2)),8);
            return;
        }
        List<String> matches=new ArrayList<>();String q=rules.filter.trim().toLowerCase(Locale.ROOT);
        // Keep the original override index, even when filtering out earlier rules.
        List<Integer> original=new ArrayList<>();
        for(int i=0;i<p.rules.size();i++){
            String rule=p.rules.get(i);
            if(q.isEmpty()||rule.toLowerCase(Locale.ROOT).contains(q)){matches.add(rule);original.add(i);}
        }
        int custom=matches.size();
        for(String line:p.index.rules)if(q.isEmpty()||line.toLowerCase(Locale.ROOT).contains(q))matches.add(line);
        d.put(cards,d.body("个人规则 "+custom+" 条   ·   订阅规则 "+(matches.size()-custom)+" 条",d.sub),12);
        if(matches.isEmpty()){
            d.put(cards,d.body(q.isEmpty()?"当前配置没有可显示的规则。":"没有匹配的规则。",d.sub),16);
            d.put(cards,q.isEmpty()?d.button("新建个人规则",false,()->dialogs.rule(p,-1)):
                d.button("清除搜索",false,()->ruleSearch.setText("")),8);return;
        }
        int step=32;
        rules.locate(matches,step);
        LinearLayout table=d.panel();d.pad(table,12,4,12,4);
        for(int i=rules.offset;i<Math.min(matches.size(),rules.offset+step);i++){
            String rule=matches.get(i);int pos=rule.lastIndexOf(',');
            String target=pos<0?"":rule.substring(pos+1);
            if("no-resolve".equals(target)&&pos>0){int end=pos;pos=rule.lastIndexOf(',',end-1);target=rule.substring(pos+1,end);}
            if(i>rules.offset)d.divider(table);
            boolean narrow=a.getResources().getConfiguration().fontScale>1.3f&&a.bodyWidth<460;
            LinearLayout r=d.box(!narrow);d.pad(r,0,10,0,10);
            boolean own=i<custom;
            int at=own?original.get(i):-1;
            String predicate=pos>0?rule.substring(0,pos):rule;
            int comma=predicate.indexOf(',');
            String kind=comma>0?predicate.substring(0,comma):predicate;
            String match=comma>0?predicate.substring(comma+1):"MATCH".equals(kind)?"所有其他流量":predicate;
            LinearLayout left=d.col();
            if(narrow)d.put(r,left,0);else d.stretch(r,left,WRAP);
            TextView label=d.label(match,15,d.ink,own);label.setMaxLines(narrow?5:2);
            label.setBreakStrategy(Layout.BREAK_STRATEGY_SIMPLE);d.put(left,label,0);
            TextView type=d.label((own?"个人规则 "+(at+1)+" · ":"")+kind,13,d.sub,false);
            type.setMaxLines(2);d.put(left,type,3);
            TextView dest=d.label(target,14,d.accent,true);dest.setMaxLines(2);
            if(narrow)d.put(r,dest,4);
            else{dest.setMaxWidth(d.dp(Math.min(148,a.bodyWidth/3)));d.gap(r,8);d.add(r,dest,WRAP,WRAP);}
            String description=(own?"编辑第 "+(at+1)+" 条个人规则 · ":"订阅规则 · ")+rule;
            d.put(table,d.click(r,()->{if(own)dialogs.rule(p,at);else dialogs.text("订阅规则",rule);},description),0);
            r.setTag(own?"rule.edit."+at:"rules.item");
            ruleRows.putIfAbsent(rule,r);
        }
        d.put(cards,table,8);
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
