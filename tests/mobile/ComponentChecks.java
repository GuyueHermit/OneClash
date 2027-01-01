package app.oneclash;

import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageInfo;
import android.os.SystemClock;
import android.util.Base64;
import java.util.*;
import org.json.*;
import static app.oneclash.Util.*;

// Only compiled in the test-only AOSP host. All network traffic in this
// fixture stays on loopback or the isolated emulator's host-only test port.
final class ComponentChecks {
    static final int RESOLVER=18892;
    final MobileRegression test;
    final OneClash app;
    final SharedPreferences saved;
    final String selected="⟦Feed⟧ B";
    ComponentChecks(MobileRegression test){
        this.test=test;app=test.app;saved=app.getSharedPreferences("component-fixture",Context.MODE_PRIVATE);
    }
    private final List<String> observed=new ArrayList<>();
    private final List<String> samples=new ArrayList<>();
    void sample(String line){
        if(samples.size()>=1300||line.length()>3100||line.contains("\n"))throw new AssertionError("sample size");
        samples.add(line);test.log(line);
    }
    // AOSP may lose individual logcat records even before the next poll. Keep
    // the authoritative transcript in test memory and return it once to the
    // shell, with a per-run action and the same permission as the staging ack.
    void receipt(String run,String frame)throws Exception{
        String action="app.oneclash.sandbox.TRACE."+run;
        byte[] data=bytes("ONECLASH "+run+" "+android.os.Process.myPid()+"\n"+frame+
            (samples.isEmpty()?"":"\n"+String.join("\n",samples)));
        if(data.length>220000)throw new AssertionError("trace size");
        String digest=CoreFiles.hash(data);
        String payload=Base64.encodeToString(data,Base64.NO_WRAP);
        java.util.concurrent.CountDownLatch sent=new java.util.concurrent.CountDownLatch(1);
        android.content.BroadcastReceiver reply=new android.content.BroadcastReceiver(){
            @Override public void onReceive(Context ctx,Intent intent){
                if(action.equals(intent.getAction())&&isOrderedBroadcast()&&sent.getCount()!=0){
                    setResult(27,payload,null);sent.countDown();
                }
            }
        };
        app.registerReceiver(reply,new android.content.IntentFilter(action),"android.permission.DUMP",null,Context.RECEIVER_EXPORTED);
        try{
            for(int i=0;i<16;i++){
                test.log("COMPONENT TRACE "+run+" "+digest);
                if(sent.await(2,java.util.concurrent.TimeUnit.SECONDS))return;
            }
            throw new AssertionError("no host receipt");
        }finally{app.unregisterReceiver(reply);}
    }
    private void complete(String phase,String run,boolean audit)throws Exception{
        // One bounded frame after cleanup. logcat can discard individual
        // progress lines even when the complete operation returns normally.
        String frame="COMPONENT DONE "+phase+" "+run+" "+String.join("|",observed);
        if(observed.isEmpty()||bytes(frame).length>3800)throw new AssertionError("stage report size");
        if(audit)receipt(run,frame);
        test.log(frame);
    }
    void require(boolean result,String message){
        if(!result)throw new AssertionError(message);
        if(message.contains("|")||message.contains("\n"))throw new AssertionError("stage report name");
        observed.add(message);
        test.log("PASS A3 "+message);
    }
    String stable(Profile p)throws Exception{
        JSONObject state=p.encode();state.remove("runtime");
        return CoreFiles.hash(bytes(state.toString()));
    }
    // Preserve existing test profiles across the six process restarts. A
    // cancelled run may leave its own UUID behind. Never infer ownership
    // from a matching title or enumerate arbitrary private files.
    void release()throws Exception{
        if(!VpnSafety.laboratory(app)||app.service!=null||app.connected!=null||app.testing)throw new SecurityException();
        if(!saved.contains("profile"))return;
        String id=saved.getString("profile","");
        Profile own=app.state.profile(id);
        if(own!=null){
            if(!"Mihomo QA".equals(own.title)||!own.url.isEmpty()||
               !stable(own).equals(saved.getString("fingerprint",""))||!own.body.contains(test.origin+"dynamic"))
                throw new SecurityException("fixture changed");
            Store.State original=new Store.State(app.state);
            original.profiles.remove(own);
            original.activeId=saved.getString("previous","");
            if(original.active()==null&&!original.profiles.isEmpty())throw new SecurityException("prior fixture missing");
            original.test=saved.getString("previousTest",original.test);
            original.mode=saved.getString("previousMode",original.mode);
            test.serial(()->{
                app.save(original);
                if(app.store.load().profile(own.id)!=null)throw new AssertionError("test profile survived");
                app.store.clearCache(own);
            });
        }
        if(!saved.edit().clear().commit())throw new java.io.IOException("fixture metadata");
    }
    void initialize(boolean redir)throws Exception{initialize(redir,false);}
    void initialize(boolean redir,boolean holdProbe)throws Exception{
        release();
        test.call("set/0");
        String yaml="proxy-providers:\n  Feed: {type: http, proxy: DIRECT, url: '"+test.origin+"dynamic', interval: 86400}\n"+
            "proxy-groups:\n  - {name: Main, type: select, use: [Feed], filter: '^(A|B)$'}\n"+
            "rule-providers:\n  Late: {type: http, proxy: DIRECT, behavior: domain, url: '"+test.origin+"late-rules', interval: 86400}\n"+
            "dns: {enable: true, enhanced-mode: "+(redir?"redir-host":"fake-ip")+", use-hosts: false, use-system-hosts: false, nameserver: ['127.0.0.1:"+RESOLVER+"']}\n"+
            "rules: ["+(redir?"'DST-PORT,3478,DIRECT',":"")+"'DOMAIN-SUFFIX,oneclash.invalid,DIRECT','RULE-SET,Late,DIRECT','MATCH,Main']\n";
        Profile p=test.profile("Mihomo QA",yaml);
        p.rules.add("DOMAIN,fixture.invalid,REJECT");p.selected.put("Main",selected);
        p.selected.put("GLOBAL","Main");p.favorites.add(selected);p.etag="fixture";p.modified="test";p.hours=0;
        for(Profile previous:app.state.profiles)
            if(!previous.url.startsWith(test.origin))throw new SecurityException();
        ProviderFiles.capture(app,p,new Request(),true);
        Engine.validate(app,p,app.state);
        if(app.state.profile(p.id)!=null)throw new SecurityException();
        Store.State temporary=new Store.State(app.state);
        temporary.put(p,true);temporary.test=test.origin+(holdProbe?"matrix/delay":"delay");temporary.mode="rule";
        if(!saved.edit().putString("previous",app.state.activeId).putString("previousMode",app.state.mode)
            .putString("previousTest",app.state.test).putString("profile",p.id).putString("fingerprint",stable(p)).commit())
            throw new java.io.IOException("fixture ownership");
        test.serial(()->app.save(temporary));
        test.start();
        // The first connection binds provider proofs. Record the new identity
        // before even a failed packet can leave a fixture for the next run.
        Profile active=app.state.active();
        require(active!=null&&p.id.equals(active.id)&&p.body.equals(active.body)&&active.url.isEmpty()&&
            saved.edit().putString("fingerprint",stable(active))
            .putInt("rules",Integer.parseInt(test.call("late-count"))).commit(),"profile and asset baseline");
        MobileTransport.verify(test,"factory","");
        require(app.connected.runtime.isEmpty()&&"verified 18902".equals(test.call("vpn/component-factory")),"built-in first packet");
    }
    void observe(String run)throws Exception{
        Engine engine=app.connected;
        String action="app.oneclash.sandbox.OBSERVED."+run;
        java.util.concurrent.CountDownLatch ack=new java.util.concurrent.CountDownLatch(1);
        android.content.BroadcastReceiver signal=new android.content.BroadcastReceiver(){
            @Override public void onReceive(Context context,Intent intent){
                if(action.equals(intent.getAction()))ack.countDown();
            }
        };
        app.registerReceiver(signal,new android.content.IntentFilter(action),
            "android.permission.DUMP",null,Context.RECEIVER_EXPORTED);
        try{
            test.log("COMPONENT OBSERVE "+run);
            if(!ack.await(40,java.util.concurrent.TimeUnit.SECONDS)||engine==null||!engine.alive()||
                app.connected!=engine||!app.online()||CoreInstall.busy(app)!=(!engine.runtime.isEmpty()))
                throw new AssertionError("component changed during observation");
        }finally{app.unregisterReceiver(signal);}
    }
    static String selectedPin(OneClash app,String slot)throws Exception{
        if(!VpnSafety.laboratory(app)||!CoreLink.slot(slot))throw new SecurityException();
        String pin=CoreLink.pin(app,slot);
        CoreLink.verified(app,pin);
        return pin;
    }
}
