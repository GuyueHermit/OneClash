package app.oneclash;

import android.view.*;
import android.widget.*;
import java.io.*;
import java.util.*;
import static app.oneclash.UiSamples.*;
import static app.oneclash.UiChecks.check;
import static app.oneclash.MainActivity.InstallNext;
import static app.oneclash.MainActivity.installNext;

// Only exercise the navigation and presentation decisions. The sandbox
// never requests installation permission and never invokes an installer.
final class UpdateUiChecks {
    final UiSamples harness;
    final OneClash app;
    final File file;
    final Updates.Pending saved;

    UpdateUiChecks(UiSamples h)throws IOException{
        harness=h;app=h.app;
        file=File.createTempFile("ui-prompt-",".fixture",app.getCacheDir());
        saved=new Updates.Pending(new Updates.Release("99.0.0","local fixture","example.apk","memory",0),file);
    }
    void run(MainActivity a){
        check(installNext(false,"memory",saved,saved,true)==InstallNext.DENIED&&
            installNext(true,"wrong",saved,saved,true)==InstallNext.CHANGED&&
            installNext(true,"memory",saved,null,true)==InstallNext.CHANGED&&
            installNext(true,"memory",null,saved,true)==InstallNext.CONFIRM&&
            installNext(true,"memory",saved,saved,false)==InstallNext.CONFIRM&&
            installNext(true,"memory",saved,saved,true)==InstallNext.INSTALL,
            "A12 permission denial, replacement, recreation and current consent have distinct outcomes");
        Util.Request old=new Util.Request(),current=new Util.Request();
        app.download=old;app.checkingUpdate=true;app.testing=true;
        a.go(4);
        View cancel=all(a.root,View.class).stream().filter(v->"取消检查更新".contentEquals(String.valueOf(v.getContentDescription()))).findFirst().get();
        app.download=current;app.checkingUpdate=false;app.transferProgress(6,16,1);a.go(2);
        cancel.performClick();
        check(!old.stopped()&&!current.stopped(),"A12 a delayed cancellation cannot cancel another transfer");
        check(app.downloadStatus().contains("取消下载更新")&&app.downloadStatus().contains("6\u00a0B"),
            "A12 transfer names its own stop action and keeps the amount with the unit");
        tap(a.root,"取消下载更新");
        check(current.stopped()&&app.testing,"A12 cancel download from another page leaves a simultaneous test running");
        app.testing=false;app.download=null;app.pending=saved;a.go(4);
        a.dialogs.addProfile(0);
        a.ready(saved);
        check(a.dialogs.editor!=null&&a.dialogs.editor.window.isShowing(),"A12 pending update does not replace the import editor");
        a.dialogs.editor.dispose();
        tap(a.root,"安装已下载的更新");tap(dialog(a),"取消");
        afterFrame(a.root,()->{a.recreate();harness.retry(()->resumed(a));});
    }
    void resumed(MainActivity old){
        if(!(app.screen instanceof MainActivity)||app.screen==old){harness.retry(()->resumed(old));return;}
        MainActivity a=(MainActivity)app.screen;
        afterFrame(a.root,()->{
            try{
                check(a.page==4&&app.pending==saved&&!app.installing,"A12 pending download survives recreated activity");
                tap(a.root,"安装已下载的更新");
                check(all(dialog(a),TextView.class).stream().anyMatch(t->"继续安装".contentEquals(t.getText()))&&
                    all(dialog(a),TextView.class).stream().anyMatch(t->t.getText().toString().contains("暂时断开 VPN")),
                    "A12 resumed install requires a new confirmation and explains the interruption");
                tap(dialog(a),"取消");
                if(app.installing)throw new AssertionError("installer launched");
            }finally{app.pending=null;if(!file.delete())throw new AssertionError("fixture cleanup");}
            log("READY check-update");
        });
    }
}
