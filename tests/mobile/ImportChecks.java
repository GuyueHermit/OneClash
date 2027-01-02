package app.oneclash;

import android.app.Activity;
import android.content.Intent;
import android.net.Uri;
import android.os.SystemClock;
import android.widget.*;
import android.view.View;
import java.util.function.BooleanSupplier;
import static app.oneclash.UiChecks.check;
import static app.oneclash.UiSamples.*;

final class ImportChecks {
    static final String FILE="proxies: [{name: Test, type: http, server: 127.0.0.1, port: 18902}]\nrules: ['MATCH,Test']\n";
    static final String source="http://127.0.0.1:18899/";
    final OneClash app;
    String active;Engine engine;
    long limit;
    ImportChecks(OneClash app){this.app=app;limit=SystemClock.elapsedRealtime()+65000;}
    void waitFor(BooleanSupplier predicate,Runnable task){
        if(predicate.getAsBoolean()){task.run();return;}
        if(SystemClock.elapsedRealtime()>limit)throw new AssertionError("import timeout "+app.phase+" / "+app.working);
        app.main.postDelayed(()->waitFor(predicate,task),65);
    }
    void start(MainActivity a){
        for(int page:new int[]{0,1,2,3}){
            a.go(page);
            check(all(a.root,View.class).stream().filter(v->v.isClickable()&&"添加订阅".equals(v.getContentDescription())).count()==1,
                "A01 one primary action for a first subscription on page "+page);
        }
        a.go(0);
        a.dialogs.addProfile(2);
        ImportEditor file=a.dialogs.editor;
        file.body.setText("stale");file.draft.working=true;
        ImportEditor.finishRead(app,file.draft,file.draft.reading,FILE,"");
        file.capture();
        check(FILE.equals(file.draft.values[2])&&FILE.contentEquals(file.body.getText()),
            "A02 immediate capture after document completion cannot replace the new file with stale text");
        file.dispose();
        a.dialogs.addProfile(0);
        ImportEditor e=a.dialogs.editor;
        e.name.setText("Demo");e.body.setText("invalid");e.body.requestFocus();e.body.setSelection(2,5);
        tap(dialog(a),"导入");
        check(e.feedback.length()>0&&app.state.active()==null&&"invalid".contentEquals(e.body.getText()),
            "A01 inline error leaves the URL editable");
        tap(dialog(a),"粘贴配置");
        e.body.setText("draft");e.body.setSelection(1,3);
        tap(dialog(a),"订阅链接");
        check("invalid".contentEquals(e.body.getText())&&e.body.getSelectionStart()==2&&e.body.getSelectionEnd()==5,
            "A01 independent draft and caret");
        e.draft.picking=true;
        a.onActivityResult(12,Activity.RESULT_CANCELED,null);
        check(!e.draft.picking&&"invalid".contentEquals(e.body.getText())&&e.window.isShowing(),"A01 document cancellation does not dismiss form");
        a.recreate();
        waitFor(()->app.screen instanceof MainActivity&&a!=app.screen,()->restored((MainActivity)app.screen));
    }
    void restored(MainActivity a){
        ImportEditor e=a.dialogs.editor;
        check(e!=null&&"invalid".contentEquals(e.body.getText())&&e.body.getSelectionStart()==2,
            "A01 recreation retains editing position without a bundle");
        tap(dialog(a),"粘贴配置");
        check("draft".contentEquals(e.body.getText())&&e.body.getSelectionEnd()==3,"A01 recreation retains other tab");
        tap(dialog(a),"订阅链接");e.body.setText(source+"a");
        ImportEditor.Draft draft=e.draft;
        e.submit();e.submit();
        waitFor(()->app.state.active()!=null&&a.memory.add==null,()->{
            check(app.state.profiles.size()==1&&!app.online()&&draft.values[0].isEmpty()&&draft.values[1].isEmpty(),
                "A01 double-tap creates one profile, clears drafts and waits for consent");
            tap(dialog(a),"稍后");
            active=app.state.activeId;
            a.connect();
            waitFor(app::online,()->{engine=app.connected;online(a,0);});
        });
    }
    void cleanup(){
        app.service.requestStop();
        waitFor(()->app.service==null,()->{
            try{
                app.onControl(()->{
                    for(Profile sample:new java.util.ArrayList<>(app.state.profiles))app.remove(sample.id);
                });
                check(app.store.load().profiles.isEmpty(),"A02 sandbox import fixtures removed");
                log("READY check-import");
            }catch(Exception failure){throw new AssertionError(failure);}
        });
    }
    void rules(MainActivity a){
        Profile b=app.state.profiles.get(1);
        a.rulesFor(b.id);
        tap(a.root,"添加规则");
        EditText editor=all(dialog(a),EditText.class).get(0);
        editor.setText("inactive.example");
        tap(dialog(a),"保存规则");
        waitFor(()->app.working.isEmpty(),()->{
            Profile saved=app.state.profile(b.id);
            check(saved.rules.size()==1&&saved.rules.get(0).contains("inactive.example")&&app.state.active().rules.isEmpty()&&
                app.connected==engine&&active.equals(app.state.activeId),"A09 saved B rule without changing A or its tunnel");
            a.rulesFor(b.id);((EditText)a.root.findViewWithTag("rules.search")).setText("inactive.example");
            a.rulesFor(active);check(a.nav.rules().filter.isEmpty(),"A09 independent A filter");
            a.rulesFor(b.id);check("inactive.example".equals(a.nav.rules().filter),"A09 restored B filter");
            long when=saved.refreshed;
            app.subscriptions.refresh(b.id);
            waitFor(()->!app.subscriptions.busy(b.id)&&app.state.profile(b.id)!=saved,()->{
                Profile refreshed=app.state.profile(b.id);
                check(refreshed.refreshed>when&&refreshed.rules.equals(saved.rules)&&app.connected==engine&&active.equals(app.state.activeId)
                    &&a.pages.ruleOwner().id.equals(b.id)&&a.nav.rules().filter.equals("inactive.example"),
                    "A09 B refresh preserves B rules, view and live A");
                failedSwitch(a);
            });
        });
    }
    void failedSwitch(MainActivity a){
        // Fail only the final vault write. Give the real sandbox engine its
        // normal private working directory for both restarts and preflight.
        Store original=app.store;
        java.io.File block;
        try{block=java.io.File.createTempFile("switch-", ".block",a.getCacheDir());}
        catch(java.io.IOException ex){throw new AssertionError(ex);}
        class IsolatedWrite extends android.content.ContextWrapper {
            boolean constructing=true;
            IsolatedWrite(){super(app);}
            @Override public java.io.File getNoBackupFilesDir(){return constructing?block:super.getNoBackupFilesDir();}
        }
        IsolatedWrite context=new IsolatedWrite();
        Store denied=new Store(context);context.constructing=false;
        a.dialogs.addProfile(1);
        ImportEditor e=a.dialogs.editor;
        e.body.setText(FILE);
        dialog(a).findViewWithTag("import.switch").performClick();
        check(e.draft.manual&&e.draft.activate,"A02 user explicitly requests a switch");
        app.store=denied;
        e.submit();
        waitFor(()->!e.draft.working&&app.working.isEmpty(),()->{
            app.store=original;
            if(!block.delete())throw new AssertionError("temporary storage blocker");
            check(app.online()&&app.connected!=engine&&active.equals(app.state.activeId)&&app.state.profiles.size()==5&&
                e.window.isShowing()&&e.feedback.getText().toString().contains("切换失败，已恢复原设置")&&
                FILE.contentEquals(e.body.getText()),"A02 failed write restores live A and leaves B editable with the real result");
            e.dispose();cleanup();
        });
    }
    void online(MainActivity a,int i){
        if(i==4){
            a.dialogs.addProfile(0);ImportEditor e=a.dialogs.editor;
            e.body.setText(source+"a");e.submit();
            check(e.confirm.isShown()&&app.state.profiles.size()==5,"A02 duplicate requires confirmation");
            e.dispose();
            a.go(2);
            Profile inactive=app.state.profiles.stream().filter(x->!x.id.equals(app.state.activeId)).findFirst().orElseThrow();
            check(all(a.root,TextView.class).stream().noneMatch(t->"使用".contentEquals(t.getText())),
                "C10 subscription switching uses the card, not a separate use button");
            a.root.findViewWithTag("profile.card."+inactive.id).performClick();
            check(all(dialog(a),TextView.class).stream().anyMatch(t->t.getText().toString().contains("中断"))&&
                app.connected==engine,"C10 switching a live subscription needs confirmation");
            tap(dialog(a),"取消");
            a.dialogs.rule(app.state.active(),-1);
            ((EditText)dialog(a).findViewWithTag("form.match")).setText("current.example");
            tap(dialog(a),"保存规则");
            check(dialog(a).findViewWithTag("form.confirm")!=null&&app.connected==engine&&app.state.active().rules.isEmpty(),
                "C10 active rule announces restart; no effect before confirmation");
            tap(dialog(a),"继续编辑");
            tap(dialog(a),"取消");tap(dialog(a),"放弃修改");
            check(app.connected==engine&&app.online(),"C10 cancelled active change retains engine and active subscription");
            rules(a);return;
        }
        if(i==0){
            a.dialogs.addProfile(0);a.dialogs.editor.body.setText(source+"b");
        }else if(i==1){
            a.dialogs.addProfile(1);a.dialogs.editor.body.setText(FILE);
        }else if(i==2){
            a.dialogs.addProfile(2);
            Intent file=new Intent().setData(Uri.parse("content://app.oneclash.sandbox.document/example"));
            a.memory.add.picking=true;
            a.onActivityResult(a.memory.add.pickerCode,Activity.RESULT_OK,file);
        }else{
            String url=source+"portal";
            Intent view=new Intent(Intent.ACTION_VIEW,Uri.parse("oneclash://install-config?url="+Uri.encode(url)+"&name=OneVPN"));
            a.incoming(view);
        }
        waitFor(()->a.dialogs.editor!=null&&!a.memory.add.working,()->{
            ImportEditor e=a.dialogs.editor;
            check(!e.draft.activate,"A02 add-only default "+i);
            tap(dialog(a),i==3?"确认导入":"导入");
            waitFor(()->a.memory.add==null||!e.draft.error.isEmpty(),()->{
                check(app.online()&&app.connected==engine&&active.equals(app.state.activeId)&&app.state.profiles.size()==i+2,
                    "A02 same session after "+new String[]{"link","paste","file","web"}[i]+" / "+e.draft.error);
                online(a,i+1);
            });
        });
    }
}
