package app.oneclash;

import android.app.Activity;
import android.content.Intent;
import android.os.*;
import java.io.File;
import java.util.concurrent.*;

// The disposable test activity already owns VPN consent. Inject the final
// consent callback separately so a late delivery cannot hide in a timing race.
final class MobileRecovery {
    final MobileRegression lab;
    final OneClash app;
    MobileRecovery(MobileRegression l){lab=l;app=l.app;}
    void ui(Runnable action)throws Exception{
        FutureTask<Void> pending=new FutureTask<>(action,null);
        lab.screen.runOnUiThread(pending);
        pending.get(5,TimeUnit.SECONDS);
    }
    void kill(Engine e)throws Exception{
        if(!"ranchu".equals(Build.HARDWARE)||!"app.oneclash.sandbox".equals(app.getPackageName())||
           app.connected!=e||!e.alive())throw new AssertionError("wrong child");
        java.lang.reflect.Method method=Engine.class.getDeclaredMethod("reap",int.class);
        method.setAccessible(true);method.invoke(e,9);
    }
    void check()throws Exception{
        lab.stop();
        Profile p=lab.profile("Recovery","proxies: [{name: B, type: http, server: 127.0.0.1, port: 18902}]\nrules: ['MATCH,B']\n");
        p.url=lab.origin+"recovery";lab.install(p);
        lab.start();
        lab.check("verified 18902".equals(lab.call("vpn/stop-before")),"recovery starts on B");
        long ticket=app.ticket();
        Engine old=app.connected;
        kill(old);
        if(!lab.waitFor(()->app.phase==ConnectionView.Phase.RETRY&&ConnectionView.read(app).action==ConnectionView.Action.CANCEL,6000))throw new AssertionError("retry not scheduled");
        lab.stop();Thread.sleep(1350);
        lab.check(app.connected==null&&app.service==null&&!old.alive(),"stop wins over scheduled Android retry");
        ui(()->lab.screen.startActivity(new Intent(lab.screen,MainActivity.class)));
        if(!lab.waitFor(()->app.screen instanceof MainActivity,5000))throw new AssertionError("foreground");
        MainActivity screen=(MainActivity)app.screen;
        java.lang.reflect.Field request=MainActivity.class.getDeclaredField("vpnRequest");
        request.setAccessible(true);
        ui(()->{
            try{request.setLong(screen,ticket);}catch(IllegalAccessException e){throw new AssertionError(e);}
            screen.onActivityResult(MainActivity.requestCode(ticket),Activity.RESULT_OK,new Intent());
        });
        boolean started=lab.waitFor(()->app.service!=null,1200);
        lab.check(!started,"stale VPN consent cannot take over after stop");
        lab.stop();
        int originalPid=android.os.Process.myPid();
        for(int i=0;i<3;i++){
            ui(()->screen.startForegroundService(Tunnel.connect(screen,ticket)));
            if(lab.waitFor(()->app.service!=null,480))throw new AssertionError("old service took over");
        }
        lab.check(originalPid==android.os.Process.myPid()&&app.connected==null&&app.service==null&&
            !app.getSharedPreferences("session",0).getBoolean("requested",false),
            "three stale foreground starts neither restart the app nor reverse a stop");
        ui(()->{
            screen.go(4);screen.dialogs.recovery();
            android.view.View view=MobileMetrics.dialog(screen);
            lab.check(MobileMetrics.find(view,"保护不可用")!=null&&MobileMetrics.find(view,"打开系统 VPN 设置")!=null&&
                MobileMetrics.find(view,"开启前请确认代理可用")!=null&&MobileMetrics.find(view,"严格保护已开启")==null&&
                MobileMetrics.click(view,"普通恢复"),"Android recovery controls distinguish protection from retries");
        });
        lab.check(lab.waitFor(()->!app.state.reconnect,3000)&&!app.store.load().reconnect,"ordinary mode survives reload");
        lab.start();
        Engine ordinary=app.connected;
        kill(ordinary);
        lab.check(lab.waitFor(()->app.service==null,6000)&&!ordinary.alive()&&app.phase==ConnectionView.Phase.STOPPED,
            "ordinary mode shuts down on child failure");
        lab.serial(()->app.recovery(true));
        lab.start();
        old=app.connected;
        Tunnel service=app.service;
        int pid=(Integer)MobileRegression.field(old,"pid");
        service.onRevoke();
        lab.check(lab.waitFor(()->app.service==null,5000)&&!old.alive()&&!new File("/proc/"+pid).exists(),
            "revocation callback releases the owned child");
        Thread.sleep(1200);
        lab.check(app.connected==null&&app.service==null,"revocation suppresses pending retries");
        lab.start();
        lab.check("verified 18902".equals(lab.call("vpn/stop-after")),"a new manual start restores B");
        lab.stop();
        ui(screen::finish);
    }
}
