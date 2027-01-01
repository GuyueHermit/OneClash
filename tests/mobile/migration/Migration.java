package app.oneclash.dev.migration;

import android.app.Instrumentation;
import app.oneclash.PortIntervals;
import android.content.Context;
import android.os.*;
import java.io.*;
import java.lang.reflect.*;
import java.nio.file.Files;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.time.LocalDate;
import java.util.*;
import org.json.*;

// Runs only under an explicit AOSP test install with the same development
// certificate. The target APK does not include this code or any test hooks.
// Use the actual storage classes in both versions without linking either DEX.
public final class Migration extends Instrumentation {
    private Bundle options;
    private Context app;
    private String step="start";
    private final String id="879ce2fa-a3df-491d-a0e6-d65b6b5b4d49";
    private final String other="d37024d4-81bd-4d21-8c65-9c4068e6f047";
    private static final String YAML="proxies:\n"+
        "  - {name: East, type: http, server: 127.0.0.1, port: 18901}\n"+
        "  - {name: West, type: http, server: 127.0.0.1, port: 18902}\n"+
        "proxy-groups:\n  - {name: Main, type: select, proxies: [East, West]}\n"+
        "dns: {enable: true, enhanced-mode: redir-host, nameserver: [127.0.0.1]}\nrules: ['MATCH,Main']\n";
    @Override public void onCreate(Bundle args){super.onCreate(args);options=args;start();}
    private void require(boolean value){if(!value)throw new AssertionError(step);}
    private Class<?> type(String name)throws Exception{
        return app.getClassLoader().loadClass("app.oneclash."+name);
    }
    private static Object member(Object owner,String name)throws Exception{
        Field f=owner.getClass().getDeclaredField(name);f.setAccessible(true);return f.get(owner);
    }
    private static void update(Object owner,String name,Object value)throws Exception{
        Field f=owner.getClass().getDeclaredField(name);f.setAccessible(true);f.set(owner,value);
    }
    private static Object call(Object owner,String name,Class<?>[] signature,Object...args)throws Exception{
        boolean shared=owner instanceof Class<?>;
        Class<?> cls=shared?(Class<?>)owner:owner.getClass();
        Method fn=cls.getDeclaredMethod(name,signature);fn.setAccessible(true);return fn.invoke(shared?null:owner,args);
    }
    private static Object get(Object owner,String name)throws Exception{return call(owner,name,new Class<?>[0]);}
    private String digest(File f)throws Exception{
        require(f.isFile()&&!Files.isSymbolicLink(f.toPath())&&f.length()>28&&f.length()<1024*1024);
        byte[] raw=Files.readAllBytes(f.toPath());
        require(!new String(raw,StandardCharsets.ISO_8859_1).contains("lab-etag-private"));
        byte[] hash=MessageDigest.getInstance("SHA-256").digest(raw);
        StringBuilder text=new StringBuilder();
        for(byte b:hash)text.append(String.format(Locale.ROOT,"%02x",b&255));
        return text.toString();
    }
    private JSONObject example(String key)throws Exception{
        return new JSONObject().put("id",key).put("title",key.equals(id)?"演练一":"演练二")
            .put("url","").put("body",YAML).put("hours",0).put("refreshed",1701234567890L)
            .put("etag","lab-etag-private").put("modified","Synthetic").put("used",24).put("total",80)
            .put("alternate",YAML.replace("18902","18903")).put("staged",false)
            .put("rules",new JSONArray().put("DOMAIN,local-extra.invalid,REJECT"))
            .put("favorites",new JSONArray().put("West"))
            .put("selected",new JSONObject().put("Main","West").put("GLOBAL","Main"));
    }
    private void seed(Object store,Object state,LocalDate day)throws Exception{
        require(get(state,"active")==null&&((List<?>)member(state,"profiles")).isEmpty());
        step="seed";
        Constructor<?> ctor=type("Profile").getDeclaredConstructor(JSONObject.class);ctor.setAccessible(true);
        for(String key:new String[]{other,id}){
            Object p=ctor.newInstance(example(key));
            call(state,"put",new Class<?>[]{type("Profile"),boolean.class},p,true);
        }
        update(state,"theme","dark");update(state,"mode","global");update(state,"reconnect",false);
        update(state,"systemHeadings",true);update(state,"illustration",false);
        update(state,"test","http://127.0.0.1:18899/delay");
        save(store,state);
        step="seed-usage";
        Object usage=member(app,"usage");
        call(usage,"observe",new Class<?>[]{Object.class,String.class,JSONObject.class,LocalDate.class},new Object(),id,
            new JSONObject().put("downloadTotal",123456).put("uploadTotal",251),day);
        call(usage,"flush",new Class<?>[]{boolean.class},true);
    }
    private void save(Object store,Object state)throws Exception{
        call(store,"save",new Class<?>[]{type("Store$State")},state);
    }
    private void verify(Object state,LocalDate day,boolean upgraded)throws Exception{
        step="profiles";
        require(id.equals(member(state,"activeId"))&&((List<?>)member(state,"profiles")).size()==2);
        require("dark".equals(member(state,"theme"))&&"global".equals(member(state,"mode"))&&
            !(boolean)member(state,"reconnect")&&(boolean)member(state,"systemHeadings")&&!(boolean)member(state,"illustration")&&
            "http://127.0.0.1:18899/delay".equals(member(state,"test")));
        for(String key:new String[]{id,other}){
            Object p=call(state,"profile",new Class<?>[]{String.class},key);
            JSONObject expected=example(key),actual=(JSONObject)get(p,"encode");
            for(Iterator<String> it=expected.keys();it.hasNext();){
                String field=it.next();step="check-"+field;
                require(expected.get(field).toString().equals(actual.get(field).toString()));
            }
            if(upgraded)require(actual.getString("runtime").isEmpty()&&!actual.getBoolean("review"));
        }
        step="usage";
        long[] totals=(long[])call(member(app,"usage"),"totals",new Class<?>[]{LocalDate.class},day);
        require(totals[0]==123707&&totals[1]==123707);
    }
    // Optional historical comparison. Launch the installed 1.8.2 VPN via its
    // normal service entry. Do not use a build containing a replaced library.
    private void intervals(Bundle out)throws Exception{
        step="interval-guard";
        require("1.8.2".equals(app.getPackageManager().getPackageInfo(app.getPackageName(),0).versionName));
        require(android.net.VpnService.prepare(app)==null);
        Object state=member(app,"state");
        require(get(state,"active")==null&&((List<?>)member(state,"profiles")).isEmpty());
        String body=PortIntervals.PROFILE;
        step="interval-profile";
        Constructor<?> ctor=type("Profile").getDeclaredConstructor(JSONObject.class);ctor.setAccessible(true);
        Object p=ctor.newInstance(new JSONObject().put("id",id).put("title","TCP laboratory")
            .put("url","").put("body",body).put("hours",0));
        update(p,"index",call(type("Config"),"index",new Class<?>[]{type("Profile")},p));
        call(state,"put",new Class<?>[]{type("Profile"),boolean.class},p,true);
        update(state,"test","http://127.0.0.1:18899/delay");
        update(state,"reconnect",false);
        call(app,"save",new Class<?>[]{type("Store$State")},state);
        step="interval-start";
        android.content.Intent start=(android.content.Intent)call(type("Tunnel"),"connect",
            new Class<?>[]{Context.class,long.class},app,get(app,"ticket"));
        try{
            app.startForegroundService(start);
            long end=SystemClock.elapsedRealtime()+20000;
            while(!(boolean)get(app,"online")&&SystemClock.elapsedRealtime()<end)SystemClock.sleep(50);
            Object live=member(app,"connected");
            require(live!=null&&(boolean)get(live,"alive")&&(boolean)get(app,"online"));
            step="interval-identity";
            Class<?>[] params={String.class,int.class};
            JSONObject liveCfg=(JSONObject)call(live,"get",params,"/configs",2500);
            JSONObject tun=liveCfg.getJSONObject("tun");
            require(tun.getBoolean("enable")&&"gvisor".equalsIgnoreCase(tun.getString("stack")));
            String version=((JSONObject)call(live,"get",params,"/version",2500)).getString("version");
            require(version.matches("v[0-9]+\\.[0-9]+\\.[0-9]+"));
            int pid=(int)member(live,"pid");
            require(pid>0);
            step="interval-pairs";
            String[] rows=PortIntervals.run(options.getString("ticket",""),()->{
                try{return member(app,"connected")==live&&(boolean)get(live,"alive")&&(boolean)get(app,"online");}
                catch(Exception ignored){return false;}
            });
            require(rows.length==24&&member(app,"connected")==live&&(int)member(live,"pid")==pid);
            out.putString("stack","gvisor");
            out.putString("version",version);
            out.putString("pid",Integer.toString(pid));
            for(int i=0;i<rows.length;i++)out.putString("interval"+i,rows[i]);
        }finally{
            Object service=member(app,"service");
            if(service!=null)get(service,"requestStop");
            long end=SystemClock.elapsedRealtime()+10000;
            while(member(app,"service")!=null&&SystemClock.elapsedRealtime()<end)SystemClock.sleep(50);
            require(member(app,"service")==null&&member(app,"connected")==null);
        }
        out.putString("check","complete");
    }
    @Override public void onStart(){
        Bundle out=new Bundle();
        try{
            step="identity";
            app=getTargetContext().getApplicationContext();
            String phase=options.getString("stage","");
            require("ranchu".equals(Build.HARDWARE)&&Build.VERSION.SDK_INT==36&&
                "x86_64".equals(Build.SUPPORTED_ABIS[0])&&"app.oneclash.dev".equals(app.getPackageName())&&
                phase.matches("seed|migrate|reopen|intervals"));
            require("app.oneclash.OneClash".equals(app.getClass().getName()));
            step="load";
            long end=SystemClock.elapsedRealtime()+20000;
            while((boolean)member(app,"loading")&&SystemClock.elapsedRealtime()<end)SystemClock.sleep(20);
            require(!(boolean)member(app,"failed")&&!(boolean)member(app,"loading")&&member(app,"service")==null);
            if(phase.equals("intervals")){
                require(!new File(app.getNoBackupFilesDir(),"profiles.dat").exists());
                intervals(out);finish(-1,out);return;
            }
            Object store=member(app,"store");
            File root=app.getNoBackupFilesDir();
            File file=new File(root,"profiles.dat"),backup=new File(root,"profiles-before-v2.dat");
            boolean old=phase.equals("seed");
            LocalDate day=LocalDate.parse(options.getString("day",""));
            if(old){
                require(!file.exists()&&!backup.exists());
                seed(store,member(app,"state"),day);
            }
            Object state=get(store,"load");
            verify(state,day,!old);
            if(!old){
                step="backup";
                String original=options.getString("original","");
                require(original.equals(digest(backup)));
                if(phase.equals("migrate")){
                    require(original.equals(digest(file)));
                    step="save";save(store,state);
                    require(!original.equals(digest(file)));
                }else require(options.getString("written","").equals(digest(file)));
                state=get(store,"load");
                verify(state,day,true);
                require(original.equals(digest(backup)));
                step="preflight";
                Object p=get(state,"active");
                call(type("Engine"),"validate",new Class<?>[]{type("OneClash"),type("Profile"),type("Store$State")},app,p,state);
                require(member(p,"index")!=null&&member(app,"service")==null);
                out.putString("backup",digest(backup));
            }
            out.putString("written",digest(file));
            out.putString("usage",digest(new File(root,"usage.dat")));
            out.putString("uid",Integer.toString(android.os.Process.myUid()));
            out.putString("stage",phase);
            out.putString("check","passed");
            finish(-1,out);
        }catch(Throwable failure){
            if(failure instanceof InvocationTargetException&&failure.getCause()!=null)failure=failure.getCause();
            out.putString("check","failed-"+step+"-"+failure.getClass().getSimpleName());finish(0,out);
        }
    }
}
