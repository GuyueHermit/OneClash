package app.oneclash;

import android.content.*;
import android.content.pm.*;
import android.util.Base64;
import java.io.*;
import java.nio.file.Files;
import java.security.*;
import java.security.spec.X509EncodedKeySpec;
import java.util.Arrays;
import org.json.*;
import static app.oneclash.Util.*;

// A component has no Android code or services. Its immutable native library
// runs under the existing VPN app's UID, with the same protected descriptor.
final class Mihomo {
    static final String PACKAGE="app.oneclash.mihomo";
    private static final String FEED="https://raw.githubusercontent.com/GuyueHermit/OneClash/main/updates/mihomo.json";
    private static final String KIND="OneClash.Mihomo.Route4.v1";
    final String tag,label,name,hash,ticket;
    final long size,revision;
    private final JSONObject binaries;
    private final String certificate;
    private String verifiedPath;
    private long verifiedTime;
    private static SharedPreferences store(Context c){return c.getSharedPreferences("OneClash.mihomo",Context.MODE_PRIVATE);}
    private static void save(SharedPreferences.Editor e)throws Problem{
        if(!e.commit())throw new Problem("无法保存内核选择，请检查本机空间");
    }
    private static String digest(JSONObject obj,String name)throws Problem{
        String value=ExactJson.string(obj,name);
        if(!value.matches("[a-f0-9]{64}"))throw new Problem("内核清单的摘要无效");
        return value;
    }
    private Mihomo(JSONObject data,String signed)throws Exception{
        ticket=signed;tag=ExactJson.string(data,"tag");revision=ExactJson.count(data,"revision");
        if(!KIND.equals(data.opt("kind"))||!tag.startsWith("v")||Updates.code(tag.substring(1))<Updates.code(CORE.substring(1))||
           revision<1||revision>2100000000L)throw new Problem("内核版本不兼容");
        digest(data,"source");
        label=tag+" · Route4 r"+revision;
        binaries=data.getJSONObject("binaries");
        for(String abi:new String[]{"arm64-v8a","armeabi-v7a","x86_64"})digest(binaries,abi);
        JSONObject asset=data.getJSONObject("files").getJSONObject("android");
        name="OneClash-Mihomo-r"+revision+"-android.apk";
        size=ExactJson.count(asset,"size");hash=digest(asset,"sha256");certificate=digest(asset,"certificate");
        if(!name.equals(asset.opt("name"))||size<1||size>200L*1024*1024)throw new Problem("内核组件清单无效");
    }
    static Mihomo parse(Context c,String ticket)throws Exception{
        if(ticket==null||ticket.isEmpty()||ticket.length()>16384)throw new Problem("请先检查内核更新");
        JSONObject envelope=ExactJson.read(bytes(ticket));
        byte[] payload=Base64.decode(ExactJson.string(envelope,"payload"),Base64.NO_WRAP);
        java.security.Signature verifier=java.security.Signature.getInstance("SHA256withRSA");
        verifier.initVerify(KeyFactory.getInstance("RSA").generatePublic(
            new X509EncodedKeySpec(Base64.decode(asset(c,"update-key.txt"),Base64.DEFAULT))));
        verifier.update(payload);
        if(!verifier.verify(Base64.decode(ExactJson.string(envelope,"signature"),Base64.NO_WRAP)))
            throw new Problem("内核清单签名无效，已停止更新");
        return new Mihomo(ExactJson.read(payload),ticket);
    }
    static Mihomo latest(Context c,Request call)throws Exception{
        byte[] data=UpdateTransfer.manifest(offset->open(FEED,"OneClash-Mihomo",true,offset,null,call),call);
        call.check();
        return remember(c,text(data));
    }
    static synchronized Mihomo remember(Context c,String ticket)throws Exception{
        Mihomo release=parse(c,ticket);
        SharedPreferences prefs=store(c);
        if(prefs.contains("latest")){
            Mihomo prior=known(c);
            if(release.revision<prior.revision||Updates.code(release.tag.substring(1))<Updates.code(prior.tag.substring(1))||
                release.revision==prior.revision&&!release.hash.equals(prior.hash))
                throw new Problem("内核清单过旧或版本冲突，已停止更新");
        }
        save(prefs.edit().putString("latest",ticket));
        return release;
    }
    static Mihomo known(Context c)throws Exception{return parse(c,store(c).getString("latest",""));}
    static String label(OneClash app){Mihomo selected=app.core;return selected==null?CORE+" · 随附版":selected.label;}
    static File factory(Context c){return new File(c.getApplicationInfo().nativeLibraryDir,"libmihomo.so");}
    static void idle(OneClash app)throws Problem{
        if(app.service!=null||app.connected!=null||app.pendingStart()||app.testing||app.measurement!=null)
            throw new Problem("请先断开 VPN 并结束测速，再切换内核");
    }
    private void signer(Context c,PackageInfo info)throws Exception{
        PackageInfo local=c.getPackageManager().getPackageInfo(c.getPackageName(),PackageManager.GET_SIGNING_CERTIFICATES);
        if(info==null||!PACKAGE.equals(info.packageName)||info.getLongVersionCode()!=revision||!tag.substring(1).equals(info.versionName)||
           info.applicationInfo==null||(info.applicationInfo.flags&(ApplicationInfo.FLAG_HAS_CODE|ApplicationInfo.FLAG_DEBUGGABLE))!=0||
           info.splitNames!=null&&info.splitNames.length!=0||info.requestedPermissions!=null&&info.requestedPermissions.length!=0||
           info.signingInfo==null||local.signingInfo==null)throw new Problem("独立内核的包名、版本或权限不符，请检查更新");
        android.content.pm.Signature[] signers=info.signingInfo.getApkContentsSigners();
        if(signers==null||signers.length!=1||!Arrays.equals(signers,local.signingInfo.getApkContentsSigners())||
            !certificate.equals(hex(MessageDigest.getInstance("SHA-256").digest(signers[0].toByteArray()))))
            throw new Problem("独立内核的安装签名不匹配");
    }
    private static String hashFile(File file)throws Exception{
        MessageDigest digest=MessageDigest.getInstance("SHA-256");
        try(InputStream in=new FileInputStream(file)){
            byte[] buf=new byte[131072];
            for(int n;(n=in.read(buf))!=-1;)digest.update(buf,0,n);
        }
        return hex(digest.digest());
    }
    private static void immutable(File file)throws Exception{
        if(!file.isFile()||file.canWrite()||Files.isSymbolicLink(file.toPath())||
           !file.getAbsolutePath().equals(file.getCanonicalPath()))throw new Problem("系统未提供只读内核，请切回随附版");
    }
    private synchronized File installed(Context c)throws Exception{
        PackageInfo info;
        try{info=c.getPackageManager().getPackageInfo(PACKAGE,PackageManager.GET_SIGNING_CERTIFICATES|PackageManager.GET_PERMISSIONS);}
        catch(PackageManager.NameNotFoundException e){throw new Problem("请先检查更新并安装独立内核组件");}
        signer(c,info);
        File apk=new File(info.applicationInfo.sourceDir);
        File lib=new File(info.applicationInfo.nativeLibraryDir,"libmihomo.so");
        immutable(apk);immutable(lib);
        if(!lib.canExecute()||apk.length()!=size||lib.length()<1||lib.length()>200000000L)
            throw new Problem("安装的独立内核无法执行或大小不符");
        // Only reuse the measurement within this process for the same
        // immutable Package Manager installation. A replacement has a new path.
        if(!lib.getPath().equals(verifiedPath)||info.lastUpdateTime!=verifiedTime){
            if(!hash.equals(hashFile(apk)))throw new Problem("已安装的独立内核 APK 校验失败");
            String arch=lib.getParentFile().getName();
            String abi="arm64".equals(arch)?"arm64-v8a":"arm".equals(arch)?"armeabi-v7a":"x86_64".equals(arch)?"x86_64":"";
            if(abi.isEmpty()||!digest(binaries,abi).equals(hashFile(lib)))throw new Problem("独立内核架构或摘要不符");
            verifiedTime=info.lastUpdateTime;verifiedPath=lib.getPath();
        }
        return lib;
    }
    boolean available(Context c){
        try{installed(c);return true;}catch(Exception missing){return false;}
    }
    static File executable(OneClash app,Mihomo choice)throws Exception{
        return choice==null?factory(app):choice.installed(app);
    }
    static void restore(OneClash app){
        SharedPreferences prefs=store(app);
        if(!prefs.contains("active"))return;
        try{
            if(prefs.getBoolean("starting",false))throw new Problem("首次连接中断");
            Mihomo selected=parse(app,prefs.getString("active",""));
            selected.installed(app);
            app.core=selected;
        }catch(Exception invalid){fallback(app);}
    }
    static void activate(OneClash app,Mihomo selected)throws Exception{
        idle(app);
        if(selected!=null){
            if(!selected.hash.equals(known(app).hash))throw new Problem("更新信息已改变，请重新确认");
            selected.installed(app);
            Profile active=app.state.active();
            if(active!=null)Engine.checkCore(app,new Profile(active),selected);
        }else if(!factory(app).canExecute())throw new Problem("随附内核不可用，请重新安装 OneClash");
        synchronized(app){
            idle(app);
            if(app.installing||app.download!=null)throw new Problem("请等待更新操作完成");
            SharedPreferences.Editor e=store(app).edit().remove("starting").remove("trial").remove("active");
            if(selected!=null)e.putString("active",selected.ticket).putBoolean("trial",true);
            save(e);app.core=selected;app.resetTests();app.invalidateStarts();
            app.record("已切换至 Mihomo "+label(app));app.change();
        }
    }
    static boolean trial(OneClash app)throws Problem{
        if(app.core==null||!store(app).getBoolean("trial",false))return false;
        save(store(app).edit().putBoolean("starting",true));return true;
    }
    static void confirmed(OneClash app)throws Problem{save(store(app).edit().remove("trial").remove("starting"));}
    static void fallback(OneClash app){
        app.core=null;app.resetTests();
        boolean saved=store(app).edit().remove("active").remove("starting").remove("trial").commit();
        app.notice(saved?"独立内核不可用或首次连接失败，已恢复随附版":"已临时恢复随附版，请检查本机存储");
        app.change();
    }

    void download(OneClash app,Request call)throws Exception{
        idle(app);
        String url=Updates.REPO+"/releases/download/mihomo-r"+revision+"/"+name;
        File part=File.createTempFile("oc-mihomo-",".apk",app.getCacheDir());
        try{
            UpdateTransfer.receive(offset->open(url,"OneClash-Mihomo",true,offset,null,call),part,size,call,
                (count,retry)->app.transferProgress(count,size,retry));
            if(part.length()!=size||!hash.equals(hashFile(part)))throw new Problem("内核包摘要不符，已停止安装");
            signer(app,Updates.readArchive(app.getPackageManager(),part));
            call.check();idle(app);
            if(!hash.equals(known(app).hash))throw new Problem("更新清单已改变，请重新确认");
            Updates.handoff(app,new Updates.Release(tag.substring(1),label,name,hash,size),part,true);
        }finally{Files.deleteIfExists(part.toPath());}
    }
}
