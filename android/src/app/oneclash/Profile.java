package app.oneclash;

import java.util.*;
import org.json.*;
import static app.oneclash.Util.*;

final class Profile {
    final String id;
    String title="",url="",body="";
    // One encrypted slot per subscription, either the next verified body or
    // one rollback. A staged body never replaces a running tunnel implicitly.
    String alternate="",etag="",modified="",issue="";
    boolean staged;
    long refreshed,lastAttempt,used,total,expires;
    int hours=6,failures;
    final List<String> rules=new ArrayList<>();
    final Set<String> favorites=new LinkedHashSet<>();
    final Map<String,String> selected=new LinkedHashMap<>();
    transient Config.Index index;
    Profile(){id=UUID.randomUUID().toString();}
    Profile(JSONObject data)throws JSONException{
        id=UUID.fromString(data.getString("id")).toString();
        title=data.getString("title");url=data.getString("url");body=data.getString("body");
        refreshed=data.optLong("refreshed");hours=data.optInt("hours",6);
        alternate=data.optString("alternate");staged=!alternate.isEmpty()&&data.optBoolean("staged");
        etag=data.optString("etag");modified=data.optString("modified");issue=data.optString("issue");
        lastAttempt=data.optLong("attempt");failures=data.optInt("failures");
        used=data.optLong("used");total=data.optLong("total");expires=data.optLong("expires");
        rules.addAll(strings(data.optJSONArray("rules")));
        favorites.addAll(strings(data.optJSONArray("favorites")));
        JSONObject map=data.optJSONObject("selected");
        for(String group:names(map))selected.put(group,map.getString(group));
    }
    Profile(Profile p){
        id=p.id;title=p.title;url=p.url;body=p.body;refreshed=p.refreshed;hours=p.hours;
        alternate=p.alternate;staged=p.staged;etag=p.etag;modified=p.modified;issue=p.issue;
        lastAttempt=p.lastAttempt;failures=p.failures;used=p.used;total=p.total;expires=p.expires;
        rules.addAll(p.rules);favorites.addAll(p.favorites);selected.putAll(p.selected);index=p.index;
    }
    JSONObject encode(){
        return object("id",id,"title",title,"url",url,"body",body,"refreshed",refreshed,"hours",hours,
            "alternate",alternate,"staged",staged,"etag",etag,"modified",modified,"issue",issue,
            "attempt",lastAttempt,"failures",failures,"used",used,"total",total,"expires",expires,
            "rules",new JSONArray(rules),"favorites",new JSONArray(favorites),"selected",new JSONObject(selected));
    }
    boolean remote(){return !url.isEmpty();}
    boolean expired(){return expires>0&&System.currentTimeMillis()/1000>=expires;}
    boolean exhausted(){return total>0&&used>=total;}
    long next(){
        if(!remote()||hours<=0)return 0;
        long pause=hours*3600000L;
        if(failures>0&&lastAttempt>0)
            return lastAttempt+Math.min(pause,(15L<<Math.min(2,failures-1))*60000);
        return refreshed+pause;
    }
    boolean due(){long time=next();return time>0&&System.currentTimeMillis()>=time;}
    boolean sameSource(Profile p){
        return p!=null&&id.equals(p.id)&&url.equals(p.url)&&body.equals(p.body)&&staged==p.staged&&
            alternate.equals(p.alternate)&&refreshed==p.refreshed;
    }
    void swap(){
        String old=body;body=alternate;alternate=old;
        if(!staged){etag="";modified="";}
        staged=false;
    }
    void quota(String value){
        if(value==null||value.length()>1024)return;
        long u=0,d=0,t=0,e=0;boolean known=false;
        for(String field:value.split(";")){
            String[] pair=field.trim().split("=",2);
            if(pair.length!=2)continue;
            try{
                long n=Long.parseLong(pair[1].trim());if(n<0)continue;
                switch(pair[0].trim().toLowerCase(Locale.ROOT)){
                    case "upload":u=n;break;case "download":d=n;break;case "total":t=n;break;
                    case "expire":e=n<=253402300799L?n:0;break;default:continue;
                }
                known=true;
            }catch(NumberFormatException ignored){}
        }
        if(known){used=Long.MAX_VALUE-u<d?Long.MAX_VALUE:u+d;total=t;expires=e;}
    }
}
