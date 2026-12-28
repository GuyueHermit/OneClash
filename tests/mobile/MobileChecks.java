package app.oneclash;

import android.app.*;
import android.content.*;
import android.net.VpnService;
import android.os.*;
import java.util.*;
import java.util.function.BooleanSupplier;
import java.util.concurrent.TimeUnit;

// Run only in an isolated emulator with the loopback fixture and VPN consent.
// No production build contains this class.
public final class MobileChecks extends Activity {
    private final String origin="http://127.0.0.1:18899/";
    private OneClash app;
    private int checks;
    private static boolean ink(android.graphics.Bitmap mark,int x,int y){
        int color=mark.getPixel(x,y);
        return android.graphics.Color.alpha(color)>245&&android.graphics.Color.red(color)<32;
    }
    private void ok(boolean success,String description){
        if(!success)throw new AssertionError(description);
        android.util.Log.i("OneClashQA","PASS "+description);checks++;
    }
    private void waitFor(BooleanSupplier ready,int seconds)throws Exception{
        long deadline=SystemClock.elapsedRealtime()+seconds*1000L;
        while(!ready.getAsBoolean()){
            if(SystemClock.elapsedRealtime()>deadline)throw new AssertionError("timeout "+app.phase+" "+app.error);
            Thread.sleep(100);
        }
    }
    private void serial(OneClash.Task task)throws Exception{
        app.serial.submit(()->{task.run();return true;}).get(75,TimeUnit.SECONDS);
    }
    @Override protected void onCreate(Bundle args){
        super.onCreate(args);
        if(!"app.oneclash.sandbox".equals(getPackageName())||!Build.HARDWARE.equals("ranchu")){finish();return;}
        Intent allow=VpnService.prepare(this);
        if(allow==null)runChecks();
        else startActivityForResult(allow,8);
    }
    @Override protected void onActivityResult(int req,int result,Intent data){
        super.onActivityResult(req,result,data);
        if(result==RESULT_OK)runChecks();else finish();
    }
    void geoChecks()throws Exception{
        // No real subscription credentials or internet destination is used.
        Profile p=new Profile();
        p.title="Offline Geo";
        StringBuilder input=new StringBuilder("proxies:\n  - {name: Local, type: http, server: 127.0.0.1, port: 18899}\n"+
            "proxy-groups:\n  - {name: Telegram, type: select, proxies: [Local]}\nrules:\n");
        for(int i=0;i<3872;i++)input.append("  - DOMAIN,local").append(i).append(".invalid,REJECT\n");
        input.append("  - GEOIP,telegram,Telegram,no-resolve\n  - GEOSITE,telegram,Telegram\n  - IP-ASN,13335,Telegram,no-resolve\n  - GEOIP,CN,REJECT,no-resolve\n  - MATCH,REJECT\n");
        p.body=input.toString();
        java.io.File work=app.store.dir(p.id,"check"),database=new java.io.File(work,"geoip.metadb");
        try{
            if(!work.mkdirs())throw new AssertionError("fresh GEO test directory");
            try(java.io.FileOutputStream f=new java.io.FileOutputStream(database)){f.write(new byte[]{10,1});}
            Engine.validate(app,p,app.state);
            ok(database.length()>1000000 && p.index.rules.get(3872).equals("GEOIP,telegram,Telegram,no-resolve"),
                "GEOIP telegram at 3872, truncated cache recovered, no rule substitution");
            try(Engine probe=Engine.start(app,p,app.state,null)){
                ok(new java.io.File(app.store.dir(p.id,"probe"),"GeoSite.dat").length()>1000000&&
                   probe.index.nodes.containsKey("Telegram"),"GEO assets in isolated Android probe");
            }
            java.io.File asn=new java.io.File(work,"ASN.mmdb");
            java.nio.file.Files.delete(asn.toPath());
            String node="proxies:\n  - {name: Local, type: http, server: 127.0.0.1, port: 18899}\n";
            p.body=node+"rules:\n  - IP-ASN,13335,Local,no-resolve\n  - SRC-IP-ASN,13335,Local\n  - MATCH,REJECT\n";
            Engine.validate(app,p,app.state);
            ok(asn.length()>1000000,"ASN-only rules on Android");
            java.nio.file.Files.delete(database.toPath());
            p.body=node+"dns:\n  fallback: [127.0.0.2]\nrules:\n  - MATCH,REJECT\n";
            Engine.validate(app,p,app.state);
            ok(database.length()>1000000,"DNS fallback uses offline data without a GEOIP rule");
            p.body="geodata-mode: true\n"+input;
            Engine.validate(app,p,app.state);
            ok(new java.io.File(work,"GeoIP.dat").length()>1000000,"GEOIP DAT and GEOSITE on Android");
            java.io.File main=app.store.dir(p.id,"main");
            if(!main.mkdirs())throw new AssertionError("fresh main home");
            OfflineGeo.ensure(app,main,p.body);
            ok(new java.io.File(main,"geoip.metadb").length()==database.length(),"VPN home receives the same verified public data");
        }finally{app.store.clearCache(p);}
        ok(!app.store.profileDir(p).exists()&&new java.io.File(app.getNoBackupFilesDir(),"geo/geoip.metadb").isFile(),
            "clearing profile cache preserves the read-only GEO seed");
    }
    void runChecks(){new Thread(this::check,"emulator-tests").start();}
    void check(){
        try{
            if(!Build.HARDWARE.equals("ranchu")&&!Build.HARDWARE.equals("goldfish"))
                throw new IllegalArgumentException("emulator only");
            app=(OneClash)getApplication();
            waitFor(()->app.working.isEmpty(),30);
            if(app.failed)throw new IllegalStateException();
            android.graphics.drawable.AdaptiveIconDrawable launcher=(android.graphics.drawable.AdaptiveIconDrawable)
                app.getDrawable(R.mipmap.ic_launcher);
            ok(launcher.getForeground()!=null&&launcher.getBackground()!=null&&
                (Build.VERSION.SDK_INT<33||launcher.getMonochrome()!=null),"adaptive launcher includes the themed icon on Android 13+");
            int[] files={R.drawable.mark_idle,R.drawable.mark_linking,R.drawable.mark};
            int[] hair={0xffa6afe3,0xfffeca32,0xff38efdb};
            for(int i=0;i<files.length;i++){
                android.graphics.Bitmap mark=android.graphics.BitmapFactory.decodeResource(app.getResources(),files[i]);
                ok(mark.getWidth()==256&&mark.getHeight()==256&&mark.getPixel(0,0)==0&&mark.getPixel(128,85)==hair[i],
                    "transparent status mark "+i+" uses the expected hair color");
                ok(mark.getPixel(68,208)==hair[i]&&mark.getPixel(187,208)==hair[i]&&mark.getPixel(128,227)==0,
                    "solid rounded tails and a clear chin on mark "+i);
                if(i==1){
                    ok(ink(mark,102,171)&&ink(mark,153,171)&&!ink(mark,86,171)&&!ink(mark,169,171),
                        "inward chevrons stay clear of the bangs on the linking mark");
                    ok(ink(mark,115,191)&&ink(mark,128,191)&&ink(mark,141,191)&&!ink(mark,128,197)
                        &&ink(mark,110,198)&&ink(mark,146,198),"wide three-crest mouth with lowered corners");
                }
                mark.recycle();
            }
            geoChecks();
            Profile generic=new Profile();
            generic.title="Generic";generic.body=Util.subscription(origin+"generic");
            Engine.validate(app,generic,app.state);
            ok(generic.index.nodes.containsKey("Generic"),"generic Base64 with a leading comment and HTML MIME label");
            ok(Util.subscription(origin+"wrong-mime").startsWith("proxies:"),"accept mislabeled YAML");
            for(String kind:new String[]{"login","challenge"}){
                try{Util.subscription(origin+kind);throw new AssertionError("HTML accepted");}
                catch(Util.Problem e){ok(e.getMessage().contains(kind.equals("login")?"登录页":"安全验证页")&&
                    !e.getMessage().contains("never-echo"),"classify HTML privately "+kind);}
            }
            Profile example=new Profile();
            example.title="Example";example.body=Util.asset(app,"OneVPN.example.yaml");
            example.selected.put("OneVPN","Trojan TLS");
            Engine.validate(app,example,app.state);
            ok(example.index.count==5&&example.index.sets.size()==6&&example.index.nodes.containsKey("Naive QUIC"),
                "OneVPN recommended profile with six rule providers");
            try(Engine probe=Engine.start(app,example,app.state,null)){
                ok(probe.index.nodes.containsKey("Naive HTTPS")&&"Trojan TLS".equals(probe.index.selected("rule")),
                    "OneVPN probe starts with DNS policies and preserves the manual choice");
            }finally{app.store.clearCache(example);}
            ok(!app.store.profileDir(example).exists(),"clean private cache under Android's user storage alias");
            ok(example.index.nodes.get("稳定优先").members.subList(0,2).equals(Arrays.asList("Naive HTTPS","Naive QUIC")),
                "OneVPN fallback tries both Naive transports before other nodes");
            if(app.state.profiles.isEmpty())serial(()->app.add("OneVPN",origin+"a","",true,0));
            for(Profile p:app.state.profiles)if(!p.url.startsWith(origin))throw new IllegalStateException("fixture profiles only");
            if(app.service!=null){app.service.requestStop();waitFor(()->app.service==null,15);}
            ok(app.statusMark()==R.drawable.mark_idle,"offline logo E");
            String first=app.state.profiles.get(0).id;
            String name="手动选择",b="回环节点 B";
            serial(()->{
                app.use(first);
                app.prefs(true,"light",origin+"delay");
                app.choose(name,b);
                if(app.state.profiles.size()<2)app.add("测试订阅 B",origin+"b","",false,0);
            });
            String other=app.state.profiles.get(1).id;
            ok(VpnService.prepare(app)==null,"existing VPN permission retained");
            ok(app.state.active().index.sets.contains("onevpn-domestic"),"DNS references survive import");
            runOnUiThread(()->startForegroundService(new Intent(this,Tunnel.class).setAction(Tunnel.START)));
            waitFor(()->app.online(),55);
            ok(app.statusMark()==R.drawable.mark,"active tunnel uses logo F");
            Engine old=app.connected;
            ok(old.index.selected(app.state.mode).equals(b),"selected B after reloading encrypted state");
            serial(()->app.rules(other,Collections.singletonList("DOMAIN,isolated.example,REJECT")));
            ok(old==app.connected&&app.state.active().rules.isEmpty()&&app.state.profile(other).rules.size()==1,
                "inactive rule edit does not reconnect or affect subscription A");
            serial(()->app.mode("global"));ok("global".equals(old.get("/configs",2500).optString("mode")),"live global mode");
            serial(()->app.mode("rule"));ok("rule".equals(old.get("/configs",2500).optString("mode")),"live rule mode");
            app.measure(Collections.singletonList("回环节点 A"));
            waitFor(()->!app.testing,50);
            ok(app.latency.getOrDefault("回环节点 A",-1)>0,"independent latency test while online");
            app.measure(Arrays.asList("回环节点 A",b));waitFor(()->!app.testing,50);
            ok(app.tested==2&&app.latency.getOrDefault(b,-1)>0&&app.latency.getOrDefault("回环节点 A",-1)>0,"concurrent latency test of A + B");
            ok(old==app.connected&&old.alive()&&b.equals(old.get("/proxies",2500).getJSONObject("proxies").getJSONObject(name).getString("now")),
                "no test changed live core or selection");
            serial(()->app.favorite(b));serial(()->app.refresh(other,false));
            Profile saved=app.state.profile(other);
            boolean unavailable=false;
            try{serial(()->app.edit(other,saved.title,origin+"unavailable",saved.hours));}
            catch(java.util.concurrent.ExecutionException e){
                unavailable=e.getCause() instanceof Util.Problem&&e.getCause().getMessage().contains("503");
            }
            ok(unavailable&&app.store.load().profile(other).url.equals(saved.url)&&app.state.profile(other).body.equals(saved.body)
                &&app.connected==old&&old.alive(),"HTTP 503 preserves subscription, saved URL and live VPN");
            Store.State loaded=app.store.load();
            ok(loaded.active().favorites.contains(b)&&loaded.active().selected.get(name).equals(b)&&
                loaded.profile(other).rules.get(0).contains("isolated")&&loaded.profile(other).index.sets.contains("alternate-set"),
                "subscription-scoped overrides, favorites, manual choices and refresh");
            serial(()->app.favorite(b));
            // Simulate an engine exit, not a user's disconnect.
            old.close();
            waitFor(()->app.statusMark()==R.drawable.mark_linking,15);
            ok(!app.online(),"tunnel recovery uses the yellow linking mark");
            waitFor(()->app.connected!=old&&app.online(),35);
            ok(app.connected.index.selected("rule").equals(b),"foreground VPN recovers child failure with the same choice");
            app.service.requestStop();
            waitFor(()->app.service==null&&app.connected==null,10);Thread.sleep(3200);
            ok(app.service==null&&app.connected==null&&app.statusMark()==R.drawable.mark_idle,
                "manual stop restores E and prevents reconnect");
            serial(()->{app.use(other);app.use(first);app.prefs(true,"light",Util.TEST_URL);});
            ok(app.state.active().index.sets.contains("onevpn-domestic")&&app.state.active().rules.isEmpty(),"switching twice restores A rules");
            android.util.Log.i("OneClashQA","SUCCESS "+checks+" Android checks");
        }catch(Throwable e){android.util.Log.e("OneClashQA","FAILED",e);}
        finally{if(app!=null&&app.service!=null)app.service.requestStop();runOnUiThread(this::finish);}
    }
}
