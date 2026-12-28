package app.oneclash;

import android.app.PendingIntent;
import android.content.*;
import android.content.pm.*;
import android.os.Build;
import android.util.Base64;
import java.io.*;
import java.net.HttpURLConnection;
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
    }
    static long code(String version){
        if(!version.matches("(0|[1-9][0-9]{0,2})(\\.(0|[1-9][0-9]{0,2})){2}"))return -1;
        String[] parts=version.split("\\.");
        return 1000000L*Integer.parseInt(parts[0])+1000L*Integer.parseInt(parts[1])+Integer.parseInt(parts[2]);
    }
    static Release latest(Context c)throws Exception{
        JSONObject wrapper=new JSONObject(text(fetch(REPO+"/releases/latest/download/OneClash-update.json",65536,true)));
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
    static File download(OneClash app,Release release)throws Exception{
        if(!release.newer(app))throw new Problem("当前已是最新版本");
        HttpURLConnection c=open(REPO+"/releases/download/v"+release.version+"/"+release.name,"OneClash-Android",true);
        File f=new File(app.getCacheDir(),"update.apk");
        boolean success=false;
        try{
            try(InputStream in=c.getInputStream();OutputStream out=new FileOutputStream(f)){
                long length=0;int prev=-1;
                byte[] buf=new byte[65536];
                for(int n;(n=in.read(buf))!=-1;){
                    if(app.cancelled)throw new Problem("已取消下载");
                    length+=n;if(length>release.size)throw new Problem("文件大小异常");
                    out.write(buf,0,n);
                    int pct=(int)(length*100/release.size);
                    if(prev!=pct){prev=pct;app.working="正在下载更新 · "+pct+"%";app.tick();}
                }
            }
            check(app,release,f);success=true;return f;
        }finally{c.disconnect();if(!success)f.delete();}
    }
    static void check(Context c,Release release,File f)throws Exception{
        if(!release.newer(c)||f.length()!=release.size)throw new Problem("更新包长度或版本不符");
        MessageDigest sha=MessageDigest.getInstance("SHA-256");
        try(InputStream stream=new FileInputStream(f)){
            byte[] buf=new byte[65536];for(int n;(n=stream.read(buf))!=-1;)sha.update(buf,0,n);
        }
        if(!hex(sha.digest()).equalsIgnoreCase(release.hash))throw new Problem("更新包校验失败");
        PackageManager pm=c.getPackageManager();
        PackageInfo apk=pm.getPackageArchiveInfo(f.getAbsolutePath(),PackageManager.GET_SIGNING_CERTIFICATES);
        PackageInfo current=pm.getPackageInfo(c.getPackageName(),PackageManager.GET_SIGNING_CERTIFICATES);
        if(apk==null||!c.getPackageName().equals(apk.packageName)||!release.version.equals(apk.versionName)||
            apk.getLongVersionCode()<=current.getLongVersionCode()||apk.signingInfo==null||
            !Arrays.equals(apk.signingInfo.getApkContentsSigners(),current.signingInfo.getApkContentsSigners()))
            throw new Problem("应用标识或签名与当前版本不同，已停止安装");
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
