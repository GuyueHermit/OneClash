package app.oneclash;

import java.io.*;
import java.util.Arrays;
import org.json.*;
import static app.oneclash.Util.Problem;
import static app.oneclash.ExactJson.count;

final class ControlReply {
    static void status(String method,int code)throws Problem{
        if(code!=200&&(code!=204||"GET".equals(method)))throw new Problem("内核请求失败（"+code+"）");
    }
    static JSONObject read(String method,InputStream source)throws Exception{
        PushbackInputStream input=new PushbackInputStream(new ProviderDirectory.Limited(source,28L*1024*1024));
        int first=input.read();
        if(first<0){
            if(!"GET".equals(method))return new JSONObject();
            throw new Problem("内核未返回所需数据");
        }
        input.unread(first);
        return ExactJson.read(input);
    }
    static boolean single(JSONObject group,String expected){
        JSONArray all=group.optJSONArray("all");
        return all!=null&&all.length()==1&&expected.equals(all.opt(0))&&expected.equals(group.opt("now"));
    }
    static String mode(JSONObject state)throws Problem{
        if(!(state.opt("mode") instanceof String)||((String)state.opt("mode")).isEmpty())
            throw new Problem("内核未返回路由模式");
        return (String)state.opt("mode");
    }
    static String gatedMode(JSONObject state)throws Problem{
        for(String key:Arrays.asList("mixed-port","port","socks-port","redir-port","tproxy-port"))
            if(count(state,key)!=0)throw new Problem("内核监听端口未确认关闭");
        JSONObject tun=state.optJSONObject("tun");
        if(tun==null||!Boolean.FALSE.equals(state.opt("allow-lan"))||!Boolean.FALSE.equals(tun.opt("enable")))
            throw new Problem("内核尚未就绪，已阻止接管");
        return mode(state);
    }
    static JSONObject totals(JSONObject snapshot)throws Problem{
        long down=count(snapshot,"downloadTotal"),up=count(snapshot,"uploadTotal");
        Object list=snapshot.opt("connections");
        if(down<0||up<0||down>Long.MAX_VALUE-up||!(list==JSONObject.NULL||list instanceof JSONArray))
            throw new Problem("内核流量计数或连接列表无效");
        return snapshot;
    }
}
