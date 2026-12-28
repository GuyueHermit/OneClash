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
        for(String type:new String[]{"fallback","url-test"})healthPin(type);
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
