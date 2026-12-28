package app.oneclash;

import android.app.PendingIntent;
import android.content.*;
import android.content.pm.*;
import android.os.Build;
import android.util.Base64;
import java.io.*;
import java.security.*;
import java.security.Signature;
import java.security.spec.X509EncodedKeySpec;
import java.util.*;
import org.json.*;
import static app.oneclash.Util.*;

final class Updates {
    static final String REPO="https://github.com/GuyueHermit/OneClash";
    static final class Release {
        final String version,notes,name,hash;
        final long size;
        Release(String v,String n,String f,String sha,long length){
            version=v;notes=n;name=f;hash=sha;size=length;
        }
        boolean newer(Context c){return code(version)>code(Util.version(c));}
        String currentNotice(Context c){
            String current=Util.version(c);
            return version.equals(current)?"已是最新版本 · "+current:"本机版本 "+current+" 高于发布页的 "+version+"，已保留当前版本";
        }
    }
    static long code(String version){
        if(!version.matches("(0|[1-9][0-9]{0,2})(\\.(0|[1-9][0-9]{0,2})){2}"))return -1;
        String[] parts=version.split("\\.");
        return 1000000L*Integer.parseInt(parts[0])+1000L*Integer.parseInt(parts[1])+Integer.parseInt(parts[2]);
    }
    static Release latest(Context c,Request call)throws Exception{
        String url=REPO+"/releases/latest/download/OneClash-update.json";
        byte[] data=UpdateTransfer.manifest(offset->open(url,"OneClash-Android",true,offset,null,call),call);
        return parse(c,data);
    }
    static Release parse(Context c,byte[] envelope)throws Exception{
        String body=text(envelope).trim();
        if(body.startsWith("<"))throw new Problem("更新服务返回了网页，请检查网络或代理后重试");
        try{return authenticate(c,new JSONObject(body));}
        catch(JSONException|IllegalArgumentException e){throw new Problem("更新清单格式异常，请稍后重试");}
    }
    private static Release authenticate(Context c,JSONObject wrapper)throws Exception{
        byte[] raw=Base64.decode(wrapper.getString("payload"),Base64.DEFAULT);
        Signature verify=Signature.getInstance("SHA256withRSA");
        verify.initVerify(KeyFactory.getInstance("RSA").generatePublic(
            new X509EncodedKeySpec(Base64.decode(asset(c,"update-key.txt"),Base64.DEFAULT))));
        verify.update(raw);
        if(!verify.verify(Base64.decode(wrapper.getString("signature"),Base64.DEFAULT)))throw new Problem("更新签名无效，已停止下载");
        JSONObject data=new JSONObject(text(raw));
        String version=data.getString("version"),notes=data.getString("notes");
        if(code(version)<0||notes.length()>4096)throw new Problem("无效的版本信息");
        JSONArray list=data.getJSONArray("files");
        List<String> abis=new ArrayList<>(Arrays.asList(Build.SUPPORTED_ABIS));abis.add("universal");
        for(String abi:abis){
            String name="OneClash-"+version+"-android-"+abi+".apk";
            for(int i=0;i<list.length();i++){
                JSONObject f=list.getJSONObject(i);
                if(!f.getString("name").equals(name))continue;
                long size=f.getLong("size");String digest=f.getString("sha256");
                if(size<1||size>200*1024*1024||!digest.matches("[0-9a-fA-F]{64}"))throw new Problem("更新包信息异常");
                return new Release(version,notes,name,digest,size);
            }
        }
        throw new Problem("暂无此架构的安装包");
    }
    // Run once, on the same serial executor as downloads. A process kill can
    // skip finally, leaving a large partial file or a now-installed package.
    static void tidy(Context c){
        File[] cached=c.getCacheDir().listFiles();
        if(cached==null)return;
        for(File f:cached)try{
            if(!f.isFile()||java.nio.file.Files.isSymbolicLink(f.toPath()))continue;
            if(f.getName().matches("oc-update-[0-9]+\\.part\\.apk"))java.nio.file.Files.deleteIfExists(f.toPath());
            if(f.getName().equals("update.apk")){
                PackageInfo apk=c.getPackageManager().getPackageArchiveInfo(f.getPath(),0);
                if(apk==null||!c.getPackageName().equals(apk.packageName)||apk.getLongVersionCode()<=code(version(c)))
                    java.nio.file.Files.deleteIfExists(f.toPath());
            }
        }catch(IOException|RuntimeException ignored){/* cache cleanup cannot block startup */}
    }
    static File download(OneClash app,Release release,Request call)throws Exception{
        if(!release.newer(app))throw new Problem("当前已是最新版本");
        String url=REPO+"/releases/download/v"+release.version+"/"+release.name;
        File f=new File(app.getCacheDir(),"update.apk");
        if(f.isFile()){
            try{check(app,release,f);call.check();return f;}catch(Problem invalid){/* download a new verified package */}
        }
        File part=File.createTempFile("oc-update-",".part.apk",app.getCacheDir());
        try{
            UpdateTransfer.receive(offset->open(url,"OneClash-Android",true,offset,null,call),
                part,release.size,call,pct->{app.downloadPercent=pct;app.tick();});
            check(app,release,part);call.check();
            java.nio.file.Files.move(part.toPath(),f.toPath(),
                java.nio.file.StandardCopyOption.ATOMIC_MOVE,java.nio.file.StandardCopyOption.REPLACE_EXISTING);
            return f;
        }finally{java.nio.file.Files.deleteIfExists(part.toPath());}
    }
    static void check(Context c,Release release,File f)throws Exception{
        if(!release.newer(c)||f.length()!=release.size)throw new Problem("更新包长度或版本不符");
        MessageDigest sha=MessageDigest.getInstance("SHA-256");
        try(InputStream stream=new FileInputStream(f)){
            byte[] buf=new byte[65536];for(int n;(n=stream.read(buf))!=-1;)sha.update(buf,0,n);
        }
        if(!hex(sha.digest()).equalsIgnoreCase(release.hash))throw new Problem("更新包校验失败");
        PackageManager pm=c.getPackageManager();
        PackageInfo apk=readArchive(pm,f);
        PackageInfo current=pm.getPackageInfo(c.getPackageName(),PackageManager.GET_SIGNING_CERTIFICATES);
        verifyArchive(current,apk,release.version);
    }
    @SuppressWarnings("deprecation")
    static PackageInfo readArchive(PackageManager pm,File file){
        // Android 9–11 may only collect archive certificates when the legacy
        // request bit is set (AOSP 159537841). Compare modern signers only.
        return pm.getPackageArchiveInfo(file.getAbsolutePath(),
            PackageManager.GET_SIGNING_CERTIFICATES|PackageManager.GET_SIGNATURES);
    }
    static void verifyArchive(PackageInfo current,PackageInfo apk,String version)throws Problem{
        if(apk==null)throw new Problem("系统无法读取更新包，请检查系统版本或从官方发布页下载");
        if(!current.packageName.equals(apk.packageName))throw new Problem("更新包应用标识不符，已停止安装");
        if(!version.equals(apk.versionName)||code(version)!=apk.getLongVersionCode()||
           apk.getLongVersionCode()<=current.getLongVersionCode())throw new Problem("更新包版本不符，已停止安装");
        android.content.pm.Signature[] installed=current.signingInfo==null?null:current.signingInfo.getApkContentsSigners();
        android.content.pm.Signature[] incoming=apk.signingInfo==null?null:apk.signingInfo.getApkContentsSigners();
        if(installed==null||installed.length==0||incoming==null||incoming.length==0)
            throw new Problem("系统未返回应用签名，请从官方发布页下载并覆盖安装，无需卸载");
        if(!Arrays.equals(incoming,installed))throw new Problem("应用签名与当前版本不同，已停止安装");
    }
    static void install(Context c,Release release,File f)throws Exception{
        check(c,release,f);
        PackageInstaller installer=c.getPackageManager().getPackageInstaller();
        PackageInstaller.SessionParams params=new PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL);
        params.setAppPackageName(c.getPackageName());params.setSize(release.size);
        if(Build.VERSION.SDK_INT>=31)params.setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_REQUIRED);
        int id=installer.createSession(params);
        try(PackageInstaller.Session session=installer.openSession(id)){
            try(InputStream in=new FileInputStream(f);OutputStream out=session.openWrite("base.apk",0,release.size)){
                byte[] buf=new byte[65536];for(int n;(n=in.read(buf))!=-1;)out.write(buf,0,n);session.fsync(out);
            }
            Intent receiver=new Intent(c,InstallResult.class).setAction("app.oneclash.INSTALL");
            PendingIntent pending=PendingIntent.getBroadcast(c,id,receiver,
                PendingIntent.FLAG_UPDATE_CURRENT|(Build.VERSION.SDK_INT>=31?PendingIntent.FLAG_MUTABLE:0));
            session.commit(pending.getIntentSender());
        }catch(Exception e){installer.abandonSession(id);throw e;}
    }
}
