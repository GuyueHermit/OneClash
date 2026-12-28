package app.oneclash;

import android.content.Context;
import android.net.Uri;
import android.os.ParcelFileDescriptor;
import android.os.SystemClock;
import java.io.*;
import java.net.*;
import java.util.*;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicReference;
import java.util.regex.*;
import org.json.*;
import static app.oneclash.Util.*;

final class Engine implements AutoCloseable {
    final int port;
    final NetworkPath path;
    private final String secret;
    private final int pid;
    private int status=-2;
    private volatile String detail="";
    private volatile boolean tunFailure;
    private volatile int failedProviders;
    private final CountDownLatch outputDone=new CountDownLatch(1);
    volatile Config.Index index;
    private final AtomicReference<IOException> writeError=new AtomicReference<>();

    private Engine(Context c,File dir,Profile p,Store.State prefs,ParcelFileDescriptor tunnel,boolean check)throws Exception{
        if(!dir.isDirectory()&&!dir.mkdirs())throw new IOException();
        if(check)port=0;
        else try(ServerSocket reserve=new ServerSocket(0,1,InetAddress.getByName("127.0.0.1"))){port=reserve.getLocalPort();}
        secret=nonce();index=p.index;
        path=NetworkPath.detect(c);
        String configText=Config.build(p,prefs,port,secret,tunnel!=null,path);
        OfflineGeo.ensure(c,dir,configText);
        byte[] data=bytes(configText);
        File bin=new File(c.getApplicationInfo().nativeLibraryDir,"libmihomo.so");
        if(!bin.canExecute())throw new Problem("系统未解压对应架构内核，请安装通用版 APK");
        final ParcelFileDescriptor[] config,logs;
        // Serialize pipe creation and fork, including concurrent probes.
        synchronized(Native.class){
            config=ParcelFileDescriptor.createPipe();
            try{logs=ParcelFileDescriptor.createPipe();}
            catch(Throwable e){config[0].close();config[1].close();throw e;}
            try {
                pid=Native.start(bin.getAbsolutePath(),dir.getAbsolutePath(),config[0].getFd(),config[1].getFd(),
                    logs[0].getFd(),logs[1].getFd(),tunnel==null?-1:tunnel.getFd(),check);
                if(pid<=1)throw new Problem("设备无法启动内核");
            }catch(Throwable e){
                config[1].close();logs[0].close();throw e;
            }finally{config[0].close();logs[1].close();}
        }
        new Thread(()->drain(logs[0]),"OneClash-log").start();
        new Thread(()->{
            try(OutputStream writer=new ParcelFileDescriptor.AutoCloseOutputStream(config[1])){writer.write(data);}
            catch(IOException e){writeError.set(e);}
            finally{Arrays.fill(data,(byte)0);}
        },"OneClash-config").start();
    }
    private void drain(ParcelFileDescriptor fd){
        try(BufferedReader reader=new BufferedReader(new InputStreamReader(new ParcelFileDescriptor.AutoCloseInputStream(fd)))){
            String s;
            while((s=reader.readLine())!=null){
                String lower=s.toLowerCase(Locale.ROOT);
                if(lower.contains("initial proxy provider ")&&lower.contains(" error:"))failedProviders++;
                // Do not keep raw logs. They can include URLs, credentials, server names or file paths.
                if(lower.contains("not found rule-set"))detail="订阅引用了缺失的规则集";
                else if(lower.contains("unsupported proxy")||lower.contains("unsupport proxy"))detail="订阅含当前内核不支持的节点";
                else if(lower.contains("proxy")&&lower.contains("not found"))detail="规则或分组引用了不存在的节点";
                else if(lower.contains("can't download mmdb")||lower.contains("can't download asn")||lower.contains("can't download geoip.dat")||lower.contains("can't download geosite.dat"))
                    detail="无法加载 IP 或域名规则库，请检查可用空间并更新 OneClash";
                else if(lower.contains("geo")&&(lower.contains("error")||lower.contains("failed")))detail="地理规则校验失败，请检查规则分类与数据库";
                else if(lower.contains("tun")&&(lower.contains("start tun listening error")||lower.contains("start tun listener error")||lower.contains("create tun failed")||
                    lower.contains("start tun listener failed")||lower.contains("start tun error"))){
                    tunFailure=true;detail="VPN 设备初始化失败";
                }
                else if(lower.contains("parse config")&&detail.isEmpty())detail="配置校验失败，请检查节点、DNS 与规则";
                else if(lower.contains("panic:"))detail="内核在此设备上异常退出";
            }
        }catch(IOException ignored){}finally{outputDone.countDown();}
    }
    private synchronized int reap(int signal){
        if(status==-2)status=Native.reap(pid,signal);
        return status;
    }
    boolean alive(){return reap(0)==-2&&!tunFailure;}
    private Problem failure()throws InterruptedException{
        outputDone.await(150,TimeUnit.MILLISECONDS);
        if(!detail.isEmpty())return new Problem(detail);
        if(status==126)return new Problem("设备未允许执行已安装的内核，请尝试通用版");
        return new Problem("内核未能启动，请检查配置或设备兼容性（"+status+"）");
    }
    static void validate(OneClash app,Profile p,Store.State state)throws Exception{
        validateIn(app,p,state,app.store.dir(p.id,"check"),null);
    }
    static void preflight(OneClash app,Profile p,Store.State state,Request call)throws Exception{
        File scratch=new File(app.getCacheDir(),"validate-"+UUID.randomUUID());
        try{call.check();validateIn(app,p,state,scratch,call);}
        finally{deletePrivate(scratch);}
    }
    private static void validateIn(OneClash app,Profile p,Store.State state,File dir,Request call)throws Exception{
        p.index=Config.index(p);
        if(call!=null)call.check();
        try(Engine child=new Engine(app,dir,p,state,null,true)){
            long end=SystemClock.elapsedRealtime()+45000;
            while(child.reap(0)==-2){
                if(call!=null)call.check();
                if(SystemClock.elapsedRealtime()>end)throw new Problem("校验配置超时，请检查规则库或网络");
                Thread.sleep(45);
            }
            if(child.status!=0||child.writeError.get()!=null)throw child.failure();
        }
    }
    static Engine start(OneClash app,Profile p,Store.State state,ParcelFileDescriptor tunnel)throws Exception{
        if(p.index==null)throw new Problem("此配置需要重新导入");
        Engine core=new Engine(app,app.store.dir(p.id,tunnel==null?"probe":"main"),p,state,tunnel,false);
        try{
            long end=SystemClock.elapsedRealtime()+48000;
            long providerEnd=SystemClock.elapsedRealtime()+20500;
            int interval=120;
            while(true){
                if(tunnel!=null){
                    Tunnel owner=app.service;
                    if(owner==null||owner.stopping())throw new Problem("连接已取消");
                }
                if(!core.alive())throw core.failure();
                if(SystemClock.elapsedRealtime()>end)throw new Problem("内核就绪超时，请检查订阅资源下载");
                try{
                    if(core.get("/version",1600).optString("version").contains(CORE.substring(1))){
                        JSONObject providers=p.index.providers.isEmpty()?null:
                            core.get("/providers/proxies",4000).getJSONObject("providers");
                        if(providers!=null&&SystemClock.elapsedRealtime()<providerEnd&&core.pendingProviders(providers)){
                            Thread.sleep(interval);interval=Math.min(1200,interval*2);continue;
                        }
                        JSONObject result=core.get("/proxies",3000).getJSONObject("proxies");
                        if(result.has("GLOBAL")){
                            core.index=Config.live(p.index,result,providers,tunnel!=null&&"global".equals(state.mode));
                            break;
                        }
                    }
                }catch(IOException ignored){}
                Thread.sleep(120);
            }
            if(tunnel!=null&&!core.get("/configs",5000).getJSONObject("tun").optBoolean("enable"))
                throw new Problem("内核未启用 VPN 接口");
            for(Map.Entry<String,String> kv:p.selected.entrySet()){
                Config.Node group=core.index.nodes.get(kv.getKey());
                if(group==null||!group.selectable()||(group.manual&&"GLOBAL".equals(group.name)))continue;
                // Matching an automatic group's current winner does not pin it.
                if(group.members.contains(kv.getValue())&&(group.automatic||!kv.getValue().equals(group.now)))
                    core.select(kv.getKey(),kv.getValue());
            }
            core.restoreGlobal(p,tunnel!=null&&"global".equals(state.mode));
            if(!core.alive())throw core.failure();
            return core;
        }catch(Throwable e){core.close();throw e;}
    }
    // The controller starts before the first HTTP fetch. A snapshot taken
    // then has no provider nodes and some selectors still show COMPATIBLE.
    // Bound the wait by the core's request timeout, including failed feeds.
    private boolean pendingProviders(JSONObject providers){
        int pending=0;
        for(String name:index.providers){
            JSONObject provider=providers.optJSONObject(name);
            if(provider==null)return true;
            JSONArray proxies=provider.optJSONArray("proxies");
            if("HTTP".equalsIgnoreCase(provider.optString("vehicleType"))&&(proxies==null||proxies.length()==0)&&
                provider.optString("updatedAt").startsWith("0001-"))pending++;
        }
        return pending>failedProviders;
    }
    private JSONObject request(String method,String path,JSONObject body,int timeout)throws Exception{
        if(!alive())throw new Problem("内核已断开");
        HttpURLConnection c=(HttpURLConnection)new URL("http://127.0.0.1:"+port+path).openConnection(Proxy.NO_PROXY);
        try{
            c.setConnectTimeout(1400);c.setReadTimeout(timeout);c.setUseCaches(false);c.setInstanceFollowRedirects(false);
            c.setRequestMethod(method);c.setRequestProperty("Authorization","Bearer "+secret);
            if(body!=null){
                byte[] payload=bytes(body.toString());c.setRequestProperty("Content-Type","application/json");
                c.setDoOutput(true);c.setFixedLengthStreamingMode(payload.length);
                try(OutputStream stream=c.getOutputStream()){stream.write(payload);}
            }
            int code=c.getResponseCode();
            if(code<200||code>=300)throw new Problem("内核请求失败（"+code+"）");
            if(code==204)return new JSONObject();
            String data=text(read(c.getInputStream(),10*1024*1024));
            return data.isEmpty()?new JSONObject():new JSONObject(data);
        }finally{c.disconnect();}
    }
    JSONObject get(String path,int timeout)throws Exception{return request("GET",path,null,timeout);}
    void mode(String value)throws Exception{request("PATCH","/configs",object("mode",value),3500);}
    void restoreGlobal(Profile p,boolean required)throws Exception{
        Config.Node group=index.nodes.get("GLOBAL");
        if(group!=null&&!group.manual)return;
        String choice=index.globalChoice(p.selected);
        if(choice.isEmpty()){
            if(required)throw new Problem("原全局节点已失效，请先在 GLOBAL 分组选择可用节点");
        }else if(!choice.equals(group.now)){
            select("GLOBAL",choice);
            group.now=get("/proxies/GLOBAL",3000).getString("now");
            if(!choice.equals(group.now))throw new Problem("全局节点切换未生效，请重新选择节点");
        }
    }
    private static String segment(String name)throws Problem{
        if(name.isEmpty()||name.equals(".")||name.equals(".."))throw new Problem("内核对象名称无效");
        return Uri.encode(name);
    }
    void select(String group,String name)throws Exception{
        Config.Node node=index.nodes.get(group);
        if(node==null||!node.selectable()||(name.isEmpty()?!node.automatic:!node.members.contains(name)))
            throw new Problem("此分组不支持该操作");
        String route="/proxies/"+segment(group);
        if(name.isEmpty())request("DELETE",route,null,4000);
        else request("PUT",route,object("name",name),node.automatic?6500:4000);
        node.now=node.automatic?get(route,3000).getString("now"):name;
    }
    int delay(String name,String address){
        try{
            Config.Node node=index.nodes.get(name);
            if(node==null||node.group)return -1;
            String route=node.provider==null?"/proxies/"+segment(name)+"/delay":
                "/providers/proxies/"+segment(node.provider)+"/"+segment(name)+"/healthcheck";
            return get(route+"?timeout=6000&url="+Uri.encode(address),8500).getInt("delay");
        }
        catch(Exception e){return -1;}
    }
    // Authenticated localhost only. A WAN outage or slow provider is not a
    // reason to replace a working VPN descriptor or the selected node.
    boolean ready(){
        try{return alive()&&get("/configs",2000).getJSONObject("tun").optBoolean("enable");}
        catch(Exception error){return false;}
    }
    JSONObject stats()throws Exception{return get("/connections",3000);}
    void closeConnection(String id)throws Exception{request("DELETE","/connections"+(id.isEmpty()?"":"/"+Uri.encode(id)),null,4000);}
    @Override public void close(){
        if(reap(15)==-2){
            for(int i=0;i<35;i++){
                SystemClock.sleep(30);
                if(reap(i>22?9:0)!=-2)return;
            }
            if(reap(9)==-2)new Thread(()->{while(reap(9)==-2)SystemClock.sleep(150);},"OneClash-reap").start();
        }
    }
}
