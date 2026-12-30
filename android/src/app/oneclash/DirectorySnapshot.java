package app.oneclash;

import android.util.JsonReader;
import java.io.*;
import java.util.*;
import org.json.JSONArray;
import static app.oneclash.Util.*;

// The controller sends only group choices and provider revisions on a tick.
// Decode the full compact projection directly from the stream on a change.
final class DirectorySnapshot {
    final Map<String,Long> versions=new HashMap<>();
    final Map<String,String> current=new LinkedHashMap<>();
    final Map<String,Config.Node> items=new LinkedHashMap<>();
    long epoch;
    int pending,edges;
    final boolean full;
    DirectorySnapshot(boolean all){full=all;}
    static final class Limited extends FilterInputStream {
        private int left=24*1024*1024;
        Limited(InputStream in){super(in);}
        private int count(int n)throws IOException{
            if(n>0&&(left-=n)<0)throw new Problem("内核节点目录超过 24 MiB，请精简集合");
            return n;
        }
        @Override public int read()throws IOException{
            int b=super.read();if(b>=0)count(1);return b;
        }
        @Override public int read(byte[] b,int off,int len)throws IOException{return count(super.read(b,off,len));}
    }
    DirectorySnapshot read(InputStream input)throws IOException{
        try(JsonReader in=new JsonReader(new InputStreamReader(new Limited(input),"UTF-8"))){
            in.beginObject();
            while(in.hasNext()){
                switch(in.nextName()){
                    case "epoch":epoch=in.nextLong();break;
                    case "pending":pending=in.nextInt();break;
                    case "versions":
                        in.beginObject();while(in.hasNext())versions.put(in.nextName(),in.nextLong());in.endObject();break;
                    case "nodes":
                        in.beginObject();while(in.hasNext())node(in.nextName(),in);in.endObject();break;
                    default:in.skipValue();
                }
            }
            in.endObject();
        }catch(IllegalStateException|NumberFormatException ex){throw new Problem("内核节点目录格式错误");}
        return this;
    }
    private void node(String name,JsonReader in)throws IOException{
        if(current.size()>=50000||name.length()>4096)throw new Problem("内核节点目录过大，请精简集合");
        String type="",now="",source=null,proof=null;
        boolean hidden=false;
        JSONArray members=null;
        in.beginObject();
        while(in.hasNext()){
            switch(in.nextName()){
                case "type": type=in.nextString();break;
                case "source": source=in.nextString();break;
                case "proof": proof=in.nextString();break;
                case "now": now=in.nextString();break;
                case "hidden": hidden=in.nextBoolean();break;
                case "all":
                    members=new JSONArray();in.beginArray();
                    while(in.hasNext()){
                        if(++edges>300000)throw new Problem("策略组成员过多，请精简集合");
                        members.put(in.nextString());
                    }
                    in.endArray();break;
                default:in.skipValue();
            }
        }
        in.endObject();
        current.put(name,now);
        if(full){
            Config.Node n=new Config.Node(name,type,members,now,hidden,source);
            // A missing member may be held on REJECT even when REJECT is
            // not a choice offered by the subscription.
            if(source!=null&&proof!=null&&proof.length()==43)n.proof=proof;
            n.now=now;items.put(name,n);
        }
    }
    Config.Index index(Config.Index source,boolean guarded)throws Problem{
        if(!items.containsKey("GLOBAL"))throw new Problem("内核尚未返回完整的节点目录");
        Config.Index out=new Config.Index();
        out.versions=Collections.unmodifiableMap(new HashMap<>(versions));
        out.globalDefault=source.globalDefault;
        out.ipv4Exit=source.ipv4Exit;out.ipv4Dns=source.ipv4Dns;
        out.rules.addAll(source.rules);out.sets.addAll(source.sets);out.providers.addAll(source.providers);
        Config.Node global=items.get("GLOBAL"),local=source.nodes.get("GLOBAL");
        if(guarded&&global.manual&&local!=null&&!local.members.isEmpty()&&!local.members.contains("REJECT"))
            global.members.remove("REJECT");
        for(String name:source.nodes.keySet()){
            Config.Node node=items.remove(name);if(node!=null)out.put(node);
        }
        for(Config.Node node:items.values())out.put(node);
        return out;
    }
}
