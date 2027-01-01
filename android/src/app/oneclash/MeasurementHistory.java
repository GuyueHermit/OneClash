package app.oneclash;

import java.io.IOException;
import java.security.MessageDigest;
import java.util.*;
import org.json.*;
import static app.oneclash.Util.*;

// Only the control worker writes. Publish immutable snapshots without a live
// MeasurementScope. Node ranks, retry and network assumptions never survive.
final class MeasurementHistory {
    static final int LIMIT=4*1024*1024;
    static final int SOURCES=8;
    private static final class Entry {
        final Benchmark.Report download;
        final LatencyBatch latency;
        Entry(Benchmark.Report d,LatencyBatch l){download=d;latency=l;}
    }
    private volatile Map<String,Entry> saved=Collections.emptyMap();
    private boolean readable;
    volatile String warning="";
    private static String key(Profile profile){
        try{return hex(MessageDigest.getInstance("SHA-256").digest(bytes(profile.id+"\0"+profile.url)));}
        catch(java.security.NoSuchAlgorithmException impossible){throw new AssertionError(impossible);}
    }
    Benchmark.Report last(Profile p){Entry e=p==null?null:saved.get(key(p));return e==null?null:e.download;}
    LatencyBatch delays(Profile p){Entry e=p==null?null:saved.get(key(p));return e==null?null:e.latency;}
    private static void check(boolean yes)throws IOException{if(!yes)throw new IOException();}
    private static String name(Object value)throws IOException{
        check(value instanceof String&&!((String)value).isEmpty());return (String)value;
    }
    private static String identity(JSONObject item)throws Exception{
        String value=name(item.get("engine"));
        check(Engine.validIdentity(value)&&item.getLong("at")>0&&
              item.get("online") instanceof Boolean);
        return value;
    }
    private static JSONObject encode(LatencyBatch batch)throws Exception{
        JSONArray rows=new JSONArray();
        for(Map.Entry<String,LatencyBatch.Status> row:batch.rows.entrySet()){
            JSONArray data=new JSONArray().put(row.getKey()).put(row.getValue().name());
            if(row.getValue()==LatencyBatch.Status.OK)data.put(batch.values.get(row.getKey()));
            rows.put(data);
        }
        return object("at",batch.started,"online",batch.online,"rows",rows,
            "engine",batch.scope==null?batch.priorIdentity:batch.scope.identity());
    }
    private static LatencyBatch latency(String id,JSONObject data)throws Exception{
        LatencyBatch batch=new LatencyBatch(id,data.getLong("at"),identity(data),data.getBoolean("online"));
        JSONArray rows=data.getJSONArray("rows");check(rows.length()<=50000);
        for(int i=0;i<rows.length();i++){
            JSONArray row=rows.getJSONArray(i);
            String key=name(row.get(0));
            LatencyBatch.Status status=LatencyBatch.Status.valueOf(row.getString(1));
            check(status!=LatencyBatch.Status.WAIT&&batch.rows.put(key,status)==null);
            boolean success=status==LatencyBatch.Status.OK;
            check(row.length()==(success?3:2));
            if(success){int ms=row.getInt(2);check(ms>0);batch.values.put(key,ms);}
        }
        check(!batch.values.isEmpty());
        return batch;
    }
    private static void metric(JSONObject source,JSONObject dest,String key)throws Exception{
        if(!source.has(key))return;
        Object value=source.get(key);
        check(value instanceof Number&&Double.isFinite(((Number)value).doubleValue())&&
            (key.equals("Delta")||((Number)value).doubleValue()>=0));
        dest.put(key,value);
    }
    // Create a new row from the display fields. Do not serialize the probe,
    // test URLs, headers, arbitrary failure text or future extension fields.
    private static JSONObject row(JSONObject raw)throws Exception{
        String status=raw.getString("Status");
        check(status.matches("ok|short|html|missing|timeout|range|incomplete|error|HTTP [0-9]{3}"));
        JSONObject result=object("Name",name(raw.get("Name")),"Status",status);
        for(String field:new String[]{"Bytes","Limit","Elapsed","Mbps","MiBs","Delta"})metric(raw,result,field);
        check(result.getLong("Limit")>=131072&&result.getLong("Bytes")<=result.getLong("Limit"));
        check(status.equals("ok")==result.has("Mbps")&&result.has("Mbps")==result.has("MiBs"));
        for(String field:new String[]{"Idle","Loaded"}){
            if(!raw.has(field))continue;
            JSONObject part=raw.getJSONObject(field),stats=new JSONObject();
            for(String k:new String[]{"Attempts","Valid","Failed","Timeouts","Interrupted","Median","Jitter"})metric(part,stats,k);
            check(stats.getInt("Attempts")<=3&&stats.getInt("Valid")+stats.getInt("Timeouts")+stats.getInt("Failed")+
                stats.getInt("Interrupted")==stats.getInt("Attempts")&&stats.has("Median")== (stats.getInt("Valid")>0));
            result.put(field,stats);
        }
        if(result.has("Delta"))check(result.getJSONObject("Idle").getInt("Valid")>=2&&result.getJSONObject("Loaded").getInt("Valid")>=2);
        return result;
    }
    private static JSONObject encode(Benchmark.Report report)throws Exception{
        Benchmark p=report.plan;
        JSONArray rows=new JSONArray();
        for(JSONObject raw:report.rows)rows.put(row(raw));
        return object("at",report.started,"online",report.online,"path",report.path.name(),
            "engine",report.scope==null?report.priorIdentity:report.scope.identity(),
            "only",p.download,"names",new JSONArray(p.names),"cap",p.cap,"budget",p.budget,"timeout",p.timeout,
            "used",report.used,"skipped",report.skipped,"rows",rows);
    }
    private static Benchmark.Report download(String id,JSONObject data)throws Exception{
        JSONArray names=data.getJSONArray("names"),rows=data.getJSONArray("rows");
        check(names.length()<=256&&rows.length()<=names.length());
        List<String> keys=new ArrayList<>();
        for(int i=0;i<names.length();i++)keys.add(name(names.get(i)));
        Benchmark plan=Benchmark.previous(keys,data.getLong("cap"),data.getLong("budget"),data.getInt("timeout"),data.getBoolean("only"));
        check(plan.names.size()==keys.size());
        Benchmark.Report report=new Benchmark.Report(id,plan,data.getLong("at"),identity(data));
        report.path=NetworkPath.valueOf(data.getString("path"));report.online=data.getBoolean("online");
        for(int i=0;i<rows.length();i++){
            JSONObject item=row(rows.getJSONObject(i));
            check(keys.indexOf(item.getString("Name"))<rows.length()&&!"missing".equals(item.getString("Status")));
            report.accept(object("Item",item,"Used",report.used+item.getLong("Bytes"),"Reserved",0,"Finished",i+1,"Skipped",0,"End",false));
        }
        report.accept(object("Used",data.getLong("used"),"Reserved",0,"Finished",rows.length(),"Skipped",data.getInt("skipped"),"End",true));
        check(report.valid());report.outcome="上次有效报告";
        return report;
    }
    private static Map<String,String> owners(Store.State state){
        Map<String,String> map=new HashMap<>();
        for(Profile p:state.profiles)map.put(key(p),p.id);
        return map;
    }
    void open(Store store,Store.State state){
        readable=false;saved=Collections.emptyMap();
        try{
            JSONObject book=store.openReports();
            if(book==null){readable=true;warning="";return;}
            Map<String,String> ids=owners(state);
            Map<String,Entry> entries=new LinkedHashMap<>();
            JSONArray items=book.getJSONArray("items");
            check(book.getInt("format")==1&&items.length()<=SOURCES);
            Set<String> seen=new HashSet<>();
            for(int i=0;i<items.length();i++){
                JSONObject item=items.getJSONObject(i);
                String key=name(item.get("source")),id=ids.get(key);
                check(key.matches("[a-f0-9]{64}")&&seen.add(key)&&(item.has("download")||item.has("latency")));
                if(id!=null)entries.put(key,new Entry(
                    item.has("download")?download(id,item.getJSONObject("download")):null,
                    item.has("latency")?latency(id,item.getJSONObject("latency")):null));
            }
            readable=true;saved=entries;warning="";
            if(entries.size()!=items.length())publish(store,entries);
        }catch(Exception failure){
            readable=false;warning="无法读取测速历史，已保留原文件。新报告仅在本次运行中可用。";
        }
    }
    boolean update(Store store,Store.State state,Profile profile,Benchmark.Report report,LatencyBatch batch){
        if(!readable)return false;
        try{
            Map<String,String> ids=owners(state);
            Map<String,Entry> next=new LinkedHashMap<>();
            String owner=profile==null?"":key(profile);
            if(profile!=null&&!ids.containsKey(owner))return false;
            if(report!=null||batch!=null){
                Entry prior=saved.get(owner);
                next.put(owner,new Entry(report!=null?download(profile.id,encode(report)):prior==null?null:prior.download,
                    batch!=null?latency(profile.id,encode(batch)):prior==null?null:prior.latency));
            }
            for(Map.Entry<String,Entry> entry:saved.entrySet()){
                if(next.size()>=SOURCES)break;
                if(!owner.equals(entry.getKey())&&ids.containsKey(entry.getKey()))next.put(entry.getKey(),entry.getValue());
            }
            if(report!=null||batch!=null||saved.size()!=next.size())publish(store,next);
            warning="";return true;
        }catch(Exception failure){
            warning="测速历史未能更新，请检查本机存储。原有记录已保留。";return false;
        }
    }
    private void publish(Store store,Map<String,Entry> entries)throws Exception{
        JSONArray list=new JSONArray();
        JSONObject book=object("format",1,"items",list);
        Map<String,Entry> kept=new LinkedHashMap<>();
        int size=bytes(book.toString()).length;
        for(Map.Entry<String,Entry> entry:entries.entrySet()){
            Entry e=entry.getValue();
            JSONObject item=object("source",entry.getKey());
            if(e.download!=null)item.put("download",encode(e.download));
            if(e.latency!=null)item.put("latency",encode(e.latency));
            size+=bytes(item.toString()).length+(list.length()==0?0:1);
            if(size>LIMIT){check(list.length()>0);break;}
            list.put(item);kept.put(entry.getKey(),e);
        }
        store.saveReports(bytes(book.toString()));
        saved=kept;
    }
}
