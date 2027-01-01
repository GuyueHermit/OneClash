package app.oneclash;

import java.lang.ref.WeakReference;
import java.time.*;
import java.util.*;
import org.json.*;
import static app.oneclash.Util.*;

// A filtered list and a confirmation both operate on this immutable sample.
// The controller publishes a fresh array, never mutating the previous one.
final class FlowSnapshot {
    final WeakReference<Engine> child;
    final String owner;
    final long time;
    final boolean online,failed;
    final JSONArray entries;

    FlowSnapshot(OneClash app){
        synchronized(app){
            child=new WeakReference<>(app.connected);owner=app.state.activeId;
            online=app.online();failed=app.sampleFailed;
            entries=online?app.flows:new JSONArray();time=online?app.flowsAt:0;
        }
    }
    private FlowSnapshot(FlowSnapshot owner,JSONArray rows,long stamp,boolean failure){
        child=owner.child;this.owner=owner.owner;online=owner.online;
        entries=rows;time=stamp;failed=failure;
    }
    interface Reader {JSONObject read(Engine engine)throws Exception;}
    // Always read after the tap, independent of the background sampler's
    // schedule. Never re-date cached data or copy it into another session.
    FlowSnapshot read(OneClash app,FlowSnapshot prior,Reader reader){
        Engine engine=child.get();
        if(engine==null||!current(app))return this;
        try{
            JSONObject result=reader.read(engine);
            JSONArray rows=result.optJSONArray("connections");
            if(rows==null&&result.opt("connections")!=JSONObject.NULL)throw new Problem("未收到连接列表");
            if(!current(app))return this;
            return new FlowSnapshot(this,rows==null?new JSONArray():rows,System.currentTimeMillis(),false);
        }catch(Exception unavailable){
            // A newer background poll has never been displayed in this
            // panel. A failed manual refresh must keep the visible rows.
            FlowSnapshot keep=prior.current(app)&&prior.time>0?prior:this;
            return new FlowSnapshot(keep,keep.entries,keep.time,true);
        }
    }
    static String value(JSONObject o,String key){
        return o==null||o.isNull(key)?"":o.optString(key,"").trim();
    }
    static final class Item {
        final String id,host,address,port,process,network,rule,chain,started;
        final long up,down;
        Item(JSONObject data){
            JSONObject m=data.optJSONObject("metadata");
            id=value(data,"id");host=value(m,"host");address=value(m,"destinationIP");port=value(m,"destinationPort");
            network=value(m,"network").toUpperCase(Locale.ROOT);
            String name=value(m,"process"),path=value(m,"processPath");
            process=name.isEmpty()?path.substring(path.lastIndexOf('/')+1):name;
            rule=(value(data,"rule")+" "+value(data,"rulePayload")).trim();
            JSONArray hops=data.optJSONArray("chains");StringJoiner route=new StringJoiner("  ›  ");
            if(hops!=null)for(int i=hops.length()-1;i>=0;i--)if(!hops.isNull(i))route.add(hops.optString(i));
            chain=route.toString();started=value(data,"start");
            down=ExactJson.count(data,"download");up=ExactJson.count(data,"upload");
        }
        boolean usable(){return !id.isEmpty()&&!id.equals(".")&&!id.equals("..")&&!started.isEmpty()&&
            (!host.isEmpty()||!address.isEmpty());}
        boolean same(Item other){
            return usable()&&id.equals(other.id)&&host.equals(other.host)&&address.equals(other.address)&&
                port.equals(other.port)&&network.equals(other.network)&&started.equals(other.started);
        }
        String destination(){
            String target=host.isEmpty()?address:host;
            if(target.isEmpty())return "目标未知";
            if(target.contains(":"))target="["+target+"]";
            return target+(port.isEmpty()?"":":"+port);
        }
        String duration(long when){
            try{
                long ms=when-OffsetDateTime.parse(started).toInstant().toEpochMilli();
                if(ms>=0)return clock(ms/1000);
            }catch(DateTimeException ignored){}
            return "未知";
        }
        String traffic(){return "↓ "+(down<0?"未知":size(down))+"    ↑ "+(up<0?"未知":size(up));}
        boolean matches(String query){
            return query.isEmpty()||String.join(" ",host,address,port,process,network,rule,chain)
                .toLowerCase(Locale.ROOT).contains(query);
        }
    }
    static boolean contains(JSONArray data,Item item){
        if(data!=null&&item.usable())for(int i=0;i<data.length();i++){
            JSONObject row=data.optJSONObject(i);
            if(item.id.equals(value(row,"id"))&&item.same(new Item(row)))return true;
        }
        return false;
    }
    boolean current(OneClash app){
        return online&&app.online()&&child.get()==app.connected&&Objects.equals(owner,app.state.activeId);
    }
    void close(OneClash app,Item target)throws Exception{
        Engine e=child.get();
        if(e==null||!current(app))throw new Problem("当前会话已更换，本次没有关闭请求。请刷新后重试。");
        if(target==null){e.closeAllConnections();return;}
        JSONArray latest=e.stats().optJSONArray("connections");
        if(!contains(latest,target)||!current(app))throw new Problem("原连接已结束或发生变化，请刷新列表。");
        e.closeConnection(target.id);
    }
}
