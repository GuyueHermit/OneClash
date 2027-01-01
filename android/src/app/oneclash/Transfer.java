package app.oneclash;

import android.os.SystemClock;
import java.io.*;
import java.net.*;
import java.util.*;
import java.util.concurrent.*;
import java.util.concurrent.atomic.*;
import java.util.regex.*;
import org.json.*;
import static app.oneclash.Util.*;

// Use Android's HTTP/TLS client through an authenticated, disposable
// loopback HTTP port. There is no controller extension or hand-coded tunnel.
final class Transfer {
    private static final ConcurrentMap<Integer,PasswordAuthentication> logins=new ConcurrentHashMap<>();
    static {
        // Process-local only. Never answer an origin server, arbitrary proxy,
        // DNS alias, or a challenge for a closed port.
        Authenticator.setDefault(new Authenticator(){
            @Override protected PasswordAuthentication getPasswordAuthentication(){
                if(getRequestorType()!=RequestorType.PROXY||!"127.0.0.1".equals(getRequestingHost())||
                   !"basic".equalsIgnoreCase(getRequestingScheme()))return null;
                return logins.get(getRequestingPort());
            }
        });
    }
    private static final class Route implements AutoCloseable {
        private final Engine owner;
        private final int port;
        final Proxy proxy;
        Route(OneClash app,NativeGraph graph,String key,Engine.Probe job,Request request)throws Exception{
            Config.Node target=graph.index.nodes.get(key);
            if(target==null||target.restriction!=null||target.group||Config.BUILT_INS.contains(key)||graph.index.directAlias(key))
                throw new Problem("测速出口无效");
            String name="transfer-"+nonce(),user=nonce(),token=nonce();
            JSONObject data=NativeGraph.copy(graph.plan,"tun","rule-providers","sub-rules","sniffer");
            data.put("authentication",new JSONArray().put(user+":"+token));
            data.put("mode","rule");data.put("rules",new JSONArray().put("MATCH,"+name));
            data.getJSONArray("proxy-groups").put(graph.selector(name,key));
            NativeGraph.silent(data);
            owner=Engine.open(app,graph,data,null,job,request,false);
            port=Engine.freePort();
            try{
                JSONObject group=owner.get("/proxies/"+name,6000);
                if(!ControlReply.single(group,target.raw()))
                    throw new Problem("测速出口校验失败");
                if(job!=null)job.check();
                if(request!=null)request.check();
                owner.http(port);
                if(logins.putIfAbsent(port,new PasswordAuthentication(user,token.toCharArray()))!=null)
                    throw new IOException("重复的测速监听");
                proxy=new Proxy(Proxy.Type.HTTP,new InetSocketAddress("127.0.0.1",port));
            }catch(Exception error){owner.close();throw error;}
        }
        @Override public void close(){logins.remove(port);owner.close();}
    }
    static byte[] fetch(OneClash app,Profile subject,String via,String address,Map<String,List<String>> headers,
                        int limit,Request call)throws Exception{
        // Explicit download routes must be available without the provider
        // being fetched. Never fall back to DIRECT on a dependency cycle.
        JSONObject source=Config.base(subject);
        Config.remove(source,"rule-providers","sub-rules","rules");
        JSONObject providers=source.optJSONObject("proxy-providers");
        for(String name:names(providers))if(!"inline".equals(providers.getJSONObject(name).getString("type")))providers.remove(name);
        JSONArray groups=source.optJSONArray("proxy-groups");
        for(int i=0;groups!=null&&i<groups.length();i++){
            JSONObject group=groups.getJSONObject(i);
            JSONArray available=new JSONArray();
            for(String id:strings(group.optJSONArray("use")))if(providers!=null&&providers.has(id))available.put(id);
            Config.remove(group,"use");if(available.length()>0)group.put("use",available);
            if(available.length()==0&&strings(group.optJSONArray("proxies")).isEmpty())group.put("proxies",new JSONArray().put("REJECT"));
        }
        Profile temporary=new Profile(subject);
        temporary.body=NativeGraph.yaml(source);temporary.snapshot="";temporary.rules.clear();
        NativeGraph graph=new NativeGraph(app,temporary,app.state,false);
        graph.compile(app,null,call,true,true);
        String key=via;
        for(int i=0;i<32;i++){
            Config.Node n=graph.index.nodes.get(key);
            if(n==null||!n.group)break;
            if(!graph.fixed.containsKey(key))throw new Problem("下载策略依赖尚未就绪的自动组，请指定独立出口");
            key=graph.fixed.get(key);
        }
        try(Route route=new Route(app,graph,key,null,call)){
            HttpURLConnection c=Util.open(address,"clash.meta/"+CORE,false,0,null,call,headers,route.proxy);
            try{
                if(c.getContentLengthLong()>limit)throw new Problem("集合过大");
                byte[] data=read(c.getInputStream(),limit);
                if(c.getContentLengthLong()>=0&&data.length!=c.getContentLengthLong())throw new Problem("集合下载不完整");
                return data;
            }finally{c.disconnect();}
        }
    }
    private static final class Series {
        int attempts,timeouts,failed,interrupted;
        double prior=-1,jitter;
        int pairs;
        final List<Double> values=new ArrayList<>();
        void add(double ms){
            values.add(ms);
            if(prior>=0){jitter+=Math.abs(ms-prior);pairs++;}
            prior=ms;
        }
        JSONObject result()throws Exception{
            JSONObject data=object("Attempts",attempts,"Valid",values.size(),"Timeouts",timeouts,"Failed",failed,"Interrupted",interrupted);
            if(!values.isEmpty()){
                Collections.sort(values);
                int n=values.size();data.put("Median",(values.get((n-1)/2)+values.get(n/2))/2);
            }
            if(pairs>0)data.put("Jitter",jitter/pairs);
            return data;
        }
    }
    private final Engine session;
    private final Engine.Probe job;
    private final Benchmark plan;
    private final Map<String,String> guards;
    private final ExecutorService heads=Executors.newFixedThreadPool(2);
    private final Set<HttpURLConnection> active=ConcurrentHashMap.newKeySet();
    private Transfer(Engine session,Benchmark plan,Engine.Probe job,Map<String,String> guards){
        this.session=session;this.job=job;this.plan=plan;this.guards=guards;
    }
    private HttpURLConnection open(Proxy proxy,String target,String method)throws Exception{
        job.check();
        HttpURLConnection c=(HttpURLConnection)secure(target).openConnection(proxy);
        int timeout="HEAD".equals(method)?plan.timeout:Math.max(plan.timeout,15000);
        c.setRequestMethod(method);c.setConnectTimeout(timeout);c.setReadTimeout(timeout);
        c.setInstanceFollowRedirects(false);c.setUseCaches(false);
        c.setRequestProperty("Accept-Encoding","identity");c.setRequestProperty("Connection","close");
        // Plain HTTP is allowed only for our own loopback fixtures.
        // Never attach a proxy credential to an HTTPS origin request.
        if("http".equals(c.getURL().getProtocol())){
            PasswordAuthentication credential=logins.get(((InetSocketAddress)proxy.address()).getPort());
            if(credential==null)throw new IOException();
            c.setRequestProperty("Proxy-Authorization","Basic "+android.util.Base64.encodeToString(
                bytes(credential.getUserName()+":"+new String(credential.getPassword())),android.util.Base64.NO_WRAP));
        }
        active.add(c);
        return c;
    }
    private void disconnect(HttpURLConnection c){if(c!=null){active.remove(c);c.disconnect();}}
    private JSONObject samples(Proxy proxy,AtomicBoolean loaded)throws Exception{
        Series samples=new Series();
        for(int i=0;i<3;i++){
            job.check();if(loaded!=null&&!loaded.get())break;
            samples.attempts++;
            HttpURLConnection c=null;
            long start=System.nanoTime();
            try{
                c=open(proxy,plan.target,"HEAD");
                int status=c.getResponseCode();
                if(loaded!=null&&!loaded.get()){samples.interrupted++;samples.prior=-1;}
                else if(status>=200&&status<300)samples.add((System.nanoTime()-start)/1000000.0);
                else {samples.failed++;samples.prior=-1;}
            }catch(SocketTimeoutException timeout){samples.timeouts++;samples.prior=-1;}
            catch(IOException failed){samples.failed++;samples.prior=-1;}
            finally{disconnect(c);}
            if(i<2)Thread.sleep(75);
        }
        return samples.result();
    }
    private static final Pattern RANGE=Pattern.compile("(?i)^bytes 0-([0-9]+)/([0-9]+|\\*)$");
    private JSONObject row(String key,long limit)throws Exception{
        JSONObject item=object("Name",key,"Limit",limit,"Bytes",0,"Status","missing");
        job.check();
        Config.Node node=session.index.nodes.get(key);
        if(node==null||node.group||session.index.directAlias(key)||guards.containsKey(key)&&
            (guards.get(key).isEmpty()||!guards.get(key).equals(node.proof)))return item;
        long bytes=0;
        try(Route route=new Route(session.app,session.graph,key,job,null)){
            if(!plan.download)item.put("Idle",samples(route.proxy,null));
            AtomicBoolean loading=new AtomicBoolean();
            Future<JSONObject> background=null;
            HttpURLConnection c=open(route.proxy,plan.address,"GET");
            long begin=SystemClock.elapsedRealtime();
            try{
                c.setRequestProperty("Range","bytes=0-"+(limit-1));
                int status=c.getResponseCode();
                if(status!=200&&status!=206)return item.put("Status","HTTP "+status);
                long expected=c.getContentLengthLong();
                if(status==206){
                    String range=c.getHeaderField("Content-Range");
                    Matcher m=RANGE.matcher(range==null?"":range);
                    if(!m.matches())return item.put("Status","range");
                    long end=Long.parseLong(m.group(1));
                    if(end<0||end>=limit||expected>=0&&expected!=end+1||
                        !"*".equals(m.group(2))&&Long.parseLong(m.group(2))<=end)return item.put("Status","range");
                    expected=end+1;
                }
                String type=c.getContentType();
                if(type!=null&&type.toLowerCase(Locale.ROOT).contains("html"))return item.put("Status","html");
                String encoding=c.getContentEncoding();
                if(encoding!=null&&!"identity".equalsIgnoreCase(encoding))return item.put("Status","range");
                begin=SystemClock.elapsedRealtime();
                try(InputStream input=c.getInputStream()){
                    byte[] block=new byte[16384];
                    for(;;){
                        job.check();
                        if(SystemClock.elapsedRealtime()-begin>30000)throw new SocketTimeoutException();
                        int amount=(int)Math.min(limit-bytes,block.length);
                        if(amount==0)break;
                        int count=input.read(block,0,amount);
                        if(count<0)break;
                        bytes+=count;item.put("Bytes",bytes);
                        if(count>0&&!plan.download&&background==null){
                            loading.set(true);background=heads.submit(()->samples(route.proxy,loading));
                        }
                    }
                }
                long elapsed=SystemClock.elapsedRealtime()-begin;
                item.put("Status",bytes<Math.min(expected,limit)?"incomplete":bytes<131072||elapsed<250?"short":"ok");
                if("ok".equals(item.getString("Status"))){
                    item.put("Mbps",bytes*0.008/elapsed);item.put("MiBs",bytes*1000.0/(Benchmark.MIB*elapsed));
                }
            }finally{
                loading.set(false);
                item.put("Elapsed",SystemClock.elapsedRealtime()-begin);
                disconnect(c);
                if(!plan.download){
                    JSONObject loaded=background==null?new Series().result():background.get(plan.timeout+1500L,TimeUnit.MILLISECONDS);
                    item.put("Loaded",loaded);JSONObject idle=item.getJSONObject("Idle");
                    if(loaded.getInt("Valid")>=2&&idle.getInt("Valid")>=2)
                        item.put("Delta",loaded.getDouble("Median")-idle.getDouble("Median"));
                }
            }
        }catch(SocketTimeoutException timeout){item.put("Status","timeout");}
        catch(Exception failed){job.check();item.put("Status","error");item.put("Reason",failed.getClass().getSimpleName());}
        return item;
    }
    static void run(Engine session,Benchmark plan,Engine.Probe job,Map<String,String> guards,Engine.Frame event)throws Exception{
        Transfer batch=new Transfer(session,plan,job,guards);
        ExecutorService pool=Executors.newFixedThreadPool(2);
        CompletionService<JSONObject> results=new ExecutorCompletionService<>(pool);
        long used=0,reserved=0;int sent=0,finished=0;
        try{
            while(true){
                job.check();
                while(sent<plan.names.size()&&sent-finished<2&&plan.budget-used-reserved>=131072){
                    String key=plan.names.get(sent++);
                    long limit=Math.min(plan.cap,plan.budget-used-reserved);
                    reserved+=limit;results.submit(()->batch.row(key,limit));
                }
                if(sent==finished)break;
                Future<JSONObject> next=results.poll(125,TimeUnit.MILLISECONDS);if(next==null)continue;
                JSONObject row=next.get();finished++;used+=row.getLong("Bytes");reserved-=row.getLong("Limit");
                event.accept(object("Item",row,"Used",used,"Reserved",reserved,"End",false,"Finished",finished,"Skipped",0));
            }
            event.accept(object("Used",used,"Reserved",0,"End",true,"Finished",finished,"Skipped",plan.names.size()-finished));
        }finally{
            for(HttpURLConnection c:batch.active)batch.disconnect(c);
            pool.shutdownNow();batch.heads.shutdownNow();
            pool.awaitTermination(4,TimeUnit.SECONDS);
        }
    }
}
