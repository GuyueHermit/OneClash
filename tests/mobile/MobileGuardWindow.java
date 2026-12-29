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
        lab.install(p);
        int prior=Integer.parseInt(lab.call("late-count"));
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
        lab.stop();
        lab.call("set/0");
        Profile cold=lab.profile("Guard window","proxy-providers:\n"+
            "  Feed: {type: http, proxy: DIRECT, url: '"+lab.origin+"dynamic'}\n"+
            "proxy-groups:\n  - {name: Main, type: select, proxies: [DIRECT], use: [Feed], filter: '^(A|B)$'}\n"+
            "rules: ['MATCH,Main']\n");
        cold.selected.put("Main","⟦Feed⟧ B");
        lab.install(cold);
        lab.call("slow-next");
        FutureTask<Void> connecting=new FutureTask<>(()->{lab.start();return null;});
        new Thread(connecting,"OneClash-test-start").start();
        int sent=0,blocked=0,b=0;
        try{
            long end=SystemClock.elapsedRealtime()+5000;
            while(!"2".equals(lab.call("slow-active"))){
                if(SystemClock.elapsedRealtime()>=end)throw new AssertionError("provider did not reach the fixture");
                Thread.sleep(25);
            }
            // Send while the fixture is still holding the first fetch (5.5 s).
            Thread.sleep(4900);
            long deadline=SystemClock.elapsedRealtime()+4500;
            while(!connecting.isDone()&&SystemClock.elapsedRealtime()<deadline){
                String result=lab.call("vpn/starting-"+sent++);
                if(result.equals("verified 18902"))b++;
                else if(result.equals("BLOCKED"))blocked++;
                else lab.log("REGRESSION MISS unexpected startup route "+sent+" "+result);
                Thread.sleep(25);
            }
        }finally{connecting.get(16,TimeUnit.SECONDS);}
        lab.check(sent>0&&blocked+b==sent&&lab.call("vpn/ready").equals("verified 18902"),
            "P0 first rule provider sent="+sent+" blocked="+blocked+" B="+b);
        lab.stop();

        Profile missing=lab.profile("Static","proxies:\n"+
            "  - {name: A, type: http, server: 127.0.0.1, port: 18901}\n"+
            "  - {name: B, type: http, server: 127.0.0.1, port: 18902}\n"+
            "proxy-groups: [{name: Main, type: select, proxies: [DIRECT, A]}]\nrules: ['MATCH,Main']\n");
        missing.selected.put("Main","B");missing.selected.put("GLOBAL","Main");
        missing.index=Config.index(missing);
        lab.install(missing);
        lab.start();
        String rule=lab.call("vpn/missing-static-rule");
        lab.serial(()->app.mode("global"));
        String global=lab.call("vpn/missing-static-global");
        lab.check(rule.equals("BLOCKED")&&global.equals("BLOCKED")&&app.index().needsChoice(app.state.active())
                &&"B".equals(app.state.active().selected.get("Main")),
            "P0 missing static rule="+rule+" global="+global);
        lab.serial(()->app.choose("Main","A"));
        lab.check(!app.index().needsChoice(app.state.active())&&lab.call("vpn/static-next").equals("verified 18901"),
            "P0 manual selection after missing static choice");
        lab.stop();

        Profile globalOnly=lab.profile("Rule to global",
            "proxies: [{name: B, type: http, server: 127.0.0.1, port: 18902}]\n"+
            "proxy-groups: [{name: GLOBAL, type: select, proxies: [DIRECT]}]\nrules: ['MATCH,GLOBAL']\n");
        globalOnly.selected.put("GLOBAL","B");globalOnly.index=Config.index(globalOnly);
        lab.install(globalOnly);lab.start();
        String gone=lab.call("vpn/rule-to-global");
        lab.check("BLOCKED".equals(gone)&&app.index().needsChoice(app.state.active()),
            "P0 MATCH,GLOBAL with only DIRECT remaining "+gone);
        lab.stop();
        lostAutomatic(false);lostAutomatic(true);
        reusedName();
        unknownGlobalFeed();
        for(String type:new String[]{"fallback","url-test"})healthPin(type);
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
            replace(changed,false);
            String group=lab.call("vpn/reuse-group");
            lab.stop();lab.start();
            String after=lab.call("vpn/reuse-restart");
            lab.check(before.equals("verified 18902")&&group.equals("BLOCKED")&&after.equals(group)
                &&app.index().needsChoice(app.state.active()),"P0 static becomes group "+before+" / "+group+" / "+after);
            replace(origin,false);
            String back=lab.call("vpn/reuse-back");
            replace(feed,true);
            lab.stop();lab.start();
            String other=lab.call("vpn/reuse-other");
            boolean shared=app.state.active().favorites.contains("⟦Other⟧ B");
            boolean held=app.index().needsChoice(app.state.active());
            lab.stop();replace(origin,false);lab.start();
            String again=lab.call("vpn/reuse-again");
            lab.check(back.equals(before)&&again.equals(before)&&other.equals("BLOCKED")&&held&&!shared&&
                app.state.active().favorites.contains(app.index().storeKey("B")),
                "P1-02 static becomes feed "+back+" / "+other+" / "+again+" shared="+shared);
            String noSelector="proxies: [{name: Main, type: direct}]\nrules: ['MATCH,Main']\n";
            boolean refused=false;
            try{replace(noSelector,false);}catch(Exception expected){refused=true;}
            String last=lab.call("vpn/reuse-selector");
            lab.check(refused&&last.equals(before)&&app.state.active().body.equals(origin),
                "P0 pinned selector became direct alias "+last+" refused="+refused);
            if(!refused){lab.stop();lab.install(lab.profile("Original",origin));lab.start();}
            lab.serial(()->{app.choose("GLOBAL","B");app.mode("global");});
            replace(changed,false);
            String root=lab.call("vpn/reuse-root");
            boolean rootHeld=app.index().needsChoice(app.state.active())&&"REJECT".equals(app.index().selected("global"));
            replace(origin,false);
            String restored=lab.call("vpn/reuse-root-back");
            lab.serial(()->{app.choose("Main","DIRECT");app.choose("GLOBAL","Main");});
            replace(feed,false);
            boolean clear="DIRECT".equals(app.index().selected("global"));
            lab.serial(()->app.choose("Main","⟦Other⟧ B"));
            String chosen=lab.call("vpn/reuse-chosen");
            lab.check(rootHeld&&root.equals("BLOCKED")&&before.equals(restored)&&clear&&chosen.equals("verified 18901"),
                "P0 GLOBAL reused name "+root+" / "+restored+" keptDirect="+clear+" selectedOther="+chosen);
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
        lab.install(p);lab.start();
        try{
            String first=lab.call("vpn/unknown");
            boolean held=app.index().needsChoice(app.state.active());
            lab.update(5);
            String changed=lab.call("vpn/unknown-changed");
            // The fixture updates the controller directly. Explicitly fetch
            // both revisions before acting on what the client displays.
            String key="⟦Feed⟧ B";
            boolean[] refused={false};
            lab.serial(()->{
                app.connected.refresh(app);
                if(app.index().directAlias(key)){
                    try{app.choose("Main",key);}
                    catch(Util.Problem expected){refused[0]=true;}
                }
            });
            lab.check(refused[0]&&app.index().needsChoice(app.state.active()),
                "P0 unconfirmed provider direct alias cannot inherit a lost exit");
            lab.update(0);
            lab.serial(()->{
                app.connected.refresh(app);
                if(app.index().directAlias(key))throw new AssertionError("stale provider type");
                app.choose("Main",key);app.choose("GLOBAL","Main");
            });
            String chosen=lab.call("vpn/unknown-chosen");
            lab.check(held&&first.equals("BLOCKED")&&first.equals(changed)&&chosen.equals("verified 18902"),
                "P0 unknown GLOBAL feed "+first+" / "+changed+" / "+chosen+" held="+held);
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
            org.json.JSONObject failed=app.connected.get(endpoint,4000);
            if(type.equals("url-test"))Thread.sleep(10500);
            String during=lab.call(prefix+"-failed");
            lab.call("fail-port/0");
            boolean healthy=app.connected.get(endpoint,4000).has("B");
            String after=lab.call(prefix+"-again");
            boolean retained="B".equals(app.state.active().selected.get("Auto"))&&"B".equals(app.index().nodes.get("Auto").now);
            lab.serial(()->app.choose("Auto",""));
            lab.check(failed.has("DIRECT")&&!failed.has("B")&&healthy&&retained&&"verified 18902".equals(before)&&
                before.equals(during)&&before.equals(after)&&!app.state.active().selected.containsKey("Auto"),
                "P0 "+type+" explicit pin under failed health "+before+" / "+during+" / "+after);
        }finally{lab.call("fail-port/0");lab.stop();}
    }
}
