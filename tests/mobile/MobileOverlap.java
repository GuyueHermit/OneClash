package app.oneclash;

import android.os.SystemClock;
import java.lang.reflect.Field;
import java.util.*;
import java.util.concurrent.*;
import java.util.function.BooleanSupplier;

// Real sandbox VpnService and probe children, with distinct app UIDs for
// observing VPN and loopback traffic. No Internet destination is contacted.
final class MobileOverlap {
    enum Kind { LATENCY, DOWNLOAD, COMBINED }
    enum Phase { PREPARE, IN_FLIGHT, CALLBACK }
    final MobileRegression lab;
    final OneClash app;
    static final int CAP=131072;
    final List<String> names=Collections.singletonList("Sample");
    MobileOverlap(MobileRegression l){lab=l;app=l.app;}
    void require(boolean ok,String message){
        if(!ok)throw new AssertionError(message+" / "+app.phase+" / "+app.error);
    }
    void until(BooleanSupplier done,String label)throws Exception{
        require(lab.waitFor(done,18000),label);
    }
    void run()throws Exception{
        require(app.screen==null&&!app.testing&&app.service==null,"fresh test sandbox");
        Store.State original=app.state;
        try{
            new PendingStartChecks(this).run();
            Profile p=lab.profile("VPN interleave",
                "proxies:\n  - {name: Manual, type: http, server: 127.0.0.1, port: 18901}\n"+
                "  - {name: Sample, type: http, server: 127.0.0.1, port: 18902}\n"+
                "proxy-groups:\n  - {name: Main, type: select, proxies: [Sample, Manual]}\nrules:\n  - MATCH,Main\n");
            p.selected.put("Main","Manual");
            Store.State s=new Store.State();s.test=lab.origin+"matrix/delay";s.put(p,true);
            lab.serial(()->app.save(s));
            for(Kind kind:Kind.values())for(boolean testFirst:new boolean[]{true,false})for(Phase phase:Phase.values())
                new Scenario(kind,testFirst,phase).run();
        }finally{
            app.screen=null;app.cancelMeasurements();
            lab.stop();until(()->!app.testing,"probe release");
            lab.serial(()->{app.save(original);lab.releaseFixtures(original);});
        }
    }
    // The callback scenarios submit the other action from the first
    // completion notification on the main looper itself.
    final class Scenario implements OneClash.Events {
        final Kind kind;
        final boolean first;
        final Phase phase;
        final long prior=app.measurementNumber;
        final long session=app.session;
        final CountDownLatch release=new CountDownLatch(1),arrived=new CountDownLatch(1),callback=new CountDownLatch(1);
        volatile Throwable trouble;
        volatile Engine.Probe job;
        boolean fired;
        final String label;
        Scenario(Kind k,boolean testFirst,Phase point){
            kind=k;first=testFirst;phase=point;
            label=k+(first?" test-first ":" connect-first ")+point;
        }
        void start(long request){
            require(app.validStart(request)&&app.beginStart()==0,"one connection ticket");
            app.authorize(request,false);
            lab.screen.startForegroundService(Tunnel.connect(app,request));
        }
        void measure()throws Exception{
            synchronized(app){
                if(kind==Kind.LATENCY)app.measure(names);
                else app.benchmark(app.state.active(),new Benchmark(names,lab.origin+"matrix/payload",app.state.test,
                    CAP,CAP,10000,kind==Kind.DOWNLOAD));
                job=app.measurement;
                app.measure(names);
                require(job!=null&&app.testing&&job==app.measurement&&app.measurementNumber==prior+1,
                    "one accepted batch");
            }
        }
        public void changed(){
            if(fired||phase!=Phase.CALLBACK)return;
            if(first?app.measurementNumber<=prior||app.testing:!app.online())return;
            fired=true;
            try{if(first)start(app.beginStart());else measure();}
            catch(Throwable failure){trouble=failure;}
            finally{callback.countDown();}
        }
        public void tick(){}
        public void notice(String text){}
        public void checked(Updates.Release version){}
        public void ready(Updates.Pending pending){}
        void park(){
            arrived.countDown();
            try{if(!release.await(16,TimeUnit.SECONDS))trouble=new AssertionError("barrier timeout");}
            catch(InterruptedException e){trouble=e;Thread.currentThread().interrupt();}
        }
        void run()throws Exception{
            lab.log("RUN C01 "+label);
            String control="audit/matrix/";
            boolean hold=first&&phase==Phase.IN_FLIGHT;
            lab.call(control+(hold?(kind==Kind.LATENCY?"delay":"payload"):"off"));
            try{
                if(phase==Phase.CALLBACK){
                    app.screen=this;
                    if(first)measure();else start(app.beginStart());
                    require(callback.await(18,TimeUnit.SECONDS),"completion notification");
                }else if(first){
                    if(phase==Phase.PREPARE){
                        app.measurements.execute(this::park);
                        require(arrived.await(5,TimeUnit.SECONDS),"probe queue");
                    }
                    measure();
                    if(hold){
                        long end=SystemClock.elapsedRealtime()+6500;
                        while(lab.call(control+"read").startsWith("0,")){
                            require(SystemClock.elapsedRealtime()<end,"request did not reach fixture");Thread.sleep(20);
                        }
                    }
                    require(app.testing&&!job.stopped(),"offline probe did not stay live");
                    start(app.beginStart());until(app::online,"connection independent of probe");
                    require(app.measurement==job&&!job.stopped(),"connection stopped probe");
                }else{
                    long ticket=app.beginStart();
                    if(phase==Phase.PREPARE){
                        app.authorize(ticket,true);require(app.awaitingPermission,"pending request");
                        measure();start(ticket);
                    }else{
                        app.serial.execute(this::park);
                        require(arrived.await(5,TimeUnit.SECONDS),"service launch queue");
                        start(ticket);
                        until(()->app.service!=null&&app.phase==ConnectionView.Phase.STARTING,"service accepted");
                        measure();
                    }
                }
            }finally{
                app.screen=null;release.countDown();
                if(hold)lab.call(control+"release");
            }
            if(trouble!=null)throw new AssertionError(label,trouble);
            until(()->app.online()&&!app.testing,"both operations settle");
            require(app.session==session+1&&app.measurementNumber==prior+1&&app.measurement==null&&
                app.connected.alive()&&"Manual".equals(app.index().selected("rule"))&&
                "Manual".equals(app.state.active().selected.get("Main")),"one session and retained selection");
            Field child=Engine.Probe.class.getDeclaredField("child");child.setAccessible(true);
            Engine probe=(Engine)child.get(job);
            require(probe!=null&&probe!=app.connected&&!probe.alive()&&!job.stopped(),"probe fully reaped");
            int bodies=Integer.parseInt(lab.call(control+"read").split(",")[1]);
            if(kind==Kind.LATENCY)
                require(bodies==0&&app.lastLatency!=null&&app.lastLatency.rows.size()==1&&
                    app.lastLatency.count(LatencyBatch.Status.OK)==1,"latency report");
            else{
                Benchmark.Report report=app.results;
                require(bodies==1&&report!=null&&report.end&&report.used==CAP&&report.rows.size()==1&&
                    report.completed("Sample")&&report.unsettled()==0&&report==app.lastReport(),"settled once bodies="+bodies);
            }
            require("verified 18901".equals(lab.call("vpn/overlap")),"fixture routed to manual proxy");
            lab.stop();
            require(!app.testing&&!app.pendingStart(),"release");
            lab.log("PASS C01 overlap "+label+" bodies="+bodies);
        }
    }
}
