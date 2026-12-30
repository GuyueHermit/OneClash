package app.oneclash;

import java.util.*;
import org.json.*;
import static app.oneclash.Util.*;

/** Serialized UTF-8 size before compression, including JSON escapes. */
final class Capacity {
    static final int LIMIT=28*1024*1024;
    long total,bodies,rollback,staged,rules;
    final Map<String,Long> candidates=new LinkedHashMap<>();
    private static long quoted(String value){
        if(value.isEmpty())return 0;
        return bytes(JSONObject.quote(value)).length-2;
    }
    static Capacity measure(Store.State state)throws JSONException{
        Capacity value=new Capacity();
        value.total=bytes(state.header(new JSONArray()).toString()).length;
        boolean first=true;
        for(Profile p:state.profiles){
            long body=quoted(p.body),alternate=quoted(p.alternate);
            JSONObject row=p.encode();
            row.put("body","");row.put("alternate","");
            value.total+=bytes(row.toString()).length+body+alternate+(first?0:1);
            value.bodies+=body;
            if(p.staged)value.staged+=alternate;
            else if(alternate>0){value.rollback+=alternate;value.candidates.put(p.id,alternate);}
            value.rules+=bytes(row.getJSONArray("rules").toString()).length-2;
            first=false;
        }
        return value;
    }
    void check()throws Problem{
        if(total>LIMIT)throw new Problem("配置总量超出 28 MiB 上限 "+size(total-LIMIT)+"。"+breakdown()+
            "。请在订阅的「配置空间」中查看可清理项。");
    }
    String breakdown(){
        return "正文 "+size(bodies)+" · 回退 "+size(rollback)+" · 暂存 "+size(staged)+
            " · 规则 "+size(rules)+" · 其他 "+size(total-bodies-rollback-staged-rules);
    }
    boolean near(){return total>=LIMIT*4L/5;}
    String brief(){return "本地配置  "+size(total)+" / 28 MiB";}
}
