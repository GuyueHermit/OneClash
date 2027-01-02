package app.oneclash;

import android.os.SystemClock;
import java.security.MessageDigest;
import java.time.LocalDate;
import java.time.format.DateTimeFormatter;
import java.util.*;
import org.json.*;
import static app.oneclash.Util.*;

// Each child owns two cumulative watermarks. The public connections API
// cannot identify flows which finish between samples. Keep that residual
// explicit and never charge it to the current selector or another process.
final class Usage {
    static final String UNKNOWN="未知";
    static final long MAX=10485760;
    static final class Amount {
        long down,up;
        long sum(){return down+up;}
        void add(long d,long u){down+=d;up+=u;}
    }
    static final class Period {
        final Amount total=new Amount();
        final Map<String,Amount> nodes=new HashMap<>();
        void add(String key,long down,long up){
            if(nodes.size()>=256&&!nodes.containsKey(key))key=UNKNOWN;
            nodes.computeIfAbsent(key,k->new Amount()).add(down,up);
            total.add(down,up);
        }
        JSONObject encode(){
            JSONObject entries=new JSONObject();
            for(Map.Entry<String,Amount> row:nodes.entrySet()){
                Amount b=row.getValue();
                try{entries.put(row.getKey(),new JSONArray().put(b.down).put(b.up));}
                catch(JSONException invalid){throw new IllegalArgumentException(invalid);}
            }
            return entries;
        }
        static Period parse(JSONObject data)throws Exception{
            Period value=new Period();
            if(data.length()>257)throw new JSONException("nodes");
            for(Iterator<String> it=data.keys();it.hasNext();){
                String label=it.next();JSONArray pair=data.getJSONArray(label);
                long d=pair.getLong(0),u=pair.getLong(1);
                if(d<0||u<0||d>Long.MAX_VALUE-u-value.total.sum())throw new JSONException("bytes");
                value.add(label,d,u);
            }
            return value;
        }
    }
    private final Store store;
    private final Object writes=new Object();
    private final TreeMap<String,Period> days=new TreeMap<>();
    private final ArrayList<String> notified=new ArrayList<>();
    static final class Reminder {
        final String month;
        final long threshold;
        Reminder(String month,long threshold){this.month=month;this.threshold=threshold;}
        String text(LocalDate now){
            String when=date(now).startsWith(month)?"本月":month.substring(0,4)+"-"+month.substring(4);
            return when+"已观测 "+threshold+" MiB 以上";
        }
    }
    private final LinkedHashMap<String,Reminder> pending=new LinkedHashMap<>();
    private final TreeMap<String,Long> gaps=new TreeMap<>();
    private long opened,lastSample;
    static final class Meter {
        private final Map<String,String> aliases=new HashMap<>();
        private final Config.Index nodes;
        Meter(Config.Index index){nodes=index;}
        Meter(NativeGraph graph){
            this(graph.index);
            for(String id:nodes.providers)aliases.put(graph.alias(id),id);
        }
        String resolve(String profile,JSONObject row){
            JSONArray chain=row.optJSONArray("chains"),providers=row.optJSONArray("providerChains");
            if(chain==null||!(chain.opt(0) instanceof String)||
                providers!=null&&providers.length()>0&&!(providers.opt(0) instanceof String))return UNKNOWN;
            String node=chain.optString(0),source=providers==null?"":providers.optString(0);
            if(!source.isEmpty()){
                String provider=aliases.get(source);
                if(provider==null||!nodes.nodes.containsKey("⟦"+provider.replace("⟧","⟧⟧")+"⟧ "+node))return UNKNOWN;
                return label(profile,node,provider);
            }
            if(!nodes.providers.isEmpty()&&(providers==null||providers.length()==0))return UNKNOWN;
            Config.Node n=nodes.nodes.get(node);
            if("DIRECT".equals(node))return "DIRECT";
            return n!=null&&!n.group&&n.provider==null?label(profile,node,""):UNKNOWN;
        }
    }
    private static final int FLOW_LIMIT=8192;
    private final Map<String,Amount> counters=new HashMap<>();
    private Amount water=new Amount();
    private boolean overflow;
    private final WeakHashMap<Object,Boolean> retired=new WeakHashMap<>();
    private Object owner;
    private long revision,saved;
    private boolean urgent;
    private long lastWrite=SystemClock.elapsedRealtime();
    private volatile long limit;
    private volatile boolean unreadable;
    long limit(){return limit;}
    boolean unreadable(){return unreadable;}
    Usage(Store vault){
        store=vault;
        try{
            JSONObject data=store.openUsage();if(data==null)return;
            JSONObject calendar=data.getJSONObject("days");JSONArray alerts=data.getJSONArray("notified");
            limit=data.getLong("limit");
            if(data.getInt("schema")!=1||limit<0||limit>MAX||calendar.length()>64||alerts.length()>12)
                throw new JSONException("schema");
            for(Iterator<String> it=calendar.keys();it.hasNext();){
                String key=it.next();LocalDate.parse(key,DateTimeFormatter.BASIC_ISO_DATE);
                days.put(key,Period.parse(calendar.getJSONObject(key)));
            }
            for(int i=0;i<alerts.length();i++)notified.add(alerts.getString(i));
            JSONObject reminders=data.optJSONObject("unread"),missing=data.optJSONObject("gaps");
            if(reminders!=null)for(String month:notified){
                long mark=reminders.optLong(month);
                if(month.matches("[0-9]{6}")&&mark>0&&mark<=MAX)pending.put(month,new Reminder(month,mark));
            }
            if(missing!=null)for(String day:names(missing))if(day.matches("[0-9]{8}")&&gaps.size()<64)
                gaps.put(day,Math.max(0,missing.optLong(day)));
            opened=data.optLong("opened");lastSample=data.optLong("sample");
            if(opened>0)end(false,fromTime(lastSample>0?lastSample:opened));
        }catch(Exception e){days.clear();notified.clear();pending.clear();gaps.clear();limit=0;opened=lastSample=0;unreadable=true;}
    }
    private static String date(LocalDate when){return when.format(DateTimeFormatter.BASIC_ISO_DATE);}
    private static LocalDate fromTime(long epoch){
        return java.time.Instant.ofEpochMilli(epoch).atZone(java.time.ZoneId.systemDefault()).toLocalDate();
    }
    synchronized Reminder reminder(){return pending.isEmpty()?null:pending.values().iterator().next();}
    synchronized boolean reached(LocalDate now){return notified.contains(date(now).substring(0,6));}
    synchronized void acknowledge(Reminder item){
        if(item!=null&&pending.remove(item.month,item)){urgent=true;revision++;}
    }
    synchronized void begin(){
        opened=System.currentTimeMillis();lastSample=0;revision++;urgent=true;
    }
    synchronized void end(boolean complete,LocalDate now){
        if(!complete){
            gaps.put(date(now),lastSample);
            while(gaps.size()>64)gaps.pollFirstEntry();
        }
        // Release the last session's graph and flow identities on disconnect.
        if(owner!=null){retired.put(owner,true);owner=null;}
        counters.clear();water=new Amount();overflow=false;
        opened=0;lastSample=0;revision++;urgent=true;
    }
    synchronized String missing(LocalDate now,boolean monthly){
        String prefix=date(now);if(monthly)prefix=prefix.substring(0,6);
        for(Map.Entry<String,Long> row:gaps.descendingMap().entrySet())if(row.getKey().startsWith(prefix)){
            long at=row.getValue();
            return "记录可能不完整"+(at<=0?" · 未取得结束读数":" · 中断前采样 "+
                new java.text.SimpleDateFormat("MM-dd HH:mm:ss",Locale.ROOT).format(new Date(at)));
        }
        return "";
    }
    private static String tag(String value){
        try{return hex(MessageDigest.getInstance("SHA-256").digest(bytes(value))).substring(0,10).toUpperCase(Locale.ROOT);}
        catch(Exception e){throw new IllegalStateException(e);}
    }
    private static String label(String scope,String node,String provider){
        if(node.trim().isEmpty()||scope.isEmpty())return UNKNOWN;
        if(provider.isEmpty()&&"DIRECT".equals(node))return "DIRECT";
        String alias=provider.isEmpty()?node:"⟦"+provider.replace("⟧","⟧⟧")+"⟧ "+node;
        for(int i=0;i<alias.length();i++){
            char c=alias.charAt(i);
            if(alias.length()>96||"/\\:@?#.".indexOf(c)>=0||Character.isISOControl(c)){
                alias="节点 "+tag(alias);break;
            }
        }
        return alias+" · "+tag(scope);
    }
    // No per-node copies on the one-second dashboard refresh.
    synchronized long[] totals(LocalDate now){
        String day=date(now),prefix=day.substring(0,6);
        long month=0;
        for(Map.Entry<String,Period> row:days.entrySet())
            if(row.getKey().startsWith(prefix))month+=row.getValue().total.sum();
        return new long[]{days.containsKey(day)?days.get(day).total.sum():0,month};
    }
    synchronized Period read(LocalDate now,boolean month){
        String prefix=date(now);if(month)prefix=prefix.substring(0,6);
        Period result=new Period();
        for(Map.Entry<String,Period> day:days.entrySet())if(day.getKey().startsWith(prefix)){
            for(Map.Entry<String,Amount> item:day.getValue().nodes.entrySet())
                result.add(item.getKey(),item.getValue().down,item.getValue().up);
        }
        return result;
    }
    private void credit(String day,String name,long down,long up){
        if(down==0&&up==0)return;
        if(days.size()>=64&&!days.containsKey(day))days.pollFirstEntry();
        days.computeIfAbsent(day,k->new Period()).add(name,down,up);revision++;
    }
    private static String flow(JSONObject row){
        if(row==null||!(row.opt("id") instanceof String)||!(row.opt("start") instanceof String))return null;
        String id=row.optString("id"),start=row.optString("start");
        return id.isEmpty()||id.length()>64||start.isEmpty()||start.length()>64?null:id+"\0"+start;
    }
    synchronized boolean observe(Object child,String profile,JSONObject data,LocalDate now){
        if(child==null||retired.containsKey(child))return false;
        long totalDown=ExactJson.count(data,"downloadTotal"),totalUp=ExactJson.count(data,"uploadTotal");
        if(totalDown<0||totalUp<0||totalDown>Long.MAX_VALUE-totalUp)return false;
        if(owner!=child){
            if(owner!=null)retired.put(owner,true);
            owner=child;counters.clear();water=new Amount();overflow=false;
        }
        lastSample=System.currentTimeMillis();
        String day=date(now),month=day.substring(0,6);
        long down=Math.max(0,totalDown-water.down),up=Math.max(0,totalUp-water.up);
        water.add(down,up);
        JSONArray list=data.optJSONArray("connections");
        if(list!=null){
            if(list.length()>FLOW_LIMIT-counters.size()){
                // Keep all live watermarks, even if a long flow is last in this snapshot.
                Set<String> active=new HashSet<>();
                for(int i=0;i<list.length();i++){
                    String key=flow(list.optJSONObject(i));
                    if(key!=null&&counters.containsKey(key))active.add(key);
                }
                counters.keySet().retainAll(active);
            }
            boolean incomplete=overflow;overflow=false;
            Set<String> seen=new HashSet<>();
            for(int i=0;i<list.length();i++){
                JSONObject row=list.optJSONObject(i);String key=flow(row);
                if(key==null)continue;
                long received=ExactJson.count(row,"download"),sent=ExactJson.count(row,"upload");
                if(received<0||sent<0||seen.contains(row.optString("id")))continue;
                Amount old=counters.get(key);
                if(old==null){
                    if(counters.size()>=FLOW_LIMIT){overflow=true;continue;}
                    counters.put(key,old=new Amount());
                    // An untracked flow may include bytes already charged to UNKNOWN.
                    if(incomplete)old.add(received,sent);
                }
                seen.add(row.optString("id"));
                long d=Math.max(0,received-old.down),u=Math.max(0,sent-old.up);
                old.add(d,u);
                d=Math.min(d,down);u=Math.min(u,up);
                if(d==0&&u==0)continue;
                String label=child instanceof Meter?((Meter)child).resolve(profile,row):UNKNOWN;
                credit(day,label,d,u);down-=d;up-=u;
            }
        }
        credit(day,UNKNOWN,down,up);
        if(limit==0||notified.contains(month))return false;
        long used=0;
        for(Map.Entry<String,Period> e:days.entrySet())if(e.getKey().startsWith(month))used+=e.getValue().total.sum();
        if(used<limit*Benchmark.MIB)return false;
        notified.add(month);pending.put(month,new Reminder(month,limit));
        if(notified.size()>12)pending.remove(notified.remove(0));
        urgent=true;revision++;return true;
    }
    private JSONObject snapshot(long threshold,boolean clear)throws Exception{
        JSONObject calendar=new JSONObject();
        if(!clear)for(Map.Entry<String,Period> day:days.entrySet())calendar.put(day.getKey(),day.getValue().encode());
        JSONObject unread=new JSONObject();
        if(!clear&&threshold>0)for(Reminder item:pending.values())unread.put(item.month,item.threshold);
        return object("schema",1,"limit",threshold,"days",calendar,"notified",clear?new JSONArray():new JSONArray(notified),
            "unread",unread,"opened",opened,"sample",clear?0:lastSample,"gaps",clear?new JSONObject():new JSONObject(gaps));
    }
    // File I/O is never under the application or counter lock. A late sample
    // remains dirty until a subsequent write. Clear retains current watermarks.
    void flush(boolean force)throws Exception{
        synchronized(writes){
            JSONObject next;long version;
            synchronized(this){
                if(unreadable||revision==saved||(!force&&!urgent&&SystemClock.elapsedRealtime()-lastWrite<30000))return;
                next=snapshot(limit,false);version=revision;lastWrite=SystemClock.elapsedRealtime();
            }
            store.saveUsage(next);
            synchronized(this){saved=version;if(revision==version)urgent=false;}
        }
    }
    void configure(long threshold,boolean clear)throws Exception{
        if(threshold<0||threshold>MAX)throw new Problem("提醒范围为 0 至 10,485,760 MiB");
        synchronized(writes){
            JSONObject next;long version;
            synchronized(this){
                if(unreadable&&!clear)throw new Problem("原统计文件无法读取，已保留。可明确清零后重新开始");
                next=snapshot(threshold,clear);version=revision;
            }
            store.saveUsage(next);
            synchronized(this){
                if(clear||threshold==0)pending.clear();
                if(clear){days.clear();notified.clear();gaps.clear();lastSample=0;unreadable=false;version=revision;}
                saved=version;if(version==revision)urgent=false;
                limit=threshold;lastWrite=SystemClock.elapsedRealtime();
            }
        }
    }
}
