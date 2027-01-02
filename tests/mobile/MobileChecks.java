package app.oneclash;

import android.app.*;
import android.content.*;
import android.content.pm.PackageInfo;
import android.content.pm.PackageInstaller;
import android.content.pm.PackageManager;
import android.net.VpnService;
import android.os.*;
import org.json.JSONArray;
import org.json.JSONObject;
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
    static void uidSafety()throws Exception{
        JSONObject only=Util.object("mode","rule","rules",new JSONArray().put("DOMAIN,uid.invalid,DIRECT").put("MATCH,DIRECT"));
        VpnSafety.check(only,false);
        if(VpnSafety.process("MATCH,UID")||VpnSafety.process("DOMAIN-KEYWORD,UID,DIRECT")||
            VpnSafety.process("DOMAIN-REGEX,(UID,abc),DIRECT"))throw new AssertionError("UID in a name");
        for(String rule:Arrays.asList("UID,1001,OneVPN","AND,((NETWORK,TCP),(UID,1000-2000)),OneVPN",
            "SUB-RULE,(NOT,((UID,42))),child")){
            JSONObject conflict=Util.object("mode","rule","rules",new JSONArray().put(rule).put("MATCH,DIRECT"));
            try{VpnSafety.check(conflict,false);throw new AssertionError("unresolved "+rule);}
            catch(Util.Problem refusal){if(!VpnSafety.PROCESS.equals(refusal.getMessage()))throw refusal;}
        }
        JSONArray rows=new JSONArray().put("UID,1100-1200,REJECT");
        if(!VpnSafety.processRules(Util.object("sub-rules",Util.object("child",rows)))||
            !VpnSafety.processRules(Util.object("rule-providers",Util.object("set",Util.object("behavior","classical","payload",rows))))||
            !VpnSafety.processFile("yaml",Util.bytes("payload:\n- UID,1000-2000\n"))||
            !VpnSafety.processFile("text",Util.bytes("\uFEFFUID,1001\n"))||
            VpnSafety.processFile("text",Util.bytes("# UID,1001\nDOMAIN,uid.invalid\n")))throw new AssertionError("UID in classical rules");
    }
    private void processSafety()throws Exception{
        uidSafety();
        String text="PROCESS-NAME,steam.exe,OneVPN";
        org.json.JSONObject plan=Util.object("mode","rule","dns",Util.object("enhanced-mode","redir-host"),
            "rules",new org.json.JSONArray().put(text));
        String original=plan.toString();
        boolean denied=false;
        try{VpnSafety.check(plan,false);}catch(Util.Problem refusal){denied=VpnSafety.PROCESS.equals(refusal.getMessage());}
        ok(denied&&plan.toString().equals(original),"S06 refuse incomplete PROCESS-only plan without editing the original rule");
        VpnSafety.check(plan,true);
        org.json.JSONObject safe=Util.object("mode","rule","dns",Util.object("enhanced-mode","redir-host"),
            "rules",new org.json.JSONArray().put(text).put("PROCESS-PATH,/opt/steam/client,DIRECT")
                .put("DOMAIN-SUFFIX,cn,DIRECT").put("RULE-SET,onevpn-geosite-cn,DIRECT")
                .put("RULE-SET,onevpn-geoip-cn,DIRECT").put("MATCH,OneVPN"));
        String originalSafe=safe.toString();
        org.json.JSONArray filtered=VpnSafety.guarded(safe);
        org.json.JSONArray expected=new org.json.JSONArray().put("DOMAIN-SUFFIX,cn,DIRECT")
            .put("RULE-SET,onevpn-geosite-cn,DIRECT").put("RULE-SET,onevpn-geoip-cn,DIRECT").put("MATCH,OneVPN");
        ok(filtered!=null&&filtered.toString().equals(expected.toString())&&safe.toString().equals(originalSafe),
            "Android skips simple desktop process rules, preserves rule order and leaves the subscription untouched");
        VpnSafety.check(safe,false);
        org.json.JSONObject steamReject=Util.object("mode","rule","rules",
            new org.json.JSONArray().put("PROCESS-NAME,steam.exe,REJECT")
                .put("PROCESS-PATH,/opt/steam/client,DIRECT").put("DOMAIN-SUFFIX,cn,DIRECT").put("MATCH,OneVPN"));
        org.json.JSONArray steamRejectFiltered=VpnSafety.guarded(steamReject);
        ok(steamRejectFiltered!=null&&steamRejectFiltered.toString().equals(
            new org.json.JSONArray().put("DOMAIN-SUFFIX,cn,DIRECT").put("MATCH,OneVPN").toString()),
            "S06 dotted desktop steam.exe with REJECT remains a confirmed desktop rule");
        org.json.JSONArray block=new org.json.JSONArray()
            .put("RULE-SET,onevpn-steam-download,DIRECT").put("RULE-SET,onevpn-steam,OneVPN")
            .put("PROCESS-NAME,steam.exe,OneVPN").put("PROCESS-NAME,steamwebhelper.exe,OneVPN")
            .put("PROCESS-NAME,steam,OneVPN").put("PROCESS-NAME,steamwebhelper,OneVPN")
            .put("PROCESS-NAME,steam_osx,OneVPN")
            .put("DOMAIN-SUFFIX,cn,DIRECT").put("RULE-SET,onevpn-geosite-cn,DIRECT").put("MATCH,OneVPN");
        org.json.JSONObject blockPlan=Util.object("mode","rule","rules",block);
        org.json.JSONArray blockFiltered=VpnSafety.guarded(blockPlan);
        org.json.JSONArray expectedBlock=new org.json.JSONArray().put("RULE-SET,onevpn-steam-download,DIRECT")
            .put("RULE-SET,onevpn-steam,OneVPN").put("DOMAIN-SUFFIX,cn,DIRECT")
            .put("RULE-SET,onevpn-geosite-cn,DIRECT").put("MATCH,OneVPN");
        ok(blockFiltered!=null&&blockFiltered.toString().equals(expectedBlock.toString()),
            "S06 exact desktop Steam subscription block stays confirmed and other rules keep order");
        for(String action:new String[]{"REJECT","OneVPN"}){
            org.json.JSONObject app=Util.object("mode","rule",
                "dns",Util.object("enhanced-mode","redir-host"),
                "rules",new org.json.JSONArray().put("PROCESS-NAME,com.example.app,"+action).put("MATCH,DIRECT"));
            String appOriginal=app.toString();
            boolean appRefused=false;
            try{VpnSafety.check(app,false);}catch(Util.Problem refusal){appRefused=VpnSafety.PROCESS.equals(refusal.getMessage());}
            ok(VpnSafety.guarded(app)==null&&appRefused&&app.toString().equals(appOriginal),
                "S06 unverified Android app "+action+" policy pauses rule mode instead of leaving only MATCH,DIRECT");
            Profile profile=new Profile();
            profile.body="proxies:\n  - {name: node, type: socks5, server: 127.0.0.1, port: 1080}\n"+
                "proxy-groups:\n  - {name: OneVPN, type: select, proxies: [node]}\n"+
                "rules:\n  - PROCESS-NAME,com.example.app,"+action+"\n  - MATCH,DIRECT\n";
            Config.Index appIndex=Config.index(profile);
            boolean modeRefused=false;
            try{VpnSafety.checkMode("rule",appIndex.processRules&&!appIndex.guarded,false);}
            catch(Util.Problem refusal){modeRefused=VpnSafety.PROCESS.equals(refusal.getMessage());}
            ok(appIndex.processRules&&!appIndex.guarded&&modeRefused,
                "S06 index and online rule switch keep unverified app "+action+" policy unguarded");
        }
        for(String appPath:new String[]{"/data/app/com.example.app/base.apk","/data/user/0/com.example.app/files/x"}){
            org.json.JSONObject pathPlan=Util.object("mode","rule","rules",
                new org.json.JSONArray().put("PROCESS-PATH,"+appPath+",OneVPN").put("MATCH,DIRECT"));
            boolean pathRefused=false;
            try{VpnSafety.check(pathPlan,false);}catch(Util.Problem refusal){pathRefused=VpnSafety.PROCESS.equals(refusal.getMessage());}
            ok(VpnSafety.guarded(pathPlan)==null&&pathRefused,
                "S06 unverified Android app path pauses rule mode: "+appPath);
        }
        Profile desktopProfile=new Profile();
        desktopProfile.body="proxies:\n  - {name: node, type: socks5, server: 127.0.0.1, port: 1080}\n"+
            "proxy-groups:\n  - {name: OneVPN, type: select, proxies: [node]}\n"+
            "rules:\n  - PROCESS-NAME,steam.exe,OneVPN\n  - PROCESS-PATH,/opt/steam/client,DIRECT\n"+
            "  - DOMAIN-SUFFIX,cn,DIRECT\n  - MATCH,OneVPN\n";
        Config.Index desktop=Config.index(desktopProfile);
        VpnSafety.checkMode("rule",desktop.processRules&&!desktop.guarded,false);
        ok(desktop.processRules&&desktop.guarded,
            "S06 index keeps confirmed desktop rules guarded so online rule mode stays available");
        for(String unsupported:new String[]{"PROCESS-NAME-REGEX,^steam$,OneVPN","PROCESS-PATH-WILDCARD,/opt/*,OneVPN",
            "PROCESS-NAME,steam.exe,OneVPN,no-resolve"}){
            org.json.JSONObject negative=Util.object("mode","rule","rules",
                new org.json.JSONArray().put(unsupported).put("MATCH,OneVPN"));
            boolean refused=false;
            try{VpnSafety.check(negative,false);}catch(Util.Problem refusal){refused=VpnSafety.PROCESS.equals(refusal.getMessage());}
            ok(refused,"unsupported process rule remains fail-closed: "+unsupported);
        }
        org.json.JSONObject nested=Util.object("mode","rule",
            "rules",new org.json.JSONArray().put("RULE-SET,child,OneVPN").put("MATCH,OneVPN"),
            "sub-rules",Util.object("child",new org.json.JSONArray().put("PROCESS-NAME,steam.exe,OneVPN")));
        String nestedOriginal=nested.toString();
        boolean nestedRefused=false;
        try{VpnSafety.check(nested,false);}catch(Util.Problem refusal){nestedRefused=VpnSafety.PROCESS.equals(refusal.getMessage());}
        ok(nestedRefused&&nested.toString().equals(nestedOriginal),"nested process dependency stays fail-closed without editing the source");
        org.json.JSONObject provider=Util.object("mode","rule",
            "rules",new org.json.JSONArray().put("RULE-SET,classical,OneVPN").put("MATCH,OneVPN"),
            "rule-providers",Util.object("classical",Util.object("behavior","classical",
                "payload",new org.json.JSONArray().put("PROCESS-PATH,/opt/steam/client"))));
        boolean providerRefused=false;
        try{VpnSafety.check(provider,false);}catch(Util.Problem refusal){providerRefused=VpnSafety.PROCESS.equals(refusal.getMessage());}
        ok(providerRefused,"classical rule-provider process dependency stays fail-closed");
        VpnSafety.check(plan.put("mode","global"),false);
        VpnSafety.check(plan.put("mode","direct"),false);
        VpnSafety.checkMode("rule",false,false);
        ok(!VpnSafety.process("DOMAIN,PROCESS-NAME,DIRECT")&&!VpnSafety.process("MATCH,PROCESS-PATH"),
            "S06 non-process names, global, explicit direct and independent rules remain available");
        for(String kind:new String[]{"NAME","PATH","NAME-REGEX","PATH-REGEX","NAME-WILDCARD","PATH-WILDCARD"}){
            String row="and,((NETWORK,TCP),( process-"+kind+" ,abc)),REJECT";
            ok(VpnSafety.process(row),"S06 logical process dependency "+kind);
        }
        org.json.JSONArray rules=new org.json.JSONArray().put(text);
        ok(VpnSafety.processRules(Util.object("sub-rules",Util.object("child",rules)))&&
            VpnSafety.processRules(Util.object("rule-providers",Util.object("set",Util.object("behavior","classical","payload",rules)))),
            "S06 inline and sub-rule process dependencies");
        byte[] yaml=Util.bytes("payload:\n  - \"PRO\\u0043ESS-PATH,temporary\"\n");
        ok(VpnSafety.processFile("yaml",yaml)&&VpnSafety.processFile("text",Util.bytes("# name\n PROCESS-NAME,abc\n"))&&
            !VpnSafety.processFile("mrs",yaml)&&!VpnSafety.processFile("text",Util.bytes("# PROCESS-NAME,abc\nDOMAIN,abc")),
            "S06 inspect classical rules, retain opaque binary bytes");
        denied=false;
        try{VpnSafety.checkMode("rule",true,false);}catch(Util.Problem refusal){denied=VpnSafety.PROCESS.equals(refusal.getMessage());}
        ok(denied,"S06 hot switch cannot enable rules requiring process identity");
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
    // Returning from the real node page may recreate the stopped test
    // Activity under memory pressure. Do not start a second trial or stop
    // the first one's VPN from the recreated screen.
    private static volatile String loadRun;
    private static volatile MobileChecks loadScreen;
    static MobileChecks loadScreen(String run){
        MobileChecks window=loadScreen;
        if(window==null||!run.equals(loadRun))throw new IllegalStateException("missing load activity");
        return window;
    }
    @Override protected void onDestroy(){
        if(loadScreen==this)loadScreen=null;
        super.onDestroy();
    }
    @Override protected void onCreate(Bundle args){
        super.onCreate(args);
        if(!"app.oneclash.sandbox".equals(getPackageName())||!Build.HARDWARE.equals("ranchu")){finish();return;}
        String load=getIntent().getStringExtra("load");
        if(load!=null){
            if(!load.matches("[0-9a-f]{32}")){finish();return;}
            loadScreen=this;
            if(load.equals(loadRun))return;
            if(args!=null||loadRun!=null){finish();return;}
            loadRun=load;
        }
        Intent allow=VpnService.prepare(this);
        if(allow==null)runChecks();
        else startActivityForResult(allow,8);
    }
    @Override protected void onActivityResult(int req,int result,Intent data){
        super.onActivityResult(req,result,data);
        if(result==RESULT_OK)runChecks();else finish();
    }
    private boolean pinned(Engine runtime,String group,String key)throws Exception{
        org.json.JSONObject result=runtime.get("/proxies/"+android.net.Uri.encode(group),2500);
        return "Selector".equalsIgnoreCase(result.getString("type"))&&key.equals(result.getString("now"))&&
            result.getJSONArray("all").length()==1&&key.equals(result.getJSONArray("all").getString(0));
    }
    private boolean automatic(Engine runtime,String group)throws Exception{
        org.json.JSONObject result=runtime.get("/proxies/"+android.net.Uri.encode(group),2500);
        return ("Fast".equals(group)?"URLTest":"Fallback").equalsIgnoreCase(result.getString("type"))&&
            result.getJSONArray("all").length()>1&&!runtime.graph.fixed.containsKey(group);
    }
    void storageChecks(String name,String previous,Engine live)throws Exception{
        serial(()->{
            Store original=app.store;
            java.io.File block=java.io.File.createTempFile("storage-", ".block",getCacheDir());
            try{
                app.store=new Store(new ContextWrapper(app){
                    @Override public java.io.File getNoBackupFilesDir(){return block;}
                });
                try{app.choose(name,"回环节点 A");throw new AssertionError("choice write should fail");}
                catch(java.io.IOException expected){}
                ok(app.connected==live && previous.equals(live.index.selected("rule")) &&
                    previous.equals(app.state.active().selected.get(name)) &&
                    previous.equals(live.get("/proxies/"+android.net.Uri.encode(name),2500).optString("now")),
                    "failed storage write rolls back a live Android node switch");
                try{app.choose("Fast","");throw new AssertionError("reset write should fail");}
                catch(java.io.IOException expected){}
                ok(pinned(live,"Fast",previous)&&
                    previous.equals(app.state.active().selected.get("Fast")),"rollback restores the previous automatic-group pin");
                try{app.choose("Backup",previous);throw new AssertionError("pin write should fail");}
                catch(java.io.IOException expected){}
                ok(automatic(live,"Backup")&&
                    !app.state.active().selected.containsKey("Backup"),"rollback restores automatic selection, not the transient winner");
                try{app.mode("global");throw new AssertionError("mode write should fail");}
                catch(java.io.IOException expected){}
                ok(app.connected==live && "rule".equals(app.state.mode) &&
                    "rule".equals(live.get("/configs",2500).optString("mode")),
                    "failed storage write rolls back a live Android routing change");
            }finally{app.store=original;block.delete();}
            Store.State saved=app.store.load();
            ok("rule".equals(saved.mode)&&previous.equals(saved.active().selected.get(name)),
                "failed Android edits keep the prior encrypted settings intact");
        });
    }
    private void routingChecks()throws Exception{
        Profile p=new Profile();
        p.body="proxy-providers:\n  测试来源:\n    type: inline\n    payload:\n"+
            "      - {name: 集合节点 A, type: http, server: 127.0.0.1, port: 18901}\n"+
            "proxy-groups:\n  - {name: Main, type: select, use: [测试来源]}\n";
        p.selected.put("GLOBAL","Removed");
        Store.State settings=new Store.State();settings.mode="global";
        org.json.JSONArray groups=new org.json.JSONObject(Config.build(p,settings,0,"",true,NetworkPath.DUAL)).getJSONArray("proxy-groups");
        ok(groups.length()==2&&"GLOBAL".equals(groups.getJSONObject(1).getString("name"))&&
            "REJECT".equals(groups.getJSONObject(1).getJSONArray("proxies").getString(0)),"global startup blocks until selection has been restored");
        try{
            try{Engine.validate(app,p,settings);throw new AssertionError("removed provider GLOBAL accepted");}
            catch(Util.Problem expected){ok(expected.getMessage().contains("手选"),"a missing provider GLOBAL cannot expose a route");}
            p.selected.put("GLOBAL","Main");
            Engine.validate(app,p,settings);
            try(Engine probe=Engine.start(app,p,settings,null)){
                String member="⟦测试来源⟧ 集合节点 A";
                ok("测试来源".equals(probe.index.nodes.get(member).provider)&&probe.delay(member,origin+"delay")>0,
                    "provider nodes use their own encoded health-check endpoint");
                ok("Main".equals(probe.get("/proxies/GLOBAL",2500).getString("now"))&&member.equals(probe.index.selected("global")),
                    "an explicitly chosen provider-backed primary group still routes normally");
            }
            p.selected.put("GLOBAL","DIRECT");
            try(Engine probe=Engine.start(app,p,settings,null)){
                ok("DIRECT".equals(probe.get("/proxies/GLOBAL",2500).getString("now")),"explicit GLOBAL DIRECT is preserved");
            }
            p.body="proxies: [{name: A, type: http, server: 127.0.0.1, port: 18901}]\n"+
                "proxy-groups:\n  - {name: Main, type: select, proxies: [A]}\n"+
                "  - {name: GLOBAL, type: select, proxies: [DIRECT]}\n";
            p.selected.put("GLOBAL","Removed");
            groups=new org.json.JSONObject(Config.build(p,settings,0,"",true,NetworkPath.DUAL)).getJSONArray("proxy-groups");
            ok(groups.length()==2,"a static subscription GLOBAL has no duplicate group");
            try{Engine.validate(app,p,settings);throw new AssertionError("stale global route became DIRECT");}
            catch(Util.Problem expected){ok(expected.getMessage().contains("手选"),"no implicit DIRECT when every proxy is gone");}
            p.body="proxies:\n  - {name: A, type: http, server: 127.0.0.1, port: 18901}\n"+
                "proxy-groups:\n  - {name: Main, type: select, proxies: [DIRECT, A]}\n";
            p.selected.put("GLOBAL","Main");p.selected.put("Main","Gone");
            try{Engine.validate(app,p,settings);throw new AssertionError("stale nested route accepted");}
            catch(Util.Problem expected){ok(expected.getMessage().contains("手选")&&"Gone".equals(p.selected.get("Main")),
                "deleted nested selection stays blocked offline until reselected");}
            p.body="proxy-providers:\n  feed: {type: http, url: '"+origin+"provider'}\n"+
                "proxy-groups:\n  - {name: Main, type: select, use: [feed]}\n";
            p.selected.clear();ProviderFiles.capture(app,p,new Util.Request(),true);Engine.validate(app,p,settings);
            try(Engine probe=Engine.start(app,p,settings,null)){
                ok(probe.delay("⟦feed⟧ FirstProvider",origin+"delay")>0,"wait for HTTP provider on first uncached probe");
            }
        }finally{app.store.clearCache(p);}
    }
    void geoChecks()throws Exception{
        ok(!OfflineGeo.required("type: fallback\nempty-fallback: REJECT\nrule-providers: {onevpn-geoip-cn: {behavior: ipcidr}}\n"+
            "rules:\n- RULE-SET,onevpn-geosite-cn,DIRECT\n")&&OfflineGeo.required("dns: {fallback: [1.1.1.1]}")&&
            OfflineGeo.required("rule-providers: {test: {behavior: classical}}")&&OfflineGeo.required("SRC-GEOIP,CN,DIRECT"),
            "only GEO rules, classical providers and DNS fallback need databases");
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
            OfflineGeo.ensure(app,work,p.body);Engine.validate(app,p,app.state);
            ok(database.length()>1000000 && p.index.rules.get(3872).equals("GEOIP,telegram,Telegram,no-resolve"),
                "GEOIP telegram at 3872, truncated cache recovered, no rule substitution");
            try(Engine probe=Engine.start(app,p,app.state,null)){
                ok(new java.io.File(probe.files.home,"GeoSite.dat").length()>1000000&&
                   probe.index.nodes.containsKey("Telegram"),"GEO assets in isolated Android probe");
            }
            java.io.File asn=new java.io.File(work,"ASN.mmdb");
            java.nio.file.Files.delete(asn.toPath());
            String node="proxies:\n  - {name: Local, type: http, server: 127.0.0.1, port: 18899}\n";
            p.body=node+"rules:\n  - IP-ASN,13335,Local,no-resolve\n  - SRC-IP-ASN,13335,Local\n  - MATCH,REJECT\n";
            OfflineGeo.ensure(app,work,p.body);Engine.validate(app,p,app.state);
            ok(asn.length()>1000000,"ASN-only rules on Android");
            java.nio.file.Files.delete(database.toPath());
            p.body=node+"dns:\n  fallback: [127.0.0.2]\nrules:\n  - MATCH,REJECT\n";
            OfflineGeo.ensure(app,work,p.body);Engine.validate(app,p,app.state);
            ok(database.length()>1000000,"DNS fallback uses offline data without a GEOIP rule");
            p.body="geodata-mode: true\n"+input;
            OfflineGeo.ensure(app,work,p.body);Engine.validate(app,p,app.state);
            ok(new java.io.File(work,"GeoIP.dat").length()>1000000,"GEOIP DAT and GEOSITE on Android");
            java.io.File main=app.store.dir(p.id,"main");
            if(!main.mkdirs())throw new AssertionError("fresh main home");
            OfflineGeo.ensure(app,main,p.body);
            ok(new java.io.File(main,"geoip.metadb").length()==database.length(),"VPN home receives the same verified public data");
        }finally{app.store.clearCache(p);}
        ok(!app.store.profileDir(p).exists()&&new java.io.File(app.getNoBackupFilesDir(),"geo/geoip.metadb").isFile(),
            "clearing profile cache preserves the read-only GEO seed");
    }
    private org.json.JSONObject readReply(String json)throws Exception{
        return ControlReply.read("GET",new java.io.ByteArrayInputStream(Util.bytes(json)));
    }
    private void controlChecks()throws Exception{
        ok(CoreInstall.validTag("v1.19.36")&&!CoreInstall.validTag("v1.19.36-rc")&&!CoreInstall.validTag("../x"),
            "T02 official release tags only");
        EngineInstall seed=EngineInstall.verify(app);
        ok(seed.sha.equals(new org.json.JSONObject(CoreFiles.asset(app,"official.json")).getJSONObject("Android")
            .getJSONObject(seed.abi).getString("Executable")),"T02 factory image is the official attachment's executable");
        String api="https://api.github.com/repos/MetaCubeX/mihomo/releases/";
        String web="https://github.com/MetaCubeX/mihomo/releases/";
        String abi=CoreInstall.preferredAbi(), tag=FactoryBuild.TAG;
        JSONObject pin=new JSONObject(CoreFiles.asset(app,"official.json")).getJSONObject("Android").getJSONObject(abi);
        String name="mihomo-android-"+(abi.equals("x86_64")?"amd64":abi.equals("arm64-v8a")?"arm64-v8":"armv7")+"-"+tag+".gz";
        JSONObject file=new JSONObject().put("id",9).put("state","uploaded").put("size",pin.getLong("Size")).put("name",name)
            .put("url",api+"assets/9").put("browser_download_url",web+"download/"+tag+"/"+name).put("digest","sha256:"+pin.getString("Sha256"));
        JSONObject release=new JSONObject().put("tag_name",tag).put("id",8).put("draft",false).put("prerelease",false)
            .put("url",api+"8").put("html_url",web+"tag/"+tag).put("assets",new JSONArray().put(file));
        CoreInstall.Offer official=new CoreInstall.Offer(release,tag);
        for(int i=0;i<6;i++){
            JSONObject changed=new JSONObject(release.toString());
            JSONObject entry=changed.getJSONArray("assets").getJSONObject(0);
            if(i==0)changed.put("prerelease",true);
            if(i==1)entry.put("digest","sha256:deadbeef");
            if(i==2)entry.put("browser_download_url","https://example.invalid/"+name);
            if(i==3)changed.getJSONArray("assets").put(entry);
            if(i==5)entry.put("digest","sha256:"+seed.sha);
            try{
                CoreInstall.Offer other=new CoreInstall.Offer(changed,i==4?"v0.0.1":tag);
                if(i==5)other.bind(app);
                throw new AssertionError("untrusted release accepted");
            }
            catch(Util.Problem expected){}
        }
        ok(official.hash.equals(pin.getString("Sha256"))&&official.asset.equals(name)&&official.bind(app),"T02 reject mismatched, duplicate and unofficial assets");
        for(String input:new String[]{"","null","[]","1","{","{}{}","{\"a\":1,\"\\u0061\":1}","{\"a\":{\"b\":null,\"b\":1}}"}){
            try{readReply(input);throw new AssertionError("invalid read accepted");}
            catch(Util.Problem expected){}
        }
        ok(true,"T03 controller rejects empty, duplicate and malformed responses");
        for(int code:new int[]{204,206,301,400,401,408,429,504}){
            try{ControlReply.status("GET",code);throw new AssertionError("invalid read status accepted");}
            catch(Util.Problem expected){}
        }
        ControlReply.status("PATCH",204);
        ok(ControlReply.read("DELETE",new java.io.ByteArrayInputStream(new byte[0])).length()==0,
            "T03 GET requires 200 and empty action replies remain valid");
        String state="{\"mode\":\"rule\",\"mixed-port\":0,\"port\":0,\"socks-port\":0,\"redir-port\":0,\"tproxy-port\":0,"+
            "\"allow-lan\":false,\"tun\":{\"enable\":false},\"future\":[null,{},0.25]}";
        ok("rule".equals(ControlReply.gatedMode(readReply(state))),"T03 closed gates with optional future fields");
        for(String field:new String[]{"mode","mixed-port","port","socks-port","redir-port","tproxy-port","allow-lan","tun","enable"}){
            try{ControlReply.gatedMode(readReply(state.replace("\""+field+"\"","\"new\"")));throw new AssertionError("missing "+field);}
            catch(Util.Problem expected){}
        }
        try{ControlReply.gatedMode(readReply(state.replace(":false",":\"false\"")));throw new AssertionError("coerced Boolean");}
        catch(Util.Problem expected){}
        ok(true,"T03 missing listener or coerced Boolean blocks VPN");
        ok(ControlReply.single(readReply("{\"now\":\"123\",\"all\":[\"123\"]}"),"123")&&
            !ControlReply.single(readReply("{\"now\":123,\"all\":[\"123\"]}"),"123")&&
            !ControlReply.single(readReply("{\"now\":\"123\",\"all\":[123]}"),"123")&&
            !ControlReply.single(readReply("{\"now\":\"123\",\"all\":[\"x\",\"123\"]}"),"123"),
            "T03 numeric names require exact strings and a single selected member");
        String totals="{\"downloadTotal\":0,\"uploadTotal\":0,\"connections\":null,\"new\":{}}";
        for(String invalid:new String[]{"\"0\"","0.1","0e0","-1","null","false","9223372036854775808"}){
            try{ControlReply.gatedMode(readReply(state.replace("\"port\":0","\"port\":"+invalid)));throw new AssertionError("unsafe port "+invalid);}
            catch(Util.Problem expected){}
            try{ControlReply.totals(readReply(totals.replace("\"uploadTotal\":0","\"uploadTotal\":"+invalid)));throw new AssertionError("unsafe count "+invalid);}
            catch(Util.Problem expected){}
        }
        for(String data:new String[]{totals.replace("connections","missing"),totals.replace("null","{}")}){
            try{ControlReply.totals(readReply(data));throw new AssertionError("missing connections");}
            catch(Util.Problem expected){}
        }
        ok(ControlReply.totals(readReply(totals)).isNull("connections")&&
            ExactJson.count(readReply("{\"n\":9223372036854775807}"),"n")==Long.MAX_VALUE,
            "T03 integer precision, optional fields and null connection list");
    }
    private void manifestChecks()throws Exception{
        controlChecks();
        String actual=Util.version(app);
        Updates.Release cached=new Updates.Release("0.0.1","","","",1);
        ok(!cached.newer(app)&&cached.currentNotice(app).contains(actual)&&!cached.currentNotice(app).contains("最新"),
            "a stale feed does not present the older version as current");
        Updates.Release same=new Updates.Release(actual,"","","",1);
        ok(!same.newer(app)&&same.currentNotice(app).endsWith(actual),"an equal version identifies the current build");
        Util.Request first=new Util.Request(),next=new Util.Request();
        app.download=next;
        try{
            app.stopUpdate(first);
            ok(!next.stopped(),"a stale button cannot cancel a later update");
            app.stopUpdate(next);
            ok(next.stopped(),"current update can be cancelled while the VPN remains controllable");
        }finally{app.download=null;}
        final int[] hits={0};
        Util.Request call=new Util.Request();
        byte[] reply=UpdateTransfer.manifest(offset->{
            if(++hits[0]==1)throw new java.net.SocketException();
            return Util.open(origin+(hits[0]==2?"download-cut":"bad-profile"),"Test",false,offset,null,call);
        },call);
        ok(hits[0]==3&&Util.text(reply).equals("proxies: []"),"reset and truncated manifest restart from the beginning");
        hits[0]=0;
        try{UpdateTransfer.manifest(offset->{hits[0]++;throw new java.io.EOFException();},call);
            throw new AssertionError("empty manifest accepted");}
        catch(Util.Problem e){ok(hits[0]==3,"no more than two manifest retries");}
        hits[0]=0;
        try{UpdateTransfer.manifest(offset->{hits[0]++;throw new Util.Problem("denied");},call);
            throw new AssertionError("refusal accepted");}
        catch(Util.Problem e){ok(hits[0]==1,"explicit denial stops without retry");}
        try{UpdateTransfer.manifest(offset->{hits[0]++;throw new javax.net.ssl.SSLHandshakeException("rejected");},call);
            throw new AssertionError("untrusted peer accepted");}
        catch(javax.net.ssl.SSLHandshakeException e){ok(hits[0]==2,"TLS refusal is not retried");}
        try{UpdateTransfer.manifest(offset->{hits[0]++;call.stop();throw new java.io.EOFException();},call);
            throw new AssertionError("ignored cancellation");}
        catch(java.io.InterruptedIOException e){ok(hits[0]==3,"cancel prevents any subsequent manifest transfer");}
        try{Updates.parse(app,Util.bytes(" <html>private</html>"));throw new AssertionError("HTML accepted");}
        catch(Util.Problem e){ok(e.getMessage().contains("网页")&&!e.getMessage().contains("private"),"identify HTML without echoing it");}
        try{Updates.parse(app,Util.bytes("{}"));throw new AssertionError("incomplete feed accepted");}
        catch(Util.Problem e){ok(e.getMessage().contains("格式异常"),"a malformed update manifest cannot launch a download");}
        String signature=android.util.Base64.encodeToString(new byte[256],android.util.Base64.NO_WRAP);
        String body="{\"payload\":\"e30=\",\"signature\":\""+signature+"\"}";
        try{Updates.parse(app,Util.bytes(body));throw new AssertionError("unsigned manifest accepted");}
        catch(Util.Problem|java.security.SignatureException e){ok(true,"require a valid signature before reading release metadata");}
        java.io.File scratch=java.io.File.createTempFile("oc-update-",".part.apk",app.getCacheDir());
        java.io.File keep=java.io.File.createTempFile("oc-other-",".part.apk",app.getCacheDir());
        try{
            Updates.tidy(app);
            ok(!scratch.exists()&&keep.exists(),"only abandoned update partials are removed");
        }finally{scratch.delete();keep.delete();}
        cacheChecks(body);
        byte[] packageData=Util.bytes("test-package");
        String sha=Util.hex(java.security.MessageDigest.getInstance("SHA-256").digest(packageData));
        Updates.Release expected=new Updates.Release("2.0.0","","test.apk",sha,packageData.length);
        java.io.ByteArrayOutputStream output=new java.io.ByteArrayOutputStream();
        Updates.copyForInstall(new java.io.ByteArrayInputStream(packageData),output,expected);
        ok(Arrays.equals(packageData,output.toByteArray()),"transfer exact verified bytes to installer");
        for(byte[] bad:new byte[][]{new byte[packageData.length],Arrays.copyOf(packageData,4),Arrays.copyOf(packageData,24)}){
            try{
                Updates.copyForInstall(new java.io.ByteArrayInputStream(bad),new java.io.ByteArrayOutputStream(),expected);
                throw new AssertionError("installer accepted changed input");
            }catch(Util.Problem rejected){ok(true,"block changed staging bytes of length "+bad.length);}
        }
    }
    private void componentTransferChecks(Context isolated,Updates.Release release)throws Exception{
        java.io.File part=java.io.File.createTempFile("core-",".part.apk",isolated.getCacheDir());
        java.io.File keep=java.io.File.createTempFile("core-user-",".part.apk",isolated.getCacheDir());
        java.io.File link=new java.io.File(isolated.getCacheDir(),"core-41234.part.apk");
        CoreInstall.Transfer first=CoreInstall.begin(app,"准备");
        try{
            java.nio.file.Files.createSymbolicLink(link.toPath(),keep.toPath());
            CoreInstall.tidy(isolated);
            first.report(UpdateTransfer.status(5,10,0));
            ok(part.exists()&&CoreInstall.active()==first&&first.status().contains("50%"),
                "component progress retains an active APK and its transfer identity");
            java.io.ByteArrayOutputStream target=new java.io.ByteArrayOutputStream();
            java.io.ByteArrayInputStream source=new java.io.ByteArrayInputStream(new byte[4]){
                @Override public int read(byte[] data,int off,int len){first.stop();return super.read(data,off,len);}
            };
            try{Updates.copyForInstall(source,target,release,first.call);throw new AssertionError("cancelled component copied");}
            catch(java.io.InterruptedIOException expected){ok(target.size()==0,"cancelled copy cannot enter the system installer");}
            try{first.handOff();throw new AssertionError("cancelled component submitted");}
            catch(java.io.InterruptedIOException expected){ok(true,"cancellation wins before handoff");}
            first.finish();
            CoreInstall.Transfer next=CoreInstall.begin(app,"核验");
            try{
                first.stop();
                ok(CoreInstall.active()==next&&!next.call.stopped(),"stale component cancellation leaves the next transfer running");
                next.handOff();next.stop();
                ok(!next.call.stopped()&&!next.canStop(),"only Android handles cancellation after handoff");
            }finally{next.finish();}
            CoreInstall.tidy(isolated);
            ok(!part.exists()&&keep.exists()&&java.nio.file.Files.isSymbolicLink(link.toPath()),
                "remove only abandoned private component partials without following links");
        }finally{first.finish();part.delete();link.delete();keep.delete();}
    }
    private void installerRecovery(Context isolated)throws Exception{
        PackageInstaller manager=app.getPackageManager().getPackageInstaller();
        PackageInstaller.SessionParams args=new PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL);
        args.setAppPackageName(CoreLink.packageName(app,"a"));
        int abandoned=manager.createSession(args),unrelated=-1;
        try{
            args.setAppPackageName(app.getPackageName());
            unrelated=manager.createSession(args);
            try(PackageInstaller.Session active=manager.openSession(abandoned)){
                CoreInstall.tidy(isolated);
                ok(manager.getSessionInfo(abandoned)!=null,"active installation ticket is not abandoned");
            }
            waitFor(()->!manager.getSessionInfo(abandoned).isActive(),5);
            CoreInstall.tidy(isolated);
            waitFor(()->manager.getSessionInfo(abandoned)==null,5);
            ok(manager.getSessionInfo(unrelated)!=null,"reclaim only an inactive uncommitted component installation ticket");
        }finally{
            for(int sid:new int[]{abandoned,unrelated})if(sid>=0&&manager.getSessionInfo(sid)!=null)
                manager.abandonSession(sid);
        }
    }
    private void cacheChecks(String unsigned)throws Exception{
        waitFor(()->!app.restoring,8);
        java.io.File dir=java.nio.file.Files.createTempDirectory(app.getCacheDir().toPath(),"pending-").toFile();
        Context isolated=new ContextWrapper(app){
            @Override public java.io.File getCacheDir(){return dir;}
        };
        java.io.File apk=new java.io.File(dir,"update.apk"),metadata=new java.io.File(dir,"update.json");
        java.io.File temp=java.io.File.createTempFile("oc-update-",".part.json",dir);
        try{
            componentTransferChecks(isolated,new Updates.Release("2.0.0","","test.apk","",4));
            installerRecovery(isolated);
            java.nio.file.Files.write(metadata.toPath(),Util.bytes(unsigned));
            Updates.tidy(isolated);
            ok(!metadata.exists()&&!temp.exists()&&Updates.restore(isolated)==null,"clean abandoned metadata when system evicts APK");
            java.nio.file.Files.write(apk.toPath(),new byte[]{1,2,3});
            java.nio.file.Files.write(metadata.toPath(),new byte[UpdateTransfer.LIMIT+1]);
            ok(Updates.restore(isolated)==null,"oversized cache metadata never enables install");
            java.nio.file.Files.write(metadata.toPath(),Util.bytes(unsigned));
            ok(Updates.restore(isolated)==null&&apk.exists(),"unsigned cache cannot survive as a ready update");
            java.nio.file.Files.delete(metadata.toPath());
            java.nio.file.Files.createSymbolicLink(metadata.toPath(),apk.toPath());
            ok(Updates.restore(isolated)==null,"no link traversal in update recovery");
            java.nio.file.Files.delete(metadata.toPath());
            java.nio.file.Files.copy(new java.io.File(getApplicationInfo().sourceDir).toPath(),apk.toPath(),
                java.nio.file.StandardCopyOption.REPLACE_EXISTING);
            java.nio.file.Files.write(metadata.toPath(),Util.bytes("{}"));
            Updates.tidy(isolated);
            ok(!metadata.exists()&&!apk.exists(),"remove already installed APK together with its descriptor");
        }finally{metadata.delete();apk.delete();temp.delete();dir.delete();}
    }
    private void transferChecks()throws Exception{
        ok(UpdateTransfer.status(6,16,1).contains("1/3")&&UpdateTransfer.status(6,16,1).contains("6 B")
            &&UpdateTransfer.status(6,16,0).contains("37%")&&UpdateTransfer.status(16,16,0).contains("校验"),
            "update progress distinguishes a retry, a transfer and verification");
        Updates.Release next=new Updates.Release("99.0.0","","next.apk","123",16);
        app.rememberOffer(next);
        ok(app.offer==next&&!next.matches(null),"new release is retained while the activity is absent");
        app.rememberOffer(new Updates.Release(Util.version(app),"","current.apk","123",16));
        ok(app.offer==null,"a verified current release clears an obsolete offer");
        java.io.File part=java.io.File.createTempFile("receive-",".part",app.getCacheDir());
        try{
            for(String variant:new String[]{"resume","restart","mismatch"}){
                Util.Request request=new Util.Request();
                List<Long> offsets=new ArrayList<>();boolean rejected=false;
                List<String> reports=new ArrayList<>();
                try{
                    UpdateTransfer.receive(offset->{
                        offsets.add(offset);
                        return Util.open(origin+"download-"+variant,"OneClash-Tests",false,offset,null,request);
                    },part,16,request,(count,retry)->reports.add(count+":"+retry));
                }catch(Util.Problem e){rejected=e.getMessage().contains("续传范围");}
                ok(offsets.equals(Arrays.asList(0L,6L))&&("mismatch".equals(variant)?rejected:
                    !rejected&&Util.text(java.nio.file.Files.readAllBytes(part.toPath())).equals("0123456789abcdef")),
                    "verified transfer offsets and content on "+variant);
                int retry=reports.indexOf("6:1");
                ok(retry>=0&&(rejected?reports.size()==retry+1:
                    reports.get(retry+1).equals("restart".equals(variant)?"0:0":"6:0")&&reports.get(reports.size()-1).equals("16:0")),
                    "retry progress follows the actual saved offset on "+variant);
            }
            Util.Request stop=new Util.Request();stop.stop();
            try{UpdateTransfer.receive(offset->{throw new AssertionError("request after cancel");},part,16,stop,(count,retry)->{});
                throw new AssertionError("cancel ignored");}
            catch(java.io.InterruptedIOException expected){ok(true,"cancelled update opens no additional connection");}
        }finally{part.delete();}
    }
    private void source(String id,String suffix)throws Exception{
        serial(()->{
            Profile p=app.copy(id);
            p.url=origin+suffix;p.hours=6;p.refreshed=1;p.lastAttempt=0;p.failures=0;p.issue="";p.etag="";p.modified="";
            Store.State s=new Store.State(app.state);s.put(p,false);app.save(s);
        });
    }
    private void refreshChecks(String first,String other,Engine live)throws Exception{
        Profile saved=app.state.profile(other);
        ok(saved.total==1024&&saved.used==28&&saved.expires==2100000000L&&!saved.expired(),"subscription quota is parsed and saved");
        boolean duplicate=false;
        try{app.add("Duplicate",saved.url,"",false,6);}catch(Util.Problem e){duplicate=e.getMessage().contains("已存在");}
        ok(duplicate&&app.state.profiles.size()==2,"duplicate URLs are rejected without adding a second profile");
        Profile extreme=new Profile();
        extreme.quota("upload=9000000000000000000;download=8000000000000000000;expire=-1; total=1");
        ok(extreme.used==Long.MAX_VALUE&&extreme.exhausted()&&!extreme.expired(),"quota math cannot overflow or create a bogus expiry");
        awaitCold(first,live);
        awaitFailure(other,saved,live);
        awaitStale(other,saved);
        awaitStaged(first,live);
    }
    private void awaitCold(String id,Engine live)throws Exception{
        serial(()->{
            Profile p=app.copy(id);p.hours=1;p.refreshed=1;p.etag="\"fixed\"";
            Store.State s=new Store.State(app.state);s.put(p,false);app.save(s);
        });
        android.app.job.JobScheduler scheduler=app.getSystemService(android.app.job.JobScheduler.class);
        android.app.job.JobInfo job=scheduler.getPendingJob(RefreshJob.ID);
        ok(job!=null&&job.isPersisted()&&!job.isPeriodic()&&job.getExtras().getLong(RefreshJob.NEXT)==app.state.active().next(),
            "one persisted network job for the earliest real deadline");
        java.util.concurrent.CountDownLatch done=new java.util.concurrent.CountDownLatch(1);
        app.subscriptions.due(new Util.Request(),done::countDown);
        ok(done.await(15,TimeUnit.SECONDS)&&app.state.active().refreshed>1&&!app.state.active().staged&&
            app.state.active().used==30&&app.connected==live,"online scheduler honors 304 and updates quota without restarting VPN");
    }
    private void awaitFailure(String other,Profile saved,Engine live)throws Exception{
        source(other,"unavailable");
        app.subscriptions.run(other,true,new Util.Request());
        Profile bad=app.store.load().profile(other);
        ok(bad.body.equals(saved.body)&&bad.failures==1&&!bad.due()&&bad.next()-bad.lastAttempt==900000&&
            !bad.issue.isEmpty()&&app.connected==live,"temporary failure backs off and retains the encrypted profile");
        source(other,"bad-profile");
        app.subscriptions.run(other,false,new Util.Request());
        ok(app.state.profile(other).body.equals(saved.body)&&app.state.profile(other).failures==1&&
            app.connected==live,"invalid remote change cannot replace a validated profile");
    }
    private void awaitStale(String other,Profile saved)throws Exception{
        source(other,"slow");
        app.subscriptions.refresh(other);
        waitFor(()->app.subscriptions.busy(other),3);
        Thread.sleep(180);
        serial(()->{
            Profile p=app.copy(other);p.url=saved.url;p.hours=0;
            Store.State s=new Store.State(app.state);s.put(p,false);app.save(s);
        });
        waitFor(()->!app.subscriptions.busy(other),6);
        ok(app.state.profile(other).body.equals(saved.body)&&app.state.profile(other).issue.isEmpty(),
            "stale network reply cannot overwrite a newer subscription source");
    }
    private void awaitStaged(String first,Engine live)throws Exception{
        source(first,"revision");
        String old=app.state.active().body;
        app.subscriptions.run(first,true,new Util.Request());
        Profile staged=app.store.load().active();
        ok(staged.staged&&staged.body.equals(old)&&staged.alternate.contains("回环节点 C")&&app.connected==live&&live.alive(),
            "changed online feed is validated and staged without interrupting the selected route");
    }
    private void offlineStageChecks(String first,String other)throws Exception{
        Profile waiting=app.state.active();
        serial(()->{
            Profile p=app.copy(first);p.refreshed=1;p.hours=1;
            Store.State s=new Store.State(app.state);s.put(p,false);app.save(s);
        });
        app.subscriptions.run(first,true,new Util.Request());
        Profile next=app.store.load().active();
        ok(next.staged&&next.used==30&&next.body.equals(waiting.body)&&next.alternate.equals(waiting.alternate),
            "offline 304 updates staged quota without losing the last working configuration");
        serial(()->{
            Profile p=app.copy(other);p.staged=true;p.alternate=waiting.alternate;
            p.used=42;p.total=90;p.expires=1;p.issue="stale";p.failures=2;p.modified="stale";
            Store.State s=new Store.State(app.state);s.put(p,false);app.save(s);
        });
        Profile before=app.state.profile(other);
        app.edit(other,before.title,origin+"replacement",0);
        Profile replaced=app.store.load().profile(other);
        ok(!replaced.staged&&replaced.alternate.isEmpty()&&replaced.modified.isEmpty()&&replaced.failures==0&&
            replaced.issue.isEmpty()&&replaced.used==28&&replaced.total==1024&&replaced.expires==2100000000L&&
            replaced.rules.equals(before.rules)&&replaced.index.sets.contains("onevpn-domestic"),
            "changing URL clears old pending contents and metadata but retains personal rules");
        app.edit(other,before.title,before.url,before.hours);
    }
    private void resumeAndRollback(String first,String name,String selected)throws Exception{
        runOnUiThread(()->startForegroundService(Tunnel.connect(this,app.ticket())));
        waitFor(app::online,40);
        Profile fresh=app.store.load().active();
        ok(!fresh.staged&&fresh.body.contains("回环节点 C")&&fresh.alternate.contains("回环节点 A")&&
            selected.equals(fresh.selected.get(name))&&app.connected.index.nodes.containsKey("回环节点 C"),
            "explicit reconnect adopts verified update and preserves selection");
        source(app.state.profiles.get(1).id,"hold");
        Util.Request held=new Util.Request();
        String other=app.state.profiles.get(1).id;
        app.network.execute(()->app.subscriptions.run(other,true,held));
        waitFor(()->app.subscriptions.busy(other),3);Thread.sleep(240);
        long start=SystemClock.elapsedRealtime();
        app.service.requestStop();
        waitFor(()->app.connected==null&&app.service==null,5);
        ok(SystemClock.elapsedRealtime()-start<5000&&app.subscriptions.busy(other),
            "VPN stop completes while an unresponsive provider still holds the download");
        held.stop();waitFor(()->!app.subscriptions.busy(other),8);
        ok(app.state.profile(other).failures==0,"cancelled job does not count as provider failure");
        app.subscriptions.swap(app.state.active());
        ok(app.down==0&&app.up==0,"a deliberate disconnect ends the traffic session");
        ok(app.store.load().active().body.contains("回环节点 A")&&app.state.active().index.nodes.containsKey("回环节点 A"),
            "rollback restores one prior encrypted revision");
        serial(()->{
            Profile p=app.copy(first);p.alternate="proxies: []";p.staged=true;
            Store.State s=new Store.State(app.state);s.put(p,false);app.save(s);
        });
        runOnUiThread(()->startForegroundService(Tunnel.connect(this,app.ticket())));
        waitFor(app::online,40);
        ok(app.connected.index.nodes.containsKey("回环节点 A")&&app.store.load().active().body.contains("回环节点 A"),
            "unstartable pending revision falls back to the saved working configuration");
        app.service.requestStop();waitFor(()->app.service==null&&app.connected==null,10);
        Thread.sleep(400);
        serial(()->{
            Store.State s=new Store.State(app.state);
            for(Profile p:s.profiles.toArray(new Profile[0])){
                Profile q=new Profile(p);q.url=origin+(p.id.equals(first)?"a":"b");q.hours=0;q.alternate="";q.staged=false;
                s.put(q,false);
            }
            app.save(s);
        });
    }
    private void archiveChecks()throws Exception{
        PackageManager pm=app.getPackageManager();
        PackageInfo current=pm.getPackageInfo(getPackageName(),PackageManager.GET_SIGNING_CERTIFICATES);
        java.io.File apk=java.io.File.createTempFile("verify-",".apk",getCacheDir());
        try{
            java.nio.file.Files.copy(new java.io.File(getApplicationInfo().sourceDir).toPath(),apk.toPath(),
                java.nio.file.StandardCopyOption.REPLACE_EXISTING);
            PackageInfo old=pm.getPackageArchiveInfo(apk.getPath(),PackageManager.GET_SIGNING_CERTIFICATES);
            PackageInfo next=Updates.readArchive(pm,apk);
            android.util.Log.i("OneClashQA","SDK "+Build.VERSION.SDK_INT+" modern flag alone returns signer info: "+
                (old!=null&&old.signingInfo!=null));
            ok(next!=null&&next.signingInfo!=null&&next.signingInfo.getApkContentsSigners().length>0,
                "archive exposes modern signers on this API");
            String version=current.versionName;
            long actual=current.getLongVersionCode();
            rejectArchive(current,next,version,"版本","same build");
            current.setLongVersionCode(actual-1);
            Updates.verifyArchive(current,next,version);
            ok(true,"a signed APK passes for the preceding version");
            rejectArchive(current,null,version,"读取","unreadable APK");
            rejectArchive(current,next,"9.0.0","版本","different release name");
            next.setLongVersionCode(actual+1);
            rejectArchive(current,next,version,"版本","forged version code");
            next.setLongVersionCode(actual);next.packageName="app.invalid";
            rejectArchive(current,next,version,"标识","other package");
            next.packageName=current.packageName;
            next.signingInfo=pm.getPackageInfo("android",PackageManager.GET_SIGNING_CERTIFICATES).signingInfo;
            rejectArchive(current,next,version,"不同","foreign certificate");
            next.signingInfo=null;
            rejectArchive(current,next,version,"未返回","unavailable archive signers");
            current.signingInfo=null;
            rejectArchive(current,next,version,"未返回","two missing signatures");
        }finally{java.nio.file.Files.deleteIfExists(apk.toPath());}
    }
    private void rejectArchive(PackageInfo current,PackageInfo next,String version,String cause,String what)throws Exception{
        try{Updates.verifyArchive(current,next,version);throw new AssertionError("accepted "+what);}
        catch(Util.Problem e){ok(e.getMessage().contains(cause),"reject "+what);}
    }
    void runChecks(){new Thread(this::check,"emulator-tests").start();}
    void check(){
        try{
            if(!Build.HARDWARE.equals("ranchu")&&!Build.HARDWARE.equals("goldfish"))
                throw new IllegalArgumentException("emulator only");
            app=(OneClash)getApplication();
            waitFor(()->app.working.isEmpty(),30);
            if(app.failed)throw new IllegalStateException();
            if(getIntent().hasExtra("load")){
                new MobileProviderLoad(new MobileRegression(this,app)).run(getIntent());return;
            }
            if(getIntent().hasExtra("first")){
                new FirstRequests(new MobileRegression(this,app)).run(getIntent());return;
            }
            if(getIntent().hasExtra("handoff")){
                new HandoffChecks(new MobileRegression(this,app)).run(getIntent());return;
            }
            if(getIntent().hasExtra("profiles")){
                new MobileProfiles(new MobileRegression(this,app)).run(getIntent());return;
            }
            if(getIntent().hasExtra("stack")){
                new MobileTransport(new MobileRegression(this,app)).run(getIntent());return;
            }
            if(getIntent().hasExtra("datagrams")){
                try(MobileDatagrams udp=new MobileDatagrams(new MobileRegression(this,app),getIntent().getStringExtra("datagrams"))){udp.run();}
                return;
            }
            if(getIntent().hasExtra("selection")){
                String before=app.state.json().toString();
                MobileSelection.builtIn(app);
                ok(before.equals(app.state.json().toString())&&before.equals(app.store.load().json().toString()),"selection preserves stored data");
                android.util.Log.i("OneClashQA","SELECTION DONE "+getIntent().getStringExtra("selection"));return;
            }
            if(getIntent().hasExtra("control")){
                android.util.Log.i("OneClashQA","PROTECTION run "+getIntent().getStringExtra("run"));
                new ProtectionChecks(new MobileRegression(this,app)).execute(getIntent().getStringExtra("control"));
                return;
            }
            int seconds=getIntent().getIntExtra("soak",0);
            if(seconds!=0){new MobileSoak(new MobileRegression(this,app)).run(seconds);return;}
            if(getIntent().getBooleanExtra("overlap",false)){
                String saved=app.state.json().toString();
                new MobileOverlap(new MobileRegression(this,app)).run();
                ok(saved.equals(app.state.json().toString())&&saved.equals(app.store.load().json().toString()),
                    "overlap suite restored sandbox profiles");
                android.util.Log.i("OneClashQA","OVERLAP DONE");return;
            }
            boolean providersOnly=getIntent().getBooleanExtra("providers",false);
            if(providersOnly||getIntent().getBooleanExtra("regression",false)){
                String priorProfiles=app.state.json().toString();
                new MobileRegression(this,app).run(providersOnly);
                ok(priorProfiles.equals(app.state.json().toString())&&priorProfiles.equals(app.store.load().json().toString()),
                    "regression restores original sandbox profiles in memory and on disk");
                android.util.Log.i("OneClashQA",providersOnly?"PROVIDERS DONE":"REGRESSION DONE");
                return;
            }
            VpnSafety.check(new org.json.JSONObject(),false);
            ok(VpnSafety.affected(new org.json.JSONObject().put("enhanced-mode","FAKE-IP")),"recognize Fake-IP for the isolated VPN adapter");
            VpnSafety.check(new org.json.JSONObject().put("dns",new org.json.JSONObject().put("enhanced-mode","redir-host")),false);
            ok(VpnSafety.laboratory(app),"real-address control unaffected and only disposable test variant may collect failure evidence");
            processSafety();
            archiveChecks();
            HistoryChecks.run(app);
            ok(true,"S05 new and prior snapshot formats agree, blocked tampered and oversized resources");
            ok(true,"M1 encrypted display-only history, bounded retention, purpose isolation and safe recovery");
            manifestChecks();
            android.graphics.drawable.AdaptiveIconDrawable launcher=(android.graphics.drawable.AdaptiveIconDrawable)
                app.getDrawable(R.mipmap.ic_launcher);
            ok(launcher.getForeground()!=null&&launcher.getBackground()!=null&&
                (Build.VERSION.SDK_INT<33||launcher.getMonochrome()!=null),"adaptive launcher includes the themed icon on Android 13+");
            int[] files={R.drawable.mark_idle,R.drawable.mark_linking,R.drawable.mark};
            int[] hair={0xffabb1ec,0xffffce48,0xff50e7d1};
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
                if(i==2){
                    int smile=mark.getPixel(128,194);
                    ok(mark.getPixel(93,163)==0xffffffff&&mark.getPixel(162,163)==0xffffffff&&
                        mark.getPixel(93,177)==0xff18ecdb&&mark.getPixel(162,177)==0xff18ecdb&&
                        android.graphics.Color.alpha(smile)>245&&android.graphics.Color.red(smile)>235&&
                        android.graphics.Color.green(smile)<200&&android.graphics.Color.blue(smile)<185,
                        "connected face has bright eyes with a turquoise iris and an open smile");
                }
                mark.recycle();
            }
            geoChecks();
            routingChecks();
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
            String license=Util.asset(app,"LICENSE-gVisor.txt");
            ok(license.contains("Apache License")&&license.contains("Google Inc."),"bundled gVisor license and notices");
            Profile example=new Profile();
            example.title="Example";example.body=Util.asset(app,"OneVPN.example.yaml");
            example.selected.put("OneVPN","Trojan TLS");
            Profile restricted=new Profile(example);
            restricted.body=restricted.body.replace("ipv6: true","ipv6: false");
            for(NetworkPath link:NetworkPath.values()){
                Profile source=example;
                org.json.JSONObject cfg=new org.json.JSONObject(Config.build(source,app.state,0,"",true,link));
                org.json.JSONObject dns=cfg.getJSONObject("dns");
                ok(cfg.getBoolean("ipv6")==link.allow6()&&dns.getBoolean("ipv6")==link.allow6()&&
                    cfg.getBoolean("tcp-concurrent")&&dns.has("fake-ip-range6")==(link==NetworkPath.IPV6||link==NetworkPath.DUAL)
                    &&dns.getJSONArray("default-nameserver").length()==2
                    &&dns.has("nameserver-policy")&&source.selected.get("OneVPN").equals("Trojan TLS"),
                    "automatic address policy retains private DNS rules and node "+link);
            }
            org.json.JSONObject exit4=new org.json.JSONObject(Config.build(restricted,app.state,0,"",true,NetworkPath.DUAL));
            org.json.JSONObject only6=new org.json.JSONObject(Config.build(restricted,app.state,0,"",true,NetworkPath.IPV6));
            ok(!exit4.getBoolean("ipv6")&&!exit4.getJSONObject("dns").getBoolean("ipv6")&&
                !exit4.getJSONObject("dns").has("fake-ip-range6")&&only6.getBoolean("ipv6")&&
                only6.getJSONObject("dns").has("fake-ip-range6")&&Config.index(restricted).ipv4Exit,
                "OneVPN v4 exit overrides a dual LAN while a v6-only uplink remains allowed");
            NetworkPath.Changes wake=new NetworkPath.Changes();
            wake.observe(10,NetworkPath.DUAL,NetworkPath.DUAL);
            ok(!wake.due(20),"idle family poll sleeps");
            wake.notified();
            ok(wake.due(20)&&!wake.observe(20,NetworkPath.DUAL,NetworkPath.IPV4),"link change wakes idle family poll");
            wake.notified();
            ok(!wake.due(3000)&&wake.due(3020)&&wake.observe(3020,NetworkPath.DUAL,NetworkPath.IPV4),
                "link notifications cannot bypass family debounce");
            wake.notified();
            ok(!wake.due(33000)&&wake.due(33020),"handoff backoff survives repeated notifications");
            NetworkPath.Changes paths=new NetworkPath.Changes();
            ok(!paths.observe(1,NetworkPath.IPV4,NetworkPath.IPV6)&&!paths.due(500)&&
                !paths.observe(3001,NetworkPath.IPV4,NetworkPath.UNKNOWN)&&
                !paths.observe(15000,NetworkPath.IPV4,NetworkPath.DUAL)&&
                paths.observe(19000,NetworkPath.IPV4,NetworkPath.DUAL)&&!paths.due(20000),
                "ignore a transient route and accept a stable family change");
            ok(!app.state.json().has("ipv6"),"old manual IPv6 preference is no longer persisted");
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
            if(!getPackageName().equals("app.oneclash.sandbox"))throw new AssertionError();
            new ComponentChecks(new MobileRegression(this,app)).release();
            for(Profile p:app.state.profiles)if(!p.url.startsWith(origin))throw new IllegalStateException("fixture profiles only");
            if(app.service!=null){app.service.requestStop();waitFor(()->app.service==null,15);}
            // A cancelled run can leave the A -> C revision staged. In the
            // disposable test APK start with fresh loopback fixtures so that
            // measuring A never silently tests an entry that no longer exists.
            serial(()->{
                for(Profile stale:new ArrayList<>(app.state.profiles))app.remove(stale.id);
                app.add("OneVPN",origin+"a","",true,0);
            });
            ok(app.statusMark()==R.drawable.mark_idle,"offline logo E");
            String first=app.state.profiles.get(0).id;
            String name="手动选择",b="回环节点 B";
            serial(()->{
                app.use(first);
                app.prefs("light",origin+"delay");
                app.choose(name,b);
                try{app.choose("Balance",b);throw new AssertionError("offline load balance accepted selection");}
                catch(Util.Problem expected){ok(!app.state.active().selected.containsKey("Balance"),"offline load balance is read-only");}
                app.choose("Fast",b);app.choose("Fast","");
                ok(!app.store.load().active().selected.containsKey("Fast")&&app.index().nodes.get("Fast").now.isEmpty(),
                    "offline reset clears the saved pin and does not invent a winner");
                app.choose("Fast",b);
                if(app.state.profiles.size()<2)app.add("测试订阅 B",origin+"b","",false,0);
            });
            String other=app.state.profiles.get(1).id;
            ok(VpnService.prepare(app)==null,"existing VPN permission retained");
            ok(app.state.active().index.sets.contains("onevpn-domestic"),"DNS references survive import");
            runOnUiThread(()->startForegroundService(Tunnel.connect(this,app.ticket())));
            waitFor(()->app.online(),55);
            ok(app.statusMark()==R.drawable.mark,"active tunnel uses logo F");
            Engine initial=app.connected;
            ok(initial.index.nodes.containsKey("回环节点 A"),"measurement fixture A exists after a previous interrupted run");
            ok(initial.index.selected(app.state.mode).equals(b),"selected B after reloading encrypted state");
            ok(pinned(initial,"Fast",b),"automatic group pin survives Android startup");
            storageChecks(name,b,initial);
            serial(()->{
                try{app.choose("Balance",b);throw new AssertionError("live load balance accepted selection");}
                catch(Util.Problem expected){ok(!app.state.active().selected.containsKey("Balance"),"live load balance is read-only");}
                for(String group:new String[]{"Fast","Backup"}){
                    app.choose(group,b);
                    ok(pinned(app.connected,group,b),group+" accepts a manual pin");
                    app.choose(group,"");
                    ok(automatic(app.connected,group)&&!app.store.load().active().selected.containsKey(group),
                        group+" reset clears both engine and encrypted preferences");
                }
            });
            Engine old=app.connected;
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
            serial(()->app.favorite(b));app.subscriptions.run(other,false,new Util.Request());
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
            String report=LocalReport.inspect(app);
            ok(report.contains("已连接")&&report.contains("Mihomo")&&report.contains(old.identity())&&!report.contains(b)&&!report.contains(origin)&&!report.contains("OneVPN")&&
                !report.contains("127.0.0.1")&&!report.contains("18899"),"diagnostic summary has no host, port, node or subscription details");
            transferChecks();
            refreshChecks(first,other,old);
            long started=app.since;app.down=8888;app.up=555;
            // Simulate an engine exit, not a user's disconnect.
            old.close();
            waitFor(()->app.statusMark()==R.drawable.mark_linking,15);
            ok(!app.online(),"tunnel recovery uses the yellow linking mark");
            waitFor(()->app.connected!=old&&app.online(),35);
            ok(app.connected.index.selected("rule").equals(b),"foreground VPN recovers child failure with the same choice");
            ok(!app.usage.missing(java.time.LocalDate.now(),false).isEmpty(),"F08 unexpected child exit marks the interval incomplete");
            ok(app.since==started&&app.down>=8888&&app.up>=555&&app.state.active().staged&&
                app.connected.index.nodes.containsKey("回环节点 A"),"recovery preserves timer, totals and current revision while an update is pending");
            OneClash.Readiness w=new OneClash.Readiness();
            ok(w.due(0)&&!w.observe(0,false)&&!w.due(3900)&&w.due(4000)&&!w.observe(4000,true)&&w.failures==0,
                "mobile health checks tolerate a transient local timeout");
            ok(!w.observe(34000,false)&&!w.observe(38000,false)&&!w.observe(100000,false)&&w.failures==1&&
                !w.observe(104000,false)&&w.observe(108000,false),"wake gaps reset failures and three local misses are required");
            // Exercise a still-alive child which loses its inbound. Only the
            // test APK's own emulator session can be targeted here.
            if(!getPackageName().equals("app.oneclash.sandbox"))throw new AssertionError();
            Engine running=app.connected;
            Tunnel owner=app.service;
            ok(running.ready(),"restarted engine and authenticated VPN adapter are ready");
            java.lang.reflect.Field relay=Engine.class.getDeclaredField("relay"),child=Engine.class.getDeclaredField("child");
            relay.setAccessible(true);child.setAccessible(true);
            CoreProcess adapter=(CoreProcess)relay.get(running),core=(CoreProcess)child.get(running);
            adapter.close();
            ok(core.alive()&&!adapter.alive()&&!running.ready(),"live official controller cannot mask the loss of the Android VPN adapter");
            waitFor(()->app.connected!=running&&app.online(),70);
            ok(app.connected.ready()&&app.service==owner&&app.since==started&&app.connected.index.selected("rule").equals(b)&&
                app.state.active().staged,"mobile health check recovers the interface without replacing the service, timer or node");
            app.service.requestStop();
            waitFor(()->app.service==null&&app.connected==null,10);Thread.sleep(3200);
            ok(app.service==null&&app.connected==null&&app.statusMark()==R.drawable.mark_idle,
                "manual stop restores E and prevents reconnect");
            offlineStageChecks(first,other);
            resumeAndRollback(first,name,b);
            serial(()->{app.use(other);app.use(first);app.prefs("light",Util.TEST_URL);});
            ok(app.state.active().index.sets.contains("onevpn-domestic")&&app.state.active().rules.isEmpty(),"switching twice restores A rules");
            ok(app.getSystemService(android.app.job.JobScheduler.class).getPendingJob(RefreshJob.ID)==null,
                "disabling all refresh schedules removes the pending wakeup");
            android.util.Log.i("OneClashQA","SUCCESS "+checks+" Android checks");
        }catch(Throwable e){android.util.Log.e("OneClashQA","FAILED",e);}
        finally{
            if(!getIntent().hasExtra("control")&&app!=null&&app.service!=null)app.service.requestStop();
            runOnUiThread(()->{
                if(getIntent().hasExtra("load")&&getIntent().getStringExtra("load").equals(loadRun)){
                    loadRun=null;
                    if(loadScreen!=null)loadScreen.finish();
                }else finish();
            });
        }
    }
}
