package app.oneclash;

import android.content.Context;
import android.content.Intent;
import android.net.*;
import android.os.Build;
import android.os.SystemClock;
import android.util.Base64;

// This activity is built only for testOnly AOSP 36. Android performs both
// transitions and revocation. Do not call into the recovery callbacks here.
final class HandoffChecks {
    private final MobileRegression lab;
    private final OneClash app;
    private final ComponentChecks fixture;
    private String run,pin="",profile,snapshot,reads,rules;
    private long owner;
    private int base;
    private boolean outage,dns;
    private NetworkPath wifi;
    private static final class Notice extends ConnectivityManager.NetworkCallback {
        final java.util.concurrent.atomic.AtomicInteger count=new java.util.concurrent.atomic.AtomicInteger();
        @Override public void onAvailable(Network n){count.incrementAndGet();}
        @Override public void onLinkPropertiesChanged(Network n,LinkProperties link){count.incrementAndGet();}
        @Override public void onLost(Network n){count.incrementAndGet();}
    }
    private final Notice defaults=new Notice(),physical=new Notice();
    HandoffChecks(MobileRegression l){lab=l;app=l.app;fixture=new ComponentChecks(l);}
    private void require(boolean ok,String step){
        if(!ok)throw new AssertionError("handoff "+step+" "+app.phase);
    }
    private void emit(String step){lab.log("HANDOFF "+run+" "+step);}
    private long underlay(int transport){
        ConnectivityManager cm=app.getSystemService(ConnectivityManager.class);
        Network network=cm.getActiveNetwork();
        if(network==null)return 0;
        NetworkCapabilities caps=cm.getNetworkCapabilities(network);
        if(caps==null||!caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)||!caps.hasTransport(transport))return 0;
        return network.getNetworkHandle();
    }
    private void intact()throws Exception{
        Profile p=app.store.load().active();
        require(p!=null&&profile.equals(p.id)&&pin.equals(p.runtime)&&snapshot.equals(fixture.stable(p))&&
            reads.equals(lab.call("reads"))&&rules.equals(lab.call("late-count")),"profile or asset request");
    }
    private String unbound(int n)throws Exception{return lab.call("audit/default/"+run.substring(0,12)+n);}
    private void dnsSeries(MobileDatagrams udp,int n)throws Exception{
        if(dns)for(int slot=0;slot<8;slot++)
            emit("DNS "+n+" "+slot+" "+udp.flight((base==0?0:3)+n,slot));
    }
    private long sample(MobileDatagrams udp,int n,long previous)throws Exception{
        if(n==1&&outage){
            ConnectivityManager cm=app.getSystemService(ConnectivityManager.class);
            require(lab.waitFor(()->cm.getActiveNetwork()==null,30000),"underlay not lost");
            long start=SystemClock.elapsedRealtime();
            Engine live=app.connected;
            while(SystemClock.elapsedRealtime()-start<5000){
                require(cm.getActiveNetwork()==null&&NetworkPath.detect(app)==NetworkPath.UNKNOWN&&
                    live!=null&&app.connected==live&&app.online()&&app.ticket()==owner&&live.alive(),"outage");
                Thread.sleep(120);
            }
            String result=unbound(1);
            require("B".equals(result)||result.startsWith("BLOCKED-"),"default route during outage");
            MobileTransport.verify(lab,"outage",pin);
            require(live.path==wifi&&live.get("/configs",2500).getBoolean("ipv6")==wifi.allow6(),"retained IPv6 policy");
            dnsSeries(udp,n);
            require(live.ready()&&app.connected==live&&cm.getActiveNetwork()==null,"VPN during outage");
            intact();
            emit("GAP "+("B".equals(result)?"B":"BLOCKED")+" "+(SystemClock.elapsedRealtime()-start));
            return previous;
        }
        int kind=n==1?NetworkCapabilities.TRANSPORT_CELLULAR:NetworkCapabilities.TRANSPORT_WIFI;
        require(lab.waitFor(()->{
            long network=underlay(kind);
            return network!=0&&network!=previous&&NetworkPath.detect(app)!=NetworkPath.UNKNOWN;
        },45000),"underlay "+n);
        long handle=underlay(kind);
        long began=SystemClock.elapsedRealtime(),ready=0,since=0,adjust=0,empty=0;
        NetworkPath family=NetworkPath.UNKNOWN;
        // Wi-Fi frequently reacquires IPv4 a few seconds before its IPv6
        // default route. Do not report the intermediate IPv4-only sample.
        for(;;){
            long now=SystemClock.elapsedRealtime();
            require(now-began<48000&&handle==underlay(kind),"route family "+n);
            NetworkPath path=NetworkPath.detect(app);
            if(path!=family){family=path;since=now;ready=0;}
            Engine e=app.connected;
            if(adjust==0&&app.phase==ConnectionView.Phase.ADJUSTING)adjust=now;
            if(e==null&&empty==0)empty=now;
            if(path==NetworkPath.UNKNOWN||n==2&&path!=wifi||e==null||!app.online()||path!=e.path||!e.alive()){
                ready=0;
            }else{
                if(ready==0)ready=now;
                if(now-since>=3500)break;
            }
            Thread.sleep(100);
        }
        if(n==0)wifi=family;
        Engine live=app.connected;
        MobileTransport.verify(lab,"handoff-"+n,pin);
        require(live.get("/configs",2500).getBoolean("ipv6")==family.allow6(),"live IPv6 policy "+n);
        require(live.ready()&&app.ticket()==owner&&app.service!=null&&!app.service.lockdown()&&
            live.identity().equals(CoreUpdates.previous(app))&&live.runtime.equals(pin)&&
            "B".equals(live.get("/proxies/Main",2500).getString("now")),"version, group or VPN changed");
        require("verified 18902".equals(lab.call("vpn/handoff-"+run+"-"+n))&&"B".equals(unbound(n)),"external TCP "+n);
        require(udp.redir(base+(outage&&n==2?1:n)),"external DNS, rule and UDP "+n);
        dnsSeries(udp,n);
        intact();
        require(live.path==NetworkPath.detect(app)&&handle!=0&&handle==underlay(kind)&&app.online()&&app.connected==live,"changed while sampling");
        lab.log("HANDOFF-SIGNALS "+n+" default="+defaults.count.get()+" underlay="+physical.count.get());
        emit("ACTIVE "+n+" "+(n==1?"CELLULAR":"WIFI")+" "+live.path+" "+live.version+" "+live.binary()+" "+FactoryBuild.TUN_STACK+
            " "+(ready-began)+" "+(ready-since)+" "+(adjust==0?-1:adjust-began)+" "+(empty==0?-1:empty-began));
        return handle;
    }
    private void overlap(int n)throws Exception{
        boolean latency=n==1;
        fixture.observe(run+".probe"+n);
        lab.call("audit/matrix/"+(latency?"delay":"payload"));
        try{
            long revision=app.pathRevision;
            java.util.List<String> names=java.util.Collections.singletonList(fixture.selected);
            if(latency)app.measure(names);
            else app.benchmark(app.state.active(),new Benchmark(names,lab.origin+"matrix/payload",app.state.test,
                Benchmark.MIB,Benchmark.MIB,10000,true));
            Engine.Probe probe=app.measurement;
            long limit=SystemClock.elapsedRealtime()+12000;
            while(lab.call("audit/matrix/read").startsWith("0,")){
                require(SystemClock.elapsedRealtime()<limit&&app.testing,"no live probe at the peer");Thread.sleep(25);
            }
            require(probe!=null&&probe==app.measurement&&!probe.stopped()&&app.testing&&app.online(),"probe before handoff");
            emit("PROBE "+n);
            require(lab.waitFor(()->!app.testing,10000)&&probe.stopped()&&probe.released()&&
                app.pathRevision>revision&&"网络已切换".equals(probe.reason)&&app.ticket()==owner,"stale probe not released");
            if(latency)require(app.lastLatency!=null&&probe.reason.equals(app.lastLatency.reason)&&
                !app.lastLatency.scope.current(app)&&!app.latency.containsKey(fixture.selected),"stale latency");
            else require(app.results!=null&&app.results.dispatched&&!app.results.end&&app.results.networkChanged&&
                probe.reason.equals(app.results.outcome)&&!app.results.scope.current(app)&&app.results.used==0,"stale download");
            emit("CANCELLED "+n+" "+(latency?"latency":"download"));
        }finally{lab.call("audit/matrix/release");lab.call("audit/matrix/off");}
    }
    private void revoke()throws Exception{
        Engine live=app.connected;
        require(live!=null&&app.online()&&app.ticket()==owner,"before system disconnect");
        require(lab.waitFor(()->app.service==null&&app.connected==null&&!live.alive(),60000),"system disconnect");
        require(lab.waitFor(()->VpnService.prepare(app)!=null,12000),"VPN permission still present");
        long stopped=app.ticket();
        require(stopped!=owner&&!app.pendingStart()&&!app.getSharedPreferences("session",Context.MODE_PRIVATE)
            .getBoolean("requested",false),"stale recovery intent");
        long begin=SystemClock.elapsedRealtime();
        while(SystemClock.elapsedRealtime()-begin<9000){
            require(app.connected==null&&app.service==null&&app.ticket()==stopped&&app.phase==ConnectionView.Phase.STOPPED&&
                !CoreInstall.busy(app),"late restart");
            Thread.sleep(120);
        }
        require("NO_VPN".equals(lab.call("vpn/handoff-after-"+run))&&"DIRECT".equals(unbound(3)),"missing release");
        intact();
        emit("REVOKED "+(SystemClock.elapsedRealtime()-begin));
    }
    void run(Intent intent)throws Exception{
        run=intent.getStringExtra("handoff");
        if(!VpnSafety.laboratory(app)||Build.VERSION.SDK_INT!=36||run==null||!run.matches("[0-9a-f]{32}")||
            !"gvisor".equals(FactoryBuild.TUN_STACK)||app.service!=null||app.connected!=null||app.testing)throw new SecurityException();
        boolean component=intent.hasExtra("receipt");
        outage=intent.getBooleanExtra("outage",false);
        dns=intent.getBooleanExtra("dns",false);
        base=component?(outage?2:3):0;
        try(MobileDatagrams udp=new MobileDatagrams(lab,intent.getStringExtra("udpTicket"),ComponentChecks.RESOLVER)){
            boolean measure=intent.getBooleanExtra("probe",false);
            fixture.initialize(true,measure);
            Profile p=app.state.active();
            profile=p.id;snapshot=fixture.stable(p);
            reads=lab.call("reads");rules=lab.call("late-count");lab.call("set/3");
            if(component){
                pin=ComponentChecks.selectedPin(app,intent.getStringExtra("receipt"));
                lab.serial(()->app.useRuntime(p,pin));
            }
            owner=app.ticket();
            long network=0;
            ConnectivityManager cm=app.getSystemService(ConnectivityManager.class);
            cm.registerDefaultNetworkCallback(defaults);
            try{
                cm.registerNetworkCallback(new NetworkRequest.Builder().addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
                    .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN).build(),physical);
                try{
                    for(int n=0;n<3;n++){
                        network=sample(udp,n,network);
                        if(measure&&(n==0||n==1&&!outage))overlap(n);
                    }
                }
                finally{cm.unregisterNetworkCallback(physical);}
            }finally{cm.unregisterNetworkCallback(defaults);}
            revoke();
        }finally{
            lab.stop();
            try{lab.call("set/0");}finally{fixture.release();}
        }
        require(app.store.load().profile(profile)==null,"fixture retained");
        emit("DONE");
    }
}
