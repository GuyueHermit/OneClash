package app.oneclash;

import android.net.Uri;
import android.util.Base64;
import java.util.*;
import org.json.*;
import static app.oneclash.Util.*;

final class Links {
    private static String decode(String value){
        String raw=value.replace("-","+").replace("_","/");
        return text(Base64.decode(raw,Base64.DEFAULT)).trim();
    }
    static JSONObject parse(String value)throws Exception{
        String input=value;
        if(input.length()>16&&input.indexOf(':')<0){
            try{input=decode(input);}catch(IllegalArgumentException e){return null;}
        }
        if(input.startsWith("\uFEFF"))input=input.substring(1).trim();
        int start=0;
        while(start<input.length()){
            char c=input.charAt(start);
            if(Character.isWhitespace(c)){start++;continue;}
            if(c!='#')break;
            int end=input.indexOf('\n',start);
            if(end<0)return null;
            start=end+1;
        }
        if(!input.substring(start,Math.min(start+18,input.length())).matches("(?is)^[a-z0-9+.-]{2,15}://.*"))return null;
        JSONArray result=new JSONArray();Set<String> names=new HashSet<>();
        for(String entry:input.split("\\r?\\n")){
            String line=entry.trim();
            if(line.isEmpty()||line.startsWith("#"))continue;
            try{
                JSONObject node=link(line);
                if(node==null)continue;
                String name=node.getString("name");
                int suffix=2;String candidate=name;
                while(!names.add(candidate))candidate=name+" "+suffix++;
                result.put(node.put("name",candidate));
            }catch(Exception ignored){/* Ignore unsupported entries in a mixed list. */}
        }
        if(result.length()==0)throw new Problem("未识别可用的节点链接，请使用 Clash 订阅");
        return object("proxies",result);
    }
    static String get(Uri u,String key,String fallback){
        String v=u.getQueryParameter(key);return v==null||v.isEmpty()?fallback:v;
    }
    static void transport(JSONObject v,String network,String host,String path)throws Exception{
        if(network.isEmpty()||network.equals("tcp")||network.equals("none"))return;
        v.put("network",network);
        if("ws".equals(network)){
            JSONObject ws=object("path",path.isEmpty()?"/":path);
            if(!host.isEmpty())ws.put("headers",object("Host",host));
            v.put("ws-opts",ws);
        }else if("grpc".equals(network))v.put("grpc-opts",object("grpc-service-name",path));
        else if("h2".equals(network))v.put("h2-opts",object("path",path,"host",new JSONArray().put(host)));
    }
    static JSONObject link(String line)throws Exception{
        String type=line.substring(0,line.indexOf(':')).toLowerCase(Locale.ROOT);
        if(type.equals("vmess")){
            JSONObject data=new JSONObject(decode(line.substring(8)));
            JSONObject node=object("name",data.optString("ps",data.getString("add")),"type","vmess","server",data.getString("add"),
                "port",data.getInt("port"),"uuid",data.getString("id"),"alterId",data.optInt("aid"),
                "cipher",data.optString("scy","auto"),"tls","tls".equals(data.optString("tls")),"udp",true);
            if(!data.optString("sni").isEmpty())node.put("servername",data.getString("sni"));
            transport(node,data.optString("net"),data.optString("host"),data.optString("path"));return node;
        }
        if(type.equals("hy2"))type="hysteria2";
        if(!Arrays.asList("ss","vless","trojan","hysteria2","tuic","anytls").contains(type))return null;
        Uri uri=Uri.parse(line);
        if(type.equals("ss")&&uri.getEncodedUserInfo()==null){
            String payload=line.substring(5).split("[?#]",2)[0];
            uri=Uri.parse("ss://"+decode(payload)+(uri.getEncodedFragment()==null?"":"#"+uri.getEncodedFragment()));
        }
        String host=uri.getHost(),user=uri.getUserInfo(),title=uri.getFragment();
        if(host==null||user==null||user.isEmpty())return null;
        if(host.startsWith("[")&&host.endsWith("]"))host=host.substring(1,host.length()-1);
        if(title==null||title.trim().isEmpty())title=type.toUpperCase(Locale.ROOT)+" · "+host;
        JSONObject node=object("name",title,"type",type,"server",host,"port",uri.getPort()>0?uri.getPort():443,"udp",true);
        if(type.equals("ss")){
            String[] parts=(user.contains(":")?user:decode(user)).split(":",2);
            if(uri.getQueryParameter("plugin")!=null)return null;
            return node.put("cipher",parts[0]).put("password",parts[1]);
        }
        if(type.equals("vless")){
            String security=get(uri,"security","none");
            node.put("uuid",user).put("tls",!security.equals("none"));
            if(uri.getQueryParameter("flow")!=null)node.put("flow",uri.getQueryParameter("flow"));
            if(security.equals("reality")){
                node.put("reality-opts",object("public-key",get(uri,"pbk",""),"short-id",get(uri,"sid","")));
                node.put("client-fingerprint",get(uri,"fp","chrome"));
            }
        }else if(type.equals("tuic")){
            String[] parts=user.split(":",2);
            if(parts.length==2)node.put("uuid",parts[0]).put("password",parts[1]);else node.put("token",user);
            node.put("congestion-controller",get(uri,"congestion_control","cubic"));
        }else node.put("password",user);
        String sni=get(uri,"sni",get(uri,"peer",""));
        if(!sni.isEmpty())node.put(type.equals("vless")?"servername":"sni",sni);
        if(uri.getQueryParameter("alpn")!=null)node.put("alpn",new JSONArray(Arrays.asList(uri.getQueryParameter("alpn").split(","))));
        if(uri.getQueryParameter("fp")!=null)node.put("client-fingerprint",uri.getQueryParameter("fp"));
        if(type.equals("hysteria2")&&uri.getQueryParameter("obfs")!=null){
            node.put("obfs",uri.getQueryParameter("obfs")).put("obfs-password",get(uri,"obfs-password",""));
        }
        transport(node,get(uri,"type","tcp"),get(uri,"host",""),get(uri,"serviceName",get(uri,"path","")));
        return node;
    }
}
