package app.oneclash;

import android.content.Intent;
import android.os.Build;
import android.view.View;
import android.os.SystemClock;

// Commands accepted only by the disposable test Activity, never compiled
// into the normal APK. No command writes VPN permissions or system policy.
final class ProtectionChecks {
    final MobileRegression lab;
    final OneClash app;
    ProtectionChecks(MobileRegression l){lab=l;app=l.app;}
    void require(boolean value,String message){
        if(!value)throw new AssertionError(message+" "+app.phase);
    }
    void checkPrompt(Tunnel owner)throws Exception{
        require(owner.blocked(),"not paused");
        MobileRecovery helper=new MobileRecovery(lab);
        helper.ui(()->lab.screen.startActivity(new Intent(lab.screen,MainActivity.class)));
        require(lab.waitFor(()->app.screen instanceof MainActivity,5000),"home not visible");
        MainActivity screen=(MainActivity)app.screen;
        helper.ui(()->{
            screen.go(0);
            View prompt=MobileMetrics.find(screen.root,"点此重试或退出保护");
            require(prompt!=null,"missing retry prompt");
            while(!prompt.isClickable()&&prompt.getParent() instanceof View)
                prompt=(View)prompt.getParent();
            require(prompt.isClickable()&&prompt.performClick(),"retry prompt is not clickable");
            View dialog=MobileMetrics.dialog(screen);
            require(MobileMetrics.find(dialog,"重新连接")!=null&&MobileMetrics.find(dialog,"退出严格保护")!=null,
                "retry or exit missing");
            screen.dialogs.dismiss();
        });
        require(owner.blocked()&&app.connected==null,"opening the dialog must not reconnect");
    }
    void execute(String step)throws Exception{
        require(Build.VERSION.SDK_INT==36&&"app.oneclash.sandbox".equals(app.getPackageName())&&
            "ranchu".equals(Build.HARDWARE),"disposable API 36 emulator only");
        if(step.equals("prepare")){
            require(app.service==null,"disconnect before installing the test profile");
            for(Profile previous:app.state.profiles)
                require(previous.url.startsWith(lab.origin),"loopback profiles only");
            Profile p=lab.profile("Strict test","proxies: [{name: B, type: http, server: 127.0.0.1, port: 18902}]\n"+
                "proxy-groups: [{name: Main, type: select, proxies: [B, DIRECT]}]\nrules: ['MATCH,Main']\n");
            p.url=lab.origin+"strict";p.selected.put("Main","B");lab.install(p);
        }else{
            require(app.state.active()!=null&&app.state.active().title.equals("Strict test"),"missing test profile");
            if(step.equals("start")&&app.service==null)lab.start();
            if(step.equals("stop")){
                require(app.service==null||!app.service.alwaysOn(),"disable system always-on first");
                lab.stop();
            }else{
                if(!step.equals("retry")&&!step.equals("prompt"))require(lab.waitFor(app::online,10000),"VPN not ready");
                Tunnel owner=app.service;
                require(owner!=null,"no owner");
                lab.log("PROTECTION status always="+owner.alwaysOn()+" strict="+owner.lockdown()+" blocked="+owner.blocked());
                if(!step.equals("start"))require(owner.lockdown(),"enable both Android switches");
                switch(step){
                    case "start":case "check":break;
                    case "direct":case "proxy":
                        lab.serial(()->app.choose("Main",step.equals("direct")?"DIRECT":"B"));break;
                    case "exhaust":
                        for(int i=0;i<4&&!owner.blocked();i++){
                            Engine previous=app.connected;
                            new MobileRecovery(lab).kill(previous);
                            require(lab.waitFor(()->owner.blocked()||(app.online()&&app.connected!=previous),14000),"child recovery");
                        }
                        require(app.service==owner&&owner.blocked()&&app.connected==null&&
                            "已阻止流量".equals(app.phase),"protected pause");
                        break;
                    case "prompt":checkPrompt(owner);break;
                    case "retry":
                        require(owner.blocked(),"not paused");
                        owner.retry();require(lab.waitFor(app::online,12000),"manual recovery");break;
                    case "roam":
                        Engine old=app.connected;
                        lab.serial(owner::networkChanged);
                        require(app.online()&&app.connected!=old&&!old.alive(),"network replacement");break;
                    case "crash":
                        lab.log("PROTECTION crash STOPPING");
                        // Real sandbox process death, not a request to stop VPN.
                        // Remove this test activity from the foreground first.
                        // Otherwise Android may redeliver its crash intent.
                        java.util.concurrent.CountDownLatch left=new java.util.concurrent.CountDownLatch(1);
                        lab.screen.runOnUiThread(()->{lab.screen.finish();left.countDown();});
                        require(left.await(3,java.util.concurrent.TimeUnit.SECONDS),"test activity still active");
                        SystemClock.sleep(350);android.os.Process.killProcess(android.os.Process.myPid());return;
                    default:throw new AssertionError("unknown action");
                }
            }
        }
        lab.log("PROTECTION "+step+" READY "+app.phase);
    }
}
