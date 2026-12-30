package app.oneclash;

import android.os.SystemClock;
import java.util.Collections;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;

// The permission window is represented by the same connection ticket the
// activity uses. Only the test app already has Android's actual VPN grant.
final class PendingStartChecks implements OneClash.Events {
    enum Grant { EARLY, CALLBACK, LATE, QUEUED, TILE }
    private final MobileOverlap suite;
    private final MobileRegression lab;
    private final OneClash app;
    private volatile long callback;
    PendingStartChecks(MobileOverlap suite){
        this.suite=suite;lab=suite.lab;app=suite.app;
    }
    private Profile stage()throws Exception{
        Profile p=lab.profile("Pending",
            "proxies:\n  - {name: Sample, type: http, server: 127.0.0.1, port: 18902}\n"+
            "proxy-groups:\n  - {name: Main, type: select, proxies: [Sample]}\nrules:\n  - MATCH,Main\n");
        p.url=lab.origin+"pending";p.alternate=p.body.replace("18902","18901");p.staged=true;
        Store.State s=new Store.State();s.test=lab.origin+"matrix/delay";s.put(p,true);
        lab.serial(()->app.save(s));
        return p;
    }
    private long ask(){
        long t=app.beginStart();app.authorize(t,true);
        suite.require(t!=0&&app.awaitingPermission&&app.validStart(t),"request created");
        return t;
    }
    private void grant(long t){
        app.authorize(t,false);
        lab.screen.startForegroundService(Tunnel.connect(app,t));
    }
    public void changed(){
        if(callback==0||app.testing)return;
        long t=callback;callback=0;grant(t);
    }
    public void tick(){}
    public void notice(String s){}
    public void checked(Updates.Release r){}
    public void ready(Updates.Pending p){}
    private void timing(Grant when)throws Exception{
        Profile current=stage();
        CountDownLatch blocked=new CountDownLatch(1),release=new CountDownLatch(1);
        lab.call("audit/matrix/delay");
        try{
            app.measure(Collections.singletonList("Sample"));
            long until=SystemClock.elapsedRealtime()+5500;
            while(lab.call("audit/matrix/read").startsWith("0,")){
                suite.require(SystemClock.elapsedRealtime()<until,"pending fixture");Thread.sleep(25);
            }
            long t=when==Grant.TILE?app.beginStart():ask();
            suite.require(app.validStart(t),"tap captured before consent activity");
            if(when==Grant.CALLBACK){callback=t;app.screen=this;}
            if(when==Grant.QUEUED){
                app.serial.execute(()->{
                    blocked.countDown();
                    try{release.await(15,TimeUnit.SECONDS);}
                    catch(InterruptedException e){Thread.currentThread().interrupt();}
                });
                suite.require(blocked.await(5,TimeUnit.SECONDS),"service queue");
                grant(t);suite.until(()->app.service!=null,"service accepted");
            }
            if(when==Grant.EARLY){grant(t);suite.until(app::online,"early connection");}
            lab.call("audit/matrix/release");
            suite.until(()->!app.testing,"test done");
            if(when==Grant.LATE)grant(t);
            // System UI may deliver the private consent activity only after
            // the probe is gone. It must resume this tap, not create a new one.
            if(when==Grant.TILE)lab.screen.runOnUiThread(()->lab.screen.startActivity(
                new android.content.Intent(lab.screen,TileConnect.class).putExtra("ticket",t)));
            release.countDown();
            suite.until(app::online,"grant "+when);
            String got=lab.call("vpn/staged-"+when);
            Profile saved=app.store.load().active();
            lab.check(got.equals("verified 18902")&&current.sameSource(saved)&&saved.staged&&
                saved.sameSource(app.state.active())&&app.lastLatency!=null&&app.lastLatency.count(LatencyBatch.Status.OK)==1,
                "A01 "+when+" measured A 18902, B still pending, got "+got);
        }finally{
            release.countDown();app.screen=null;callback=0;
            lab.call("audit/matrix/release");lab.stop();
        }
    }
    void run()throws Exception{
        for(Grant when:Grant.values())timing(when);
        Profile p=stage();
        long old=ask();app.cancelStart(old);
        long next=ask();app.authorize(old,false);app.cancelStart(old);
        lab.check(!app.validStart(old)&&app.validStart(next)&&app.awaitingPermission&&p.sameSource(app.state.active()),
            "A01 denial and stale callbacks preserve the new prompt");
        grant(next);suite.until(app::online,"apply staged");
        lab.check(lab.call("vpn/staged-normal").equals("verified 18901")&&!app.store.load().active().staged,
            "A01 normal start without a probe applies B");
        lab.stop();
        Profile changing=stage();long obsolete=ask();
        Profile replacement=new Profile(changing);replacement.swap();replacement.index=Config.index(replacement);
        lab.install(replacement);
        lab.check(!app.validStart(obsolete)&&!app.pendingStart()&&app.error.contains("重新"),
            "A01 replaced active revision needs a new request");
        app.cancelStart(obsolete);app.attention.resolve(Attention.Source.VPN);
    }
}
