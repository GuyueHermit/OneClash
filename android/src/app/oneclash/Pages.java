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
    private SettingsScreen settings;
    NodeScreen nodes;
    private LinearLayout cards;
    private EditText ruleSearch;
    private Navigation.Position rules;
    private final Map<String,View> ruleRows=new LinkedHashMap<>();
    private final List<RuleLine> remoteRows=new ArrayList<>();
    private RuleFilter remoteFilter;
    private LinearLayout ruleTable;
    Pages(MainActivity activity,LinearLayout panel){
        a=activity;app=a.app;root=panel;d=a.ui;dialogs=a.dialogs;
    }
    void show(){
        if(a.page==0){home=new Home(a);home.draw(root);return;}
        if(a.page==4){settings=new SettingsScreen(a);settings.show(root);return;}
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
        if(settings!=null)capture(a.nav.settings,settings.rows,null);
        if(subscriptions!=null)capture(subscriptions.position,subscriptions.rows,null);
        if(rules!=null)capture(rules,ruleRows,ruleSearch);
    }
    boolean restore(){
        if(nodes!=null)return nodes.restore();
        if(settings!=null){restore(a.nav.settings,settings.rows,null);return true;}
        if(subscriptions!=null){restore(subscriptions.position,subscriptions.rows,null);return true;}
        if(rules!=null){restore(rules,ruleRows,ruleSearch);return true;}
        return false;
    }
    void capture(Navigation.Position position,Map<String,View> rows,EditText field){
        position.scroll=a.scroll.getScrollY();
        position.first="";position.focused="";position.action="";position.proof="";position.spoken=false;
        View spoken=a.spokenControl==null?null:a.spokenControl.get();
        if(field!=null){
            position.editing=field.isFocused();
            position.start=field.getSelectionStart();position.end=field.getSelectionEnd();
        }
        for(Map.Entry<String,View> entry:rows.entrySet()){
            View v=entry.getValue();
            View target=v.findFocus();
            boolean reading=spoken!=null&&descendant(v,spoken);
            if(reading)target=spoken;
            if(target!=null&&!position.spoken){
                position.focused=entry.getKey();position.action=actionId(target);position.spoken=reading;
                if(nodes!=null&&nodes.index!=null)position.proof=identity(nodes.index.nodes.get(position.focused));
            }
            if(!position.first.isEmpty()||!v.isLaidOut())continue;
            Rect r=new Rect();v.getDrawingRect(r);a.scroll.offsetDescendantRectToMyCoords(v,r);
            if(r.bottom>position.scroll){
                position.first=entry.getKey();position.inset=r.top-position.scroll;
            }
        }
    }
    private static boolean descendant(View root,View target){
        while(target!=null){
            if(target==root)return true;
            ViewParent parent=target.getParent();target=parent instanceof View?(View)parent:null;
        }
        return false;
    }
    private static String identity(Config.Node member){
        if(member==null)return "";
        return Config.Node.kind(member.type)+"\u001f"+member.provider+"\u001f"+member.proof;
    }
    private static String actionId(View v){
        String id=String.valueOf(v.getTag());
        if(id.startsWith("node."))return id.substring(0,id.lastIndexOf('.'));
        return id;
    }
    private static View action(View row,String id){
        if(row==null)return null;
        if(row.isFocusable()&&row.isEnabled()&&actionId(row).equals(id))return row;
        if(row instanceof ViewGroup)for(int i=0;i<((ViewGroup)row).getChildCount();i++){
            View item=action(((ViewGroup)row).getChildAt(i),id);
            if(item!=null)return item;
        }
        return null;
    }
    void restore(Navigation.Position position,Map<String,View> rows,EditText field){
        if(position.editing&&field!=null){
            field.requestFocus();
            field.setSelection(Math.max(0,Math.min(position.start,field.length())),Math.max(0,Math.min(position.end,field.length())));
        }else if(!position.focused.isEmpty()){
            View row=rows.get(position.focused);
            if(nodes!=null&&(nodes.index==null||!position.proof.equals(identity(nodes.index.nodes.get(position.focused)))))row=null;
            View target=action(row,position.action);
            if(target==null&&nodes!=null)target=action(row,"node.more");
            if(target==null)target=field;
            if(target!=null){
                if(position.spoken)target.performAccessibilityAction(
                    android.view.accessibility.AccessibilityNodeInfo.ACTION_ACCESSIBILITY_FOCUS,null);
                else target.requestFocus();
            }
        }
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
        d.add(box,d.mark(),64,64);d.space(box,17);d.add(box,d.heading("先添加一份订阅",19,d.ink),WRAP,WRAP);
        d.space(box,20);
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
    private static TextView ownerLabel(MainActivity a,String label,String title,boolean editing){
        Design d=a.ui;
        TextView item=d.label(label+"   "+title,editing?15:13,editing?d.accent:d.sub,editing);
        item.setMaxLines(2);
        // The header is pinned above a ScrollView. Keep both contexts
        // bounded and reserve the suffix that distinguishes similar sources.
        int room=d.dp(a.bodyWidth-58);
        if(item.getPaint().measureText(item.getText().toString())>room){
            CharSequence name=TextUtils.ellipsize(title,item.getPaint(),room,TextUtils.TruncateAt.MIDDLE);
            item.setText(label+"\n"+name);
        }
        return item;
    }
    static void ruleHeader(MainActivity a,LinearLayout content){
        Profile chosen=a.app.state.profile(a.nav.profile.ruleId),active=a.app.state.active();
        if(chosen==null||active==null)return;
        Design d=a.ui;
        LinearLayout owner=d.round(d.row(),d.card,14,d.line);
        d.pad(owner,14,8,12,8);
        LinearLayout pair=d.stretch(owner,d.col(),WRAP);
        TextView first=ownerLabel(a,"正在编辑",chosen.title,true);
        d.put(pair,first,0);
        boolean current=chosen.id.equals(active.id);
        if(current){
            TextView badge=d.chip("当前使用",d.accent,d.mint);
            // Reserve the chevron, insets and a gap. Move the badge before truncating the name.
            float text=first.getPaint().measureText(first.getText().toString());
            float chip=badge.getPaint().measureText(badge.getText().toString())+badge.getPaddingLeft()+badge.getPaddingRight();
            if(text+chip>d.dp(a.bodyWidth-58))d.add(pair,badge,WRAP,WRAP,0,4);
            else{d.gap(owner,8);d.add(owner,badge,WRAP,WRAP);}
        }else{
            TextView second=ownerLabel(a,"当前使用",active.title,false);
            d.put(pair,second,2);
        }
        d.gap(owner,6);d.add(owner,d.symbol("unfold",d.sub),18,18);
        String description="正在编辑 "+chosen.title+" · 当前使用"+(current?"":" "+active.title)+" · 选择编辑对象";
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
        if(!enabled)d.put(root,d.body(("global".equals(app.state.mode)?"全局":"直连")+"模式 · 切回规则模式后生效",d.warn),4);
        if(p.index!=null&&!p.index.sets.isEmpty()){
            LinearLayout sets=d.action("规则集合",null,p.index.sets.size()+" 个",
                ()->dialogs.text("规则集合",TextUtils.join("\n",p.index.sets)));
            d.put(root,sets,4);
        }
        LinearLayout line=d.row();
        filter(line,"搜索规则或策略",rules.filter,q->{
            if(rules.filter.equals(q))return;
            rules.filter=q;rules.top();ruleList(p);
        });
        ruleSearch.setTag("rules.search");ruleSearch.setContentDescription("搜索当前编辑对象的规则");
        d.gap(line,8);
        ImageView clear=d.round(d.symbol("close",d.sub),d.card,10,d.line);
        d.pad(clear,14,14,14,14);
        d.add(line,d.click(clear,()->ruleSearch.setText(""),"清除规则搜索"),48,48);
        d.put(root,line,10);cards=d.put(root,d.col(),0);ruleList(p);
    }
    private void ruleList(Profile p){
        if(ruleTable!=null){
            remoteRows.removeIf(line->!a.canRecycle(line.row));
            for(RuleLine line:remoteRows)line.row.cancelPendingInputEvents();
            ruleTable.removeAllViews();
        }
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
        if(q.isEmpty())matches.addAll(p.index.rules);
        else{
            if(remoteFilter==null)remoteFilter=new RuleFilter(p.index.rules.size());
            remoteFilter.find(p.index.rules,q,matches);
        }
        if(a.afterSearchFilter!=null)a.afterSearchFilter.run();
        if(!matches.isEmpty()){
            String counts=custom==0?"订阅规则 "+matches.size()+" 条":custom==matches.size()?"个人规则 "+custom+" 条":
                "个人规则 "+custom+" 条   ·   订阅规则 "+(matches.size()-custom)+" 条";
            d.put(cards,d.body(counts,d.sub),12);
        }
        if(matches.isEmpty()){
            d.put(cards,d.body(q.isEmpty()?"当前配置没有可显示的规则。":"没有匹配的规则。",d.sub),16);
            d.put(cards,q.isEmpty()?d.button("新建个人规则",false,()->dialogs.rule(p,-1)):
                d.button("清除搜索",false,()->ruleSearch.setText("")),8);return;
        }
        int step=32;
        rules.locate(matches,step);
        if(ruleTable==null){ruleTable=d.panel();d.pad(ruleTable,12,4,12,4);}
        LinearLayout table=ruleTable;
        int used=0;
        for(int i=rules.offset;i<Math.min(matches.size(),rules.offset+step);i++){
            String rule=matches.get(i);
            if(i>rules.offset)d.divider(table);
            int at=i<custom?original.get(i):-1;
            RuleLine line=at>=0?new RuleLine(true):remoteLine(used++);
            line.bind(p,rule,at);
            d.put(table,line.row,0);
            ruleRows.putIfAbsent(rule,line.row);
        }
        d.put(cards,table,8);
        pages(cards,rules.offset,matches.size(),step,start->{rules.top();rules.offset=start;ruleList(p);a.scroll.scrollTo(0,0);});
    }

    // Only one page of read-only controls. Never reassign a focused or
    // pressed row and always give personal edits a new immutable index.
    private RuleLine remoteLine(int slot){
        if(slot==remoteRows.size())remoteRows.add(new RuleLine(false));
        return remoteRows.get(slot);
    }
    private final class RuleLine {
        final LinearLayout row;
        final TextView label,type,dest;
        RuleLine(boolean own){
            boolean narrow=a.getResources().getConfiguration().fontScale>1.3f&&a.bodyWidth<460;
            row=d.box(!narrow);d.pad(row,0,10,0,10);
            LinearLayout left=d.col();
            if(narrow)d.put(row,left,0);else d.stretch(row,left,WRAP);
            label=d.label("",15,d.ink,own);label.setMaxLines(narrow?5:2);
            label.setBreakStrategy(Layout.BREAK_STRATEGY_SIMPLE);d.put(left,label,0);
            type=d.label("",13,d.sub,false);type.setMaxLines(2);d.put(left,type,3);
            dest=d.label("",14,d.accent,true);dest.setMaxLines(2);
            if(narrow)d.put(row,dest,4);
            else{dest.setMaxWidth(d.dp(Math.min(148,a.bodyWidth/3)));d.gap(row,8);d.add(row,dest,WRAP,WRAP);}
        }
        void bind(Profile p,String rule,int at){
            boolean own=at>=0;
            int pos=rule.lastIndexOf(',');
            String target=pos<0?"":rule.substring(pos+1);
            if("no-resolve".equals(target)&&pos>0){int end=pos;pos=rule.lastIndexOf(',',end-1);target=rule.substring(pos+1,end);}
            String predicate=pos>0?rule.substring(0,pos):rule;
            int comma=predicate.indexOf(',');
            String kind=comma>0?predicate.substring(0,comma):predicate;
            String match=comma>0?predicate.substring(comma+1):"MATCH".equals(kind)?"所有其他流量":predicate;
            String title=(own?"个人规则 "+(at+1)+" · ":"")+kind;
            if(!match.contentEquals(label.getText()))label.setText(match);
            if(!title.contentEquals(type.getText()))type.setText(title);
            if(!target.contentEquals(dest.getText()))dest.setText(target);
            String description=(own?"编辑第 "+(at+1)+" 条个人规则 · ":"订阅规则 · ")+rule;
            d.click(row,()->{if(own)dialogs.rule(p,at);else dialogs.text("订阅规则",rule);},description);
            row.setTag(own?"rule.edit."+at:"rules.item");
        }
    }
}
