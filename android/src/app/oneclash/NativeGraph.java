package app.oneclash;

import android.os.SystemClock;
import app.oneclash.ProviderDirectory.Entry;
import java.io.*;
import java.security.MessageDigest;
import java.util.*;
import org.json.*;
import static app.oneclash.Util.*;

// Ask the selected runtime for filtered group membership with no route,
// public listener, health checks, or VPN. The second, immutable graph is
// checked again before enabling the inherited VpnService descriptor.
final class NativeGraph {
    private final String prefix="oc-"+nonce().substring(0,16)+"-";
    private final String empty=prefix+"empty";
    private final Map<String,String> aliases=new LinkedHashMap<>();
    private final Map<String,List<String>> uses=new LinkedHashMap<>();
    private final Map<String,String> origins=new LinkedHashMap<>();
    private final Map<String,String> originals=new LinkedHashMap<>();
    private final Map<String,LinkedHashMap<String,String>> parts=new LinkedHashMap<>();
    final Map<String,String> fixed=new LinkedHashMap<>();
    final Config.Index index;
    final JSONObject plan;
    final ProviderFiles files;
    final NetworkPath path;
    final Profile profile;
    private boolean discover;
    static final Set<String> LOCAL=new HashSet<>(Arrays.asList("private-key-file","certificate-file","ca-file","ca-path",
        "private-key-path","client-key-file","client-cert-file","external-controller","external-controller-unix","external-controller-pipe",
        "external-controller-tls","external-ui","external-ui-url","external-ui-name","listeners","tunnels","routing-mark",
        "interface-name","network-namespace","override-expr","script","load-balance-script","plugin-path","path-provider",
        "geox-url","geox-auto-update","geo-auto-update","profile","secret","authentication","allow-lan","bind-address","tun",
        "skip-auth-prefixes","lan-allowed-ips","lan-disallowed-ips","hosts-file","include-interface","exclude-interface"));
    static void checkFields(Object value,int depth)throws Exception{
        if(value instanceof JSONArray){
            JSONArray array=(JSONArray)value;
            for(int i=0;i<array.length();i++)checkFields(array.get(i),depth+1);
            return;
        }
        if(!(value instanceof JSONObject))return;
        JSONObject object=(JSONObject)value;
        if(Arrays.asList("module","script","tailscale","easytier").contains(object.optString("type").toLowerCase(Locale.ROOT)))
            throw new Problem("不允许从订阅加载可执行模块或创建附加网络接口");
        for(String key:names(object)){
            String field=key.toLowerCase(Locale.ROOT);
            if(LOCAL.contains(field))throw new Problem("配置引用了受保护的系统选项，请检查节点、监听和本地文件");
            // Mihomo accepts both PEM and filesystem references in these fields.
            if(Arrays.asList("ca","certificate","client-cert","client-key").contains(field)&&
                object.opt(key) instanceof String&&!object.optString(key).isEmpty()&&
                !object.optString(key).trim().startsWith("-----BEGIN "))throw new Problem("节点引用了本机证书文件");
            checkFields(object.get(key),depth+1);
        }
    }
    static String yaml(JSONObject object){return object.toString().replace("\\/","/");}
    static JSONObject copy(JSONObject original,String... remove)throws Exception{
        JSONObject result=new JSONObject(original.toString());Config.remove(result,remove);return result;
    }
    static void silent(JSONObject graph)throws Exception{
        JSONObject feeds=graph.optJSONObject("proxy-providers");
        for(String name:names(feeds))Config.remove(feeds.getJSONObject(name),"health-check");
        JSONArray groups=graph.getJSONArray("proxy-groups");
        for(int i=0;i<groups.length();i++){
            JSONObject g=groups.getJSONObject(i);
            if(!"select".equalsIgnoreCase(g.optString("type"))){
                Config.remove(g,"url","interval","timeout","expected-status","lazy","strategy","tolerance");
                g.put("type","select");
            }
        }
    }
    NativeGraph(OneClash app,Profile p,Store.State prefs,boolean vpn)throws Exception{
        if(p.review)throw new Problem("原配置使用了其他内核，请在内核更新中确认使用内置 Mihomo");
        profile=new Profile(p);profile.index=null;path=NetworkPath.detect(app);
        index=Config.index(p);
        plan=new JSONObject(Config.build(p,prefs,0,"",vpn,path));
        if(vpn) VpnSafety.check(plan,VpnSafety.laboratory(app));
        if(FactoryBuild.EMULATOR_TEST&&VpnSafety.laboratory(app))FactoryBuild.labTrust(plan);
        files=ProviderFiles.open(app,p,plan);
        index.processRules|=files.processRules;
        if(files.processRules)index.guarded=false;
        if(vpn)VpnSafety.checkMode(prefs.mode,index.processRules&&!index.guarded,false);
        JSONObject providers=plan.optJSONObject("proxy-providers"),runtime=new JSONObject();
        List<String> sorted=new ArrayList<>(names(providers));Collections.sort(sorted);
        for(String name:sorted){
            String alias=prefix+aliases.size();aliases.put(name,alias);
            runtime.put(alias,providers.getJSONObject(name));
        }
        if(!aliases.isEmpty()){discover=true;plan.put("proxy-providers",runtime);}
        JSONArray groups=plan.getJSONArray("proxy-groups");
        for(int i=0;i<groups.length();i++){
            JSONObject g=groups.getJSONObject(i);
            String name=g.getString("name");
            List<String> references=g.optBoolean("include-all")||g.optBoolean("include-all-providers")?
                sorted:strings(g.optJSONArray("use"));
            uses.put(name,references);
            if(new HashSet<>(references).size()!=references.size()||!aliases.keySet().containsAll(references))
                throw new Problem("策略组引用的节点集合缺失或重复");
            JSONArray use=new JSONArray();
            for(String ref:references)use.put(aliases.get(ref));
            if(g.optBoolean("include-all"))g.put("include-all-proxies",true);
            Config.remove(g,"include-all","include-all-providers","use");
            if(use.length()>0)g.put("use",use);
            if(g.optBoolean("include-all-proxies")||g.has("filter")||g.has("exclude-filter")||g.has("exclude-type"))discover=true;
            g.put("empty-fallback","REJECT");
        }
    }
    private JSONObject inspection()throws Exception{
        JSONObject graph=copy(plan,"tun","rule-providers","sub-rules","dns","sniffer","hosts");
        graph.put("mode","rule");graph.put("rules",new JSONArray().put("MATCH,REJECT"));
        JSONArray proxies=graph.optJSONArray("proxies");
        if(proxies==null)graph.put("proxies",proxies=new JSONArray());
        proxies.put(object("name",empty,"type","reject"));
        silent(graph);
        JSONObject providers=graph.optJSONObject("proxy-providers");
        for(String source:aliases.keySet()){
            String alias=aliases.get(source);
            JSONObject provider=providers.getJSONObject(alias);
            JSONObject override=provider.optJSONObject("override");
            if(override!=null&&override.has("proxy-name")){
                originals.put(source,alias+"-before");
                providers.put(alias+"-before",copy(provider,"override"));
            }
        }
        JSONArray groups=graph.getJSONArray("proxy-groups");
        int count=groups.length();
        for(int i=0;i<count;i++){
            JSONObject group=groups.getJSONObject(i);
            String name=group.getString("name");
            group.put("empty-fallback",empty);
            List<String> sources=uses.get(name);
            boolean explicit=group.optBoolean("include-all-proxies")||!strings(group.optJSONArray("proxies")).isEmpty();
            LinkedHashMap<String,String> layout=new LinkedHashMap<>();
            if(explicit)layout.put(null,name);
            for(String src:sources)layout.put(src,name);
            parts.put(name,layout);
            if(layout.size()<=1)continue;
            for(String source:layout.keySet()){
                if(groups.length()>=5600)throw new Problem("集合与分组组合过多");
                String id=prefix+"part-"+groups.length();
                JSONObject part=copy(group,"proxies","include-all-proxies","use");
                part.put("name",id);part.put("hidden",true);
                if(source==null){
                    part.put("proxies",group.opt("proxies"));part.put("include-all-proxies",group.optBoolean("include-all-proxies"));
                }else part.put("use",new JSONArray().put(aliases.get(source)));
                layout.put(source,id);groups.put(part);
            }
        }
        return graph;
    }
    private static String qualify(String source,String raw){return source==null?raw:"⟦"+source.replace("⟧","⟧⟧")+"⟧ "+raw;}
    private final Map<String,List<Entry>> directory=new HashMap<>();
    // updateProxies publishes the map before loadProvider has run. The
    // controller marker is necessary, but an empty native file provider
    // must never be accepted or mistaken for a successfully loaded graph.
    private static List<Entry> members(Engine engine,String alias,long deadline)throws Exception{
        int delay=20;
        for(;;){
            List<Entry> data=engine.members(alias);
            if(!data.isEmpty())return data;
            if(!engine.alive()||SystemClock.elapsedRealtime()>=deadline)
                throw new Problem("节点集合为空或内核未能加载节点，未接管流量");
            Thread.sleep(delay);delay=Math.min(250,delay*2);
        }
    }
    private void readDirectory(Engine engine)throws Exception{
        long deadline=SystemClock.elapsedRealtime()+15000;
        Map<String,Long> revisions=new HashMap<>();
        MessageDigest sha=MessageDigest.getInstance("SHA-256");
        for(String source:aliases.keySet()){
            List<Entry> values=members(engine,aliases.get(source),deadline);
            List<Entry> raw=originals.containsKey(source)?members(engine,originals.get(source),deadline):values;
            if(values.size()!=raw.size())throw new Problem("节点重命名结果不明确");
            directory.put(source,values);
            String version=files.digests.get(source);
            revisions.put(source,Long.parseLong(version.substring(0,15),16));
            for(int i=0;i<values.size();i++){
                Entry value=values.get(i);
                String name=value.name,type=value.type,key=qualify(source,name);
                if(index.nodes.containsKey(key))
                    throw new Problem("集合内的节点重名或名称无效，请检查重命名规则");
                if(index.count>=35000)throw new Problem("集合节点过多");
                Config.Node n=new Config.Node(key,type,null,"",false,source);
                String origin=CoreFiles.hex(sha.digest(bytes(new JSONArray().put(files.sources.get(source)).put(raw.get(i).name).put(type).toString())));
                n.proof=CoreFiles.hex(sha.digest(bytes(origin+version)));
                origins.put(key,origin);index.put(n);
            }
        }
        index.versions=Collections.unmodifiableMap(revisions);
        JSONObject nodes=engine.get("/proxies",15000).getJSONObject("proxies");
        for(String name:index.groups){
            Config.Node g=index.nodes.get(name);
            LinkedHashSet<String> all=new LinkedHashSet<>();
            for(Map.Entry<String,String> part:parts.get(name).entrySet()){
                JSONArray members=nodes.getJSONObject(part.getValue()).getJSONArray("all");
                for(int idx=0;idx<members.length();idx++){
                    if(!(members.opt(idx) instanceof String))throw new Problem("内核分组成员名称无效");
                    String value=(String)members.opt(idx);
                    if(empty.equals(value))continue;
                    String key=qualify(part.getKey(),value);
                    Config.Node node=index.nodes.get(key);
                    if(node==null&&!Config.BUILT_INS.contains(key))throw new Problem("内核返回了未知分组成员");
                    // Keep a single qualified string even when many groups share a feed.
                    all.add(node==null?key:node.name);
                }
            }
            g.members.clear();g.members.addAll(all);
            String restored=index.restore(profile.selected.get(name),g);
            g.now=restored==null?g.manual&&!all.isEmpty()?all.iterator().next():"":restored;
            if("GLOBAL".equals(name)&&!g.members.isEmpty())index.globalDefault=g.members.get(0);
        }
    }
    private static String exact(String raw){
        StringBuilder regex=new StringBuilder("\\A");
        for(int i=0;i<raw.length();i++){
            char ch=raw.charAt(i);
            if(ch==96){regex.append("\\x60");continue;}
            if("\\.^$|?*+()[]{}".indexOf(ch)>=0)regex.append('\\');
            regex.append(ch);
        }
        return regex.append("\\z").toString();
    }
    JSONObject selector(String name,String key)throws Exception{
        Config.Node node=index.nodes.get(key);
        JSONObject config=object("name",name,"type","select","empty-fallback","REJECT");
        if(node!=null&&node.provider!=null){
            config.put("use",new JSONArray().put(aliases.get(node.provider)));
            config.put("filter",exact(node.raw()));
        }else config.put("proxies",new JSONArray().put(key));
        return config;
    }
    void compile(OneClash app,Engine.Probe job,Request request,boolean isolated,boolean preview)throws Exception{
        if(discover)try(Engine inspector=Engine.open(app,this,inspection(),null,job,request,false)){
            readDirectory(inspector);
        }
        if(index.count==0)throw new Problem("没有可用的代理节点");
        index.checkTargets(profile);
        JSONArray groups=plan.getJSONArray("proxy-groups");
        for(int pass=0;pass<2;pass++)for(int i=0;i<groups.length();i++){
            JSONObject raw=groups.getJSONObject(i);
            String name=raw.getString("name");
            if("GLOBAL".equals(name)!=(pass==1))continue;
            Config.Node group=index.nodes.get(name);
            String saved=profile.selected.get(name);
            if(group.members.isEmpty()&&!preview)throw new Problem("策略组没有可用成员，请检查节点集合与过滤规则");
            if(!group.manual&&saved==null){
                if(group.automatic||"load-balance".equalsIgnoreCase(group.type)){
                    List<String> safe=new ArrayList<>();
                    for(String member:strings(raw.optJSONArray("proxies"))){
                        if("DIRECT".equals(member)&&index.providers.isEmpty()&&!safe.isEmpty()&&
                            member.equals(group.members.get(group.members.size()-1))&&"fallback".equalsIgnoreCase(group.type))safe.add(member);
                        else if(!index.directAlias(member)&&!Config.BUILT_INS.contains(member))safe.add(member);
                    }
                    if(raw.has("proxies"))raw.put("proxies",new JSONArray(safe));
                    List<String> block=new ArrayList<>();
                    if(raw.has("exclude-filter"))block.add(raw.getString("exclude-filter"));
                    for(String key:group.members){
                        Config.Node candidate=index.nodes.get(key);
                        if(index.directAlias(key)&&candidate.provider!=null)block.add(exact(candidate.raw()));
                    }
                    if(!block.isEmpty())raw.put("exclude-filter",String.join(String.valueOf((char)96),block));
                    if(safe.isEmpty()&&strings(raw.optJSONArray("use")).isEmpty()&&!raw.optBoolean("include-all-proxies")&&!preview)
                        throw new Problem("自动选择组没有可用代理");
                }
                continue;
            }
            String selected="GLOBAL".equals(name)&&group.manual?index.globalChoice(profile.selected):
                saved!=null?index.restore(saved,group):group.members.isEmpty()?null:group.members.get(0);
            String prior=profile.origins.get(name);
            boolean invalid=selected==null||!group.members.contains(selected)||index.changedType(saved,selected)||
                prior!=null&&!prior.equals(origins.get(selected))||saved==null&&(index.directAlias(selected)||
                "COMPATIBLE".equals(selected)||"PASS".equals(selected)||"PASS-RULE".equals(selected)||
                "DIRECT".equals(selected)&&!("GLOBAL".equals(name)&&"DIRECT".equals(index.globalDefault)));
            if(invalid){
                if(!preview&&saved!=null)throw new Problem("手选节点或来源已变化，请先重新选择，原连接未修改");
                selected="REJECT";
            }
            group.now=selected;
            fixed.put(name,selected);
            JSONObject frozen=selector(name,selected);
            for(String key:Arrays.asList("hidden","disable-udp","icon"))if(raw.has(key))frozen.put(key,raw.get(key));
            groups.put(i,frozen);
        }
        if(!preview)for(String name:profile.selected.keySet())if(!fixed.containsKey(name))throw new Problem("手选分组已移除，请重新选择");
        if(isolated)silent(plan);
    }
    static boolean rulesLoaded(JSONObject providers,List<String> required)throws Exception{
        boolean ready=true;
        for(String name:required){
            if(!providers.has(name)){ready=false;continue;}
            JSONObject row=providers.getJSONObject(name);
            long count=ExactJson.count(row,"ruleCount");
            if(!name.equals(row.opt("name"))||count<0)throw new Problem("规则集身份或计数无效");
            if(count==0)ready=false;
        }
        return ready;
    }
    void verify(Engine worker)throws Exception{
        long deadline=SystemClock.elapsedRealtime()+15000;
        for(String source:aliases.keySet()){
            if(!members(worker,aliases.get(source),deadline).equals(directory.get(source)))
                throw new Problem("集合加载结果已变化，请刷新后重新选择");
        }
        if(!index.sets.isEmpty())for(;;){
            JSONObject providers=worker.get("/providers/rules",12000).getJSONObject("providers");
            if(rulesLoaded(providers,index.sets))break;
            if(!worker.alive()||SystemClock.elapsedRealtime()>=deadline)throw new Problem("规则集未正确加载");
            Thread.sleep(75);
        }
        JSONObject nodes=worker.get("/proxies",15000).getJSONObject("proxies");
        for(Map.Entry<String,String> item:fixed.entrySet()){
            Config.Node node=index.nodes.get(item.getValue());
            String expected=node==null?item.getValue():node.raw();
            JSONObject actual=nodes.getJSONObject(item.getKey());
            if(!ControlReply.single(actual,expected))
                throw new Problem("内核策略与手选出口不一致，已阻止连接");
        }
    }
    // Only called for the final VPN. A measurement graph can still
    // launch isolated routes from its captured provider files.
    void releaseVpnInput(){
        files.release();
        directory.clear();
        origins.keySet().retainAll(new HashSet<>(fixed.values()));
    }
    String origin(String key){return origins.get(key);}
    String alias(String name){return aliases.get(name);}
    Profile bind(Profile original){
        Profile next=index.bind(original);
        for(Map.Entry<String,String> entry:next.selected.entrySet()){
            String name=entry.getKey(),id=origins.get(fixed.get(name));
            if(id!=null&&!next.origins.containsKey(name)){
                if(next==original)next=new Profile(original);
                next.origins.put(name,id);
            }
        }
        return next;
    }
    boolean refresh(JSONObject proxies)throws Exception{
        boolean changed=false;
        for(String name:index.groups){
            if(fixed.containsKey(name))continue;
            Config.Node group=index.nodes.get(name);
            JSONObject state=proxies.getJSONObject(name);
            if(!state.has("now"))continue;
            if(!(state.opt("now") instanceof String))throw new Problem("自动策略返回了无效的节点名称");
            String raw=(String)state.opt("now"),unique=null;
            for(String candidate:group.members){
                Config.Node n=index.nodes.get(candidate);
                if(raw.equals(n==null?candidate:n.raw())){
                    if(unique!=null){unique="";break;}
                    unique=candidate;
                }
            }
            if(unique!=null&&!unique.equals(group.now)){group.now=unique;changed=true;}
        }
        return changed;
    }
}
