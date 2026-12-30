package app.oneclash;

import android.os.SystemClock;
import java.security.MessageDigest;
import java.time.LocalDate;
import java.time.format.DateTimeFormatter;
import java.util.*;
import org.json.*;
import static app.oneclash.Util.*;

// Observe monotonic per-adapter counters, even for connections which have
// already closed. Keep the watermarks in memory only, keyed by the child.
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
    private final Map<String,Amount> counters=new HashMap<>();
    private final Map<String,String> labels=new HashMap<>();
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
        }catch(Exception e){days.clear();notified.clear();limit=0;unreadable=true;}
    }
    private static String date(LocalDate when){return when.format(DateTimeFormatter.BASIC_ISO_DATE);}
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
    private void accumulate(String date,String scope,String key,String node,String provider,long down,long up){
        Amount prior=counters.computeIfAbsent(key,k->new Amount());
        long d=Math.max(down,prior.down)-prior.down,u=Math.max(up,prior.up)-prior.up;
        if(d==0&&u==0)return;
        prior.add(d,u);
        if(days.size()>=64&&!days.containsKey(date))days.pollFirstEntry();
        String name=labels.computeIfAbsent(key,k->label(scope,node,provider));
        days.computeIfAbsent(date,k->new Period()).add(name,d,u);revision++;
    }
    synchronized boolean observe(Object child,String profile,JSONObject data,LocalDate now){
        if(owner!=child){owner=child;counters.clear();labels.clear();}
        String day=date(now),month=day.substring(0,6);
        JSONArray list=data.optJSONArray("Usage");
        if(list==null)accumulate(day,"","","","",data.optLong("downloadTotal"),data.optLong("uploadTotal"));
        else for(int i=0;i<list.length();i++){
            JSONObject row=list.optJSONObject(i);if(row==null)continue;
            String node=row.optString("Node"),source=row.optString("Provider");
            // App ownership is not available with find-process-mode off.
            String key=row.optLong("Epoch")+"\0"+node+"\0"+source+"\0"+row.optString("App");
            accumulate(day,profile,key,node,source,row.optLong("Down"),row.optLong("Up"));
        }
        if(limit==0||notified.contains(month))return false;
        long used=0;
        for(Map.Entry<String,Period> e:days.entrySet())if(e.getKey().startsWith(month))used+=e.getValue().total.sum();
        if(used<limit*Benchmark.MIB)return false;
        notified.add(month);if(notified.size()>12)notified.remove(0);
        urgent=true;revision++;return true;
    }
    private JSONObject snapshot(long threshold,boolean clear)throws Exception{
        JSONObject calendar=new JSONObject();
        if(!clear)for(Map.Entry<String,Period> day:days.entrySet())calendar.put(day.getKey(),day.getValue().encode());
        return object("schema",1,"limit",threshold,"days",calendar,"notified",clear?new JSONArray():new JSONArray(notified));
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
                if(clear){days.clear();notified.clear();unreadable=false;version=revision;}
                saved=version;if(version==revision)urgent=false;
                limit=threshold;lastWrite=SystemClock.elapsedRealtime();
            }
        }
    }
}
