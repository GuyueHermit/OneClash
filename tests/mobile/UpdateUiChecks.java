package app.oneclash;

import android.content.Intent;
import android.content.pm.PackageInstaller;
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
        a.root.findViewWithTag("update.progress").performClick();
        check(!current.stopped()&&!app.downloadStatus().contains("取消")&&app.downloadStatus().contains("6\u00a0B")&&
            a.dialogs.visible!=null,"S08 progress opens details without cancellation and keeps the unit together");
        a.dialogs.dismiss();
        tap(a.root,"取消下载更新");
        check(current.stopped()&&app.testing,"A12 cancel download from another page leaves a simultaneous test running");
        app.testing=false;app.download=null;app.pending=saved;
        Updates.Release offer=new Updates.Release("99.0.1","next","B.apk","B",16);
        app.rememberOffer(offer);a.go(4);
        check(a.root.findViewWithTag("update.offer")!=null&&a.root.findViewWithTag("update.local")!=null,
            "S05 newer offer and usable prior download are both present");
        a.root.findViewWithTag("update.offer").performClick();tap(dialog(a),"取消");
        check(app.pending==saved&&app.offer==offer,"S05 cancelling newer release keeps prior download");
        a.dialogs.addProfile(0);
        a.ready(saved);
        check(a.dialogs.editor!=null&&a.dialogs.editor.window.isShowing(),"A12 pending update does not replace the import editor");
        a.dialogs.editor.dispose();
        a.root.findViewWithTag("update.local").performClick();tap(dialog(a),"取消");
        afterFrame(a.root,()->{a.recreate();harness.retry(()->resumed(a));});
    }
    void resumed(MainActivity old){
        if(!(app.screen instanceof MainActivity)||app.screen==old){harness.retry(()->resumed(old));return;}
        MainActivity a=(MainActivity)app.screen;
        afterFrame(a.root,()->{
            try{
                check(a.page==4&&app.pending==saved&&!app.installing,"A12 pending download survives recreated activity");
                a.root.findViewWithTag("update.local").performClick();
                check(all(dialog(a),TextView.class).stream().anyMatch(t->"继续安装".contentEquals(t.getText()))&&
                    all(dialog(a),TextView.class).stream().anyMatch(t->t.getText().toString().contains("暂时断开 VPN")),
                    "A12 resumed install requires a new confirmation and explains the interruption");
                tap(dialog(a),"取消");
                if(app.installing)throw new AssertionError("installer launched");
                receipt(a);return;
            }catch(Exception failure){throw new AssertionError(failure);}
        });
    }
    void receipt(MainActivity a)throws Exception{
        String hash=String.join("",Collections.nCopies(64,"a"));
        Updates.Release release=new Updates.Release("99.0.0","none","A.apk",hash,0);
        app.pending=new Updates.Pending(release,file);
        Installation first=new Installation(71,release);
        Installation active=new Installation(72,release);
        Intent callback=active.receiver(app).putExtra(PackageInstaller.EXTRA_SESSION_ID,72);
        active.save(app);
        Installation recovered=Installation.saved(app);
        first.clear(app);
        check(recovered!=null&&recovered.accepts(callback,app.getPackageName())&&recovered.matches(app.pending)&&
            !first.accepts(callback,app.getPackageName())&&
            !active.matches(new Updates.Pending(new Updates.Release("99.0.1","","next.apk",hash,0),file))&&
            !active.accepts(new Intent(callback).putExtra(PackageInstaller.EXTRA_SESSION_ID,73),app.getPackageName())&&
            !active.accepts(new Intent(callback).putExtra(PackageInstaller.EXTRA_PACKAGE_NAME,"fake"),app.getPackageName()),
            "S04 private receipt restored; reject wrong id, token, package and version");
        app.installing=true;app.installation=active;
        app.finishInstallation(first,false);app.installUpdate(app.pending);
        check(app.installing&&app.installation==active,"S04 stale final result and repeat submit cannot replace active ticket");
        a.dialogs.addProfile(0);
        check(active.pending(new Intent("sandbox-placeholder"))&&!active.pending(new Intent())&&!a.canPresent(active),
            "S04 delayed consent cannot take over a draft or be replayed");
        a.dialogs.editor.dispose();
        FeedbackScreen.enter(a);
        check(!a.canPresent(active)&&a.root.findViewWithTag("update.session")==null,
            "S04 no installer or version visible under the privacy mask");
        FeedbackScreen.leave(a);a.go(2);
        check(!a.canPresent(active),"S04 pending consent cannot take over another section");
        a.go(4);
        afterFrame(a.root,()->{a.recreate();harness.retry(()->restoredReceipt(a));});
    }
    void restoredReceipt(MainActivity old){
        if(!(app.screen instanceof MainActivity)||app.screen==old){harness.retry(()->restoredReceipt(old));return;}
        MainActivity a=(MainActivity)app.screen;
        afterFrame(a.root,()->{
            try{
                Installation active=app.installation;
                check(active!=null&&active.waiting()&&a.root.findViewWithTag("update.session")!=null&&a.canPresent(active),
                    "S04 rotated settings offers the pending request instead of a second install");
                check(active.take()!=null&&active.take()==null,"S04 one system prompt claim only");
                app.finishInstallation(active,false);
                check(!app.installing&&app.pending!=null&&Installation.saved(app)==null,"S04 decline clears only receipt and retains APK");
                app.offer=new Updates.Release("99.0.0","changed","A.apk","other",0);
                app.checkPackage();a.go(4);
                check(app.pending==null&&a.root.findViewWithTag("update.local")==null&&!app.packageIssue.isEmpty(),
                    "S05 signed manifest replacement invalidates the old package");
                app.offer=null;app.pending=saved;
                if(!file.delete())throw new AssertionError("fixture removal");
                a.go(4);
                check(a.root.findViewWithTag("update.local")==null,"S05 removed local file cannot be installed");
            }finally{app.pending=null;app.offer=null;if(file.exists()&&!file.delete())throw new AssertionError("fixture cleanup");}
            log("READY check-update");
        });
    }
}
