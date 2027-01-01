package app.oneclash;

import java.util.*;
import org.json.*;
import static app.oneclash.Util.*;

// Part of encrypted profile state, separate from the immutable receipt. A
// successful check of identical bytes cannot change a selection or a report.
final class FeedSchedule {
    static final FeedSchedule EMPTY=new FeedSchedule(Collections.emptyMap());
    private final Map<String,Long> times;
    private final long first;
    FeedSchedule(Map<String,Long> deadlines){
        times=Collections.unmodifiableMap(new LinkedHashMap<>(deadlines));
        first=times.isEmpty()?Long.MAX_VALUE:Collections.min(times.values());
    }
    static FeedSchedule read(JSONObject stored)throws JSONException{
        if(stored==null||stored.length()==0)return EMPTY;
        if(stored.length()>1024)throw new JSONException("集合时间表过长");
        Map<String,Long> times=new LinkedHashMap<>();
        for(String key:names(stored)){
            long time=stored.getLong(key);
            if(!key.matches("[0-9a-f]{64}")||time<=0)throw new JSONException("集合时间无效");
            times.put(key,time);
        }
        return new FeedSchedule(times);
    }
    long first(){return first;}
    boolean due(long now){return first<=now&&!times.isEmpty();}
    long next(String key){return times.getOrDefault(key,Long.MAX_VALUE);}
    JSONObject encode(){return new JSONObject(times);}
}
