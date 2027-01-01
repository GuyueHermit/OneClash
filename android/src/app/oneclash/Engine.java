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
    final String profileId;
    final Object meter=new Object();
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

    private Engine(OneClash c,File dir,Profile p,Store.State prefs,ParcelFileDescriptor tunnel,boolean check,Mihomo selection)throws Exception{
        profileId=p.id;
        if(!dir.isDirectory()&&!dir.mkdirs())throw new IOException();
        if(check)port=0;
        else try(ServerSocket reserve=new ServerSocket(0,1,InetAddress.getByName("127.0.0.1"))){port=reserve.getLocalPort();}
        secret=nonce();index=p.index;
        path=NetworkPath.detect(c);
        String configText=Config.build(p,prefs,port,secret,tunnel!=null,path);
        OfflineGeo.ensure(c,dir,configText);
        byte[] data=bytes(configText);
        File bin=Mihomo.executable(c,selection);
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
        validateIn(app,p,state,app.store.dir(p.id,"check"),null,app.core);
    }
    static void preflight(OneClash app,Profile p,Store.State state,Request call)throws Exception{
        File scratch=new File(app.getCacheDir(),"validate-"+UUID.randomUUID());
        try{call.check();validateIn(app,p,state,scratch,call,app.core);}
        finally{deletePrivate(scratch);}
    }
    static void checkCore(OneClash app,Profile p,Mihomo selected)throws Exception{
        File scratch=new File(app.getCacheDir(),"validate-"+UUID.randomUUID());
        try{validateIn(app,p,app.state,scratch,null,selected);}
        finally{deletePrivate(scratch);}
    }
    private static void validateIn(OneClash app,Profile p,Store.State state,File dir,Request call,Mihomo selected)throws Exception{
        p.index=Config.index(p);
        if(call!=null)call.check();
        try(Engine child=new Engine(app,dir,p,state,null,true,selected)){
            long end=SystemClock.elapsedRealtime()+45000;
            while(child.reap(0)==-2){
                if(call!=null)call.check();
                if(SystemClock.elapsedRealtime()>end)throw new Problem("校验配置超时，请检查规则库或网络");
                Thread.sleep(45);
            }
            if(child.status!=0||child.writeError.get()!=null)throw child.failure();
        }
    }
    // Own exactly one temporary child, from fork through provider startup.
    // Killing it interrupts blocked controller requests without touching the VPN.
    static final class Probe {
        private volatile boolean stopped;
        private volatile Engine child;
        volatile String reason="已停止";
        final boolean preview;
        Probe(){this(false);}
        Probe(boolean preview){this.preview=preview;}
        void attach(Engine e)throws InterruptedIOException{
            child=e;if(stopped){e.reap(9);throw new InterruptedIOException();}
        }
        void check()throws InterruptedIOException{if(stopped)throw new InterruptedIOException();}
        void stop(){stop("已停止");}
        synchronized void stop(String why){
            if(stopped)return;
            reason=why;stopped=true;Engine e=child;if(e!=null)e.reap(9);
        }
        boolean stopped(){return stopped;}
    }
    private static final String PROOF_SCOPE=java.util.UUID.randomUUID().toString().replace("-","");
    private volatile long epoch;
    private volatile Map<String,Long> versions=Collections.emptyMap();
    private long revision;
    private boolean guarded;
    int fullReads,summaryReads;
    static Engine start(OneClash app,Profile p,Store.State state,ParcelFileDescriptor tunnel)throws Exception{
        return start(app,p,state,tunnel,null);
    }
    static Engine start(OneClash app,Profile p,Store.State state,ParcelFileDescriptor tunnel,Probe job)throws Exception{
        if(p.index==null)throw new Problem("此配置需要重新导入");
        if(job!=null)job.check();
        Mihomo selected=app.core;
        Engine core=new Engine(app,app.store.dir(p.id,tunnel==null?"probe":"main"),p,state,tunnel,false,selected);
        try{
            if(job!=null)job.attach(core);
            core.guarded=tunnel!=null&&"global".equals(state.mode);
            long end=SystemClock.elapsedRealtime()+48000;
            long providerEnd=SystemClock.elapsedRealtime()+20500;
            int interval=100;
            while(true){
                if(job!=null)job.check();
                if(tunnel!=null){
                    Tunnel owner=app.service;
                    if(owner==null||owner.stopping())throw new Problem("连接已取消");
                }
                if(!core.alive())throw core.failure();
                if(SystemClock.elapsedRealtime()>end)throw new Problem("内核就绪超时，请检查订阅资源下载");
                try{
                    DirectorySnapshot stateInfo=core.directory(false);
                    if(stateInfo.epoch!=0&&stateInfo.current.containsKey("GLOBAL")&&
                        ((stateInfo.pending<=core.failedProviders&&stateInfo.versions.keySet().containsAll(p.index.providers))
                            ||SystemClock.elapsedRealtime()>=providerEnd)){
                        DirectorySnapshot all=core.directory(true);
                        core.index=all.index(p.index,core.guarded);
                        core.versions=all.versions;
                        core.epoch=all.epoch;
                        break;
                    }
                }catch(Problem permanent){throw permanent;}
                catch(IOException transientFailure){/* controller not yet listening or provider revision changed */}
                for(int slept=0;slept<interval;slept+=80){
                    if(job!=null)job.check();
                    if(tunnel!=null&&(app.service==null||app.service.stopping()))throw new Problem("连接已取消");
                    Thread.sleep(Math.min(80,interval-slept));
                }
                interval=Math.min(1000,interval*2);
            }
            if(selected!=null&&!selected.tag.equals(core.get("/version",5000).optString("version")))
                throw new Problem("实际启动的内核版本与选择不符");
            if(tunnel!=null&&!core.get("/configs",5000).getJSONObject("tun").optBoolean("enable"))
                throw new Problem("内核未启用 VPN 接口");
            for(Map.Entry<String,String> kv:p.selected.entrySet()){
                Config.Node group=core.index.nodes.get(kv.getKey());
                if(group==null||!group.selectable())continue;
                String choice=core.index.restore(kv.getValue(),group);
                boolean global=group.manual&&"GLOBAL".equals(group.name);
                if(core.index.changedType(kv.getValue(),choice)){
                    core.select(group.name,choice,false);
                }else if(choice==null){
                    // An unbound legacy name cannot inherit a changing
                    // provider's first member through an unpinned group.
                    if(!global||kv.getValue().startsWith("⟦")||!core.index.providers.isEmpty()){
                        core.request("POST","/oneclash",object("epoch",core.epoch,"group",group.name,
                            "pin",core.index.bind(kv.getValue(),group)),3000);
                        group.now="REJECT";
                    }
                }else if(!global)core.select(group.name,choice,kv.getValue().startsWith(Config.Index.GRANT));
            }
            core.restoreGlobal(p,core.guarded);
            core.request("POST","/oneclash",object("epoch",core.epoch),3000);
            if(job!=null)job.check();
            if(!core.alive())throw core.failure();
            return core;
        }catch(Throwable e){core.close();throw e;}
    }
    private DirectorySnapshot directory(boolean full)throws IOException{
        if(full)fullReads++;else summaryReads++;
        HttpURLConnection c=(HttpURLConnection)new URL("http://127.0.0.1:"+port+"/oneclash"+(full?"?full=1":"")).openConnection(Proxy.NO_PROXY);
        try{
            c.setConnectTimeout(900);c.setReadTimeout(full?10000:2500);c.setUseCaches(false);c.setInstanceFollowRedirects(false);
            c.setRequestProperty("Authorization","Bearer "+secret);
            c.setRequestProperty("X-OneClash-Scope",PROOF_SCOPE);
            int status=c.getResponseCode();
            if(status==409)throw new IOException("provider changed");
            if(status==422)throw new Problem("节点目录过大或同一集合存在重名，请精简订阅或调整名称");
            if(status!=200)throw new Problem("内核节点目录不可用（"+status+"）");
            return new DirectorySnapshot(full).read(c.getInputStream());
        }finally{c.disconnect();}
    }
    boolean refresh(OneClash app)throws Exception{
        Config.Index old=index;
        long stamp;
        synchronized(this){stamp=revision;if((stamp&1)!=0)return false;}
        DirectorySnapshot data=directory(false);
        if(data.epoch!=epoch)return false;
        boolean changed=!versions.equals(data.versions);
        Config.Index replacement=null;
        if(changed){
            data=directory(true);
            if(data.epoch!=epoch)return false;
            replacement=data.index(old,guarded);
        }
        synchronized(this){
            if(app.connected!=this||stamp!=revision||old!=index)return false;
            if(replacement!=null){index=replacement;versions=data.versions;}
            else for(String group:old.groups){
                Config.Node n=old.nodes.get(group);
                String current=data.current.get(group);
                if(current!=null&&!n.now.equals(current)){n.now=current;changed=true;}
            }
        }
        return changed;
    }
    private JSONObject request(String method,String path,JSONObject body,int timeout)throws Exception{
        if(!alive())throw new Problem("内核已断开");
        HttpURLConnection c=(HttpURLConnection)new URL("http://127.0.0.1:"+port+path).openConnection(Proxy.NO_PROXY);
        try{
            c.setConnectTimeout(1400);c.setReadTimeout(timeout);c.setUseCaches(false);c.setInstanceFollowRedirects(false);
            c.setRequestMethod(method);c.setRequestProperty("Authorization","Bearer "+secret);
            c.setRequestProperty("X-OneClash-Scope",PROOF_SCOPE);
            if(body!=null){
                byte[] payload=bytes(body.toString());c.setRequestProperty("Content-Type","application/json");
                c.setDoOutput(true);c.setFixedLengthStreamingMode(payload.length);
                try(OutputStream stream=c.getOutputStream()){stream.write(payload);}
            }
            int code=c.getResponseCode();
            if((code==408||code==504)&&(path.contains("/delay?")||path.contains("/healthcheck?")))
                throw new SocketTimeoutException();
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
        String saved=p.selected.get("GLOBAL");
        if(group==null||!group.manual)return;
        if(saved!=null&&index.held(group,p.selected)&&
            (!index.providers.isEmpty()||saved.startsWith("⟦")||index.changedType(saved,index.restore(saved,group))))return;
        String choice=index.globalChoice(p.selected);
        if(choice.isEmpty()){
            if(required)throw new Problem("原全局节点已失效，请先在 GLOBAL 分组选择可用节点");
            // MATCH,GLOBAL is legal in rule mode as well.
            if(saved!=null&&index.restore(saved,group)==null)restoreMissing("GLOBAL",saved);
        }else if(!choice.equals(group.now)||p.selected.containsKey("GLOBAL")){
            String stored=p.selected.get("GLOBAL");
            select("GLOBAL",choice,stored==null||stored.startsWith(Config.Index.GRANT));
            if(!choice.equals(group.now))throw new Problem("全局节点切换未生效，请重新选择节点");
        }
    }
    private static String segment(String name)throws Problem{
        if(name.isEmpty()||name.equals(".")||name.equals(".."))throw new Problem("内核对象名称无效");
        return Uri.encode(name);
    }
    void restoreMissing(String group,String saved)throws Exception{
        Config.Node node=index.nodes.get(group);
        if(node==null)throw new Problem("分组已变化");
        String prior=index.restore(saved,node);
        request("POST","/oneclash",object("epoch",epoch,"group",group,"pin",prior==null?index.bind(saved,node):prior),3000);
        node.now=get("/proxies/"+segment(group),3000).getString("now");
    }
    void select(String group,String name)throws Exception{select(group,name,false);}
    void select(String group,String name,boolean grant)throws Exception{
        Config.Node node=index.nodes.get(group);
        if(node==null||!node.selectable()||(name.isEmpty()?!node.automatic:!node.members.contains(name)))
            throw new Problem("此分组不支持该操作");
        synchronized(this){revision++;}
        try{
        String route="/proxies/"+segment(group);
        if(name.isEmpty())request("DELETE",route,null,4000);
        else if(Config.BUILT_INS.contains(name)||(grant&&index.directAlias(name)))
            request("PUT",route,object("name",name),node.automatic?6500:4000);
        else request("POST","/oneclash",object("epoch",epoch,"group",group,"pin",name),3000);
        node.now=get(route,3000).getString("now");
        }finally{synchronized(this){revision++;}}
    }
    boolean unchanged(String key){
        Config.Node node=index.nodes.get(key);
        if(node==null)return false;
        if(node.provider==null)return true;
        try{
            DirectorySnapshot now=directory(false);
            Long version=versions.get(node.provider);
            return now.epoch==epoch&&version!=null&&version.equals(now.versions.get(node.provider));
        }catch(Exception unavailable){return false;}
    }
    void run(Benchmark plan,Probe job,Map<String,String> guards,Frame event)throws Exception{
        job.check();
        HttpURLConnection c=(HttpURLConnection)new URL("http://127.0.0.1:"+port+"/oneclash/measure").openConnection(Proxy.NO_PROXY);
        try{
            c.setConnectTimeout(1500);c.setReadTimeout(plan.timeout*3+32000);
            c.setUseCaches(false);c.setInstanceFollowRedirects(false);
            c.setRequestMethod("POST");c.setRequestProperty("Authorization","Bearer "+secret);
            c.setRequestProperty("X-OneClash-Scope",PROOF_SCOPE);
            byte[] body=bytes(plan.request(epoch).put("Proofs",new JSONObject(guards)).toString());
            c.setRequestProperty("Content-Type","application/json");c.setDoOutput(true);c.setFixedLengthStreamingMode(body.length);
            try(OutputStream stream=c.getOutputStream()){stream.write(body);}
            int code=c.getResponseCode();
            if(code!=200)throw new Problem(code==409?"测速环境已变化，请重试":"内核测速请求失败（"+code+"）");
            try(BufferedReader reader=new BufferedReader(new InputStreamReader(c.getInputStream(),java.nio.charset.StandardCharsets.UTF_8))){
                for(int i=0;i<=plan.names.size();i++){
                    String line=reader.readLine();job.check();
                    if(line==null||line.length()>32768)break;
                    JSONObject frame=new JSONObject(line);
                    event.accept(frame);
                    if(frame.getBoolean("End"))return;
                }
            }
            throw new Problem("测速意外中断");
        }finally{c.disconnect();}
    }
    interface Frame {void accept(JSONObject frame)throws Exception;}
    int delay(String name,String address){
        try{
            Config.Node node=index.nodes.get(name);
            if(node==null||node.group)return 0;
            String route=node.provider==null?"/proxies/"+segment(name)+"/delay":
                "/providers/proxies/"+segment(node.provider)+"/"+segment(node.raw())+"/healthcheck";
            return get(route+"?timeout=6000&url="+Uri.encode(address),8500).getInt("delay");
        }
        catch(SocketTimeoutException e){return -1;}
        catch(Exception e){return 0;}
    }
    // Authenticated localhost only. A WAN outage or slow provider is not a
    // reason to replace a working VPN descriptor or the selected node.
    boolean ready(){
        try{return alive()&&get("/configs",2000).getJSONObject("tun").optBoolean("enable");}
        catch(Exception error){return false;}
    }
    JSONObject stats()throws Exception{return get("/connections",3000);}
    void closeConnection(String id)throws Exception{
        if(id.trim().isEmpty()||id.equals(".")||id.equals(".."))throw new Util.Problem("缺少连接标识，请刷新后重试");
        request("DELETE","/connections/"+Uri.encode(id),null,4000);
    }
    void closeAllConnections()throws Exception{request("DELETE","/connections",null,4000);}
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
