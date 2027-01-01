package app.oneclash;

import android.os.SystemClock;
import java.util.concurrent.FutureTask;
import java.util.concurrent.TimeUnit;

// Requests originate in the second APK. A suspended VPN may reject a socket
// or finish it via the saved B, but must not use the first member DIRECT.
final class MobileGuardWindow {
    final MobileRegression lab;
    final OneClash app;
    MobileGuardWindow(MobileRegression test){lab=test;app=test.app;}

    void lateRules()throws Exception{
        lab.stop();
        Profile p=lab.profile("Late rules","proxies: [{name: B, type: http, server: 127.0.0.1, port: 18902}]\n"+
            "rule-providers:\n  Late: {type: http, proxy: DIRECT, behavior: domain, url: '"+lab.origin+"late-rules', interval: 86400}\n"+
            "rules: ['RULE-SET,Late,DIRECT','MATCH,B']\n");
        int prior=Integer.parseInt(lab.call("late-count"));
        lab.install(p);
        long start=SystemClock.elapsedRealtime();
        lab.start();
        try{
            long ready=SystemClock.elapsedRealtime()-start;
            String first=lab.call("vpn/rule-first");
            int loaded=Integer.parseInt(lab.call("late-count"))-prior;
            Thread.sleep(1700);
            String second=lab.call("vpn/rule-after");
            lab.check(loaded==1&&first.equals("verified 18902")&&first.equals(second),
                "P0 delayed rules ready="+ready+"ms loaded="+loaded+" "+first+" / "+second);
        }finally{lab.stop();}
    }

    void rapidRestart()throws Exception{
        lab.stop();
        Profile p=lab.profile("Immediate reconnect",
            "proxies: [{name: B, type: http, server: 127.0.0.1, port: 18902}]\nrules: ['MATCH,B']\n");
        lab.install(p);
        java.lang.reflect.Field descriptor=Tunnel.class.getDeclaredField("device");descriptor.setAccessible(true);
        lab.start();
        int released=0,viaB=0;
        try{
            for(int i=0;i<8;i++){
                Tunnel owner=app.service;
                Engine old=app.connected;
                if(owner==null||old==null||descriptor.get(owner)==null)throw new AssertionError("no current VPN");
                owner.requestStop();
                long end=SystemClock.elapsedRealtime()+8000;
                // Start as soon as the UI can see the disconnected state.
                while(app.service!=null&&SystemClock.elapsedRealtime()<end)Thread.sleep(1);
                if(app.service!=null)throw new AssertionError("stop #"+i);
                if(descriptor.get(owner)==null&&app.connected==null&&!old.alive())released++;
                else lab.log("REGRESSION MISS early disconnect #"+i);
                lab.start();
                if(app.connected!=old&&lab.call("vpn/reconnect-"+i).equals("verified 18902"))viaB++;
            }
            lab.check(released==8&&viaB==8,"P1-03 immediate reconnect closed="+released+" B="+viaB);
            String ports=lab.call("port-reuse");
            lab.check(ports.equals("DONE viaB=6 repeated=2 timeout=0 bind=0 other=0"),
                "TCP source port reuse "+ports);
        }finally{lab.stop();}
    }

    void run()throws Exception{
        lab.stop();lab.call("set/0");
        Profile cold=lab.profile("Guard window","proxy-providers:\n"+
            "  Feed: {type: http, proxy: DIRECT, url: '"+lab.origin+"dynamic'}\n"+
            "proxy-groups: [{name: Main, type: select, proxies: [DIRECT], use: [Feed]}]\nrules: ['MATCH,Main']\n");
        cold.selected.put("Main","⟦Feed⟧ B");
        lab.install(cold);
        lab.call("set/3");
        for(int i=0;i<5;i++){
            lab.start();
            lab.check("verified 18902".equals(lab.call("vpn/first-warm-"+i)),"P0 first packet uses frozen B "+i);
            lab.stop();
        }
        lab.call("set/0");
        Profile missing=lab.profile("Missing","proxies: [{name: A, type: http, server: 127.0.0.1, port: 18901}]\n"+
            "proxy-groups: [{name: Main, type: select, proxies: [DIRECT,A]}]\nrules: ['MATCH,Main']\n");
        missing.selected.put("Main","B");missing.selected.put("GLOBAL","Main");
        for(String mode:new String[]{"rule","global"}){
            Store.State state=new Store.State();state.mode=mode;
            try{Engine.validate(app,missing,state);throw new AssertionError("stale nested route accepted");}
            catch(Util.Problem blocked){lab.check(blocked.getMessage().contains("手选")&&app.service==null,
                "P0 missing nested pin stopped before VPN "+mode);}
        }
        Profile global=lab.profile("Rule to GLOBAL","proxies: [{name: A, type: http, server: 127.0.0.1, port: 18901}]\n"+
            "proxy-groups: [{name: GLOBAL, type: select, proxies: [DIRECT]}]\nrules: ['MATCH,GLOBAL']\n");
        global.selected.put("GLOBAL","B");
        try{Engine.validate(app,global,new Store.State());throw new AssertionError("stale global accepted");}
        catch(Util.Problem blocked){lab.check(blocked.getMessage().contains("手选")&&app.service==null,
            "P0 MATCH GLOBAL does not inherit DIRECT");}
        reusedName();lostAutomatic(false);lostAutomatic(true);
        unknownGlobalFeed();healthPin("fallback");healthPin("url-test");
    }

