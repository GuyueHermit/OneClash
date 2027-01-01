package app.oneclash;

import android.content.Context;
import android.net.Uri;
import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.security.*;
import java.util.*;
import java.util.zip.GZIPInputStream;
import java.util.zip.GZIPOutputStream;
import javax.net.ssl.HttpsURLConnection;
import org.json.*;

final class Util {
    static final String CORE=FactoryBuild.TAG, TEST_URL="https://www.gstatic.com/generate_204";
    static final String CORE_BUILD=CORE+" · "+FactoryBuild.FLAVOR;
    static final int MAX_CONFIG=6*1024*1024;
    static final class Problem extends IOException {
        Problem(String message){super(message);}
    }
    static String problem(Throwable e){
        if(e instanceof Problem) return e.getMessage();
        if(e instanceof SocketTimeoutException)return "连接超时，请检查网络或订阅地址";
        if(e instanceof UnknownHostException)return "无法解析主机名，请检查网络";
        if(e instanceof IOException)return "读写失败，请检查文件权限或网络连接";
        if(e instanceof GeneralSecurityException)return "校验失败，请检查系统时间和证书";
        return "未能完成操作，请检查配置后重试";
    }
    static String version(Context c){
        try{return c.getPackageManager().getPackageInfo(c.getPackageName(),0).versionName;}
        catch(Exception e){throw new IllegalStateException(e);}
    }
    static byte[] read(InputStream in,int limit)throws IOException {
        try(InputStream source=in;ByteArrayOutputStream out=new ByteArrayOutputStream()){
            byte[] buf=new byte[16384];
            for(int n;(n=source.read(buf))!=-1;){
                if(out.size()+n>limit)throw new Problem("内容超出允许的大小");
                out.write(buf,0,n);
            }
            return out.toByteArray();
        }
    }
    static String text(byte[] b){return new String(b,StandardCharsets.UTF_8);}
    static byte[] bytes(String s){return s.getBytes(StandardCharsets.UTF_8);}
    static String hex(byte[] value){
        StringBuilder b=new StringBuilder();
        for(byte v:value)b.append(String.format(Locale.ROOT,"%02x",v&255));
        return b.toString();
    }
    static String nonce(){
        byte[] data=new byte[24];new SecureRandom().nextBytes(data);return hex(data);
    }
    static String asset(Context c,String name)throws IOException{return text(read(c.getAssets().open(name),200000));}
    static String size(long value){
        long n=Math.max(0,value);String[] unit={"B","KiB","MiB","GiB","TiB","PiB"};
        double d=n;int i=0;while(d>=1024&&i<unit.length-1){d/=1024;i++;}
        return String.format(Locale.ROOT,i==0?"%.0f %s":d>=100?"%.0f %s":d>=10?"%.1f %s":"%.2f %s",d,unit[i]);
    }
    static String clock(long seconds){
        return String.format(Locale.ROOT,"%02d:%02d:%02d",seconds/3600,seconds/60%60,seconds%60);
    }
    static String since(long stamp){
        return stamp<=0?"未更新":new java.text.SimpleDateFormat("MM-dd HH:mm",Locale.CHINA).format(new Date(stamp));
    }
    static URL secure(String url)throws IOException{
        try {
            URL parsed=new URL(url);
            if(parsed.getUserInfo()!=null||parsed.getHost().isEmpty()||
                (!"https".equals(parsed.getProtocol())&&!("http".equals(parsed.getProtocol())&&"127.0.0.1".equals(parsed.getHost()))))
                throw new Problem("请输入 HTTPS 订阅链接");
            return parsed;
        }catch(MalformedURLException e){throw new Problem("链接格式有误");}
    }
    // Redirects never receive a token from a request header. Do not send
    // private subscription URLs or body text to crash logs / UI errors.
    static final class Request {
        private volatile HttpURLConnection current;
        private volatile boolean cancelled;
        boolean stopped(){return cancelled;}
        void check()throws InterruptedIOException{if(cancelled)throw new InterruptedIOException();}
        void stop(){
            cancelled=true;
            HttpURLConnection c=current;
            if(c!=null)new Thread(c::disconnect,"OneClash-cancel").start();
        }
    }
    static HttpURLConnection open(String address,String agent,boolean onlyHttps)throws IOException{
        return open(address,agent,onlyHttps,0,null,new Request());
    }
    static HttpURLConnection open(String address,String agent,boolean onlyHttps,long offset,Profile conditional,Request call)throws IOException{
        return open(address,agent,onlyHttps,offset,conditional,call,Collections.emptyMap(),Proxy.NO_PROXY);
    }
    static HttpURLConnection open(String address,String agent,boolean onlyHttps,long offset,Profile conditional,Request call,
                                  Map<String,List<String>> headers,Proxy route)throws IOException{
        return open(address,agent,onlyHttps,offset,conditional,call,headers,route,false);
    }
    static HttpURLConnection open(String address,String agent,boolean onlyHttps,long offset,Profile conditional,Request call,
                                  Map<String,List<String>> headers,Proxy route,boolean officialAsset)throws IOException{
        URL target=secure(address);
        URL origin=target;
        for(int i=0;i<6;i++){
            call.check();
            if(officialAsset&&(target.getUserInfo()!=null||target.getPort()!=-1&&target.getPort()!=443||
               !(i==0?"github.com".equals(target.getHost()):"release-assets.githubusercontent.com".equals(target.getHost())||
                    "objects.githubusercontent.com".equals(target.getHost()))))throw new Problem("官方文件跳转地址不符");
            if(onlyHttps&&!"https".equals(target.getProtocol()))throw new Problem("下载地址需要 HTTPS");
            HttpURLConnection c=(HttpURLConnection)target.openConnection(route);
            c.setInstanceFollowRedirects(false);c.setUseCaches(false);c.setConnectTimeout(15000);c.setReadTimeout(35000);
            c.setRequestProperty("User-Agent",agent);c.setRequestProperty("Accept-Encoding","identity");
            if(!onlyHttps)c.setRequestProperty("Accept","application/yaml, text/yaml, text/plain, application/octet-stream, */*;q=0.5");
            if(!headers.isEmpty()){
                if(!origin.getHost().equalsIgnoreCase(target.getHost())||!origin.getProtocol().equals(target.getProtocol())||
                    origin.getPort()!=target.getPort())throw new Problem("拒绝将私有请求头转发给其他站点");
                for(Map.Entry<String,List<String>> header:headers.entrySet()){
                    boolean first=true;
                    for(String value:header.getValue()){
                        if(first)c.setRequestProperty(header.getKey(),value);else c.addRequestProperty(header.getKey(),value);
                        first=false;
                    }
                }
            }
            if(offset>0)c.setRequestProperty("Range","bytes="+offset+"-");
            boolean cached=i==0&&conditional!=null&&(!conditional.etag.isEmpty()||!conditional.modified.isEmpty());
            if(cached){
                if(!conditional.etag.isEmpty())c.setRequestProperty("If-None-Match",conditional.etag);
                if(!conditional.modified.isEmpty())c.setRequestProperty("If-Modified-Since",conditional.modified);
            }
            try{
                call.current=c;call.check();
                int code=c.getResponseCode();
                if(code==200||(offset>0&&code==206)||(cached&&code==304))return c;
                if((code==301||code==302||code==303||code==307||code==308)&&c.getHeaderField("Location")!=null){
                    URL next=secure(new URL(target,c.getHeaderField("Location")).toString());
                    if(!next.getProtocol().equals("https"))throw new Problem("已拒绝不安全的跳转");
                    c.disconnect();target=next;continue;
                }
                if(onlyHttps&&(code==408||code==502||code==503||code==504)&&c.getHeaderField("Retry-After")==null)
                    throw new IOException("Temporary transfer failure");
                throw new Problem("服务端返回 HTTP "+code);
            }catch(IOException e){c.disconnect();throw e;}
        }
        throw new Problem("跳转过多，请检查链接");
    }
    static String subscription(String url)throws IOException{
        // A generic subscription can be YAML or Base64 even when tagged text/html.
        Profile p=new Profile();p.url=url;
        return subscription(p,false,new Request());
    }
    private static String validator(String value){
        if(value==null||value.length()>240)return "";
        for(int i=0;i<value.length();i++)if(value.charAt(i)<32||value.charAt(i)>126)return "";
        return value;
    }
    // Work on a private profile copy. Validators and quota are committed
    // together with a verified body, never on a failed or cancelled update.
    static String subscription(Profile candidate,boolean conditional,Request call)throws IOException{
        HttpURLConnection c=open(candidate.url,"clash.meta/"+CORE,false,0,conditional?candidate:null,call);
        try{
            candidate.quota(c.getHeaderField("subscription-userinfo"));
            if(c.getResponseCode()==304)return candidate.staged?candidate.alternate:candidate.body;
            candidate.etag=validator(c.getHeaderField("ETag"));
            candidate.modified=validator(c.getHeaderField("Last-Modified"));
            InputStream in=c.getInputStream();
            if("gzip".equalsIgnoreCase(c.getContentEncoding()))in=new GZIPInputStream(in);
            byte[] raw=read(in,MAX_CONFIG);
            call.check();
            long length=c.getContentLengthLong();
            if(c.getContentEncoding()==null&&length>=0&&length!=raw.length)throw new Problem("订阅内容不完整，请重试");
            return checkedBody(text(raw).trim());
        }finally{c.disconnect();call.current=null;}
    }
    private static String checkedBody(String body)throws Problem{
        if(body.startsWith("\uFEFF"))body=body.substring(1).trim();
        if(body.isEmpty()||body.indexOf(0)>=0)throw new Problem("收到的内容为空或格式错误，请确认提供的是有效订阅");
        if(body.startsWith("<")){
            String head=body.substring(0,Math.min(body.length(),16384)).toLowerCase(Locale.ROOT);
            if(head.contains("cf-chl-")||head.contains("challenge-platform")||head.contains("captcha")||
                    head.contains("just a moment")||head.contains("人机验证")||head.contains("安全验证"))
                throw new Problem("订阅服务器返回了安全验证页，请在服务商网站完成验证或获取客户端订阅地址");
            if(head.contains("password")||head.contains("sign in")||head.contains("登录")||head.contains("login"))
                throw new Problem("订阅请求返回了登录页，请确认订阅有效并重新复制通用或 Clash 订阅链接");
            throw new Problem("订阅服务器返回了网页，请确认订阅有效或尝试 Clash / Mihomo 格式的链接");
        }
        return body;
    }
    static List<String> strings(JSONArray a){
        ArrayList<String> result=new ArrayList<>();
        if(a!=null)for(int i=0;i<a.length();i++)result.add(a.optString(i));
        return result;
    }
    static List<String> names(JSONObject obj){
        if(obj==null)return Collections.emptyList();
        return strings(obj.names());
    }
    static JSONObject object(Object... pairs){
        try{
            JSONObject o=new JSONObject();
            for(int i=0;i<pairs.length;i+=2)o.put((String)pairs[i],pairs[i+1]);
            return o;
        }catch(JSONException e){throw new IllegalArgumentException(e);}
    }
    static void deletePrivate(File root)throws IOException{
        // Never traverse symbolic links, even if a child points outside
        // the private cache. Android exposes java.nio.file since API 26.
        java.nio.file.Path path=root.toPath();
        if(!java.nio.file.Files.exists(path,java.nio.file.LinkOption.NOFOLLOW_LINKS))return;
        java.nio.file.Files.walkFileTree(path,new java.nio.file.SimpleFileVisitor<java.nio.file.Path>(){
            @Override public java.nio.file.FileVisitResult visitFile(java.nio.file.Path item,java.nio.file.attribute.BasicFileAttributes attrs)throws IOException{
                java.nio.file.Files.delete(item);return java.nio.file.FileVisitResult.CONTINUE;
            }
            @Override public java.nio.file.FileVisitResult postVisitDirectory(java.nio.file.Path dir,IOException e)throws IOException{
                if(e!=null)throw e;
                java.nio.file.Files.delete(dir);return java.nio.file.FileVisitResult.CONTINUE;
            }
        });
    }
    private Util(){}
}
