package app.oneclash;

import android.content.Context;
import android.net.Uri;
import android.os.ParcelFileDescriptor;
import android.os.SystemClock;
import java.io.*;
import java.net.*;
import java.util.*;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.regex.*;
import org.json.*;
import static app.oneclash.Util.*;

final class Engine implements AutoCloseable {
    final int port;
    final String profileId;
    final Usage.Meter meter;
    final NetworkPath path;
    private final String secret;
    final OneClash app;
    final NativeGraph graph;
    final Config.Index index;
    final String runtime,version;
    private final String marker="ready-"+nonce();
    private volatile String expectedMode;
    final CoreFiles files;
    private CoreProcess child;
    String binary(){return child.binary;}
    static boolean validIdentity(String value){
        return value!=null&&value.matches("(?:内置版|官方版) v?[0-9.]{5,32} · [a-f0-9]{12}");
    }
    String identity(){
        return (runtime.isEmpty()?"内置版 ":"官方版 ")+version+" · "+binary().substring(0,12);
    }
    int childPid(){return child==null?-1:child.pid;}
    private final EngineInstall image;
    private final VpnAdapter adapter;
    private volatile CoreProcess relay;
    private Probe parent;
    private volatile boolean closed;
    int fullReads,summaryReads,providerReads,providerPolls;
    static int freePort()throws IOException{
        try(ServerSocket reserve=new ServerSocket(0,1,InetAddress.getByName("127.0.0.1"))){return reserve.getLocalPort();}
    }
    private Engine(OneClash owner,NativeGraph graph,JSONObject config,boolean vpn)throws Exception{
        this.app=owner;this.graph=graph;meter=new Usage.Meter(graph);
        port=freePort();secret=nonce();
        expectedMode=config.getString("mode");
        index=graph.index;profileId=graph.profile.id;runtime=graph.profile.runtime;path=graph.path;
        image=EngineInstall.resolve(owner,runtime);
        version=runtime.isEmpty()?CORE:CoreLink.version(owner,runtime);
        adapter=vpn?new VpnAdapter(port):null;
        files=new CoreFiles(owner);
        try{
            graph.files.attach(files);files.set(sealedInput(config));
        }catch(Throwable error){files.close();throw error;}
    }
    private String sealedInput(JSONObject config)throws Exception{
        JSONObject job=NativeGraph.copy(config,"tun");
        if(adapter!=null){
            if(index.guarded){
                JSONArray guarded=VpnSafety.guarded(job);
                if(guarded==null)throw new Problem(VpnSafety.PROCESS);
                job.put("rules",guarded);
            }
            adapter.configure(job);
        }
        job.put("external-controller","127.0.0.1:"+port);job.put("secret",secret);
        job.getJSONArray("proxy-groups").put(object("name",marker,"hidden",true,"type","select","proxies",new JSONArray().put("REJECT")));
        return NativeGraph.yaml(job);
    }
    static Engine open(OneClash app,NativeGraph graph,JSONObject config,ParcelFileDescriptor fd,
                       Probe job,Request request,boolean check)throws Exception{
        Engine session=new Engine(app,graph,config,fd!=null);
        try{
            if(job!=null)job.attach(session);
            if(request!=null)request.check();
            session.files.materialize(app,app);
            if(check)try(CoreProcess verifier=session.files.launch(session.image,true)){verifier.checked();}
            if(job!=null)job.check();
            if(request!=null)request.check();
            session.child=session.files.launch(session.image,false);
            session.waitReady(job,request,fd!=null);
            // Lab-only root: some dialers capture the CA pool before the
            // first parse installs it. Replay identical bytes behind the
            // closed gate, then verify mode, listeners and marker again.
            if(FactoryBuild.EMULATOR_TEST&&VpnSafety.laboratory(app)&&config.has("tls")){
                session.request("PUT","/configs?force=true",object("payload",session.sealedInput(config)),30000);
                session.waitReady(job,request,fd!=null);
            }
            return session;
        }catch(Throwable failed){session.close();throw failed;}
    }
    boolean alive(){return !closed&&child!=null&&child.alive()&&!child.badInput()&&(relay==null||relay.alive());}
    private void abort(){
        CoreProcess p=child;if(p!=null)p.abort();
        CoreProcess link=relay;if(link!=null)link.abort();
    }
    private void waitReady(Probe job,Request request,boolean vpn)throws Exception{
        long until=SystemClock.elapsedRealtime()+42000;
        for(;;){
            if(job!=null)job.check();
            if(request!=null)request.check();
            if(vpn&&(app.service==null||app.service.stopping()))throw new Problem("连接已取消");
            if(!alive()){
                if(child==null)throw new Problem("官方版已退出");
                IOException error=child.failure();
                if(error instanceof CoreProcess.Unsupported)throw error;
                throw new Problem(error.getMessage());
            }
            if(SystemClock.elapsedRealtime()>=until)throw new Problem("内核就绪超时，未接管流量");
            HttpURLConnection test=(HttpURLConnection)new URL("http://127.0.0.1:"+port+"/version").openConnection(Proxy.NO_PROXY);
            try{
                test.setConnectTimeout(750);test.setReadTimeout(1000);test.setInstanceFollowRedirects(false);test.setUseCaches(false);
                if(test.getResponseCode()!=401)throw new Problem("管理接口未启用认证");
                break;
            }catch(ConnectException|SocketTimeoutException preparing){Thread.sleep(40);}
            finally{test.disconnect();}
        }
        if(!version.equals(get("/version",4500).opt("version")))throw new Problem("运行版本与选定的 Mihomo 不一致");
        // A controller can answer before Mihomo finishes applying the
        // configuration. Query the unique, hidden REJECT marker and the
        // actual mode. No delay alone can grant access to the VPN.
        for(;;){
            if(job!=null)job.check();
            if(request!=null)request.check();
            if(!alive()||SystemClock.elapsedRealtime()>=until)throw new Problem("配置尚未就绪，未接管流量");
            JSONObject state=get("/configs",4500);
            if(expectedMode.equalsIgnoreCase(ControlReply.gatedMode(state))){
                try{
                    JSONObject mark=get("/proxies/"+marker,3500);
                    if(marker.equals(mark.opt("name"))&&"REJECT".equals(mark.opt("now")))break;
                    throw new Problem("启动标识校验失败");
                }catch(FileNotFoundException pending){}
            }
            Thread.sleep(35);
        }
    }
    static NativeGraph prepare(OneClash owner,Profile p,Store.State state,Request request,boolean vpn)throws Exception{
        ProtocolCheck policy=new ProtocolCheck();
        for(;;){
            if(request!=null)request.check();
            NativeGraph graph=new NativeGraph(owner,p,state,vpn);
            policy.apply(graph);
            try{
                graph.compile(owner,null,request,false,false);
                JSONObject dry=NativeGraph.copy(graph.plan);
                NativeGraph.silent(dry);
                try(Engine verifier=open(owner,graph,dry,null,null,request,true)){graph.verify(verifier);}
                if(request!=null)request.check();
                return graph;
            }catch(CoreProcess.Unsupported error){policy.confirm(owner,graph,error,null,request);}
        }
    }
    static void validate(OneClash app,Profile p,Store.State state)throws Exception{
        NativeGraph graph=prepare(app,p,state,null,false);
        p.index=graph.index;
    }
    static void preflight(OneClash app,Profile p,Store.State state,Request request)throws Exception{
        request.check();
        NativeGraph graph=prepare(app,p,state,request,false);
        p.index=graph.index;
    }
    // Own exactly one temporary child, from fork through provider startup.
    // Killing it interrupts blocked controller requests without touching the VPN.
    static final class Probe {
        private volatile boolean stopped;
        private final Set<Engine> children=ConcurrentHashMap.newKeySet();
        private final AtomicInteger starts=new AtomicInteger();
        boolean released(){return starts.get()>0&&children.isEmpty();}
        volatile String reason="已停止";
        final boolean preview;
        Probe(){this(false);}
        Probe(boolean preview){this.preview=preview;}
        void attach(Engine e)throws InterruptedIOException{
            children.add(e);starts.incrementAndGet();e.parent=this;
            if(stopped){e.abort();throw new InterruptedIOException();}
        }
        void check()throws InterruptedIOException{if(stopped)throw new InterruptedIOException();}
        void stop(){stop("已停止");}
        synchronized void stop(String why){
            if(stopped)return;
            reason=why;stopped=true;for(Engine e:children)e.abort();
        }
        boolean stopped(){return stopped;}
    }
    static Engine start(OneClash app,Profile p,Store.State state,ParcelFileDescriptor fd)throws Exception{
        return start(app,p,state,fd,null);
    }
    static Engine start(OneClash app,Profile p,Store.State state,ParcelFileDescriptor fd,Probe job)throws Exception{
        if(fd!=null)return start(app,prepare(app,p,state,null,true),fd,job);
        ProtocolCheck policy=new ProtocolCheck();
        for(;;){
            if(job!=null)job.check();
            NativeGraph graph=new NativeGraph(app,p,state,false);
            policy.apply(graph);
            try{
                graph.compile(app,job,null,true,job!=null&&job.preview);
                return start(app,graph,null,job);
            }catch(CoreProcess.Unsupported error){policy.confirm(app,graph,error,job,null);}
        }
    }
    static Engine start(OneClash app,NativeGraph graph,ParcelFileDescriptor fd,Probe job)throws Exception{
        Engine engine=open(app,graph,graph.plan,fd,job,null,false);
        try{
            graph.verify(engine);
            if(job!=null)job.check();
            if(fd!=null){
                Tunnel owner=app.service;
                if(owner==null||owner.stopping()||NetworkPath.detect(app)!=engine.path)throw new Problem("网络路径已变更，请重新连接");
                engine.relay=engine.adapter.start(app,engine.files.home,fd);
                if(!engine.ready())throw new Problem("VPN 接管校验失败");
                graph.releaseVpnInput();
            }
            return engine;
        }catch(Throwable failed){engine.close();throw failed;}
    }
    boolean refresh(OneClash owner)throws Exception{
        if(owner!=app||!alive())throw new Problem("内核已断开");
        JSONObject current=new JSONObject();
        for(String group:index.groups){
            if(graph.fixed.containsKey(group))continue;
            // Keep ordinary refresh independent of provider history size.
            if(current.length()==16)return graph.refresh(get("/proxies",10000).getJSONObject("proxies"));
            summaryReads++;
            current.put(group,get("/proxies/"+segment(group),4500));
        }
        return current.length()>0&&graph.refresh(current);
    }
    static final class ProbeTimeout extends SocketTimeoutException {}
    interface Reader<T> { T parse(InputStream source)throws Exception; }
    private <T> T response(String method,String path,JSONObject body,int timeout,Reader<T> reader)throws Exception{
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
            if(path.equals("/proxies"))fullReads++;
            int code=c.getResponseCode();
            if((code==408||code==504)&&(path.contains("/delay?")||path.contains("/healthcheck?")))
                throw new ProbeTimeout();
            if(code==404&&path.equals("/proxies/"+marker))throw new FileNotFoundException();
            ControlReply.status(method,code);
            try(InputStream input=code==204?new ByteArrayInputStream(new byte[0]):c.getInputStream()){
                T value=reader.parse(input);
                if(!alive())throw new Problem("内核已断开");
                return value;
            }
        }finally{c.disconnect();}
    }
    // Test builds may categorize a single local trial failure without
    // exporting the raw log stream or giving the fixture controller credentials.
    String laboratoryWarning(Reader<String> filter)throws Exception{
        if(!FactoryBuild.EMULATOR_TEST||!VpnSafety.laboratory(app))throw new SecurityException();
        return response("GET","/logs?level=warning",null,12000,filter);
    }
    private JSONObject request(String method,String path,JSONObject body,int timeout)throws Exception{
        return response(method,path,body,timeout,input->ControlReply.read(method,input));
    }
    List<ProviderDirectory.Entry> members(String alias)throws Exception{
        List<ProviderDirectory.Entry> list=response("GET","/providers/proxies/"+segment(alias),null,15000,
            input->ProviderDirectory.parse(alias,input));
        if(list.isEmpty())providerPolls++;else providerReads++;
        return list;
    }
    JSONObject get(String path,int timeout)throws Exception{return request("GET",path,null,timeout);}
    void http(int local)throws Exception{
        request("PATCH","/configs",object("port",local),4500);
        if(ExactJson.count(get("/configs",4000),"port")!=local)throw new Problem("独立测速监听尚未就绪");
    }
    void mode(String value)throws Exception{
        request("PATCH","/configs",object("mode",value),3500);
        if(!value.equalsIgnoreCase(ControlReply.mode(get("/configs",3000))))throw new Problem("模式回读不一致");
        expectedMode=value;
    }
    private static String segment(String name)throws Problem{
        if(name.isEmpty()||name.equals(".")||name.equals(".."))throw new Problem("内核对象名称无效");
        return Uri.encode(name);
    }
    boolean unchanged(String key){return alive()&&index.nodes.containsKey(key)&&!index.blocked(key);}
    void run(Benchmark plan,Probe job,Map<String,String> guards,Frame event)throws Exception{
        Transfer.run(this,plan,job,guards,event);
    }
    static byte[] fetch(OneClash app,Profile p,String via,String url,Map<String,List<String>> headers,int limit,Request call)throws Exception{
        return Transfer.fetch(app,p,via,url,headers,limit,call);
    }
    interface Frame {void accept(JSONObject frame)throws Exception;}
    int delay(String name,String address){
        try{
            Config.Node node=index.nodes.get(name);
            if(node==null||node.restriction!=null||node.group)return 0;
            String route=node.provider==null?"/proxies/"+segment(name)+"/delay":
                "/providers/proxies/"+segment(graph.alias(node.provider))+"/"+segment(node.raw())+"/healthcheck";
            long ms=ExactJson.count(get(route+"?timeout=6000&url="+Uri.encode(address),8500),"delay");
            return ms>0&&ms<65536?(int)ms:0;
        }
        catch(SocketTimeoutException e){return -1;}
        catch(Exception e){return 0;}
    }
    // Authenticated localhost only. A WAN outage or slow provider is not a
    // reason to replace a working VPN descriptor or the selected node.
    boolean ready(){
        if(relay==null)return false;
        try{return alive()&&expectedMode.equalsIgnoreCase(ControlReply.gatedMode(get("/configs",2000)));}
        catch(Exception error){return false;}
    }
    JSONObject stats()throws Exception{return stats(3000);}
    JSONObject stats(int timeout)throws Exception{
        return ControlReply.totals(get("/connections",timeout));
    }
    void closeConnection(String id)throws Exception{
        if(id.trim().isEmpty()||id.equals(".")||id.equals(".."))throw new Util.Problem("缺少连接标识，请刷新后重试");
        request("DELETE","/connections/"+Uri.encode(id),null,4000);
    }
    void closeAllConnections()throws Exception{request("DELETE","/connections",null,4000);}
    @Override public synchronized void close(){
        if(closed)return;
        closed=true;
        try{if(relay!=null)relay.close();if(child!=null)child.close();}
        finally{files.close();if(parent!=null)parent.children.remove(this);}
    }
}