    private void replace(String body,boolean stage)throws Exception{
        lab.serial(()->{
            Profile updated=app.copy(app.state.activeId);
            if(stage){updated.alternate=body;updated.staged=true;}
            else{updated.body=body;updated.index=Config.index(updated);}
            Store.State next=new Store.State(app.state);next.put(updated,false);
            app.commit(next,!stage);
        });
    }

    private void reusedName()throws Exception{
        String origin="proxies:\n"+
            "  - {name: A, type: http, server: 127.0.0.1, port: 18901}\n"+
            "  - {name: B, type: http, server: 127.0.0.1, port: 18902}\n"+
            "proxy-groups: [{name: Main, type: select, proxies: [DIRECT, A, B]}]\nrules: ['MATCH,Main']\n";
        String changed="proxies: [{name: A, type: http, server: 127.0.0.1, port: 18901}]\n"+
            "proxy-groups:\n  - {name: B, type: select, proxies: [DIRECT, A]}\n"+
            "  - {name: Main, type: select, proxies: [DIRECT, A, B]}\nrules: ['MATCH,Main']\n";
        String feed="proxies: [{name: A, type: http, server: 127.0.0.1, port: 18901}]\n"+
            "proxy-providers: {Other: {type: inline, payload: [{name: B, type: http, server: 127.0.0.1, port: 18901}]}}\n"+
            "proxy-groups: [{name: Main, type: select, proxies: [DIRECT, A], use: [Other]}]\nrules: ['MATCH,Main']\n";
        lab.install(lab.profile("Reuse",origin));lab.start();
        try{
            lab.serial(()->{app.choose("Main","B");app.favorite("B");app.choose("GLOBAL","Main");});
            String before=lab.call("vpn/reuse-before");
            Engine previous=app.connected;
            for(String input:new String[]{changed,feed,origin.replace("name: Main","name: Other").replace("MATCH,Main","MATCH,Other")}){
                boolean refused=false;
                try{replace(input,false);}catch(Util.Problem expected){refused=true;}
                lab.check(refused&&app.connected==previous&&app.state.active().body.equals(origin)&&
                    app.state.active().favorites.contains("B")&&before.equals(lab.call("vpn/reuse-rejected")),
                    "P0 source or target changed, old pinned route retained");
            }
            lab.stop();lab.start();
            lab.check("verified 18902".equals(before)&&before.equals(lab.call("vpn/reuse-restart")),
                "P0 rejected candidate never survives restart");
            lab.serial(()->app.choose("Main","A"));
            lab.check("verified 18901".equals(lab.call("vpn/reuse-reselect")),"P0 explicit replacement route accepted");
        }finally{lab.stop();}
    }

