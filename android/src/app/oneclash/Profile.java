package app.oneclash;

import java.util.*;
import org.json.*;
import static app.oneclash.Util.*;

final class Profile {
    final String id;
    String title="",url="",body="";
    long refreshed;
    int hours=6;
    final List<String> rules=new ArrayList<>();
    final Set<String> favorites=new LinkedHashSet<>();
    final Map<String,String> selected=new LinkedHashMap<>();
    transient Config.Index index;
    Profile(){id=UUID.randomUUID().toString();}
    Profile(JSONObject data)throws JSONException{
        id=UUID.fromString(data.getString("id")).toString();
        title=data.getString("title");url=data.getString("url");body=data.getString("body");
        refreshed=data.optLong("refreshed");hours=data.optInt("hours",6);
        rules.addAll(strings(data.optJSONArray("rules")));
        favorites.addAll(strings(data.optJSONArray("favorites")));
        JSONObject map=data.optJSONObject("selected");
        for(String group:names(map))selected.put(group,map.getString(group));
    }
    Profile(Profile p){
        id=p.id;title=p.title;url=p.url;body=p.body;refreshed=p.refreshed;hours=p.hours;
        rules.addAll(p.rules);favorites.addAll(p.favorites);selected.putAll(p.selected);index=p.index;
    }
    JSONObject encode(){
        return object("id",id,"title",title,"url",url,"body",body,"refreshed",refreshed,"hours",hours,
            "rules",new JSONArray(rules),"favorites",new JSONArray(favorites),"selected",new JSONObject(selected));
    }
    boolean remote(){return !url.isEmpty();}
    boolean due(){return remote()&&hours>0&&System.currentTimeMillis()-refreshed>=hours*3600000L;}
}
