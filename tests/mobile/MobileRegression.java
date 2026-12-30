package app.oneclash;

import android.app.*;
import android.content.*;
import android.os.*;
import android.util.Log;
import java.io.*;
import java.net.*;
import java.util.*;
import java.util.function.BooleanSupplier;
import org.json.JSONObject;
import static app.oneclash.Util.*;

// This suite also runs against v1.3.6 to collect the pre-fix observations.
final class MobileRegression {
    final Activity screen;
    final OneClash app;
    final List<Profile> generated=new ArrayList<>();
    final String origin="http://127.0.0.1:18899/";
    MobileRegression(Activity s,OneClash a){screen=s;app=a;}
    void log(String text){Log.i("OneClashQA",text);}
    void check(boolean ok,String what){log((ok?"PASS ":"REGRESSION MISS ")+what);}
    boolean recovered(Engine old){
        // The service publishes null while the old child is being reaped.
        // A null seen after an earlier online() read is not a replacement.
        Engine candidate=app.connected;
        return candidate!=null&&candidate!=old&&app.online()&&candidate.alive()&&app.connected==candidate;
    }
    boolean waitFor(BooleanSupplier f,int ms)throws Exception{
        long end=SystemClock.elapsedRealtime()+ms;
        while(!f.getAsBoolean()){
            if(SystemClock.elapsedRealtime()>=end)return false;
            Thread.sleep(50);
        }
        return true;
    }
    String call(String command)throws Exception{
        HttpURLConnection h=(HttpURLConnection)new URL(origin+command).openConnection(Proxy.NO_PROXY);
        h.setConnectTimeout(2000);h.setReadTimeout(7000);
        try{return text(read(h.getInputStream(),8192));}finally{h.disconnect();}
    }
    Profile profile(String title,String yaml)throws Exception{
        Profile p=new Profile();p.title=title;p.body=yaml;p.hours=0;p.index=Config.index(p);
        generated.add(p);
        return p;
    }
    void serial(OneClash.Task action)throws Exception{app.onControl(action);}
    void start()throws Exception{
        screen.runOnUiThread(()->screen.startForegroundService(Tunnel.connect(app,app.ticket())));
        if(!waitFor(app::online,15000))throw new AssertionError(app.phase+" "+app.error);
    }
    void stop()throws Exception{
        if(app.service!=null)app.service.requestStop();
        if(!waitFor(()->app.service==null&&app.connected==null,8000))throw new AssertionError("stop");
    }
    void update(int revision)throws Exception{
        call("set/"+revision);
        java.lang.reflect.Method method=Engine.class.getDeclaredMethod("request",String.class,String.class,JSONObject.class,int.class);
        method.setAccessible(true);method.invoke(app.connected,"PUT","/providers/proxies/Feed",null,5000);
    }
    void install(Profile...profiles)throws Exception{
        Store.State next=new Store.State();next.test=origin+"delay";
        for(Profile p:profiles)next.put(p,false);
        serial(()->app.save(next));
    }
    static String key(Config.Index index,String name){
        for(Config.Node n:index.nodes.values())if(n.provider!=null&&(n.name.equals(name)||n.name.endsWith("⟧ "+name)))return n.name;
        return "";
    }
    int[] counts()throws Exception{
        String[] values=call("counts").split(",");
        int[] result=new int[values.length];
        for(int i=0;i<values.length;i++)result[i]=Integer.parseInt(values[i]);
        return result;
    }
    void testNames(List<String> names,boolean... expected)throws Exception{
        int[] before=counts();
        app.measure(names);
        boolean done=waitFor(()->!app.testing,15000);
        int[] after=counts();
        boolean ok=done&&app.tested==names.size();
        for(int i=0;i<3;i++)ok&=(after[i]>before[i])==expected[i];
        for(String key:names)ok&=app.latency.getOrDefault(key,-1)>0;
        check(ok,"P1-02 independent latency "+names+" "+Arrays.toString(before)+" -> "+Arrays.toString(after));
    }
    void auto(String group,String expected,String id)throws Exception{
        // Deliberately inject health information in this fixture only.
        app.connected.get("/group/"+group+"/delay?timeout=2500&keep-fixed=true&url="+
            android.net.Uri.encode(origin+"delay"),5000);
        boolean updated=waitFor(()->app.index().selected("global").equals(expected),18000);
        String actual=call("vpn/"+id);
        check(updated&&app.index().nodes.get(group).now.equals(expected)&&
            actual.equals(expected.endsWith("B")?"verified 18902":"verified 18901"),
            "P1-01 "+group+" "+app.index().selected("global")+" "+actual);
    }
    void run()throws Exception{
        stop();
        // Both startup checks install their own temporary profiles.
        // Save the original list before either check, even on an early failure.
        Store.State before=app.state;
        try{
            new MobileGuardWindow(this).lateRules();
            new MobileGuardWindow(this).rapidRestart();
            int[] reads={0};
            check(waitFor(()->++reads[0]==1,100)&&reads[0]==1,"wait condition consumes a successful observation once");
            String dynamic="proxy-providers:\n  Feed: {type: http, proxy: DIRECT, url: '"+origin+"dynamic'}\n"+
                "proxy-groups:\n  - {name: Main, type: select, proxies: [DIRECT], use: [Feed], filter: '^(A|B)$'}\n"+
                "  - {name: Fast, type: url-test, use: [Feed], filter: '^(A|B)$', url: '"+origin+"delay', interval: 3600}\n"+
                "  - {name: Stable, type: fallback, use: [Feed], filter: '^(A|B)$', url: '"+origin+"delay', interval: 3600}\n"+
                "rules: ['MATCH,Main']\n";
            call("set/0");
            Profile p=profile("Guard",dynamic);
            install(p);start();
            String b=key(app.index(),"B");
            serial(()->{app.choose("Main",b);app.choose("GLOBAL","Main");app.mode("global");});
            String first=call("vpn/before");
            check(first.equals("verified 18902"),"P0 VPN selected B "+first);
            check("1048576".equals(call("vpn/payload")),"P2-01 known background bytes");
            long down=app.connected.stats().optLong("downloadTotal");
            serial(()->app.service.networkChanged());
            check(down>=1048576&&app.down>=down,"P2-01 background settle "+down+" -> "+app.down);
            update(1);
            for(int i=0;i<4;i++){
                String actual=call("vpn/missing"+i);
                check(actual.equals("BLOCKED"),"P0 VPN missing B "+i+" "+actual);
            }
            screen.runOnUiThread(()->screen.startActivity(new Intent(screen,MainActivity.class)));
            if(!waitFor(()->app.screen instanceof MainActivity,5000))throw new AssertionError("foreground");
            MainActivity main=(MainActivity)app.screen;
            check(waitFor(()->!app.index().nodes.get("Main").members.contains(b),3500),"P1-01 foreground catalog after provider update");
            check(app.index().needsChoice(app.state.active()),"P1-01 lost pin is visible");
            update(2);
            check("BLOCKED".equals(call("vpn/empty")),"P0 VPN no usable members");
            update(0);
            check(waitFor(()->app.index().nodes.get("Main").members.contains(b),9000)&&
                "verified 18902".equals(call("vpn/back")),"P0 original source returns");
            update(5);
            check("BLOCKED".equals(call("vpn/changed-type")),"P0 replaced B changed to direct");
            serial(()->app.service.networkChanged());
            check(app.index().needsChoice(app.state.active())&&"BLOCKED".equals(call("vpn/changed-type-restart")),
                "P0 direct alias remains blocked and visible after restart");
            boolean rejected=false;
            try{serial(()->app.choose("Main",b));}catch(Problem expected){rejected=true;}
            check(rejected,"P0 direct alias needs separate user confirmation");
            update(0);
            check(waitFor(()->!app.index().needsChoice(app.state.active()),9000)&&
                "verified 18902".equals(call("vpn/back-as-proxy")),"P0 B restores service as a proxy");
            int fullBefore=app.connected.fullReads;
            String a=key(app.index(),"A");
            serial(()->app.choose("GLOBAL","Stable"));
            call("fail-port/18901");auto("Stable",b,"fallback");
            call("fail-port/0");auto("Stable",a,"restored");
            serial(()->app.choose("GLOBAL","Fast"));
            call("slow-port/18901");auto("Fast",b,"fastB");
            call("slow-port/18902");auto("Fast",a,"fastA");
            call("slow-port/0");
            serial(()->{app.choose("Fast",b);app.choose("Fast","");app.mode("rule");});
            ConnectionView ruleView=ConnectionView.read(app);
            boolean ruleNotice=app.service.noticeMatches(ruleView);
            serial(()->app.mode("global"));
            check(ruleNotice&&app.service.noticeMatches(ConnectionView.read(app))&&
                !app.service.noticeMatches(ruleView),
                "A05 posted notification follows the saved routing mode");
            check(!app.state.active().selected.containsKey("Fast")&&app.connected.fullReads==fullBefore,
                "P1-01 restored auto, steady foreground full requests="+(app.connected.fullReads-fullBefore));
            serial(()->{app.choose("GLOBAL","Main");app.choose("Main","DIRECT");});
            check("DIRECT".equals(call("vpn/explicit")),"P0 deliberate DIRECT reaches host loopback");
            new MobileMetrics(this).controls(main);
            long stopToken=app.ticket();
            Notification ready=app.service.build(null);
            check(ready.actions!=null&&ready.actions.length==1&&"断开连接".contentEquals(ready.actions[0].title)&&
                (Build.VERSION.SDK_INT<31||ready.actions[0].actionIntent.isService()&&ready.contentIntent.isActivity())&&
                ready.extras.getCharSequence(Notification.EXTRA_TEXT).toString().startsWith("VPN 已连接"),
                "A05 ordinary notification offers a session-bound disconnect and opens the app");
            screen.runOnUiThread(()->screen.startService(Tunnel.disconnect(app,stopToken-1)));
            Thread.sleep(300);
            check(app.online()&&app.ticket()==stopToken,"A05 stale notification cannot stop this session");
            screen.runOnUiThread(()->{
                main.dialogs.addProfile(2);main.memory.add.picking=true;
                main.onActivityResult(main.memory.add.pickerCode,Activity.RESULT_OK,new Intent().setData(
                    android.net.Uri.parse("content://app.oneclash.sandbox.document/hold")));
            });
            if(!waitFor(()->SlowDocument.reading,3000))throw new AssertionError("document never opened");
            long stopAt=SystemClock.elapsedRealtime();
            Engine old=app.connected;
            Tunnel priorService=app.service;
            screen.runOnUiThread(()->screen.startService(Tunnel.disconnect(app,stopToken)));
            boolean released=waitFor(()->app.connected==null&&app.service==null&&!old.alive(),6000);
            long elapsed=SystemClock.elapsedRealtime()-stopAt;
            java.lang.reflect.Field descriptor=Tunnel.class.getDeclaredField("device");
            descriptor.setAccessible(true);
            check(released&&elapsed<1800&&SlowDocument.reading&&descriptor.get(priorService)==null,"P1-03 stop during document open ms="+elapsed);
            waitFor(()->app.working.isEmpty(),6000);
            screen.runOnUiThread(main::finish);
            Profile slow=profile("Slow",dynamic.replace("/dynamic","/slow-feed"));
            install(slow);
            app.measure(Collections.singletonList(b));Thread.sleep(450);
            long cancelAt=SystemClock.elapsedRealtime();
            app.cancelMeasurements();
            boolean stopped=waitFor(()->!app.testing,9000);
            check(stopped&&SystemClock.elapsedRealtime()-cancelAt<1600&&app.tested==0,
                "P1-03 stop initial provider ms="+(SystemClock.elapsedRealtime()-cancelAt));
            Profile switching=profile("Switching",dynamic.substring(0,dynamic.indexOf("  - {name: Fast"))+"rules: ['MATCH,Main']\n");
            install(switching);start();Engine beforeSwitch=app.connected;
            String liveB=key(app.index(),"B");
            call("slow-next");app.measure(Collections.singletonList(liveB));
            for(int i=0;i<60&&!"2".equals(call("slow-active"));i++)Thread.sleep(50);
            if(!"2".equals(call("slow-active")))throw new AssertionError("no pending fetch");
            long changedAt=SystemClock.elapsedRealtime();
            serial(()->app.service.networkChanged());
            boolean switched=waitFor(()->!app.testing,1600);
            check(switched&&app.tested==0&&!beforeSwitch.alive()&&app.online()&&SystemClock.elapsedRealtime()-changedAt<2500,
                "P1-03 network change cancels pending probe ms="+(SystemClock.elapsedRealtime()-changedAt));
            testNames(Collections.singletonList(liveB),false,true,false);stop();
            Profile same=profile("Duplicate","proxies: [{name: HK, type: http, server: 127.0.0.1, port: 18903}]\n"+
                "proxy-providers:\n  One: {type: inline, payload: [{name: HK, type: http, server: 127.0.0.1, port: 18901}]}\n"+
                "  Two: {type: inline, payload: [{name: HK, type: http, server: 127.0.0.1, port: 18902}]}\n"+
                "proxy-groups: [{name: M, type: select, proxies: [HK], use: [One, Two]}]\n");
            install(same);
            try(Engine probe=Engine.start(app,same,app.state,null)){
                check(probe.index.count==3&&new HashSet<>(probe.index.nodes.get("M").members).size()==3,
                    "P1-02 homonyms count="+probe.index.count);
            }
            String one="⟦One⟧ HK",two="⟦Two⟧ HK";
            testNames(Collections.singletonList(two),false,true,false);
            testNames(Collections.singletonList(one),true,false,false);
            testNames(Collections.singletonList("HK"),false,false,true);
            testNames(Arrays.asList(one,two,"HK"),true,true,true);
            start();
            serial(()->{app.favorite(two);app.favorite("HK");app.choose("M",two);app.choose("GLOBAL","M");app.mode("global");});
            MobileMetrics metrics=new MobileMetrics(this);
            metrics.measure(one,two);
            metrics.live(one,two);
            Engine original=app.connected;
            serial(()->app.service.networkChanged());
            check(!original.alive()&&app.state.active().favorites.contains(two)&&app.state.active().favorites.contains("⟦⟧ HK")&&
                two.equals(app.index().selected("global"))&&"verified 18902".equals(call("vpn/duplicate")),
                "P1-02 source-specific selection and favorites on restart");
            check(app.store.load().active().favorites.equals(app.state.active().favorites),"P1-02 encrypted favorites round trip");
            Profile without=profile("Gone",same.body.replace("use: [One, Two]","use: [One]").replaceAll("(?m)^  Two: .*\\n",""));
            without.selected.putAll(app.state.active().selected);
            stop();install(without);start();
            serial(()->app.mode("global"));
            check(app.index().needsChoice(app.state.active())&&"BLOCKED".equals(call("vpn/missing-duplicate")),
                "P1-02 lost provider never silently uses a homonym");
            metrics.missing(two);
            serial(()->app.choose("M","HK"));
            check("verified 18903".equals(call("vpn/explicit-static")),"P1-02 choosing static after provider loss");
            stop();
            Profile staged=profile("Staged","proxies: [{name: X, type: http, server: 127.0.0.1, port: 18901}]\n"+
                "proxy-groups: [{name: G, type: select, proxies: [X]}]\n");
            staged.staged=true;staged.alternate=staged.body.replace("name: G","name: G2");
            staged.rules.add("DOMAIN,local.invalid,G");
            install(same,staged);
            try{serial(()->app.use(staged.id));}catch(Exception e){log("staged error "+problem(e));}
            check(app.state.activeId.equals(staged.id)&&app.state.active().staged&&app.state.active().rules.size()==1,
                "P1-06 latest personal rules invalidate staged version, retain both");
            metrics.calendar();
            large();
            new MobileGuardWindow(this).run();
            new MobileRecovery(this).check();
        }finally{
            stop();
            serial(()->{
                app.save(before);
                releaseFixtures(before);
            });
        }
    }
    // Only the UUIDs allocated by this regression run. Never enumerate the
    // private store or discard a cache referenced by the restored profiles.
    private void releaseFixtures(Store.State before)throws Exception{
        if(!"app.oneclash.sandbox".equals(app.getPackageName())||
            (app.getApplicationInfo().flags&android.content.pm.ApplicationInfo.FLAG_TEST_ONLY)==0||
            app.testing||app.connected!=null||app.service!=null)throw new AssertionError("sandbox still in use");
        Store.State saved=app.store.load();
        int removed=0;
        for(Profile p:generated){
            if(before.profile(p.id)!=null||app.state.profile(p.id)!=null||saved.profile(p.id)!=null)
                throw new AssertionError("retained profile still owns this directory");
            File home=app.store.profileDir(p);
            if(!home.exists())continue;
            app.store.clearCache(p);
            if(home.exists())throw new AssertionError("temporary engine files survived cleanup");
            removed++;
        }
        check(removed>0,"removed "+removed+" temporary regression engine directories after restoring sandbox");
        generated.clear();
    }
    static Object field(Engine probe,String name)throws Exception{
        java.lang.reflect.Field f=Engine.class.getDeclaredField(name);f.setAccessible(true);return f.get(probe);
    }
    static long memory(String pid){
        try(BufferedReader reader=new BufferedReader(new FileReader("/proc/"+pid+"/status"))){
            for(String line;(line=reader.readLine())!=null;)
                if(line.startsWith("VmHWM:"))return Long.parseLong(line.replaceAll("[^0-9]",""));
        }catch(Exception ignored){}
        return -1;
    }
    static long measureOldApi(Engine probe)throws Exception{
        HttpURLConnection h=(HttpURLConnection)new URL("http://127.0.0.1:"+field(probe,"port")+"/providers/proxies").openConnection(Proxy.NO_PROXY);
        h.setRequestProperty("Authorization","Bearer "+field(probe,"secret"));h.setInstanceFollowRedirects(false);
        h.setReadTimeout(6000);h.setConnectTimeout(1000);
        try(InputStream stream=h.getInputStream()){
            byte[] buffer=new byte[16384];long bytes=0;
            for(int n;(n=stream.read(buffer))!=-1;)bytes+=n;
            return bytes;
        }finally{h.disconnect();}
    }
    void large()throws Exception{
        Profile p=profile("Large","proxy-providers:\n  Alpha: {type: http, proxy: DIRECT, url: '"+origin+"big/a'}\n"+
            "  Beta: {type: http, proxy: DIRECT, url: '"+origin+"big/b'}\n"+
            "proxy-groups: [{name: M, type: select, use: [Alpha, Beta]}]\n");
        int hits=counts()[3];
        long start=SystemClock.elapsedRealtime();int count=0;
        try(Engine probe=Engine.start(app,p,new Store.State(),null)){
            long elapsed=SystemClock.elapsedRealtime()-start;count=probe.index.count;
            int requests=counts()[3]-hits;
            long appPeak=memory("self"),corePeak=memory(field(probe,"pid").toString());
            long bytes=measureOldApi(probe);
            check(count==21000&&elapsed<15000&&bytes>10485760&&requests==2&&probe.fullReads==1,
                "P2-03 count="+count+" elapsed ms="+elapsed+" old bytes="+bytes+" fetch="+requests+
                " full="+probe.fullReads+" summary="+probe.summaryReads+" peak KiB="+appPeak+"/"+corePeak);
        }catch(Exception e){check(false,"P2-03 "+problem(e));}
    }
}
