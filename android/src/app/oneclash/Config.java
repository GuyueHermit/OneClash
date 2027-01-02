package app.oneclash;

import java.util.*;
import org.json.*;
import org.yaml.snakeyaml.*;
import org.yaml.snakeyaml.constructor.SafeConstructor;
import static app.oneclash.Util.*;

final class Config {
    static final class Node {
        final String name,type,provider;
        final List<String> members;
        final boolean group,manual,automatic,hidden;
        volatile String now;
        String restriction;
        List<String> originalMembers;
        List<String> displayed(){return originalMembers==null?members:originalMembers;}
        String proof; // transient identity of source, effective name and frozen bytes
        byte[] definition; // static declaration, never persisted or displayed
        Node(String n,String t,JSONArray list,String choice,boolean hide) {
            this(n,t,list,choice,hide,null);
        }
        Node(String n,String t,JSONArray list,String choice,boolean hide,String source) {
            name=n;type=t;provider=source;group=list!=null;members=strings(list);
            manual=group&&("select".equalsIgnoreCase(t)||"Selector".equalsIgnoreCase(t));
            automatic=group&&("url-test".equalsIgnoreCase(t)||"URLTest".equalsIgnoreCase(t)||"fallback".equalsIgnoreCase(t));
            now=!selectable()||members.isEmpty()?"":members.contains(choice)?choice:manual?members.get(0):"";
            hidden=hide;
        }
        static String kind(String type){
            String value=type.toLowerCase(Locale.ROOT).replace(" ","").replace("-","").replace("_","");
            switch(value){
                case "ss":return "shadowsocks";
                case "ssr":return "shadowsocksr";
                case "hy2":return "hysteria2";
                case "wg":return "wireguard";
                case "socks":return "socks5";
                default:return value;
            }
        }
        boolean matches(String query){
            if(query.isEmpty())return true;
            if(name.toLowerCase(Locale.ROOT).contains(query)||type.toLowerCase(Locale.ROOT).contains(query)||
               provider!=null&&provider.toLowerCase(Locale.ROOT).contains(query))return true;
            return kind(type).equals(kind(query));
        }
        boolean selectable(){return manual||automatic;}
        String raw(){
            String prefix=provider==null?"":"⟦"+provider.replace("⟧","⟧⟧")+"⟧ ";
            return name.startsWith(prefix)?name.substring(prefix.length()):name;
        }
    }
    static final class Index {
        final LinkedHashMap<String,Node> nodes=new LinkedHashMap<>();
        final List<String> groups=new ArrayList<>(),rules=new ArrayList<>(),sets=new ArrayList<>(),providers=new ArrayList<>();
        Map<String,Long> versions=Collections.emptyMap();
        boolean ipv4Exit,ipv4Dns,fakeIp,redirHost,processRules,guarded;
        int steamBlock;
        String globalDefault="";
        int count,restricted;
        volatile boolean restored,checking;
        volatile String reviewIssue="";
        String summary(){return restricted==0?count+" 个节点":(count-restricted)+" / "+count+" 个兼容";}
        boolean blocked(String key){
            Node n=nodes.get(key);return n!=null&&n.restriction!=null;
        }
        String storeKey(String key){
            Node n=nodes.get(key);
            return !providers.isEmpty()&&n!=null&&n.provider==null&&!n.group&&!BUILT_INS.contains(key)?"⟦⟧ "+key:key;
        }
        static final String GRANT="⟦⟧! ";
        // A new subscription may reuse a static proxy's bare name for a
        // group or a member of a new feed. Bind against the old directory
        // before turning the replacement into the active configuration.
        static final String STATIC="⟦⟧ ",ABSENT_GROUP="⟦⟧# ";
        static boolean localKey(String value){
            if(value==null)return false;
            if(value.startsWith(GRANT))value=value.substring(GRANT.length());
            return value.startsWith(STATIC)||value.startsWith(ABSENT_GROUP);
        }
        String keep(Index prior,String saved,boolean sameFeeds){
            String grant=saved.startsWith(GRANT)?GRANT:"";
            String key=saved.substring(grant.length());
            if(key.startsWith(ABSENT_GROUP)){
                String raw=key.substring(ABSENT_GROUP.length());Node n=nodes.get(raw);
                return n!=null&&n.group?raw:saved;
            }
            if(key.startsWith(STATIC)){
                String raw=key.substring(STATIC.length());Node n=nodes.get(raw);
                return n!=null&&!n.group&&n.provider==null&&!BUILT_INS.contains(raw)?grant+storeKey(raw):saved;
            }
            if(key.startsWith("⟦")||BUILT_INS.contains(key)||"GLOBAL".equals(key))return saved;
            if(prior==null)return "⟦⟧? "+key;
            Node previous=prior.nodes.get(key),next=nodes.get(key);
            if(previous!=null&&previous.group)return next!=null&&next.group?saved:ABSENT_GROUP+key;
            if(previous==null&&!prior.providers.isEmpty())
                return next!=null||!sameFeeds?"⟦⟧? "+key:saved;
            return !providers.isEmpty()||(next!=null&&next.group)?grant+STATIC+key:saved;
        }
        void checkTargets(Profile p)throws Problem{
            for(String group:p.selected.keySet()){
                Node node=nodes.get(group);
                if(node!=null&&!node.selectable())
                    throw new Problem("原手选分组已变为不可选项，已保留旧配置。请检查订阅，或将新配置单独导入");
            }
        }
        void preserveSources(Profile previous,Profile p)throws Exception{
            checkTargets(p);
            Index prior=previous.index;
            boolean sameFeeds=prior!=null&&new HashSet<>(providers).equals(new HashSet<>(prior.providers));
            boolean changed=false;
            for(Map.Entry<String,String> pin:p.selected.entrySet()){
                String saved=pin.getValue();
                if(!saved.equals(previous.selected.get(pin.getKey())))continue;
                String kept=keep(prior,saved,sameFeeds);
                if(!kept.equals(saved)){pin.setValue(kept);changed=true;}
            }
            Set<String> stars=new LinkedHashSet<>();
            for(String star:p.favorites)stars.add(previous.favorites.contains(star)?keep(prior,star,sameFeeds):star);
            p.favorites.clear();p.favorites.addAll(stars);
            if(changed)p.index=Config.index(p);
        }
        boolean directAlias(String key){
            Node n=nodes.get(key);
            if(n==null||n.group||BUILT_INS.contains(key))return false;
            switch(n.type.toLowerCase(Locale.ROOT)){
                case "direct":case "compatible":case "pass":case "passrule":case "pass-rule":return true;
                default:return false;
            }
        }
        boolean changedType(String saved,String key){return saved!=null&&!saved.startsWith(GRANT)&&directAlias(key);}
        boolean probeLeaf(String key){
            Node n=nodes.get(key);
            return n!=null&&!n.group&&n.restriction==null&&!BUILT_INS.contains(key)&&!directAlias(key)&&
                !"reject".equalsIgnoreCase(n.type)&&!"reject-drop".equalsIgnoreCase(n.type)&&
                (n.provider==null||n.proof!=null);
        }
        String probeTarget(String key,Profile profile,boolean online){
            Node group=nodes.get(key);
            if(group==null||!group.group)return probeLeaf(key)?key:null;
            if(!group.automatic||group.restriction!=null||profile==null||BUILT_INS.contains(key))return null;
            String saved=profile.selected.get(key),now=group.now;
            if(saved!=null&&(!now.equals(restore(saved,group))||changedType(saved,now)))return null;
            // A live or pinned choice must never fall through to another exit.
            if(!now.isEmpty())return group.members.contains(now)&&probeLeaf(now)?now:null;
            if(!online&&saved==null)for(String member:group.members)if(probeLeaf(member))return member;
            return null;
        }
        String restore(String old,Node group){
            if(old==null||old.isEmpty())return null;
            if(old.startsWith(GRANT))old=old.substring(GRANT.length());
            if(old.startsWith("⟦⟧ ")){
                String raw=old.substring("⟦⟧ ".length());Node n=nodes.get(raw);
                return n!=null&&n.provider==null&&!n.group&&(group==null||group.members.contains(raw))?raw:null;
            }
            Node n=nodes.get(old);
            if(old.startsWith("⟦")||providers.isEmpty()||BUILT_INS.contains(old)||(n!=null&&n.group))
                return (group==null?nodes.containsKey(old):group.members.contains(old))?old:null;
            String match=null;
            for(String key:group==null?nodes.keySet():group.members){
                Node member=nodes.get(key);
                if(member==null||member.group||!member.raw().equals(old))continue;
                if(match!=null&&!match.equals(key))return null;
                match=key;
            }
            return match;
        }
        String bind(String value,Node group){
            if(value.startsWith("⟦"))return value;
            String name=restore(value,group);
            return name==null?"⟦⟧? "+value:storeKey(name);
        }
        Profile bind(Profile original){
            if(providers.isEmpty())return original;
            Profile copy=new Profile(original);
            for(Map.Entry<String,String> pin:copy.selected.entrySet()){
                Node g=nodes.get(pin.getKey());
                if(g==null)continue;
                pin.setValue(bind(pin.getValue(),g));
            }
            copy.favorites.clear();
            for(String star:original.favorites)copy.favorites.add(bind(star,null));
            return copy.selected.equals(original.selected)&&copy.favorites.equals(original.favorites)?original:copy;
        }
        boolean held(Node n,Map<String,String> pins){
            String old=pins.get(n.name);
            if(!"REJECT".equals(n.now)||old==null||"REJECT".equals(old))return false;
            String name=restore(old,n);
            return changedType(old,name)||name==null;
        }
        boolean needsChoice(Profile p){
            for(String name:groups)if(held(nodes.get(name),p.selected))return true;
            return false;
        }
        String primary(){
            for(String g:groups)if(!"GLOBAL".equals(g)&&nodes.get(g).manual&&!nodes.get(g).hidden)return g;
            return groups.isEmpty()?"":groups.get(0);
        }
        String preferred(String mode){return "global".equals(mode)&&nodes.containsKey("GLOBAL")?"GLOBAL":primary();}
        String selected(String mode){
            if("direct".equals(mode))return "DIRECT";
            return resolve(preferred(mode));
        }
        private String resolve(String n){
            for(int i=0;i<16;i++){
                Node v=nodes.get(n);if(v==null||!v.group||v.now.isEmpty())break;
                n=v.now;
            }
            return n;
        }
        private boolean allowedPath(String name,Map<String,String> pins,boolean requireProxy,boolean stale){
            for(int i=0;i<16;i++){
                Node n=nodes.get(name);
                if(n==null||BUILT_INS.contains(name))return !requireProxy;
                if(n.restriction!=null)return false;
                if(!n.group)return !requireProxy||!(directAlias(name)||"reject".equalsIgnoreCase(n.type)
                    ||"reject-drop".equalsIgnoreCase(n.type));
                // Never recover a removed exit through a transient winner. A
                // nested fallback or load balancer can change on the next dial.
                if(stale&&!n.manual)return false;
                if(held(n,pins))return true;
                if(n.selectable()&&pins.containsKey(name)&&restore(pins.get(name),n)==null)requireProxy=true;
                if(n.now.isEmpty())return !requireProxy;
                name=n.now;
            }
            return false;
        }
        // A removed choice is different from an explicit DIRECT. Never inherit
        // Mihomo's first entry when a saved global route has disappeared.
        String globalChoice(Map<String,String> pins){
            Node g=nodes.get("GLOBAL");
            if(g==null||!g.manual)return "";
            String saved=pins.get("GLOBAL"),primary=primary();
            String restored=restore(saved,g);
            if(saved!=null&&restored==null&&(localKey(saved)||!providers.isEmpty()))return "";
            if(restored!=null)saved=restored;
            boolean stale=saved!=null&&!g.members.contains(saved);
            String preferred=saved;
            if(saved==null||stale)preferred=g.members.contains(primary)?primary:globalDefault.isEmpty()?g.now:globalDefault;
            if(g.members.contains(preferred)&&allowedPath(preferred,pins,stale,stale))return preferred;
            if(g.members.contains(primary)&&allowedPath(primary,pins,true,stale))return primary;
            for(String candidate:g.members)if(allowedPath(candidate,pins,true,stale))return candidate;
            return "";
        }
        void put(Node n){
            nodes.put(n.name,n);
            if(n.group)groups.add(n.name);
            else if(!BUILT_INS.contains(n.name))count++;
        }
    }
    static final List<String> BUILT_INS=Arrays.asList("DIRECT","REJECT","REJECT-DROP","PASS","PASS-RULE","COMPATIBLE");
    static final List<String> KEYS=Arrays.asList("proxies","proxy-groups","proxy-providers","rules","rule-providers",
        "sub-rules","hosts","dns","sniffer","geodata-mode","geodata-loader","geosite-matcher","global-client-fingerprint",
        "keep-alive-interval","keep-alive-idle","disable-keep-alive");
    // Reject cyclic and overly expanded aliases before constructing JSON.
    private static Object copy(Object src,int depth,int[] budget)throws Exception{
        if(depth>45||--budget[0]<0)throw new Problem("配置嵌套或数据量过大");
        if(src instanceof Map){
            JSONObject out=new JSONObject();
            for(Map.Entry<?,?> kv:((Map<?,?>)src).entrySet()){
                String key=String.valueOf(kv.getKey());
                if(out.has(key))throw new Problem("配置包含重复字段");
                out.put(key,copy(kv.getValue(),depth+1,budget));
            }
            return out;
        }
        if(src instanceof List){
            JSONArray a=new JSONArray();
            for(Object o:(List<?>)src)a.put(copy(o,depth+1,budget));
            return a;
        }
        if(src instanceof String){budget[1]-=((String)src).length();if(budget[1]<0)throw new Problem("配置展开后过大");}
        if(src==null)return JSONObject.NULL;
        if(src instanceof Boolean||src instanceof Number||src instanceof String)return src;
        throw new Problem("配置中含有不支持的数据类型");
    }
    private static JSONObject parse(String body)throws Exception{
        if(body.isEmpty()||bytes(body).length>MAX_CONFIG)throw new Problem("订阅为空或超过 6 MiB");
        String input=body.trim();
        if(input.startsWith("\ufeff"))input=input.substring(1);
        JSONObject links=Links.parse(input);
        if(links!=null)return links;
        try{
            LoaderOptions options=new LoaderOptions();
            options.setAllowDuplicateKeys(false);options.setAllowRecursiveKeys(false);
            options.setMaxAliasesForCollections(120);options.setNestingDepthLimit(45);options.setCodePointLimit(MAX_CONFIG);
            Object source=new Yaml(new SafeConstructor(options)).load(input);
            if(source instanceof Map)return (JSONObject)copy(source,0,new int[]{600000,14*1024*1024});
        }catch(Problem e){throw e;}
        catch(Exception e){throw new Problem("无法解析订阅，请检查 YAML 格式和缩进");}
        throw new Problem("需要 Clash / Mihomo 配置或受支持的节点链接");
    }
    static void remove(JSONObject obj,String... blocked) {
        for(String key:names(obj))for(String b:blocked)if(b.equalsIgnoreCase(key))obj.remove(key);
    }
    private static long providerNumber(JSONObject item,String key,long maximum)throws Problem{
        if(!item.has(key))return 0;
        String value=item.optString(key);
        if(!value.matches("[0-9]{1,18}"))throw new Problem("集合的 "+key+" 应为非负整数");
        long parsed=Long.parseLong(value);
        if(parsed>maximum)throw new Problem("集合的 "+key+" 超出范围");
        return parsed;
    }
    static void providers(JSONObject sets,boolean proxy)throws Exception{
        if(sets==null)return;
        for(String name:names(sets)){
            if(name.trim().isEmpty()||name.length()>512||name.matches(".*[\\p{Cntrl}].*"))throw new Problem("集合名称无效");
            JSONObject provider=sets.getJSONObject(name);
            String type=provider.optString("type"),url=provider.optString("url");
            long limit=providerNumber(provider,"size-limit",Long.MAX_VALUE);
            remove(provider,"type","url","path","size-limit");
            if("http".equals(type)){
                // A loopback feed cannot be fetched through the very group it
                // supplies. Keep any explicit upstream, including RULES.
                if("127.0.0.1".equals(secure(url).getHost())&&!provider.has("proxy"))provider.put("proxy","DIRECT");
                if(provider.has("interval"))provider.put("interval",providerNumber(provider,"interval",Integer.MAX_VALUE));
                if(provider.has("proxy")&&!(provider.opt("proxy") instanceof String))throw new Problem("集合的下载代理无效");
                int maximum=(proxy?8:32)*1024*1024;
                provider.put("url",url);provider.put("size-limit",limit==0?maximum:Math.min(limit,maximum));
            }else if(!"inline".equals(type))throw new Problem("集合只支持 inline 和 HTTP 订阅，不能引用本机文件");
            provider.put("type",type);
        }
    }
    static boolean disabled(JSONObject settings){
        if(settings!=null)for(String key:names(settings))if("ipv6".equalsIgnoreCase(key)){
            String flag=settings.optString(key).trim().toLowerCase(Locale.ROOT);
            if("false".equals(flag)||"0".equals(flag)||"no".equals(flag)||"off".equals(flag))return true;
        }
        return false;
    }
    static JSONObject base(Profile profile)throws Exception{
        JSONObject source=parse(profile.body),out=new JSONObject();
        for(String key:KEYS)if(!source.isNull(key))out.put(key,source.get(key));
        // Never interpret file or process options inside a subscription.
        NativeGraph.checkFields(out,0);
        out.put("ipv6",!disabled(source));
        JSONObject prov=out.optJSONObject("proxy-providers");
        providers(prov,true);providers(out.optJSONObject("rule-providers"),false);
        JSONArray proxies=out.optJSONArray("proxies"),groups=out.optJSONArray("proxy-groups");
        if(proxies==null)proxies=new JSONArray();
        if(proxies.length()==0&&(prov==null||prov.length()==0))throw new Problem("配置中没有可用节点，请使用 Clash 格式订阅");
        if(proxies.length()>30000||(groups!=null&&groups.length()>1500))throw new Problem("节点或分组太多");
        if(groups==null||groups.length()==0){
            JSONArray members=new JSONArray();
            for(int i=0;i<proxies.length();i++)members.put(proxies.getJSONObject(i).getString("name"));
            JSONObject group=object("name","节点选择","type","select");
            if(members.length()>0)group.put("proxies",members.put("DIRECT"));
            if(prov!=null&&prov.length()>0)group.put("use",prov.names());
            groups=new JSONArray().put(group);out.put("proxy-groups",groups);
        }
        if(out.optJSONArray("rules")==null||out.getJSONArray("rules").length()==0){
            String first=groups.getJSONObject(0).getString("name");
            out.put("rules",new JSONArray(Arrays.asList("DOMAIN,localhost,DIRECT","IP-CIDR,127.0.0.0/8,DIRECT,no-resolve",
                "IP-CIDR,10.0.0.0/8,DIRECT,no-resolve","IP-CIDR,172.16.0.0/12,DIRECT,no-resolve",
                "IP-CIDR,192.168.0.0/16,DIRECT,no-resolve","IP-CIDR6,fc00::/7,DIRECT,no-resolve","MATCH,"+first)));
        }
        return out;
    }
    private static JSONArray globalMembers(JSONObject data)throws JSONException{
        JSONArray all=new JSONArray().put("REJECT").put("DIRECT");
        for(String key:Arrays.asList("proxies","proxy-groups")){
            JSONArray entries=data.optJSONArray(key);
            if(entries!=null)for(int i=0;i<entries.length();i++){
                String name=entries.getJSONObject(i).getString("name");
                if("GLOBAL".equals(name))return null;
                all.put(name);
            }
        }
        return all;
    }
    static Index index(Profile p)throws Exception{
        JSONObject data=base(p);Index result=new Index();
        result.steamBlock=VpnSafety.desktopSteam(data,p.ignoredSteamRules);
        // Activation, refresh and rollback all rebuild the index. Never carry
        // an old grant through a different or incomplete rule block.
        if(p.ignoredSteamRules!=result.steamBlock)p.ignoredSteamRules=0;
        result.ipv4Exit=disabled(data);
        result.fakeIp=VpnSafety.affected(data.optJSONObject("dns"));
        result.redirHost=data.optJSONObject("dns")!=null&&"redir-host".equalsIgnoreCase(data.optJSONObject("dns").optString("enhanced-mode").trim());
        result.ipv4Dns=disabled(data.optJSONObject("dns"));
        result.sets.addAll(names(data.optJSONObject("rule-providers")));
        result.providers.addAll(names(data.optJSONObject("proxy-providers")));
        result.rules.addAll(strings(data.optJSONArray("rules")));
        result.processRules=VpnSafety.processRules(data);
        for(String custom:p.rules)if(VpnSafety.process(custom)){result.processRules=true;break;}
        if(result.processRules){
            JSONObject checked=new JSONObject(data.toString());
            JSONArray combined=new JSONArray(p.rules);for(String rule:result.rules)combined.put(rule);
            result.guarded=VpnSafety.guarded(checked.put("rules",combined))!=null;
        }
        java.security.MessageDigest digest=java.security.MessageDigest.getInstance("SHA-256");
        byte[] resolver=digest.digest(bytes(new JSONArray().put(data.opt("hosts")).put(data.opt("dns")).toString()));
        for(String key:Arrays.asList("proxy-groups","proxies")){
            JSONArray a=data.optJSONArray(key);
            if(a==null)continue;
            for(int i=0;i<a.length();i++){
                JSONObject v=a.getJSONObject(i);String name=v.getString("name");
                if("proxies".equals(key)&&"GLOBAL".equals(name))throw new Problem("GLOBAL 是保留的分组名称，请更换节点名");
                if(name.isEmpty()||name.startsWith("⟦")||name.length()>250||name.indexOf('\n')!=-1||result.nodes.containsKey(name))
                    throw new Problem("节点名称无效或重复");
                JSONArray list="proxies".equals(key)?null:v.optJSONArray("proxies");
                if(list==null&&!"proxies".equals(key))list=new JSONArray();
                String selected=p.selected.get(name);
                if(selected!=null&&selected.startsWith(Index.GRANT))selected=selected.substring(Index.GRANT.length());
                if(selected!=null&&selected.startsWith("⟦⟧ "))selected=selected.substring("⟦⟧ ".length());
                Node node=new Node(name,v.getString("type"),list,selected,v.optBoolean("hidden"));
                // A chained exit cannot be pinned by this declaration alone.
                if(!node.group&&names(v).stream().noneMatch(k->"dialer-proxy".equalsIgnoreCase(k))){
                    digest.update(resolver);
                    node.definition=digest.digest(bytes(v.toString()));
                }
                result.put(node);
            }
        }
        if(!result.nodes.containsKey("GLOBAL"))result.put(new Node("GLOBAL","select",globalMembers(data),null,false));
        for(Map.Entry<String,String> pin:p.selected.entrySet()){
            if(!result.providers.isEmpty()&&!Index.localKey(pin.getValue()))continue;
            Node group=result.nodes.get(pin.getKey());
            if(group==null||!group.selectable()||"GLOBAL".equals(group.name))continue;
            String key=result.restore(pin.getValue(),group);
            if(key==null||result.changedType(pin.getValue(),key))group.now="REJECT";
        }
        Node global=result.nodes.get("GLOBAL");
        if(global.manual){
            if(!global.members.isEmpty())result.globalDefault=global.members.get(0);
            global.now=result.globalChoice(p.selected);
            if(global.now.isEmpty()&&p.selected.containsKey("GLOBAL")&&
                (result.providers.isEmpty()||Index.localKey(p.selected.get("GLOBAL"))))global.now="REJECT";
        }
        return result;
    }
    static String build(Profile p,Store.State settings,int port,String secret,boolean tun,NetworkPath path)throws Exception{
        JSONObject out=base(p);
        VpnSafety.desktopSteam(out,p.ignoredSteamRules);
        JSONArray global=globalMembers(out);
        if(global!=null)out.getJSONArray("proxy-groups").put(object("name","GLOBAL","type","select","proxies",global));
        out.put("geo-auto-update",false);
        JSONArray rules=new JSONArray(p.rules);
        for(String item:strings(out.optJSONArray("rules")))rules.put(item);
        out.put("rules",rules);out.put("mode",settings.mode);out.put("log-level","info");
        boolean ipv6=path.allow6()&&(!disabled(out)||path==NetworkPath.IPV6);
        out.put("ipv6",ipv6);out.put("allow-lan",false);out.put("mixed-port",0);
        out.put("tcp-concurrent",true);
        // VpnService traffic enters over a private local socket. The sender
        // of that socket is not the app that originated the request.
        out.put("find-process-mode","off");
        out.put("profile",object("store-selected",false,"store-fake-ip",false));
        if(port>0){out.put("external-controller","127.0.0.1:"+port);out.put("secret",secret);}
        // VpnService owns routes and DNS. Neither the subscription nor the
        // probe can request another device, listener or controller.
        JSONObject dns=out.optJSONObject("dns");if(dns==null)dns=new JSONObject();
        boolean dns6=ipv6&&(!disabled(dns)||path==NetworkPath.IPV6);
        remove(dns,"listen","enable","ipv6");
        dns.put("enable",true);dns.put("ipv6",dns6);
        if(!dns.has("enhanced-mode"))dns.put("enhanced-mode","fake-ip");
        if(!dns6)remove(dns,"fake-ip-range6");
        else if(tun&&path!=NetworkPath.UNKNOWN&&"fake-ip".equals(dns.optString("enhanced-mode"))&&dns.isNull("fake-ip-range6"))
            dns.put("fake-ip-range6","fdfe:dcba:9876::1/64");
        if(path==NetworkPath.IPV6&&dns.isNull("default-nameserver"))
            dns.put("default-nameserver",new JSONArray().put("system"));
        if(!dns.has("nameserver"))dns.put("nameserver",new JSONArray(Arrays.asList("https://dns.alidns.com/dns-query","https://doh.pub/dns-query")));
        out.put("dns",dns);
        // Android's JSONStringer escapes slashes. Mihomo's YAML decoder
        // treats that JSON escape as invalid, including in tcp://any:53.
        return out.toString().replace("\\/", "/");
    }
}
