package app.oneclash;

import android.content.*;
import android.os.SystemClock;
import android.util.Base64;
import java.io.*;
import java.net.*;
import java.time.LocalDate;
import java.util.*;
import java.util.concurrent.*;
import org.json.*;
import static app.oneclash.Util.*;

// Only compiled into the testOnly sandbox. Each run has its own encrypted
// store. The test CA belongs exclusively to this local, numbered peer.
final class MobileProfiles {
    static final String[] SETS={"recommended","full","fixed"};
    static final String[] ALL={"reality","hy2","tuic","trojan","ss","anytls","vmess","vless","snell","https","wg","ovpn","naive-https","naive-quic"};
    static final String[] FEW={"reality","anytls","hy2","naive-https","naive-quic"};
    static final String[] LABELS={"VLESS REALITY Vision","Hysteria 2","TUIC v5","Trojan TLS","Shadowsocks 2022","AnyTLS",
        "VMess WS TLS","VLESS WS TLS","Snell v6","HTTPS CONNECT","WireGuard","OpenVPN","Naive HTTPS","Naive QUIC"};
    static volatile String pem;
    static void bindTrust(JSONObject plan)throws Exception{
        String cert=pem;
        if(cert==null)return;
        if(plan.has("tls")||!cert.startsWith("-----BEGIN CERTIFICATE-----"))throw new SecurityException();
        plan.put("tls",object("custom-certifactes",new JSONArray().put(cert)));
        JSONArray nodes=plan.getJSONArray("proxies");
        for(int n=0;n<nodes.length();n++){
            JSONObject row=nodes.getJSONObject(n);
            if("naive".equals(row.getString("type"))){
                if(row.has("ca"))throw new SecurityException();
                row.put("ca",cert);
            }
        }
    }
    final MobileRegression test;
    final OneClash app;
    String base,run,role,pin="",tag=CORE,step="start";
    int number,bad;
    boolean policy,inventory;
    String trace;
    final ComponentChecks observer;
    MobileProfiles(MobileRegression t){test=t;app=t.app;observer=new ComponentChecks(t);}
    void observe(String sample,String key,JSONObject row)throws Exception{
        Engine e=app.connected;
        assertThat(e!=null&&e.ready()&&e.childPid()>1);
        row.put("pid",e.childPid()).put("binary",e.binary()).put("version",e.version);
        if(inventory)observer.observe(trace+"."+role+"-"+sample+"-"+key);
        assertThat(e==app.connected&&e.ready()&&e.childPid()==row.getInt("pid"));
    }
    private void assertThat(boolean success){if(!success)throw new AssertionError(step);}
    String readLocal(String path)throws Exception{
        HttpURLConnection c=(HttpURLConnection)secure(path).openConnection(Proxy.NO_PROXY);
        c.setConnectTimeout(3000);c.setReadTimeout(16000);c.setInstanceFollowRedirects(false);
        c.setUseCaches(false);
        try{
            if(c.getResponseCode()!=200)throw new IOException();
            return text(read(c.getInputStream(),16384));
        }finally{c.disconnect();}
    }
    JSONObject info(String path)throws Exception{return new JSONObject(readLocal(base+path));}
    void event(String kind,JSONObject data){
        String line="PROFILES "+run+" "+role+" "+kind+" "+data;
        if(inventory)observer.sample(line);else test.log(line);
    }
    private String fingerprint(Profile p)throws Exception{
        JSONObject stored=p.encode();
        stored.remove("runtime");
        return CoreFiles.hash(bytes(stored.toString()));
    }
    private Profile stored(String sample)throws Exception{
        for(Profile p:app.state.profiles)if(sample.equals(p.title))return p;
        throw new AssertionError("sample");
    }
    private void checkStatus(String path)throws Exception{
        JSONObject state=info(path);
        assertThat(state.getInt("sources")==3&&state.getInt("rules")==12&&state.getBoolean("frozen")&&
            state.getInt("extra")==0&&state.getInt("external")==0);
    }
    private void acquire()throws Exception{
        Store.State fresh=new Store.State();
        fresh.mode="global";fresh.reconnect=false;fresh.test=test.origin+"delay";
        for(String sample:SETS){
            step="acquire-"+sample;
            Profile p=new Profile();p.title=sample;p.url=base+"source/"+sample;p.hours=0;
            p.body=subscription(p,false,new Request());
            p.selected.put("GLOBAL","OneVPN");p.selected.put("OneVPN",LABELS[0]);
            p.rules.add("DOMAIN,local-extra.invalid,REJECT");
            p.favorites.add("Naive HTTPS");
            p.index=Config.index(p);
            step="capture-"+sample;
            ProviderFiles.capture(app,p,new Request(),true);
            assertThat(!p.snapshot.isEmpty()&&p.index.count==(sample.equals("full")?14:5));
            fresh.put(p,false);
        }
        step="freeze";checkStatus("freeze");
        test.serial(()->app.save(fresh));
    }
    private void identity(Engine e,String label)throws Exception{
        assertThat(app.online()&&e==app.connected&&pin.equals(e.runtime)&&tag.equals(e.version)&&e.ready()&&
            pin.equals(e.runtime)&&tag.equals(e.get("/version",4000).getString("version"))&&
            "global".equalsIgnoreCase(e.get("/configs",4000).getString("mode"))&&
            "OneVPN".equals(e.get("/proxies/GLOBAL",4000).getString("now"))&&
            label.equals(e.get("/proxies/OneVPN",4000).getString("now"))&&
            label.equals(app.state.active().selected.get("OneVPN"))&&
            e.profileId.equals(app.state.active().id)&&e.index.sets.size()>=4);
    }
    private void blocked(String label,String key)throws Exception{
        step="blocked";
        Engine live=app.connected;
        String before=fingerprint(app.state.active());
        int prior=info("health/"+key).getInt("count");
        boolean refused=false;
        try{test.serial(()->app.choose("OneVPN",label));}
        catch(Problem expected){refused=expected.getMessage().contains(tag);}
        JSONObject actual=live.get("/proxies",6000).getJSONObject("proxies");
        assertThat(refused&&live==app.connected&&live.alive()&&!actual.has(label)&&
            live.index.nodes.get(label).restriction.contains(tag)&&live.delay(label,test.origin+"delay")==0&&
            !live.unchanged(label)&&before.equals(fingerprint(app.state.active()))&&prior==info("health/"+key).getInt("count"));
    }
    private FutureTask<String> categories(Engine engine){
        FutureTask<String> result=new FutureTask<>(()->engine.laboratoryWarning(stream->{
            BufferedReader input=new BufferedReader(new InputStreamReader(stream,java.nio.charset.StandardCharsets.UTF_8));
            String message;
            while((message=input.readLine())!=null){
                String lower=message.toLowerCase(Locale.ROOT);
                if(!lower.contains("dial")&&!lower.contains("[tcp]")&&!lower.contains("failed"))continue;
                List<String> found=new ArrayList<>();
                for(String reason:new String[]{"refused","deadline","timed out","timeout","inactivity","no recent network","idle","eof","no such host",
                    "dns","invalid","reset","verify","certificate","authority","rejected","canceled","quic","handshake","tls","x509",
                    "auth","authentication","denied","route","closed","i/o","unreachable","protocol","loop","403","400","connect","bind","not permitted"})
                    if(lower.contains(reason))found.add(reason);
                return found.isEmpty()?"other":String.join("-",found);
            }
            return "ended";
        }));
        new Thread(result,"Mihomo-test-categories").start();
        return result;
    }
    private boolean leaf(String sample,String key,boolean positive)throws Exception{
        String label=LABELS[Arrays.asList(ALL).indexOf(key)];
        JSONObject result=object("sample",sample,"key",key,"outcome","failed");
        long started=SystemClock.elapsedRealtime();
        try{
            step="compatibility";
            boolean old="v1.19.35".equals(tag)&&key.startsWith("naive-");
            assertThat(app.index().blocked(label)==old);
            if(old){
                blocked(label,key);
                assertThat(positive);
                result.put("outcome","restricted").put("positive",true).put("pid",app.connected.childPid())
                    .put("binary",app.connected.binary()).put("version",tag).put("reason","unsupported-by-target");
                return false;
            }
            step="choose";
            if(!label.equals(app.state.active().selected.get("OneVPN")))test.serial(()->app.choose("OneVPN",label));
            Engine e=app.connected;
            step="identity";identity(e,label);
            observe(sample,key,result);
            String ticket=nonce().substring(0,24);
            String target=key.equals("wg")||key.equals("ovpn")?key:"tcp";
            int source=number++;
            result.put("number",ticket).put("source",source).put("config",CoreFiles.hash(bytes(e.graph.plan.toString())));
            step="numbered";
            FutureTask<String> warnings=categories(e);
            String reply=readLocal(test.origin+"profile-wire/"+ticket+"/"+target+"/"+source);
            String safe=reply.matches("OK-[0-9]{5}|NO-VPN|(TIMEOUT|ERROR)-(bind|connect|reply)")?reply:"invalid";
            result.put("wire",safe);
            if(!safe.startsWith("OK-")){
                try{result.put("reason",warnings.get(2,TimeUnit.SECONDS));}
                catch(Exception noWarning){result.put("reason","no-warning");}
            }
            step="receiver";
            JSONObject seen=info("observed/"+key+"/"+ticket);
            result.put("exact",seen.getBoolean("exact")).put("wrong",seen.getInt("other")).put("direct",seen.getInt("bypass"));
            assertThat(ticket.equals(seen.getString("number"))&&seen.getBoolean("exact")&&seen.getInt("other")==0&&
                seen.getInt("bypass")==0&&seen.getInt("extra")==0&&("OK-"+source).equals(reply));
            step="settle";identity(e,label);
            test.serial(()->assertThat(app.settle(e)));
            result.put("outcome","passed");
            return true;
        }catch(Exception|AssertionError failure){
            result.put("step",step).put("error",failure.getClass().getSimpleName());
            bad++;
            return false;
        }finally{
            result.put("ms",SystemClock.elapsedRealtime()-started);
            event("leaf",result);
        }
    }
    private void sample(String name)throws Exception{
        Profile original=stored(name);
        String saved=fingerprint(original);
        step="offline";
        if(role.equals("restart"))assertThat(original.runtime.equals(pin));
        else test.serial(()->app.useRuntime(original,pin));
        step="select";
        test.serial(()->app.use(original.id));
        assertThat(fingerprint(app.state.active()).equals(saved));
        step="start";test.start();
        step="ready";identity(app.connected,LABELS[0]);
        String[] keys=name.equals("fixed")?new String[]{"hy2"}:name.equals("full")?ALL:FEW;
        boolean positive=false;
        for(String key:keys)positive|=leaf(name,key,positive);
        if(policy&&!name.equals("fixed")){
            step="policies";
            new MobilePolicies(this,name).measure();
        }
        step="restore";
        if(!LABELS[0].equals(app.state.active().selected.get("OneVPN")))test.serial(()->app.choose("OneVPN",LABELS[0]));
        identity(app.connected,LABELS[0]);
        test.stop();
        step="verify";
        assertThat(fingerprint(app.store.load().active()).equals(saved)&&app.state.active().runtime.equals(pin));
        checkStatus("status");
        event("sample",object("sample",name,"saved",saved,"raw",CoreFiles.hash(bytes(original.body)),
            "snapshot",original.snapshot,"positive",positive));
    }
    private File space(String run)throws Exception{
        File parent=app.getCacheDir().getCanonicalFile(),dir=new File(parent,"profiles-"+run);
        if(!dir.equals(dir.getCanonicalFile()))throw new SecurityException();
        return dir;
    }
    // The Android controller needs only a loopback challenge. It receives
    // no arbitrary target hosts, paths, certificates or process arguments.
    void run(Intent intent){
        Store initial=app.store;
        Store.State state=app.state;
        Usage initialUsage=app.usage;
        boolean done=false;
        try{
            if(!VpnSafety.laboratory(app)||app.service!=null||app.testing||app.connected!=null)throw new SecurityException();
            run=intent.getStringExtra("profiles");role=intent.getStringExtra("phase");
            if(!run.matches("[0-9a-f]{24}")||!role.matches("factory|first|second|restart|recovery|clean"))throw new SecurityException();
            File dir=space(run);
            if(role.equals("clean")){
                deletePrivate(dir);assertThat(!dir.exists());done=true;return;
            }
            String challenge=intent.getStringExtra("challenge");
            int port=intent.getIntExtra("reverse",0);
            number=intent.getIntExtra("source",0);
            if(!challenge.matches("[0-9a-f]{48}")||port<=1024||port>65535||number<22000||number>=30980)
                throw new SecurityException();
            policy=intent.getBooleanExtra("policy",false);
            trace=intent.getStringExtra("trace");
            inventory=trace!=null;
            if(inventory&&!trace.matches("[0-9a-f]{32}"))throw new SecurityException();
            base="http://127.0.0.1:"+port+"/"+challenge+"/";
            step="trust";pem=readLocal(base+"root");
            boolean warm=role.equals("factory");
            if(!warm){
                pin=ComponentChecks.selectedPin(app,intent.getStringExtra("receipt"));
                tag=CoreLink.verified(app,pin).build;
            }
            step="isolation";
            if(warm?!dir.mkdir():!dir.isDirectory())throw new SecurityException();
            test.serial(()->{
                app.store=new Store(new ContextWrapper(app){
                    @Override public File getNoBackupFilesDir(){return dir;}
                });
                app.usage=new Usage(app.store);
                app.adopt(app.store.load());
            });
            if(warm)acquire();
            step="baseline";checkStatus("status");
            assertThat(app.state.profiles.size()==3);
            event("begin",object("tag",tag,"uid",android.os.Process.myUid(),"pid",android.os.Process.myPid(),
                "host",pin.isEmpty(),"usage",app.usage.totals(LocalDate.now())[1]));
            for(String set:SETS){
                try{sample(set);}
                catch(Exception|AssertionError failure){
                    bad++;event("error",object("sample",set,"step",step,"error",failure.getClass().getSimpleName()));
                    test.stop();
                }
            }
            step="offline";checkStatus("status");app.usage.flush(true);
            event("end",object("bad",bad,"usage",app.usage.totals(LocalDate.now())[1]));
            done=true;
        }catch(Exception|AssertionError failure){
            if(run!=null&&run.matches("[0-9a-f]{24}"))event("error",object("step",step,"error",failure.getClass().getSimpleName()));
        }finally{
            pem=null;
            try{
                if(app.store!=initial){
                    test.stop();
                    test.serial(()->{app.store=initial;app.usage=initialUsage;app.adopt(state);});
                }
                if(done&&app.state==state&&app.store==initial&&app.usage==initialUsage){
                    event("done",object("bad",bad));
                    if(inventory)observer.receipt(trace,"PROFILES DONE "+trace+" "+run+" "+role);
                }
                else test.log("PROFILES FAILED");
            }catch(Exception error){test.log("PROFILES FAILED");}
        }
    }
}
