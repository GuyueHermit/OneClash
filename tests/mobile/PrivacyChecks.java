package app.oneclash;

import android.content.Intent;
import android.net.Uri;
import android.view.*;
import android.view.accessibility.AccessibilityNodeInfo;
import android.widget.*;
import java.util.*;
import static app.oneclash.UiChecks.check;
import static app.oneclash.UiSamples.*;

final class PrivacyChecks {
    final UiSamples harness;
    final OneClash app;
    final String value="https://canary.example/private?token=CONFIDENTIAL";
    PrivacyChecks(UiSamples h){harness=h;app=h.app;}
    void run(MainActivity a){
        app.record("canary.exe 127.0.0.1 /data/private/canary");
        a.go(1);a.pages.nodes.search.setText("东京");
        a.dialogs.addProfile(0);
        ImportEditor e=a.dialogs.editor;e.name.setText("SecretName");e.body.requestFocus();
        e.body.setText(value);e.body.setSelection(8,14);
        tap(dialog(a),"遮盖当前弹窗和主界面");
        a.notice("SecretName");a.incoming(new Intent(Intent.ACTION_VIEW,Uri.parse("oneclash://install-config?url="+Uri.encode(value))));
        afterFrame(a.root,()->{
            check(app.covered&&a.pages==null&&a.dialogs.visible==null&&a.memory.add!=null&&safe(a.root),
                "A11 masked body, editor, web import, logs, hints, tooltips, and accessibility labels");
            String scope=ConnectionView.read(app).scope;
            boolean warning=false;
            for(TextView line:all(a.root,TextView.class)){
                String text=line.getText().toString();
                check(!text.contains(scope)&&!text.contains("连接后显示实时流量"),"A11 no idle instructions under mask");
                if(text.contains("不能阻止系统截屏"))warning=true;
            }
            check(warning,"A11 scope of screen protection remains explicit");
            a.recreate();harness.retry(()->rotated(a));
        });
    }
    boolean safe(View root){
        for(View v:all(root,View.class)){
            AccessibilityNodeInfo info=v.createAccessibilityNodeInfo();
            String text=""+v.getContentDescription()+v.getTooltipText()+info.getText()+info.getContentDescription()+
                info.getHintText()+info.getError()+info.getTooltipText();
            if(v instanceof TextView)text+=((TextView)v).getText().toString()+((TextView)v).getHint();
            String low=text.toLowerCase(Locale.ROOT);
            for(String secret:new String[]{"canary","confidential","secretname","source.invalid","127.0.0.1","东京","/data/private",app.state.active().title})
                if(low.contains(secret.toLowerCase(Locale.ROOT)))return false;
        }
        return true;
    }
    void rotated(MainActivity old){
        if(!(app.screen instanceof MainActivity)||old==app.screen){harness.retry(()->rotated(old));return;}
        MainActivity a=(MainActivity)app.screen;
        afterFrame(a.root,()->{
            check(app.covered&&a.dialogs.visible==null&&safe(a.root),"A11 rotation does not unmask a draft");
            tap(a.root,"运行诊断");afterReport(a,()->copyPreview(a));
        });
    }
    void copyPreview(MainActivity a){
        tap(dialog(a),"复制诊断摘要");
        afterFrame(dialog(a),()->{
            check(safe(dialog(a))&&dialog(a).findViewWithTag("diagnostics.summary")!=null,
                "A11 masked copy preview contains only the fixed summary and has a separate consent");
            tap(dialog(a),"取消");tap(a.root,"关闭遮罩");
            afterFrame(dialog(a),()->{
                ImportEditor editor=a.dialogs.editor;
                check(!app.covered&&editor!=null&&value.contentEquals(editor.body.getText())&&
                    editor.body.getSelectionStart()==8&&editor.body.getSelectionEnd()==14&&
                    "东京".equals(a.nav.visit().here().filter),"A11 original draft, caret and underlying filter restored");
                editor.dispose();
                check(a.memory.add==null,"A11 abandoned editor removed");
                log("READY check-privacy");
            });
        });
    }
}
