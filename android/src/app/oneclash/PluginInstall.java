package app.oneclash;

import android.app.PendingIntent;
import android.content.*;
import android.content.pm.*;
import android.net.Uri;
import android.os.Build;
import android.provider.Settings;
import android.util.Base64;
import java.io.*;
import java.nio.file.Files;
import java.security.KeyFactory;
import java.security.MessageDigest;
import java.security.spec.X509EncodedKeySpec;
import java.util.*;
import java.util.concurrent.atomic.AtomicReference;
import java.util.zip.*;
import org.json.*;
import static app.oneclash.Util.*;

// Deliberately separate from the application updater. No URL or key in a
// subscription, package or unsigned envelope can select the distribution root.
public final class PluginInstall extends BroadcastReceiver {
    private static final String PREFS="core-install";
    private static final AtomicReference<Request> transfer=new AtomicReference<>();
    private static Intent consent;
    private static int consentSession=-1;

    private static boolean foreground(MainActivity a){
        return !a.isFinishing()&&!a.isDestroyed()&&a.app.screen==a&&!a.app.covered;
    }
    private static SharedPreferences state(Context c){return c.getSharedPreferences(PREFS,Context.MODE_PRIVATE);}
    private static void require(boolean ok)throws Problem{
        if(!ok)throw new Problem("插件目录、版本或签名不符");
    }
    private static String pkg(String id)throws Problem{
        require("xray".equals(id)||"concord".equals(id)||"singbox".equals(id));
        return "app.oneclash.core."+id;
    }
    private static long installed(Context c,String name){
        try{return c.getPackageManager().getPackageInfo(name,0).getLongVersionCode();}
        catch(PackageManager.NameNotFoundException missing){return 0;}
    }
    private static String signer(PackageInfo info)throws Exception{
        require(info!=null&&info.signingInfo!=null);
        android.content.pm.Signature[] signatures=info.signingInfo.getApkContentsSigners();
        require(signatures!=null&&signatures.length==1);
        return hex(MessageDigest.getInstance("SHA-256").digest(signatures[0].toByteArray()));
    }
    static final class Offer {
        final String engine,name,tag,asset,hash,certificate,abi,nativeHash;
        final long code,bytes;
        final int minSdk;
        Offer(Context c,String id,byte[] envelope,boolean rollback)throws Exception{
            require("app.oneclash".equals(c.getPackageName())&&envelope.length<=UpdateTransfer.LIMIT);
            JSONObject wrapper=new JSONObject(text(envelope));
            byte[] raw=Base64.decode(wrapper.getString("payload"),Base64.DEFAULT);
            java.security.Signature verifier=java.security.Signature.getInstance("SHA256withRSA");
            verifier.initVerify(KeyFactory.getInstance("RSA").generatePublic(
                new X509EncodedKeySpec(Base64.decode(Util.asset(c,"update-key.txt"),Base64.DEFAULT))));
            verifier.update(raw);
            require(verifier.verify(Base64.decode(wrapper.getString("signature"),Base64.DEFAULT)));
            JSONObject catalog=new JSONObject(text(raw));
            engine=id;name=pkg(id);
            require(catalog.getInt("schema")==1&&id.equals(catalog.getString("engine"))&&name.equals(catalog.getString("package")));
            if(!catalog.has(rollback?"recovery":"current"))throw new Problem(rollback?"暂无更高版本码的恢复包":"暂无可用插件");
            JSONObject item=catalog.getJSONObject(rollback?"recovery":"current");
            tag=item.getString("tag");code=item.getLong("code");bytes=item.getLong("bytes");
            hash=item.getString("sha256");certificate=item.getString("certificate");
            minSdk=item.getInt("minSdk");
            require(tag.matches("v[0-9]{1,5}\\.[0-9]{1,5}\\.[0-9]{1,5}(\\+[0-9]{1,5})?")&&code>0&&code<=2100000000L&&
                bytes>0&&bytes<=192000000&&hash.matches("[a-f0-9]{64}")&&minSdk>=28&&
                item.getInt("minIpc")<=1&&item.getInt("maxIpc")>=1);
            if(minSdk>Build.VERSION.SDK_INT)throw new Problem("插件需要更高的系统版本");
            require(certificate.equalsIgnoreCase(signer(c.getPackageManager().getPackageInfo(c.getPackageName(),PackageManager.GET_SIGNING_CERTIFICATES))));
            if(code<=installed(c,name))throw new Problem(rollback?"暂无更高版本码的恢复包":"无需更新此插件");
            asset="OneClash-core-"+id+"-"+code+".apk";
            require(asset.equals(item.getString("file")));
            JSONObject abis=item.getJSONObject("abis");
            String match=null;
            for(String value:Build.SUPPORTED_ABIS)if(abis.has(value)){match=value;break;}
            if(match==null)throw new Problem("此插件尚不支持本机架构");
            abi=match;nativeHash=abis.getString(match);
            require(nativeHash.matches("[a-f0-9]{64}"));
        }
        String url(){return Updates.REPO+"/releases/download/core-"+engine+"-"+code+"/"+asset;}
        void validate(Context c,File file)throws Exception{
            require(file.length()==bytes&&code>installed(c,name));
            PackageInfo incoming=Updates.readArchive(c.getPackageManager(),file);
            require(certificate.equalsIgnoreCase(signer(incoming))&&name.equals(incoming.packageName)&&
                code==incoming.getLongVersionCode()&&tag.equals(incoming.versionName)&&incoming.applicationInfo!=null&&
                minSdk==incoming.applicationInfo.minSdkVersion);
            String library=engine.equals("singbox")?"libbox.so":"lib"+engine+".so";
            try(ZipFile zip=new ZipFile(file)){
                ZipEntry binary=zip.getEntry("lib/"+abi+"/"+library);
                require(binary!=null&&binary.getSize()>0&&binary.getSize()<=256000000);
                MessageDigest sha=MessageDigest.getInstance("SHA-256");
                long total=0;
                try(InputStream in=zip.getInputStream(binary)){
                    byte[] buf=new byte[65536];
                    for(int n;(n=in.read(buf))!=-1;){total+=n;require(total<=binary.getSize());sha.update(buf,0,n);}
                }
                require(total==binary.getSize()&&hex(sha.digest()).equalsIgnoreCase(nativeHash));
            }
        }
    }
    static void check(MainActivity a,String id){check(a,id,false);}
    static void check(MainActivity a,String id,boolean rollback){
        if(!"app.oneclash".equals(a.getPackageName())){a.notice("开发版仅支持同签名测试插件");return;}
        if(pending(a,id))return;
        Request call=new Request();
        if(!transfer.compareAndSet(null,call)){a.notice("已有插件任务");return;}
        a.notice("正在核对插件目录");
        new Thread(()->{
            try{
                pkg(id);
                String url=Updates.REPO+"/releases/download/core-"+id+"-catalog/OneClash-core-"+id+".json";
                byte[] data=UpdateTransfer.manifest(offset->open(url,"OneClash-Android",true,offset,null,call),call);
                Offer offer=new Offer(a,id,data,rollback);
                a.runOnUiThread(()->{
                    if(foreground(a))a.dialogs.confirm(rollback?"恢复插件":"安装插件",offer.engine+" "+offer.tag+" · "+
                        offer.abi+" · "+size(offer.bytes)+"\n仅更新此插件，需系统确认。","继续",()->download(a,offer));
                });
            }catch(Exception e){report(a,e);}
            finally{transfer.compareAndSet(call,null);}
        },"OneClash-plugin-catalog").start();
    }
    private static void report(MainActivity a,Exception e){
        a.runOnUiThread(()->{if(foreground(a))a.notice(e instanceof Problem?e.getMessage():"插件操作未完成，请检查网络或稍后重试");});
    }
    private static void download(MainActivity a,Offer offer){
        if(!foreground(a)||pending(a,offer.engine))return;
        if(!a.getPackageManager().canRequestPackageInstalls()){
            try{a.startActivity(new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,Uri.parse("package:"+a.getPackageName())));}
            catch(RuntimeException e){a.notice("请在系统设置中允许安装应用");}
            return;
        }
        Request call=new Request();
        if(!transfer.compareAndSet(null,call)){a.notice("已有插件任务");return;}
        new Thread(()->{
            try{
                File file=File.createTempFile("core-",".part.apk",a.getCacheDir());
                try{
                    UpdateTransfer.receive(offset->open(offer.url(),"OneClash-Android",true,offset,null,call),
                        file,offer.bytes,call,(count,retry)->{});
                    call.check();
                    try(InputStream in=new FileInputStream(file)){
                        Updates.copyForInstall(in,new OutputStream(){
                            public void write(int b){}
                            public void write(byte[] b,int off,int len){}
                        },new Updates.Release(offer.tag,"",offer.asset,offer.hash,offer.bytes));
                    }
                    offer.validate(a,file);
                    install(a,offer,file,call);
                }finally{Files.deleteIfExists(file.toPath());}
            }catch(Exception e){if(!call.stopped())report(a,e);}
            finally{transfer.compareAndSet(call,null);}
        },"OneClash-plugin-fetch").start();
        a.notice("正在下载插件，可在内核管理中取消");
    }
    private static void install(Context c,Offer offer,File file,Request call)throws Exception{
        PackageInstaller installer=c.getPackageManager().getPackageInstaller();
        PackageInstaller.SessionParams p=new PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL);
        p.setAppPackageName(offer.name);p.setSize(offer.bytes);
        if(Build.VERSION.SDK_INT>=31)p.setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_REQUIRED);
        int sid=installer.createSession(p);
        try(PackageInstaller.Session session=installer.openSession(sid)){
            try(InputStream in=new FileInputStream(file);OutputStream out=session.openWrite("base.apk",0,offer.bytes)){
                Updates.copyForInstall(in,out,new Updates.Release(offer.tag,"",offer.asset,offer.hash,offer.bytes));
                session.fsync(out);
            }
            call.check();
            String token=nonce();
            Intent event=new Intent(c,PluginInstall.class).setAction(c.getPackageName()+".PLUGIN."+token);
            PendingIntent reply=PendingIntent.getBroadcast(c,sid,event,PendingIntent.FLAG_UPDATE_CURRENT|
                (Build.VERSION.SDK_INT>=31?PendingIntent.FLAG_MUTABLE:0));
            require(offer.code>installed(c,offer.name)&&!state(c).contains("sid"));
            require(state(c).edit().putInt("sid",sid).putString("engine",offer.engine).putString("tag",offer.tag)
                .putLong("code",offer.code).putString("action",event.getAction()).commit());
            session.commit(reply.getIntentSender());
        }catch(Exception e){
            if(state(c).getInt("sid",-1)==sid)state(c).edit().clear().apply();
            try{installer.abandonSession(sid);}catch(RuntimeException ignored){}
            throw e;
        }
    }
    static boolean pending(MainActivity a,String id){
        Request active=transfer.get();
        if(active!=null){a.dialogs.confirm("插件任务进行中","取消后保留已安装的版本。","取消任务",active::stop);return true;}
        SharedPreferences prefs=state(a);int sid=prefs.getInt("sid",-1);
        if(sid<0)return false;
        if(!id.equals(prefs.getString("engine",""))){a.notice("请先完成其他插件的安装");return true;}
        PackageInstaller installer=a.getPackageManager().getPackageInstaller();
        if(installer.getSessionInfo(sid)==null){
            prefs.edit().clear().apply();consent=null;consentSession=-1;
            a.notice("安装会话已结束，请重新检查插件");return true;
        }
        if(consent!=null&&consentSession==sid&&foreground(a)){
            try{a.startActivity(consent);consent=null;}
            catch(RuntimeException e){a.notice("系统安装器不可用");}
        }else a.dialogs.confirm("等待系统安装","取消后可重新检查。","取消安装",()->{
            try{installer.abandonSession(sid);}catch(RuntimeException ignored){}
        });
        return true;
    }
    @Override public void onReceive(Context c,Intent event){
        SharedPreferences prefs=state(c);
        int sid=prefs.getInt("sid",-1);
        if(sid<0||sid!=event.getIntExtra(PackageInstaller.EXTRA_SESSION_ID,-1)||
            !prefs.getString("action","").equals(event.getAction()))return;
        OneClash app=(OneClash)c.getApplicationContext();
        MainActivity a=app.screen instanceof MainActivity?(MainActivity)app.screen:null;
        String id=prefs.getString("engine",""),tag=prefs.getString("tag","");
        long code=prefs.getLong("code",-1);
        int status=event.getIntExtra(PackageInstaller.EXTRA_STATUS,PackageInstaller.STATUS_FAILURE);
        if(status==PackageInstaller.STATUS_PENDING_USER_ACTION){
            consent=event.getParcelableExtra(Intent.EXTRA_INTENT);consentSession=sid;
            if(a!=null&&foreground(a)&&consent!=null){
                try{a.startActivity(consent);consent=null;}catch(RuntimeException e){a.notice("请重新打开内核管理");}
            }
            return;
        }
        prefs.edit().clear().apply();consent=null;consentSession=-1;
        if(a!=null&&foreground(a)){
            if(status==PackageInstaller.STATUS_SUCCESS)new PluginManager(a).installed(id,code,tag);
            else a.notice(status==PackageInstaller.STATUS_FAILURE_ABORTED?"安装已取消":"插件安装失败，请重新检查");
        }
    }
}
