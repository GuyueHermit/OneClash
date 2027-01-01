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
    final android.content.SharedPreferences saved;
    ProtectionChecks(MobileRegression l){
        lab=l;app=l.app;saved=app.getSharedPreferences("protection-fixture",android.content.Context.MODE_PRIVATE);
    }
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
            android.widget.TextView state=screen.root.findViewWithTag("home.status");
            require(state!=null&&"已阻止流量".contentEquals(state.getText()),"missing blocked status");
            View prompt=state;
            while(!prompt.isClickable()&&prompt.getParent() instanceof View)
                prompt=(View)prompt.getParent();
            require(prompt.isClickable()&&prompt.isEnabled()&&prompt.getContentDescription()!=null&&
                prompt.getContentDescription().toString().contains("管理系统 VPN")&&prompt.performClick(),
                "blocked status must open VPN management");
            View dialog=MobileMetrics.dialog(screen);
            require(MobileMetrics.find(dialog,"重新连接")!=null&&MobileMetrics.find(dialog,"退出严格保护 · 打开系统设置")!=null,
                "retry or exit missing");
            require(MobileMetrics.find(dialog,"严格保护已开启")!=null&&MobileMetrics.find(dialog,"先关闭「阻止未使用 VPN 的连接」")!=null&&
                MobileMetrics.find(dialog,"开启前")==null&&MobileMetrics.find(dialog,"常开 VPN")==null&&
                MobileMetrics.find(dialog,"断开并恢复网络")==null,"managed recovery should show one status and safe exit steps");
            screen.dialogs.dismiss();
        });
        long ticket=app.ticket();
        android.app.Notification paused=owner.build(null);
        require(paused.actions!=null&&paused.actions.length==1&&"管理系统 VPN".contentEquals(paused.actions[0].title)&&
            paused.actions[0].actionIntent.isActivity()&&paused.contentIntent.equals(paused.actions[0].actionIntent),
            "managed notification must navigate without a disconnect service intent");
        helper.ui(()->{
            screen.go(4);
            require(MobileMetrics.find(screen.root,"点按可管理系统 VPN")!=null,
                "the tile guide must describe managed VPN rather than manual disconnection");
            screen.incoming(MainActivity.vpnControls(screen,ticket-1));
        });
        helper.ui(()->{
            require(screen.dialogs.visible==null,"old action opened controls for a later connection");
            screen.dialogs.addProfile(0);
            screen.dialogs.editor.body.setText("fixture");
            screen.incoming(MainActivity.vpnControls(screen,ticket));
        });
        helper.ui(()->{
            require(screen.dialogs.editor!=null&&"fixture".contentEquals(screen.dialogs.editor.body.getText()),
                "management notification replaced an editor");
            screen.dialogs.editor.dispose();
            screen.startActivity(MainActivity.vpnControls(screen,ticket));
        });
        require(lab.waitFor(()->screen.dialogs.visible!=null,3000),"management did not open over Settings");
        helper.ui(()->{
            require(screen.page==4&&MobileMetrics.find(MobileMetrics.dialog(screen),"重新连接")!=null,
                "notification did not reach blocked controls");
            screen.dialogs.dismiss();
        });
        require(owner.blocked()&&app.connected==null&&app.ticket()==ticket,"opening the dialog must not reconnect");
        lab.log("PROTECTION paused home, notification, stale action and editor READY");
    }
    private static final String BODY="proxies: [{name: B, type: http, server: 127.0.0.1, port: 18902}]\n"+
        "proxy-groups: [{name: Main, type: select, proxies: [B, DIRECT]}]\n"+
        "dns: {enable: true, enhanced-mode: redir-host, nameserver: ['127.0.0.1:18892']}\nrules: ['MATCH,Main']\n";
    private Profile owned(){
        Profile p=app.state.profile(saved.getString("profile",""));
        if(p!=null)require("Strict test".equals(p.title)&&p.url.equals(lab.origin+"strict")&&
            BODY.equals(p.body)&&p.hours==0&&!p.staged&&p.rules.isEmpty()&&p.favorites.isEmpty()&&!p.review,
            "changed test profile");
        return p;
    }
    private void release()throws Exception{
        require(app.service==null&&app.connected==null&&!app.testing,"disconnect before release");
        if(!saved.contains("profile"))return;
        Profile p=owned();
        if(p!=null){
            Store.State prior=new Store.State(app.state);
            require(p==prior.active()&&prior.profiles.remove(p),"changed active profile");
            prior.activeId=saved.getString("previous","");
            prior.mode=saved.getString("mode","");
            require(prior.active()!=null||prior.profiles.isEmpty(),"previous choice is missing");
            lab.serial(()->{
                app.save(prior);
                Store.State read=app.store.load();
                require(read.profile(p.id)==null&&read.activeId.equals(prior.activeId)&&
                    read.mode.equals(prior.mode)&&read.profiles.size()==prior.profiles.size(),"sandbox restore");
                app.store.clearCache(p);
            });
        }
        require(saved.edit().clear().commit(),"release metadata");
    }
    private void prepare()throws Exception{
        release();
        for(Profile previous:app.state.profiles)
            require(previous.url.startsWith(lab.origin),"loopback profiles only");
        Profile p=lab.profile("Strict test",BODY);
        p.url=lab.origin+"strict";p.selected.put("Main","B");
        Store.State next=new Store.State(app.state);
        require(next.profile(p.id)==null&&saved.edit().putString("previous",next.activeId)
            .putString("mode",next.mode).putString("profile",p.id).commit(),"fixture ownership");
        next.mode="rule";next.put(p,true);
        lab.serial(()->app.save(next));
    }
    private void checkBuiltin()throws Exception{
        MobileTransport.verify(lab,"protection","");
        Engine current=app.connected;
        require(app.online()&&current!=null&&current.childPid()>0&&current.identity().equals(CoreUpdates.previous(app))&&
            "B".equals(owned().selected.get("Main"))&&app.store.load().active().sameSource(owned()),"live profile");
        lab.log("PROTECTION verified "+current.childPid()+" "+current.version+" "+current.binary()+" "+FactoryBuild.TUN_STACK);
    }
    private String verifiedPin()throws Exception{
        String receipt=lab.screen.getIntent().getStringExtra("receipt");
        return ComponentChecks.selectedPin(app,receipt);
    }
    private void launchComponent(Tunnel owner)throws Exception{
        checkBuiltin();
        require(!owner.alwaysOn()&&!owner.lockdown(),"disable protection before running the component");
        String pin=verifiedPin();
        lab.serial(()->app.useRuntime(owned(),pin));
        MobileTransport.verify(lab,"protection",pin);
        require(owner==app.service&&app.online()&&owned().updated()&&
            app.store.load().active().sameSource(owned())&&CoreInstall.busy(app),"component session");
    }
    private void checkComponent()throws Exception{
        checkBuiltin();
        Engine before=app.connected;
        Profile previous=owned();
        String pin=verifiedPin();
        try{
            lab.serial(()->app.useRuntime(previous,pin));
            throw new AssertionError("strict VPN accepted the component");
        }catch(Util.Problem denied){
            require(denied.getMessage().contains("系统保护模式下请使用内置内核"),"unexpected rejection");
        }
        require(before==app.connected&&before.alive()&&app.online()&&previous==owned()&&!previous.updated()&&
            app.store.load().active().sameSource(previous)&&!CoreInstall.busy(app),"rejection disturbed live VPN");
    }
    private void failFinalWrite(Tunnel owner)throws Exception{
        Profile previous=owned();
        require(owner.canRestoreBuiltin(previous)&&owner.attempt()==0,"component is not paused");
        long session=app.session;
        lab.serial(()->{
            Store original=app.store;
            // Only the final profiles.dat target points below a file.
            // Staging, cached assets and the actual engine use their normal
            // sandbox paths. A write error before startup must not pass.
            java.io.File block=java.io.File.createTempFile("restore-", ".block",app.getCacheDir());
            try{
                app.store=new Store(new android.content.ContextWrapper(app){
                    boolean first=true;
                    @Override public java.io.File getNoBackupFilesDir(){
                        if(first){first=false;return block;}
                        return super.getNoBackupFilesDir();
                    }
                });
                try{
                    owner.restoreBuiltin(previous,()->true);
                    throw new AssertionError("unexpected successful write");
                }catch(java.io.IOException refused){
                    require(app.session==session+1,"did not reach final save");
                }
            }finally{
                app.store=original;
                require(block.delete(),"fixture cleanup");
            }
        });
        require(owner.canRestoreBuiltin(previous)&&owner.attempt()==0&&previous==owned()&&
            app.store.load().active().sameSource(previous),"write failure changed saved choice or started a retry");
    }
    private void restoreComponentPause(Tunnel owner)throws Exception{
        Profile previous=owned();
        require(owner.canRestoreBuiltin(previous)&&owner.attempt()==0&&previous.updated()&&
            app.store.load().active().sameSource(previous),"component pause without retries");
        try{
            lab.serial(()->owner.restoreBuiltin(previous,()->false));
            throw new AssertionError("stale confirmation accepted");
        }catch(Util.Problem expected){
            require(expected.getMessage().contains("保护状态已变化"),"wrong stale reason");
        }
        MobileRecovery helper=new MobileRecovery(lab);
        helper.ui(()->lab.screen.startActivity(new Intent(lab.screen,MainActivity.class)));
        require(lab.waitFor(()->app.screen instanceof MainActivity,5000),"home not visible");
        MainActivity screen=(MainActivity)app.screen;
        for(boolean accept:new boolean[]{false,true}){
            require(owner.canRestoreBuiltin(previous)&&app.store.load().active().sameSource(previous),
                "cancel changed choice or lockdown");
            helper.ui(()->{
                screen.dialogs.recovery();
                View dialog=MobileMetrics.dialog(screen);
                require(MobileMetrics.find(dialog,"严格保护下无法使用更新组件")!=null&&
                    MobileMetrics.find(dialog,"重新连接")==null&&MobileMetrics.click(dialog,"核验内置版"),
                    "blocked controls must explain policy");
            });
            require(lab.waitFor(()->screen.dialogs.visible!=null,12000),"missing built-in confirmation");
            helper.ui(()->{
                View dialog=MobileMetrics.dialog(screen);
                require(MobileMetrics.find(dialog,"未刷新订阅")!=null&&MobileMetrics.find(dialog,"严格保护保持开启")!=null&&
                    MobileMetrics.find(dialog,"切回并重新连接")!=null,"policy confirmation");
                require(dialog.findViewWithTag(accept?"dialog.ok":"dialog.cancel").performClick(),"action not available");
            });
            if(!accept)lab.serial(()->require(owner.canRestoreBuiltin(previous),"cancel started a child"));
        }
        require(lab.waitFor(app::online,16000)&&app.service==owner&&owner.lockdown()&&
            !owned().updated()&&previous.id.equals(owned().id)&&!CoreInstall.busy(app),"strict built-in restore");
        checkBuiltin();
    }
    private void exhaust(Tunnel owner)throws Exception{
        require(owner.attempt()==0,"start with a fresh budget");
        for(int i=0;i<4;i++){
            Engine previous=app.connected;
            long start=SystemClock.elapsedRealtime();
            new MobileRecovery(lab).kill(previous);
            require(lab.waitFor(()->owner.blocked()||lab.recovered(previous),14000),"child recovery");
            long ms=SystemClock.elapsedRealtime()-start;
            require(app.service==owner&&owner.lockdown()&&!previous.alive()&&owner.attempt()==Math.min(i+1,3),"retry count");
            if(i<3){
                require(!owner.blocked()&&ms>=(1000L<<i),"retry budget");
                checkBuiltin();
            }else{
                require(owner.blocked()&&app.connected==null&&app.phase==ConnectionView.Phase.BLOCKED,"protected pause");
            }
            lab.log("PROTECTION loss "+(i+1)+" "+ms+" "+app.phase);
        }
    }
    void execute(String step)throws Exception{
        require(Build.VERSION.SDK_INT==36&&VpnSafety.laboratory(app),"disposable API 36 emulator only");
        if(step.equals("prepare"))prepare();
        else if(step.equals("release"))release();
        else{
            require(owned()!=null&&owned()==app.state.active(),"missing test profile");
            if(step.equals("start")&&app.service==null)lab.start();
            if(step.equals("stop")){
                require(app.service==null||!app.service.alwaysOn(),"disable system always-on first");
                lab.stop();
            }else{
                if(step.equals("restore")||step.equals("storage"))require(lab.waitFor(()->app.service!=null&&app.service.blocked(),5000),"no pause");
                else if(!step.equals("retry")&&!step.equals("prompt"))require(lab.waitFor(app::online,10000),"VPN not ready");
                Tunnel owner=app.service;
                require(owner!=null,"no owner");
                lab.log("PROTECTION status always="+owner.alwaysOn()+" strict="+owner.lockdown()+" blocked="+owner.blocked());
                if(!step.equals("start")&&!step.equals("launch"))require(owner.lockdown(),"enable both Android switches");
                switch(step){
                    case "start":case "check":checkBuiltin();break;
                    case "component":checkComponent();break;
                    case "storage":failFinalWrite(owner);break;
                    case "restore":restoreComponentPause(owner);break;
                    case "launch":launchComponent(owner);break;
                    case "direct":case "proxy":
                        lab.serial(()->app.choose("Main",step.equals("direct")?"DIRECT":"B"));break;
                    case "exhaust":exhaust(owner);break;
                    case "prompt":checkPrompt(owner);break;
                    case "retry":
                        require(owner.blocked(),"not paused");
                        owner.retry();require(lab.waitFor(app::online,12000),"manual recovery");checkBuiltin();break;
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
