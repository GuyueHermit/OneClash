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
    long refreshed,lastAttempt,used,total,expires,reported;
    int quotaFields;
    static final int UP=1,DOWN=2,TOTAL=4,EXPIRES=8;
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
        reported=data.optLong("reported");quotaFields=data.optInt("quotaFields",(used>0?UP|DOWN:0)|(total>0?TOTAL:0));
        rules.addAll(strings(data.optJSONArray("rules")));
        favorites.addAll(strings(data.optJSONArray("favorites")));
        JSONObject map=data.optJSONObject("selected");
        for(String group:names(map))selected.put(group,map.getString(group));
    }
    Profile(Profile p){
        id=p.id;title=p.title;url=p.url;body=p.body;refreshed=p.refreshed;hours=p.hours;
        alternate=p.alternate;staged=p.staged;etag=p.etag;modified=p.modified;issue=p.issue;
        lastAttempt=p.lastAttempt;failures=p.failures;copyQuota(p);
        rules.addAll(p.rules);favorites.addAll(p.favorites);selected.putAll(p.selected);index=p.index;
    }
    JSONObject encode(){
        return object("id",id,"title",title,"url",url,"body",body,"refreshed",refreshed,"hours",hours,
            "alternate",alternate,"staged",staged,"etag",etag,"modified",modified,"issue",issue,
            "attempt",lastAttempt,"failures",failures,"used",used,"total",total,"expires",expires,"reported",reported,"quotaFields",quotaFields,
            "rules",new JSONArray(rules),"favorites",new JSONArray(favorites),"selected",new JSONObject(selected));
    }
    boolean remote(){return !url.isEmpty();}
    boolean expired(){return expires>0&&System.currentTimeMillis()/1000>=expires;}
    boolean hasUsed(){return (quotaFields&(UP|DOWN))==(UP|DOWN);}
    boolean exhausted(){return hasUsed()&&total>0&&used>=total;}
    void copyQuota(Profile p){
        used=p.used;total=p.total;expires=p.expires;reported=p.reported;quotaFields=p.quotaFields;
    }
    void clearQuota(){used=total=expires=reported=0;quotaFields=0;}
    String quantity(){
        if(quotaFields==0&&expires<=0)return "";
        String usage=hasUsed()?size(used):(quotaFields&UP)>0?"上传 "+size(used):(quotaFields&DOWN)>0?"下载 "+size(used):"未知";
        String amount=(quotaFields&(UP|DOWN|TOTAL))==0?"":"  "+usage+" / "+((quotaFields&TOTAL)==0?"未知":size(total));
        return "服务商上报 "+(reported>0?since(reported):"时间未知")+amount;
    }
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
            alternate.equals(p.alternate);
    }
    void swap(){
        String old=body;body=alternate;alternate=old;
        if(!staged){etag="";modified="";}
        staged=false;
    }
    void quota(String value){
        if(value==null||value.length()>1024)return;
        long u=0,d=0,t=0,e=0;int fields=0;
        for(String field:value.split(";")){
            String[] pair=field.trim().split("=",2);
            if(pair.length!=2)continue;
            try{
                long n=Long.parseLong(pair[1].trim());if(n<0)continue;
                switch(pair[0].trim().toLowerCase(Locale.ROOT)){
                    case "upload":u=n;fields|=UP;break;case "download":d=n;fields|=DOWN;break;
                    case "total":t=n;fields|=TOTAL;break;
                    case "expire":if(n<=253402300799L){e=n;fields|=EXPIRES;}break;default:continue;
                }
            }catch(NumberFormatException ignored){}
        }
        if(fields!=0){used=Long.MAX_VALUE-u<d?Long.MAX_VALUE:u+d;total=t;expires=e;
            reported=System.currentTimeMillis();quotaFields=fields;}
    }
}
