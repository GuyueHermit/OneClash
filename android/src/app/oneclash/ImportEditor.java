package app.oneclash;

import android.app.Dialog;
import android.content.*;
import android.net.Uri;
import android.os.*;
import android.text.method.PasswordTransformationMethod;
import android.view.*;
import android.view.inputmethod.EditorInfo;
import android.widget.*;
import java.util.*;
import java.util.concurrent.*;
import static app.oneclash.Util.*;

// Only the Draft survives a configuration change. It never holds a View,
// Activity, Bundle, clipboard item, document URI or saved-instance-state key.
final class ImportEditor {
    private static int requestSequence;
    static final class Draft {
        final String[] names={"","",""},values={"","",""};
        final int[] cursors=new int[3],ends=new int[3],titleCursors=new int[3],titleEnds=new int[3];
        int tab;
        boolean web,manual,activate,working,picking,closed,focusName;
        String origin="",error="",resultId="";
        OneClash.ImportTarget target;
        final Request request=new Request();
        int reading,pickerCode=12;
        boolean receivedFile,asking;
        Future<?> file;
        boolean dirty(){
            if(working||picking||candidate!=null)return true;
            if(web)return false;
            for(int i=0;i<values.length;i++)if(!names[i].isEmpty()||!values[i].isEmpty())return true;
            return manual&&activate!=target.initial;
        }
        String duplicate="",lastFile="",candidate;
        boolean canReplace(){return candidate!=null&&tab==2;}
        void acceptFile(String value){
            candidate=null;lastFile=values[2]=value;cursors[2]=ends[2]=0;receivedFile=true;
        }
        Draft(OneClash app,int tab){
            this.tab=tab;target=new OneClash.ImportTarget(app);activate=target.initial;
        }
        void clear(){
            closed=true;reading++;request.stop();
            if(file!=null){file.cancel(true);file=null;}
            Arrays.fill(names,"");Arrays.fill(values,"");
            candidate=null;lastFile=duplicate=error=origin="";target=null;
        }
    }
    final MainActivity a;
    final OneClash app;
    final Draft draft;
    final Design d;
    Dialog window;
    EditText name,body;
    TextView feedback,confirm;
    LinearLayout replace;
    ImportEditor(MainActivity owner,Draft draft){
        a=owner;this.draft=draft;app=a.app;d=a.ui;
    }
    static void open(MainActivity a,int tab){open(a,new Draft(a.app,tab));}
    static void open(MainActivity a,Draft draft){
        if(a.app.covered||draft.closed)return;
        if(a.memory.add!=null&&a.memory.add!=draft&&!a.memory.add.closed){
            a.notice("请先完成当前导入");return;
        }
        a.memory.add=draft;
        ImportEditor editor=new ImportEditor(a,draft);a.dialogs.editor=editor;editor.draw();
    }
    static void web(MainActivity a,String url,String title,String source){
        Draft draft=new Draft(a.app,0);draft.web=true;draft.origin=source;
        draft.names[0]=title;draft.values[0]=url;open(a,draft);
    }
    void capture(){
        if(draft.web||draft.closed||draft.asking||body==null||draft.working)return;
        int i=draft.tab;
        // A provider may finish in the same main-loop turn as a tap or rotation.
        // Never overwrite a newly received file with the previous editor text.
        if(i==2&&draft.receivedFile)receiveFile();
        draft.values[i]=body.getText().toString();draft.names[i]=name.getText().toString();
        draft.cursors[i]=Math.max(0,body.getSelectionStart());draft.ends[i]=Math.max(0,body.getSelectionEnd());
        draft.titleCursors[i]=Math.max(0,name.getSelectionStart());draft.titleEnds[i]=Math.max(0,name.getSelectionEnd());
        draft.focusName=name.hasFocus();
    }
    void dispose(){
        if(a.memory.add==draft)a.memory.add=null;
        if(a.dialogs.editor==this)a.dialogs.editor=null;
        draft.clear();
        if(body!=null){body.setText("");name.setText("");}
        if(window==a.dialogs.visible)a.dialogs.dismiss();
    }
    void close(){
        if(draft.closed||a.dialogs.editor!=this||window!=a.dialogs.visible)return;
        if(draft.asking){draft.asking=false;draw();return;}
        capture();
        if(!draft.dirty()){dispose();return;}
        draft.asking=true;draw();
    }
    private void bindWindow(){
        Dialog current=window=a.dialogs.visible;
        current.setOnDismissListener(ignored->{
            if(window==current&&!a.isChangingConfigurations()&&!draft.closed)dispose();
        });
    }
    void draw(){
        // Replacing our own panel (tabs or confirmation) must not dispose the draft.
        if(window!=null)window.setOnDismissListener(null);
        if(draft.asking){
            a.dialogs.dialog("放弃本次导入？",d.body("所有标签的草稿都会清空。",d.sub),"放弃修改",()->{
                if(draft.asking&&a.dialogs.editor==this&&window==a.dialogs.visible)dispose();
            },"继续编辑");
            bindWindow();return;
        }
        int tab=draft.tab;
        LinearLayout panel=d.col();
        if(draft.web){
            d.put(panel,d.body("来自 "+draft.origin,d.accent),0);
            d.put(panel,d.body("仅在信任这个来源时继续。",d.sub),8);
        }else{
            d.put(panel,d.segment(new String[]{"订阅链接","粘贴配置","本地文件"},tab,i->{
                if(draft.working||draft.picking||draft.tab==i)return;
                capture();draft.tab=i;draft.error="";draft.duplicate="";draw();
                if(i==2&&draft.values[2].isEmpty()&&!draft.canReplace())pick();
            }),0);
            name=d.input("订阅名称（可选）",draft.names[tab],false);
            body=d.input(tab==0?"https://…":tab==1?"粘贴 YAML 或节点链接":"选择本地配置文件",draft.values[tab],tab!=0);
            body.setTypeface(android.graphics.Typeface.MONOSPACE);
            if(tab==0){
                body.setTransformationMethod(PasswordTransformationMethod.getInstance());
                body.addTextChangedListener(new android.text.TextWatcher(){
                    public void beforeTextChanged(CharSequence s,int start,int count,int after){}
                    public void onTextChanged(CharSequence s,int start,int before,int count){}
                    public void afterTextChanged(android.text.Editable text){
                        if(!draft.duplicate.isEmpty()){draft.duplicate="";draft.error="";refresh();}
                    }
                });
            }
            for(EditText e:new EditText[]{name,body}){
                e.setSaveEnabled(false);e.setFreezesText(false);
                e.setImeOptions(e.getImeOptions()|EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING|EditorInfo.IME_FLAG_NO_EXTRACT_UI);
                if(Build.VERSION.SDK_INT>=29)e.setImportantForContentCapture(View.IMPORTANT_FOR_CONTENT_CAPTURE_NO_EXCLUDE_DESCENDANTS);
            }
            name.setSelection(Math.min(name.length(),draft.titleCursors[tab]),Math.min(name.length(),draft.titleEnds[tab]));
            body.setSelection(Math.min(body.length(),draft.cursors[tab]),Math.min(body.length(),draft.ends[tab]));
            d.put(panel,name,12);
            if(tab==2)d.put(panel,d.button("选择文件",false,this::pick),8);
            d.put(panel,body,8);
            if(tab==0)d.put(panel,d.body("HTTPS · 每 6 小时更新",d.sub),8);
        }
        if(!draft.target.owner.isEmpty()){
            TextView toggle=d.button("",false,()->{});
            TextView interruption=d.body("切换可能短暂断开连接",d.sub);
            Runnable label=()->{
                String text=draft.activate?"添加并切换":"仅添加";
                toggle.setText(text);toggle.setContentDescription(text+"，点按更改");toggle.setSelected(draft.activate);
                interruption.setVisibility(draft.activate&&app.online()?View.VISIBLE:View.GONE);
            };
            toggle.setOnClickListener(v->{
                if(draft.working)return;
                draft.manual=true;draft.target=new OneClash.ImportTarget(app);draft.activate=!draft.activate;label.run();
            });
            label.run();
            toggle.setTag("import.switch");d.put(panel,toggle,12);d.put(panel,interruption,6);
        }
        feedback=d.body(draft.error,d.bad);
        feedback.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_ASSERTIVE);
        d.put(panel,feedback,10);
        confirm=d.button("确认更新",false,this::update);
        d.put(panel,confirm,8);
        replace=d.col();d.put(panel,replace,8);
        if(tab==2){
            d.put(replace,d.body("新文件将替换手动修改的正文，名称保留。",d.warn),0);
            d.put(replace,d.button("保留原稿",false,()->{draft.candidate=null;refresh();}),6);
            d.put(replace,d.button("替换正文",false,()->{
                if(!draft.canReplace()||draft.working||draft.closed)return;
                draft.acceptFile(draft.candidate);refresh();
            }),6);
        }
        a.dialogs.dialog(draft.web?"导入订阅":"添加订阅",panel,draft.web?"确认导入":"导入",this::submit);
        bindWindow();
        if(!draft.web&&(draft.focusName||draft.cursors[tab]>0))
            (draft.focusName?name:body).requestFocus();
        refresh();
    }
    void refresh(){
        if(draft.closed||a.isDestroyed()||a.isFinishing())return;
        if(!draft.resultId.isEmpty()){
            Profile saved=app.state.profile(draft.resultId);
            boolean first=draft.target.owner.isEmpty();
            dispose();
            if(saved==null)return;
            String count=saved.index==null?"已通过校验":saved.index.count>0?saved.index.count+" 个节点":saved.index.groups.size()+" 个策略组";
            String result="「"+saved.title+"」 · "+count;
            boolean active=saved.id.equals(app.state.activeId);
            if(first&&active&&ConnectionView.read(app).action==ConnectionView.Action.START){
                Runnable action=a.power(ConnectionView.read(app));
                a.dialogs.dialog("导入成功",d.body(result,d.sub),"立即连接",
                    ()->{a.dialogs.dismiss();action.run();},"稍后");
            }else a.notice(result+(active?" · 已切换":" · 保留当前订阅"));
            return;
        }
        if(draft.asking)return;
        if(body!=null&&draft.receivedFile&&draft.tab==2)receiveFile();
        String reason="正在校验，请稍候";
        if(body!=null){d.available(body,!draft.working,reason);d.available(name,!draft.working,reason);}
        for(String key:new String[]{"dialog.ok","import.switch"}){
            View control=window.getWindow().getDecorView().findViewWithTag(key);
            if(control!=null)d.available(control,!draft.working,reason);
        }
        d.available(confirm,!draft.working,reason);
        if(!draft.duplicate.isEmpty()){
            Profile target=app.state.profile(draft.duplicate);
            if(target==null||!target.url.equals(draft.values[0].trim())){
                draft.duplicate="";draft.error="原订阅已变化，请重新检查地址。";
            }
        }
        confirm.setVisibility(draft.duplicate.isEmpty()?View.GONE:View.VISIBLE);
        replace.setVisibility(draft.canReplace()?View.VISIBLE:View.GONE);
        feedback.setText(draft.working?"正在校验，请稍候":draft.error);
        feedback.setTextColor(draft.working?d.sub:d.bad);
        feedback.setVisibility(feedback.length()==0?View.GONE:View.VISIBLE);
    }
    private void receiveFile(){
        draft.receivedFile=false;body.setText(draft.values[2]);body.setSelection(0);
    }
    void error(String message){
        draft.error=message;refresh();
        feedback.post(()->feedback.requestRectangleOnScreen(new android.graphics.Rect(0,0,feedback.getWidth(),feedback.getHeight())));
    }
    void update(){
        if(draft.working)return;
        capture();Profile prior=app.state.profile(draft.duplicate);
        if(prior==null||draft.tab!=0||!prior.url.equals(draft.values[0].trim())){
            draft.duplicate="";error("来源已变化，请重新确认。");return;
        }
        dispose();app.subscriptions.refresh(prior.id);
    }
    void submit(){
        if(draft.working||draft.closed||draft.asking)return;
        if(draft.canReplace()){error("请先选择保留原稿或替换正文");return;}
        capture();draft.duplicate="";
        String value=draft.values[draft.tab].trim();
        boolean remote=draft.tab==0;
        if(value.isEmpty()){error(remote?"请填写订阅链接":draft.tab==1?"请先粘贴配置":"请先选择文件");return;}
        if(remote)try{
            secure(value);
            for(Profile p:app.state.profiles)if(value.equals(p.url)){
                draft.duplicate=p.id;error("已有相同订阅。更新会保留个人规则与选择，在线新配置将在下次连接生效。");return;
            }
        }catch(Exception e){error(problem(e));return;}
        draft.working=true;refresh();
        save(app,draft,draft.names[draft.tab].trim(),remote,value);
    }
    private static void save(OneClash app,Draft draft,String name,boolean remote,String value){
        OneClash.ImportTarget target=draft.target;
        boolean use=draft.activate,manual=draft.manual;
        if(!app.remote("正在导入并校验配置",()->{
            try{
                Profile saved=app.add(name,remote?value:"",remote?"":value,use,remote?6:0,target,manual,draft.request);
                app.main.post(()->{
                    if(draft.closed){app.notice("配置已保存，可在订阅页查看");return;}
                    draft.resultId=saved.id;draft.working=false;
                });
            }catch(Exception failure){
                String safe=problem(failure).replaceAll("(?i)[a-z][a-z0-9+.-]*://\\S+","[地址已隐藏]");
                app.main.post(()->{if(!draft.closed){draft.error=safe;draft.working=false;}});
            }
        },"")){
            draft.error="请等待上一项操作完成，再重试。";draft.working=false;app.change();
        }
    }
    void pick(){
        if(draft.closed||draft.asking||draft.working||draft.picking)return;
        capture();
        try{
            Intent intent=new Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*");
            draft.pickerCode=0xc000|(++requestSequence&0x3fff);
            draft.picking=true;a.startActivityForResult(intent,draft.pickerCode);
        }catch(Exception e){draft.picking=false;error("无法打开文件选择器，请粘贴配置");}
    }
    static void document(MainActivity a,Uri uri){
        Draft draft=a.memory.add;
        if(uri==null){if(draft!=null)draft.picking=false;return;}
        if(draft==null||!draft.picking||draft.closed||draft.tab!=2)return;
        draft.picking=false;
        if(!"content".equals(uri.getScheme())){a.dialogs.editor.error("请选择本机文档");return;}
        readFile(a.app,draft,uri);
    }
    static void readFile(OneClash app,Draft draft,Uri uri){
        if(draft.closed||draft.working)return;
        draft.working=true;draft.candidate=null;draft.error="";int version=++draft.reading;app.change();
        // A slow content provider must not own the VPN control executor.
        Future<?> file=draft.file=app.network.submit(()->{
            try{
                String value=text(read(app.getContentResolver().openInputStream(uri),MAX_CONFIG));
                app.main.post(()->finishRead(app,draft,version,value,""));
            }catch(Exception e){
                app.main.post(()->finishRead(app,draft,version,null,"无法读取文件，请检查文件类型、大小和访问权限。"));
            }
        });
        app.main.postDelayed(()->{
            if(draft.reading==version&&!file.isDone()){
                file.cancel(true);finishRead(app,draft,version,null,"文件读取超时，请重新选择。");
            }
        },30000);
    }
    static void finishRead(OneClash app,Draft draft,int version,String value,String problem){
        if(draft.closed||draft.reading!=version)return;
        draft.file=null;draft.working=false;draft.reading++;draft.error=problem;
        if(value!=null){
            if(!draft.values[2].equals(draft.lastFile)&&!draft.values[2].equals(value))draft.candidate=value;
            else draft.acceptFile(value);
        }
        if(app.screen instanceof MainActivity){
            ImportEditor editor=((MainActivity)app.screen).dialogs.editor;
            if(editor!=null&&editor.draft==draft)editor.refresh();
        }
        app.change();
    }
}
