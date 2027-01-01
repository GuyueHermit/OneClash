package app.oneclash;

import java.io.*;
import java.net.*;
import java.util.*;
import org.json.*;
import static app.oneclash.Util.*;

// Only import and an authorized refresh call capture(). All starts,
// diagnostics, measurements and core changes go through open() offline.
final class ProviderFiles {
    private static final List<String> SETS=Arrays.asList("proxy-providers","rule-providers");
    boolean processRules;
    private final Map<String,byte[]> files=new LinkedHashMap<>();
    final Map<String,String> sources=new LinkedHashMap<>(),digests=new LinkedHashMap<>();
    private final Map<String,String> paths=new LinkedHashMap<>();

    private static String identity(Profile p)throws Exception{
        return CoreFiles.hash(bytes(new JSONArray().put(p.id).put(p.url).put(p.body).toString()));
    }
    private static String signature(String kind,JSONObject feed)throws Exception{
        return CoreFiles.hash(bytes(new JSONArray().put(kind).put(feed.optString("url")).put(feed.opt("header"))
            .put(feed.optString("proxy")).put(feed.optString("format")).put(feed.optString("behavior")).toString()));
    }
    private static Map<String,List<String>> headers(JSONObject header)throws Exception{
        Map<String,List<String>> values=new TreeMap<>(String.CASE_INSENSITIVE_ORDER);
        if(header==null)return values;
        for(String name:names(header)){
            if(name.length()>96||!name.matches("[a-zA-Z0-9_-]+")||values.containsKey(name)||
               Arrays.asList("host","content-length","accept-encoding","connection","range","transfer-encoding","proxy-authorization","upgrade","expect")
                   .contains(name.toLowerCase(Locale.ROOT)))throw new Problem("集合请求头无效");
            Object item=header.get(name);
            List<String> list=new ArrayList<>();
            if(item instanceof String)list.add((String)item);
            else if(item instanceof JSONArray){
                JSONArray array=(JSONArray)item;
                for(int i=0;i<array.length();i++){
                    if(!(array.get(i) instanceof String))throw new Problem("集合请求头需要文本");
                    list.add(array.getString(i));
                }
            }else throw new Problem("集合请求头无效");
            if(list.isEmpty()||list.size()>16||values.size()>=32)throw new Problem("集合请求头数量无效");
            for(String text:list)if(text.length()>8192||text.matches("(?s).*[\\p{Cntrl}].*"))throw new Problem("集合请求头无效");
            values.put(name,list);
        }
        return values;
    }
    private static final class Source {
        final JSONObject item;
        final Map<String,List<String>> auth;
        int limit;
        long seconds;
        Source(JSONObject item)throws Exception{
            this.item=item;
            if(item.has("header")&&item.optJSONObject("header")==null)throw new Problem("集合请求头必须是映射");
            auth=headers(item.optJSONObject("header"));
            limit=item.getInt("size-limit");
            seconds=item.optLong("interval");
        }
        void merge(Source other){
            limit=Math.min(limit,other.limit);
            if(seconds==0||other.seconds>0&&other.seconds<seconds)seconds=other.seconds;
        }
        byte[] fetch(OneClash app,Profile p,Request request)throws Exception{
            String via=item.optString("proxy","DIRECT"),url=item.getString("url");
            if(!"DIRECT".equals(via)&&!via.isEmpty())return Engine.fetch(app,p,via,url,auth,limit,request);
            HttpURLConnection connection=Util.open(url,"clash.meta/"+CORE,false,0,null,request,auth,Proxy.NO_PROXY);
            try{
                if(connection.getContentLengthLong()>limit)throw new Problem("远程集合超过大小限制");
                byte[] content=read(connection.getInputStream(),limit);
                if(connection.getContentLengthLong()>=0&&connection.getContentLengthLong()!=content.length)
                    throw new Problem("集合下载不完整");
                return content;
            }finally{connection.disconnect();}
        }
    }
    private static Map<String,Source> sources(Profile p)throws Exception{
        JSONObject data=Config.base(p);
        Map<String,Source> all=new LinkedHashMap<>();
        for(String kind:SETS){
            JSONObject set=data.optJSONObject(kind);
            for(String name:names(set)){
                JSONObject item=set.getJSONObject(name);
                if(!"http".equals(item.getString("type")))continue;
                String key=signature(kind,item);
                Source source=new Source(item),prior=all.putIfAbsent(key,source);
                if(prior!=null)prior.merge(source);
                if(all.size()>1024)throw new Problem("远程集合过多");
            }
        }
        return all;
    }
    private static JSONObject receipt(Store store,Profile p)throws Exception{
        if(p.snapshot.isEmpty())return null;
        byte[] body=store.captured(p,p.snapshot);
        if(!p.snapshot.equals(CoreFiles.hash(body)))throw new Problem("快照清单已变化");
        JSONObject saved=new JSONObject(text(body));
        if(saved.getInt("schema")!=1||!identity(p).equals(saved.getString("source")))throw new Problem("集合与当前订阅不匹配，请手动更新");
        return saved.getJSONObject("files");
    }
    static Set<String> references(Store store,Profile active)throws Exception{
        Set<String> keep=new HashSet<>();
        Profile p=new Profile(active);
        for(int i=0;i<2;i++){
            if(i>0)p.swap();
            JSONObject saved=receipt(store,p);
            if(saved==null)continue;
            keep.add(p.snapshot);
            for(String key:names(saved)){
                String digest=saved.getString(key);
                if(!key.matches("[0-9a-f]{64}")||!digest.matches("[0-9a-f]{64}"))throw new IOException();
                keep.add(CoreFiles.hash(bytes(key+digest)));
            }
        }
        return keep;
    }
    private static byte[] checked(OneClash app,Profile p,String key,String digest,int limit)throws Exception{
        byte[] raw=app.store.captured(p,CoreFiles.hash(bytes(key+digest)));
        if(raw.length==0||raw.length>limit||!digest.equals(CoreFiles.hash(raw)))throw new Problem("集合内容校验失败，请手动更新");
        return raw;
    }
    static void capture(OneClash app,Profile p,Request request,boolean refresh)throws Exception{
        if(!refresh&&!p.snapshot.isEmpty())return;
        collect(app,p,request,0);
    }
    static void refreshDue(OneClash app,Profile p,Request request,long now)throws Exception{
        if(!p.feeds.due(now)||p.snapshot.isEmpty()||p.staged)return;
        collect(app,p,request,now);
    }
    private static void collect(OneClash app,Profile p,Request request,long now)throws Exception{
        Map<String,Source> sources=sources(p);
        Map<String,String> saved=new LinkedHashMap<>();
        Map<String,Long> next=new LinkedHashMap<>();
        long total=0;
        if(now>0){
            // Timers are not a repair path. Check the complete previous receipt
            // before any request, even when the damaged entry itself is due.
            JSONObject entries=receipt(app.store,p);
            if(entries==null||entries.length()!=sources.size())throw new Problem("集合与订阅不匹配");
            for(Map.Entry<String,Source> row:sources.entrySet()){
                request.check();
                String key=row.getKey(),digest=entries.getString(key);
                int size=checked(app,p,key,digest,row.getValue().limit).length;
                saved.put(key,digest);
                if(p.feeds.next(key)>now)total+=size;
            }
        }
        boolean changed=now==0;
        for(Map.Entry<String,Source> row:sources.entrySet()){
            request.check();
            String key=row.getKey();
            Source source=row.getValue();
            if(now>0&&p.feeds.next(key)>now){
                if(source.seconds>0)next.put(key,p.feeds.next(key));
                continue;
            }
            byte[] content=source.fetch(app,p,request);
            request.check();
            total+=content.length;
            if(content.length==0||total>CoreFiles.MAX)throw new Problem("集合数据为空或总量过大");
            String digest=CoreFiles.hash(content);
            if(!digest.equals(saved.get(key))){
                changed=true;
                app.store.capture(p,CoreFiles.hash(bytes(key+digest)),content);
                checked(app,p,key,digest,source.limit);
                saved.put(key,digest);
            }
            if(source.seconds>0)next.put(key,System.currentTimeMillis()+source.seconds*1000L);
        }
        String receipt=p.snapshot;
        if(saved.isEmpty())receipt="";
        else if(changed){
            byte[] encoded=bytes(object("schema",1,"source",identity(p),"files",new JSONObject(saved)).toString());
            receipt=CoreFiles.hash(encoded);
            app.store.capture(p,receipt,encoded);
            if(!receipt.equals(CoreFiles.hash(app.store.captured(p,receipt))))throw new Problem("快照落盘校验失败");
        }
        request.check();
        p.snapshot=receipt;p.feeds=new FeedSchedule(next);
    }
    static ProviderFiles open(OneClash app,Profile p,JSONObject plan)throws Exception{
        ProviderFiles result=new ProviderFiles();
        JSONObject entries=receipt(app.store,p);
        int i=0;
        long total=0;
        for(String kind:SETS){
            JSONObject set=plan.optJSONObject(kind);
            boolean proxy="proxy-providers".equals(kind);
            for(String name:names(set)){
                JSONObject entry=set.getJSONObject(name);
                String key=signature(kind,entry);
                if(proxy)result.sources.put(name,key);
                if(!"http".equals(entry.getString("type"))){
                    if(proxy)result.digests.put(name,CoreFiles.hash(bytes(entry.toString())));
                    continue;
                }
                if(entries==null||!entries.has(key))throw new Problem("缺少离线集合，请手动更新订阅");
                String digest=entries.getString(key);
                if(proxy)result.digests.put(name,digest);
                String path=result.paths.get(key);
                if(path==null){
                    byte[] raw=checked(app,p,key,digest,entry.getInt("size-limit"));
                    total+=raw.length;if(total>CoreFiles.MAX)throw new Problem("快照总量过大");
                    String format=entry.optString("format","yaml");
                    path=(proxy?"p":"r")+(i++)+("mrs".equals(format)?".mrs":"text".equals(format)?".txt":".yaml");
                    if(!proxy&&!result.processRules&&"classical".equalsIgnoreCase(entry.optString("behavior")))
                        result.processRules=VpnSafety.processFile(format,raw);
                    result.files.put(path,raw);
                    result.paths.put(key,path);
                }
                if(result.files.get(path).length>entry.getInt("size-limit"))throw new Problem("集合内容超出配置限制");
                Config.remove(entry,"url","header","proxy","interval","size-limit","path","type");
                entry.put("type","file");entry.put("path",path);entry.put("interval",0);
            }
        }
        return result;
    }
    private boolean released;
    void release(){
        released=true;
        files.clear();
    }
    void attach(CoreFiles home)throws Exception{
        if(released)throw new Problem("内核输入已释放，请重新预检");
        for(Map.Entry<String,byte[]> entry:files.entrySet())home.add(entry.getKey(),entry.getValue());
    }
}