    private void lostAutomatic(boolean nested)throws Exception{
        String url=lab.origin+"delay";
        String group=nested?"Outer":"Auto";
        String origin="proxies:\n"+
            "  - {name: A, type: http, server: 127.0.0.1, port: 18901}\n"+
            "  - {name: B, type: http, server: 127.0.0.1, port: 18902}\n"+
            "proxy-groups:\n"+
            "  - {name: Auto, type: fallback, url: '"+url+"', interval: 3600, proxies: [A, DIRECT]}\n"+
            (nested?"  - {name: Outer, type: select, proxies: [Auto, DIRECT]}\n":"")+
            "  - {name: GLOBAL, type: select, proxies: [B, "+group+", A, DIRECT]}\nrules: ['MATCH,GLOBAL']\n";
        Profile p=lab.profile("Lost automatic "+group,origin);
        p.selected.put("GLOBAL","B");p.index=Config.index(p);
        lab.install(p);lab.start();
        String endpoint="/group/Auto/delay?timeout=2000&url="+android.net.Uri.encode(url);
        String prefix="vpn/lost-"+group;
        try{
            if(!nested)lab.serial(()->app.mode("global"));
            String before=lab.call(prefix+"-before");
            replace(origin.replace("name: B,","name: C,").replace("[B, "+group,"["+group),false);
            String lost=lab.call(prefix+"-lost");
            lab.call("fail-port/18901");
            org.json.JSONObject failed=app.connected.get(endpoint,4000);
            String root=app.connected.get("/proxies/GLOBAL",2500).getString("now");
            String auto=app.connected.get("/proxies/Auto",2500).getString("now");
            String during=lab.call(prefix+"-failed");
            lab.call("fail-port/0");
            boolean healthy=app.connected.get(endpoint,4000).has("A");
            String after=lab.call(prefix+"-healthy");
            replace(origin,false);
            String back=lab.call(prefix+"-back");
            lab.check(failed.has("DIRECT")&&!failed.has("A")&&healthy&&"DIRECT".equals(auto)&&"A".equals(root)&&
                "verified 18902".equals(before)&&before.equals(back)&&"verified 18901".equals(lost)&&lost.equals(during)&&lost.equals(after),
                "P0 stale GLOBAL via "+group+" root="+root+" auto="+auto+" "+before+" / "+lost+" / "+during+" / "+after+" / "+back);
        }finally{lab.call("fail-port/0");lab.stop();}
    }

    private void unknownGlobalFeed()throws Exception{
        lab.call("set/0");
        Profile p=lab.profile("Unknown global feed","proxy-providers:\n"+
            "  Feed: {type: http, proxy: DIRECT, url: '"+lab.origin+"dynamic', interval: 86400}\n"+
            "proxy-groups:\n  - {name: Main, type: select, use: [Feed], filter: '^B$'}\n"+
            "  - {name: GLOBAL, type: select, proxies: [Main, DIRECT]}\nrules: ['MATCH,GLOBAL']\n");
        p.selected.put("GLOBAL","Gone");p.index=Config.index(p);
        lab.install(p);
        try{Engine.validate(app,p,new Store.State());throw new AssertionError("missing global accepted");}
        catch(Util.Problem blocked){lab.check(blocked.getMessage().contains("手选"),"unknown global feed is refused");}
        try{
            lab.serial(()->{app.choose("GLOBAL","Main");app.choose("Main","⟦Feed⟧ B");});
            lab.start();
            lab.check("verified 18902".equals(lab.call("vpn/unknown-chosen")),"P0 explicit replacement on reviewed feed");
        }finally{lab.call("set/0");lab.stop();}
    }

    private void healthPin(String type)throws Exception{
        String url=lab.origin+"delay";
        Profile p=lab.profile("Pinned "+type,
            "proxies: [{name: B, type: http, server: 127.0.0.1, port: 18902}]\n"+
            "proxy-groups: [{name: Auto, type: "+type+", url: '"+url+"', interval: 3600, proxies: [DIRECT, B]}]\n"+
            "rules: ['MATCH,Auto']\n");
        p.selected.put("Auto","B");p.selected.put("GLOBAL","Auto");p.index=Config.index(p);
        lab.install(p);lab.start();
        String endpoint="/group/Auto/delay?timeout=2000&keep-fixed=true&url="+android.net.Uri.encode(url);
        String prefix="vpn/health-"+type;
        try{
            String before=lab.call(prefix+"-first");
            lab.call("fail-port/18902");
            // A singleton pin has no alternate. Stock Mihomo returns 504
            // when the only member fails. A client-side timeout still fails.
            org.json.JSONObject failed;
            try{failed=app.connected.get(endpoint,4000);}
            catch(Engine.ProbeTimeout allDown){failed=new org.json.JSONObject();}
            if(type.equals("url-test"))Thread.sleep(10500);
            String during=lab.call(prefix+"-failed");
            lab.call("fail-port/0");
            boolean healthy=app.connected.get(endpoint,4000).has("B");
            String after=lab.call(prefix+"-again");
            boolean retained="B".equals(app.state.active().selected.get("Auto"))&&"B".equals(app.index().nodes.get("Auto").now);
            lab.serial(()->app.choose("Auto",""));
            lab.check(!failed.has("DIRECT")&&!failed.has("B")&&healthy&&retained&&"verified 18902".equals(before)&&
                before.equals(during)&&before.equals(after)&&!app.state.active().selected.containsKey("Auto"),
                "P0 "+type+" explicit pin under failed health "+before+" / "+during+" / "+after);
        }finally{lab.call("fail-port/0");lab.stop();}
    }
}
