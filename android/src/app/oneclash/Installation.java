package app.oneclash;

import android.content.*;
import android.content.pm.PackageInstaller;
import android.net.Uri;
import static app.oneclash.Util.*;

/** One package-verified PackageInstaller transaction. Never persist system
 * consent Intents or an authorization to open an Activity on the next run. */
final class Installation {
    static final String ACTION="app.oneclash.INSTALL";
    private static final String STATE="OneClash.update-session";
    final int id;
    final boolean core;
    final String version,hash;
    private final String token;
    private Intent consent;
    private boolean shown;
    Installation(int id,Updates.Release release){this(id,release,false);}
    Installation(int id,Updates.Release release,boolean core){this(id,release.version,release.hash,nonce(),core);}
    private Installation(int id,String version,String hash,String token,boolean core){
        this.core=core;
        this.id=id;this.version=version;this.hash=hash;this.token=token;
    }
    private static SharedPreferences preferences(Context c){return c.getSharedPreferences(STATE,Context.MODE_PRIVATE);}
    void save(Context c)throws Problem{
        if(!preferences(c).edit().clear().putInt("id",id).putString("version",version)
            .putBoolean("core",core).putString("hash",hash).putString("token",token).commit())
            throw new Problem("无法保存安装状态，请稍后重试");
    }
    static Installation saved(Context c){
        SharedPreferences p=preferences(c);
        try{
            int id=p.getInt("id",-1);
            String v=p.getString("version",""),sha=p.getString("hash",""),key=p.getString("token","");
            boolean component=p.getBoolean("core",false);
            if(id>=0&&Updates.code(v)>(component?-1:Updates.code(Util.version(c)))&&sha.matches("[0-9a-fA-F]{64}")&&key.matches("[a-f0-9]{48}"))
                return new Installation(id,v,sha,key,component);
        }catch(RuntimeException ignored){}
        if(p.contains("id"))p.edit().clear().apply();
        return null;
    }
    void clear(Context c){
        SharedPreferences p=preferences(c);
        if(token.equals(p.getString("token","")))p.edit().clear().apply();
    }
    boolean live(Context c){
        PackageInstaller.SessionInfo info=c.getPackageManager().getPackageInstaller().getSessionInfo(id);
        return info!=null&&c.getPackageName().equals(info.getInstallerPackageName())&&
            (core?Mihomo.PACKAGE:c.getPackageName()).equals(info.getAppPackageName());
    }
    boolean matches(Updates.Pending local){
        return !core&&local!=null&&version.equals(local.release.version)&&hash.equalsIgnoreCase(local.release.hash);
    }
    private Uri key(){
        return new Uri.Builder().scheme("oneclash-internal").authority("install").appendPath(Integer.toString(id))
            .appendPath(version).appendPath(token).build();
    }
    Intent receiver(Context c){return new Intent(c,InstallResult.class).setAction(ACTION).setData(key());}
    boolean accepts(Intent callback,String packageName){
        if(callback==null||!ACTION.equals(callback.getAction())||!key().equals(callback.getData())||
            callback.getIntExtra(PackageInstaller.EXTRA_SESSION_ID,-1)!=id)return false;
        String target=callback.getStringExtra(PackageInstaller.EXTRA_PACKAGE_NAME);
        return target==null||(core?Mihomo.PACKAGE:packageName).equals(target);
    }
    synchronized boolean pending(Intent next){
        if(next==null||consent!=null||shown)return false;
        consent=new Intent(next);return true;
    }
    synchronized boolean waiting(){return consent!=null&&!shown;}
    synchronized Intent take(){
        if(!waiting())return null;
        Intent result=consent;consent=null;shown=true;return result;
    }
    synchronized void retry(Intent previous){shown=false;consent=previous;}
}
