package app.oneclash;

import android.graphics.*;
import android.text.*;
import android.text.method.PasswordTransformationMethod;
import android.view.*;
import android.view.inputmethod.EditorInfo;
import android.widget.*;
import java.util.*;
import java.util.function.Consumer;
import static app.oneclash.Design.*;
import static app.oneclash.Util.*;

/** A draft survives rotation and privacy masking. Neither the model nor
 * the asynchronous submission holds a Window, View or Activity. */
final class FormEditor {
    private enum Prompt { NONE, DISCARD, DELETE, REPLACE, APPLY }
    private static final List<Integer> HOURS=Arrays.asList(0,1,6,12,24);
    static final class Draft {
        final boolean rule;
        Profile base;
        String title="",url="",value="",target="DIRECT",error="";
        String defaultTarget="DIRECT";
        int hours,index,type,field;
        boolean working,saved;
        Prompt prompt=Prompt.NONE;
        ApplyIntent shown;
        Draft(Profile p){rule=false;reset(p);}
        Draft(Profile p,int index){rule=true;this.index=index;reset(p);}
        void reset(Profile p){
            base=p;title=p.title;url=p.url;hours=p.hours;
            if(rule){
                defaultTarget=preferredTarget(p);
                if(index<0){type=0;value="";target=defaultTarget;}
                else{
                    String[] parts=p.rules.get(index).split(",",3);
                    type=RuleInput.TYPES.indexOf(parts[0]);value=parts[1];target=parts[2];
                }
            }
            clear();
        }
        private static String preferredTarget(Profile p){
            if(p.index!=null)for(String group:p.index.groups)if(!"GLOBAL".equals(group)&&!group.contains(","))return group;
            return "DIRECT";
        }
        void clear(){error="";field=0;prompt=Prompt.NONE;shown=null;}
        String line(){return RuleInput.TYPES.get(type)+","+value.trim()+","+target;}
        boolean dirty(){
            if(!rule)return !title.equals(base.title)||!url.equals(base.url)||hours!=base.hours;
            if(index<0)return !value.isEmpty()||type!=0||!target.equals(defaultTarget);
            return type<0||!line().equals(base.rules.get(index));
        }
        void open(Dialogs dialogs){
            if(!saved&&!dialogs.app.covered)new FormEditor(dialogs,this).draw();
        }
        String conflict(Profile live){
            if(live==null)return "原订阅已移除，无法写入同名订阅。";
            if(!base.url.equals(live.url))return "订阅来源已替换。";
            if(rule&&!base.rules.equals(live.rules))return "个人规则或顺序已变化。";
            if(!base.sameSource(live))return "订阅正文或保留版本已更新。";
            if(!rule){
                if(!base.title.equals(live.title)&&!base.title.equals(title.trim())&&!title.trim().equals(live.title))return "名称已在别处修改。";
                if(hours!=base.hours&&hours!=live.hours&&live.hours!=base.hours)return "更新周期已在别处修改。";
            }
            return "";
        }
        private void result(String message){
            working=false;saved=message.isEmpty();error=message;
            if(saved){url="";title="";value="";}
        }
        void submit(OneClash app,boolean delete,ApplyIntent intent){
            if(working||saved)return;
            Profile p=base;
            String key=(rule?"rules/":"profile/")+p.id;
            OneClash.Task action;
            if(rule){
                List<String> edits=new ArrayList<>(p.rules);
                if(delete)edits.remove(index);
                else if(index<0)edits.add(0,line());
                else edits.set(index,line());
                action=()->app.rules(p,edits,intent);
                field=1;
            }else{
                String name=title,link=url;int period=hours;
                action=()->app.edit(p,name,link,period,intent);
                field=base.url.equals(url.trim())?1:2;
            }
            working=true;prompt=Prompt.NONE;error="";
            if(!app.submit(app.network,key,rule?"正在校验规则":"正在保存订阅",action,
                delete?"已删除":rule?"规则已保存":"已保存",this::result)){
                result("请等待上一项操作完成，再重试。");
            }
        }
    }
    final Dialogs dialogs;
    final Draft draft;
    final OneClash app;
    final Design d;
    private final LinearLayout body,actions;
    private final List<View> controls=new ArrayList<>();
    private EditText first,link;
    private TextView feedback,hint,modify;
    private Spinner types,targets;
    private int duplicate=-1;
    private boolean focused;
    private FormEditor(Dialogs dialogs,Draft state){
        this.dialogs=dialogs;draft=state;app=dialogs.app;d=dialogs.a.ui;
        body=d.col();actions=d.col();
    }
    private void draw(){
        if(draft.rule)rule();else profile();
        feedback=d.body("",d.bad);feedback.setTag("form.feedback");
        feedback.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        d.put(body,feedback,10);d.put(body,actions,0);
        String title=!draft.rule?"管理订阅":draft.index<0?"添加规则":"编辑规则";
        dialogs.dialog(title,body,draft.rule?"保存规则":"保存",this::save);
        dialogs.form=this;dialogs.reopen=draft::open;
        View decor=dialogs.visible.getWindow().getDecorView();
        controls.add(decor.findViewWithTag("dialog.ok"));
        controls.add(decor.findViewWithTag("dialog.cancel"));
        refresh();
    }
    private void watch(EditText view,Consumer<String> update){
        controls.add(view);
        view.addTextChangedListener(new TextWatcher(){
            public void beforeTextChanged(CharSequence s,int start,int count,int after){}
            public void onTextChanged(CharSequence s,int start,int before,int count){}
            public void afterTextChanged(Editable s){
                if(draft.working||draft.saved)return;
                update.accept(s.toString());edited();
            }
        });
    }
    private void edited(){
        if(draft.rule)liveRule();
        if(draft.error.isEmpty()&&draft.prompt==Prompt.NONE)return;
        draft.clear();refresh();
    }
    private void profile(){
        first=d.input("订阅名称",draft.title,false);first.setTag("form.title");
        first.setContentDescription("订阅名称");d.put(body,first,0);
        watch(first,v->draft.title=v);
        if(!draft.base.remote())return;
        link=d.input("订阅地址",draft.url,false);link.setTag("form.url");
        link.setTransformationMethod(PasswordTransformationMethod.getInstance());
        link.setImeOptions(EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING|EditorInfo.IME_ACTION_DONE);
        link.setContentDescription("订阅地址");d.put(body,link,10);
        watch(link,v->draft.url=v);
        d.put(body,d.label("自动更新",14,d.ink,true),16);
        LinearLayout group=d.segment(new String[]{"关闭","1h","6h","12h","24h"},HOURS.indexOf(draft.hours),this::hours);
        group.setTag("form.period");d.put(body,group,7);
        for(int i=0;i<group.getChildCount();i++)controls.add(group.getChildAt(i));
    }
    private void hours(int selected){
        if(draft.working)return;
        draft.hours=HOURS.get(selected);
        LinearLayout group=body.findViewWithTag("form.period");
        for(int i=0;i<group.getChildCount();i++){
            TextView choice=(TextView)group.getChildAt(i);boolean on=i==selected;
            choice.setSelected(on);choice.setTextColor(on?d.accent:d.sub);
            choice.setBackground(on?new InkPaper(d,InkPaper.TAB):null);
        }
        edited();
    }
    private Spinner spinner(List<String> items,int position,String name,String tag){
        ContextThemeWrapper theme=new ContextThemeWrapper(dialogs.a,d.dark?
            android.R.style.Theme_Material:android.R.style.Theme_Material_Light);
        Spinner spinner=new Spinner(theme,Spinner.MODE_DIALOG);
        spinner.setAdapter(new ArrayAdapter<String>(theme,android.R.layout.simple_spinner_dropdown_item,items){
            private TextView item(int pos,boolean popup){
                boolean selected=pos==spinner.getSelectedItemPosition();
                TextView v=d.label(items.get(pos),14,selected?d.accent:d.ink,selected);
                if(!popup||selected){
                    v.setCompoundDrawablePadding(d.dp(7));
                    v.setCompoundDrawables(null,null,d.actionIcon(popup?"check":"unfold",18,d.accent),null);
                    if(popup)v.setContentDescription(items.get(pos)+"，已选中");
                }
                d.pad(v,14,10,14,10);v.setMinHeight(d.dp(48));v.setMaxLines(4);
                v.setGravity(Gravity.CENTER_VERTICAL);
                if(popup){
                    // The check stays on the saved item. ListView moves
                    // state_selected independently on keyboard navigation.
                    int fill=selected?d.mint:d.card;
                    android.graphics.drawable.StateListDrawable states=new android.graphics.drawable.StateListDrawable();
                    states.addState(new int[]{android.R.attr.state_pressed},d.shape(d.well,0,d.focus));
                    states.addState(new int[]{android.R.attr.state_selected},d.shape(fill,0,d.focus));
                    states.addState(new int[]{android.R.attr.state_focused},d.shape(fill,0,d.focus));
                    states.addState(new int[]{},new android.graphics.drawable.ColorDrawable(fill));
                    v.setBackground(states);
                }
                return v;
            }
            @Override public View getView(int pos,View old,ViewGroup parent){return item(pos,false);}
            @Override public View getDropDownView(int pos,View old,ViewGroup parent){return item(pos,true);}
        });
        d.round(spinner,d.well,12,0);spinner.setSelection(Math.max(0,position));
        spinner.setContentDescription(name);spinner.setPrompt(name);spinner.setTag(tag);controls.add(spinner);
        return spinner;
    }
    private void rule(){
        Profile p=draft.base;
        d.put(body,d.body("订阅 · "+p.title,d.sub),0);
        List<String> outputs=new ArrayList<>(Arrays.asList("DIRECT","REJECT"));
        if(p.index!=null)for(String s:p.index.groups)if(!s.equals("GLOBAL")&&!s.contains(",")&&!outputs.contains(s))outputs.add(s);
        if(!outputs.contains(draft.target))outputs.add(draft.target);
        types=spinner(RuleInput.LABELS,draft.type,"规则类型","form.type");
        targets=spinner(outputs,outputs.indexOf(draft.target),"处理方式","form.target");
        d.add(body,types,MATCH,WRAP,0,10);
        first=d.input("",draft.value,false);
        first.setTag("form.match");first.setContentDescription("匹配内容");
        d.put(body,first,10);
        d.put(body,d.label("处理方式",14,d.ink,true),14);d.add(body,targets,MATCH,WRAP,0,6);
        hint=d.body("",d.warn);hint.setTag("form.hint");
        hint.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        d.put(body,hint,8);
        modify=d.button("修改现有规则",false,()->{
            if(duplicate>=0&&!draft.working){
                draft.index=duplicate;draft.clear();draft.open(dialogs);
            }
        });
        d.put(body,modify,6);controls.add(modify);
        if(draft.index>=0){
            TextView delete=d.button("删除此规则",false,()->prompt(Prompt.DELETE));delete.setTextColor(d.bad);
            delete.setTag("form.delete");d.put(body,delete,12);controls.add(delete);
        }
        watch(first,v->draft.value=v);
        AdapterView.OnItemSelectedListener selected=new AdapterView.OnItemSelectedListener(){
            public void onItemSelected(AdapterView<?> parent,View item,int position,long id){pick();}
            public void onNothingSelected(AdapterView<?> parent){}
        };
        types.setOnItemSelectedListener(selected);targets.setOnItemSelectedListener(selected);
        liveRule();
    }
    private void pick(){
        if(draft.working||draft.saved||types.getSelectedItemPosition()<0||targets.getSelectedItem()==null)return;
        int type=types.getSelectedItemPosition();String target=targets.getSelectedItem().toString();
        if(type!=draft.type||!draft.target.equals(target)){draft.type=type;draft.target=target;edited();}
    }
    private void liveRule(){
        String value=draft.value.trim();
        first.setHint("例如 "+RuleInput.EXAMPLES[Math.max(0,draft.type)]);
        String issue=value.isEmpty()?"":RuleInput.problem(draft.type,value);
        duplicate=issue.isEmpty()&&!value.isEmpty()?RuleInput.duplicate(draft.base.rules,draft.index,draft.type,value):-1;
        if(duplicate>=0){
            String other=draft.base.rules.get(duplicate).split(",",3)[2];
            issue=RuleInput.description(draft.index,duplicate,draft.target,other);
        }
        hint.setTextColor(duplicate<0?d.bad:d.warn);hint.setText(issue);
        hint.setVisibility(issue.isEmpty()?View.GONE:View.VISIBLE);
        modify.setVisibility(duplicate>=0?View.VISIBLE:View.GONE);
    }
    void close(){
        if(draft.working)return;
        if(draft.prompt!=Prompt.NONE){resume();return;}
        if(draft.dirty())prompt(Prompt.DISCARD);else dialogs.dismiss();
    }
    private void resume(){
        draft.clear();refresh();first.requestFocus();
    }
    private void prompt(Prompt prompt){
        if(draft.working||dialogs.form!=this)return;
        draft.clear();draft.prompt=prompt;draft.shown=new ApplyIntent(app);refresh();reveal(actions);
    }
    private void reveal(View v){
        v.post(()->{if(v.isShown())v.requestRectangleOnScreen(new Rect(0,0,v.getWidth(),v.getHeight()));});
    }
    private void fail(String reason,int field){
        draft.clear();draft.error=reason;draft.field=field;focused=false;refresh();
    }
    private void save(){
        if(draft.saved||draft.working||dialogs.form!=this||draft.prompt!=Prompt.NONE)return;
        if(draft.rule)pick();
        if(!draft.conflict(app.state.profile(draft.base.id)).isEmpty()){refresh();reveal(actions);return;}
        if(draft.rule){
            String reason=RuleInput.problem(draft.type,draft.value.trim());
            if(!reason.isEmpty()){fail(reason,1);return;}
        }else{
            String reason=OneClash.titleError(draft.title);
            if(!reason.isEmpty()){fail(reason,1);return;}
            if(draft.base.remote()&&!draft.base.url.equals(draft.url.trim())){
                try{secure(draft.url.trim());}catch(Exception e){fail(problem(e),2);return;}
                prompt(Prompt.REPLACE);return;
            }
        }
        if(!draft.dirty()){dialogs.dismiss();return;}
        ApplyIntent intent=new ApplyIntent(app);
        if(draft.rule&&intent.interrupts(draft.base.id)){prompt(Prompt.APPLY);return;}
        start(false,intent);
    }
    private void start(boolean delete,ApplyIntent intent){
        if(dialogs.form!=this||draft.working||draft.saved||intent==null)return;
        if(!draft.conflict(app.state.profile(draft.base.id)).isEmpty()){draft.clear();refresh();reveal(actions);return;}
        focused=false;draft.submit(app,delete,intent);refresh();
    }
    private void action(String label,String tag,Runnable click){
        TextView button=d.button(label,false,click);button.setTag(tag);d.put(actions,button,7);
    }
    private void resolve(Profile live,String message){
        d.put(actions,d.body(message,d.warn),8);
        if(live==null)return;
        boolean sameRules=live.rules.equals(draft.base.rules);
        boolean sameUrl=draft.base.url.equals(live.url);
        if(sameUrl&&(!draft.rule||sameRules)&&(!draft.rule||live.index!=null)){
            action(draft.rule?"保留草稿，核对新版":"将修改合并到新版","form.merge",()->{
                if(dialogs.form!=this||live!=app.state.profile(live.id))return;
                if(draft.title.equals(draft.base.title))draft.title=live.title;
                if(draft.hours==draft.base.hours)draft.hours=live.hours;
                draft.base=live;draft.clear();draft.open(dialogs);
            });
        }
        action("放弃草稿，查看新版","form.reload",()->{
            if(dialogs.form!=this||live!=app.state.profile(live.id))return;
            if(draft.rule&&(!sameRules||live.index==null||!sameUrl)){dialogs.dismiss();dialogs.a.rulesFor(live.id);return;}
            draft.reset(live);draft.open(dialogs);
        });
    }
    private void confirm(){
        ApplyIntent intent=draft.shown;
        boolean delete=draft.prompt==Prompt.DELETE,leave=draft.prompt==Prompt.DISCARD;
        String effect=leave?"尚有修改未保存。":delete?"从「"+draft.base.title+"」中删除这条规则？":
            draft.prompt==Prompt.REPLACE?"替换来源将清除旧额度和回退版本。":"应用到「"+draft.base.title+"」。";
        if(!leave&&intent.interrupts(draft.base.id))effect+="将重启内核，正在传输的连接会中断。";
        d.put(actions,d.body(effect,d.warn),8);
        String ok=leave?"放弃修改":delete?"确认删除":draft.prompt==Prompt.REPLACE?"确认替换":"保存并应用";
        action("继续编辑","form.resume",this::resume);
        action(ok,"form.confirm",()->{
            if(intent!=draft.shown||dialogs.form!=this)return;
            if(leave)dialogs.dismiss();else start(delete,intent);
        });
    }
    void refresh(){
        if(dialogs.form!=this)return;
        if(draft.saved){dialogs.dismiss();return;}
        for(View view:controls)d.available(view,!draft.working,"正在校验，请稍候");
        String message=draft.working?"正在校验…":draft.error;
        feedback.setText(message);feedback.setTextColor(draft.working?d.sub:d.bad);
        boolean inline=draft.rule&&message.contentEquals(hint.getText());
        feedback.setVisibility(message.isEmpty()||inline?View.GONE:View.VISIBLE);
        actions.removeAllViews();
        View decor=dialogs.visible.getWindow().getDecorView();
        decor.findViewWithTag("dialog.actions").setVisibility(draft.prompt!=Prompt.NONE&&!draft.working?View.GONE:View.VISIBLE);
        if(draft.working)return;
        Profile live=app.state.profile(draft.base.id);
        String conflict=draft.conflict(live);
        if(draft.prompt==Prompt.DISCARD)confirm();
        else if(!conflict.isEmpty()){draft.prompt=Prompt.NONE;resolve(live,conflict);}
        else if(draft.prompt!=Prompt.NONE)confirm();
        boolean ask=draft.prompt!=Prompt.NONE;
        decor.findViewWithTag("dialog.actions").setVisibility(ask?View.GONE:View.VISIBLE);
        d.available(decor.findViewWithTag("dialog.ok"),!ask&&conflict.isEmpty(),"请先确认当前操作");
        if(!draft.error.isEmpty()&&!focused){
            focused=true;
            EditText source=draft.field==2&&link!=null?link:first;
            source.requestFocus();reveal(inline?hint:feedback);
        }
    }
}
