package app.oneclash;

import android.app.Activity;
import android.content.Intent;
import android.net.Uri;
import android.os.SystemClock;
import android.view.MotionEvent;
import android.widget.TextView;
import java.util.*;
import static app.oneclash.UiSamples.*;
import static app.oneclash.UiChecks.check;

final class DraftChecks extends SceneDriver {
    DraftChecks(MainActivity initial){super(initial);}
    void start(){
        new Thread(()->{
            try{exercise();log("READY check-drafts");}
            catch(Throwable e){android.util.Log.e(TAG,"FAILED check-drafts",e);}
        },"OneClash-check-drafts").start();
    }
    ImportEditor editor(){return a.dialogs.editor;}
    boolean prompt(){
        return a.dialogs.visible!=null&&all(dialog(a),TextView.class).stream().anyMatch(t->"放弃修改".contentEquals(t.getText()));
    }
    void outside(){
        long now=SystemClock.uptimeMillis();
        MotionEvent event=MotionEvent.obtain(now,now,MotionEvent.ACTION_OUTSIDE,-100,-100,0);
        try{check(editor().window.onTouchEvent(event),"A03 framework handles shade tap");}finally{event.recycle();}
    }
    void choose(String path){
        ImportEditor.Draft draft=a.memory.add;
        draft.picking=true;
        a.onActivityResult(draft.pickerCode,Activity.RESULT_OK,new Intent().setData(
            Uri.parse("content://app.oneclash.sandbox.document/"+path)));
    }
    void exercise()throws Exception{
        ui(()->a.dialogs.addProfile(0));
        waitFor(()->dialog(a).isLaidOut(),"clean dialog");ui(this::outside);
        waitFor(()->a.memory.add==null,"clean close");
        boolean[] saved={true};
        for(String action:new String[]{"outside","back","关闭","取消"}){
            ui(()->{
                a.dialogs.addProfile(2);
                ImportEditor e=editor();e.name.setText("local");e.body.setText("my file");e.body.setSelection(2,5);
                tap(dialog(a),"粘贴配置");e.body.setText("sample text");e.body.setSelection(3,7);
                tap(dialog(a),"订阅链接");e.body.setText("draft link");e.body.requestFocus();e.body.setSelection(1,4);
                if(action.equals("outside"))outside();
                else if(action.equals("back"))e.window.onBackPressed();
                else tap(dialog(a),action);
            });
            ui(()->{
                log("A03 "+action+" prompt="+prompt()+" cleared="+(a.memory.add==null));
                if(!prompt()){
                    saved[0]=false;if(editor()!=null)editor().dispose();return;
                }
                ImportEditor.Draft held=a.memory.add;
                if(action.equals("back"))editor().window.onBackPressed();else tap(dialog(a),"继续编辑");
                ImportEditor e=editor();
                check("draft link".contentEquals(e.body.getText())&&e.body.getSelectionStart()==1&&e.body.getSelectionEnd()==4,
                    "A03 link selection "+action);
                tap(dialog(a),"粘贴配置");
                check("sample text".contentEquals(e.body.getText())&&e.body.getSelectionStart()==3&&e.body.getSelectionEnd()==7,
                    "A03 paste selection "+action);
                tap(dialog(a),"本地文件");
                check("my file".contentEquals(e.body.getText())&&"local".contentEquals(e.name.getText())&&
                    e.body.getSelectionStart()==2&&e.body.getSelectionEnd()==5,"A03 file selection "+action);
                tap(dialog(a),"取消");tap(dialog(a),"放弃修改");
                check(held.closed&&Arrays.stream(held.names).allMatch(String::isEmpty)&&Arrays.stream(held.values).allMatch(String::isEmpty)
                    &&a.memory.add==null&&editor()==null,"A03 explicit discard clears all pages "+action);
            });
        }
        check(saved[0],"A03 all exits ask before removing multi-tab edits");
        ui(()->{
            a.dialogs.addProfile(0);editor().name.setText("title only");editor().name.setSelection(1,3);
            tap(dialog(a),"粘贴配置");outside();check(prompt(),"A03 another tab's title is dirty");
        });
        rotated();
        ui(()->{
            check(prompt(),"A03 rotation keeps discard decision");tap(dialog(a),"继续编辑");tap(dialog(a),"订阅链接");
            check(editor().name.getSelectionEnd()==3&&"title only".contentEquals(editor().name.getText()),"A03 restore title");
            tap(dialog(a),"取消");tap(dialog(a),"放弃修改");
            a.dialogs.addProfile(2);editor().body.setText("file draft");editor().body.setSelection(2,4);editor().capture();
            choose("example");
        });
        waitFor(()->a.memory.add.candidate!=null,"unaccepted replacement");
        ui(()->{
            editor().body.setText("");outside();check(prompt(),"A03 candidate alone prevents silent discard");
            tap(dialog(a),"继续编辑");tap(dialog(a),"替换正文");
            check(ImportChecks.FILE.contentEquals(editor().body.getText()),"A03 pending file can still be accepted");
            tap(dialog(a),"关闭");tap(dialog(a),"放弃修改");
            a.dialogs.addProfile(2);choose("hold");
        });
        waitFor(()->SlowDocument.reading,"file reading");
        ui(()->{
            outside();check(prompt(),"A03 read in progress");tap(dialog(a),"放弃修改");
            a.dialogs.addProfile(0);editor().body.setText("new draft");
        });
        waitFor(()->!SlowDocument.reading,"late file result");
        ui(()->{
            check("new draft".contentEquals(editor().body.getText())&&a.memory.add.error.isEmpty(),"A03 late file cannot replace draft");
            editor().body.setText(ImportChecks.source+"slow");editor().submit();
            check(a.memory.add.working,"A03 validation in progress");tap(dialog(a),"关闭");tap(dialog(a),"放弃修改");
        });
        waitFor(()->app.working.isEmpty(),"cancel validation");
        rotated();
        ui(()->check(a.memory.add==null&&editor()==null&&app.state.profiles.isEmpty()&&a.dialogs.visible==null,
            "A03 discarded validation never reopens or imports"));
    }
}
