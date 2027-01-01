package app.oneclash;

import android.app.PendingIntent;
import android.content.*;
import android.content.pm.*;
import android.net.Uri;
import android.os.Build;
import java.net.*;
import java.io.*;
import java.nio.file.Files;
import java.security.MessageDigest;
import java.util.*;
import java.util.concurrent.atomic.AtomicReference;
import java.util.zip.*;
import org.json.*;
import static app.oneclash.Util.*;

// Deliberately separate from the application updater. No URL or key in a
// subscription, package or unsigned envelope can select the distribution root.
public final class CoreInstall extends BroadcastReceiver {
    private static final String PREFS="core-install";
    private static final AtomicReference<Transfer> transfer=new AtomicReference<>();
    // A cancel action belongs to exactly one transfer, including when the
    // activity rotates. After hand-off only the system can cancel an install.
    static final class Transfer {
        final Request call=new Request();
        private final OneClash app;
        private volatile String label;
        private volatile boolean handedOff;
        Transfer(OneClash app,String text){this.app=app;label=text;}
        boolean canStop(){return !handedOff&&!call.stopped();}
        String status(){return call.stopped()?"正在取消内核任务…":label;}
        void report(String text){label=text;if(transfer.get()==this)app.tick();}
        synchronized void stop(){
            if(transfer.get()!=this||handedOff||call.stopped())return;
            call.stop();
            app.tick();
        }
        synchronized void handOff()throws IOException{
            call.check();
            if(transfer.get()!=this)throw new InterruptedIOException();
            handedOff=true;
            report("等待系统安装确认");
        }
        void finish(){
            if(transfer.compareAndSet(this,null))app.change();
        }
    }
    static Transfer active(){return transfer.get();}
    static Transfer begin(OneClash app,String text){
        Transfer work=new Transfer(app,text);
        if(!transfer.compareAndSet(null,work)){app.notice("已有更新内核任务");return null;}
        app.change();
        return work;
    }
    private static synchronized File scratch(Context c)throws IOException{
        return File.createTempFile("core-",".part.apk",c.getCacheDir());
    }
    static synchronized void tidy(Context c){
        // New downloads reserve their place before creating a scratch file.
        // App updates and other packages' installer sessions are independent.
        if(transfer.get()!=null)return;
        try{
            File[] files=c.getCacheDir().listFiles();
            if(files!=null)for(File file:files)try{
                if(file.getName().matches("core-[0-9]{1,20}\\.part\\.apk")&&
                    Files.isRegularFile(file.toPath(),java.nio.file.LinkOption.NOFOLLOW_LINKS))
                    Files.deleteIfExists(file.toPath());
            }catch(IOException|RuntimeException ignored){}
        }catch(RuntimeException ignored){}
        try{
            PackageInstaller installer=c.getPackageManager().getPackageInstaller();
            for(PackageInstaller.SessionInfo s:installer.getMySessions()){
                if(!c.getPackageName().equals(s.getInstallerPackageName())||
                    !CoreLink.owned(c,s.getAppPackageName())||s.isActive()||s.isSealed())continue;
                if(Build.VERSION.SDK_INT>=29&&s.isCommitted())continue;
                try{
                    installer.abandonSession(s.getSessionId());
                    if(state(c).getInt("sid",-1)==s.getSessionId())state(c).edit().clear().apply();
                }catch(RuntimeException ignored){}
            }
        }catch(RuntimeException ignored){/* retain the explicit recovery action */}
    }
    static boolean replacing(Context c){
        int id=state(c).getInt("sid",-1);
        if(id<0)return false;
        try{
            PackageInstaller.SessionInfo s=c.getPackageManager().getPackageInstaller().getSessionInfo(id);
            return s!=null&&c.getPackageName().equals(s.getInstallerPackageName())&&
                CoreLink.owned(c,s.getAppPackageName());
        }catch(RuntimeException unknown){return true;}
    }
    private static Intent consent;
    private static int consentSession=-1;

    private static boolean foreground(MainActivity a){
        return !a.isFinishing()&&!a.isDestroyed()&&a.app.screen==a&&!a.app.covered;
    }
    private static SharedPreferences state(Context c){return c.getSharedPreferences(PREFS,Context.MODE_PRIVATE);}
    private static void require(boolean ok)throws Problem{
        if(!ok)throw new Problem("官方版本、架构或摘要不符");
    }
    static boolean busy(Context c){
        OneClash app=(OneClash)c.getApplicationContext();
        return app.measuring()||app.pendingStart()||app.connected!=null&&!app.connected.runtime.isEmpty();
    }
    static String signer(PackageInfo info)throws Exception{
        require(info!=null&&info.signingInfo!=null);
        android.content.pm.Signature[] signatures=info.signingInfo.getApkContentsSigners();
        require(signatures!=null&&signatures.length==1);
        return hex(MessageDigest.getInstance("SHA-256").digest(signatures[0].toByteArray()));
    }
    static String preferredAbi()throws Problem{
        for(String abi:Build.SUPPORTED_ABIS)
            if(abi.equals("arm64-v8a")||abi.equals("armeabi-v7a")||abi.equals("x86_64"))return abi;
        throw new Problem("官方内核尚不支持本机架构");
    }
    private static final String API="https://api.github.com/repos/MetaCubeX/mihomo/releases/";
    private static final String REPO="https://github.com/MetaCubeX/mihomo/releases/";
    static boolean validTag(String tag){
        return tag!=null&&tag.matches("v(?:0|[1-9][0-9]{0,4})(?:\\.(?:0|[1-9][0-9]{0,4})){2}");
    }
    static final class Offer {
        final String tag,abi,asset,hash;
        final long bytes;
        Offer(JSONObject release,String exact)throws Exception{
            tag=ExactJson.string(release,"tag_name");abi=preferredAbi();
            long id=ExactJson.count(release,"id");
            require(validTag(tag)&&(exact==null||tag.equals(exact))&&id>0&&Boolean.FALSE.equals(release.opt("draft"))&&
                Boolean.FALSE.equals(release.opt("prerelease"))&&(API+id).equals(release.opt("url"))&&
                (REPO+"tag/"+tag).equals(release.opt("html_url")));
            String cpu=abi.equals("x86_64")?"amd64":abi.equals("arm64-v8a")?"arm64-v8":"armv7";
            asset="mihomo-android-"+cpu+"-"+tag+".gz";
            JSONObject found=null;JSONArray list=release.getJSONArray("assets");
            for(int i=0;i<list.length();i++){
                JSONObject entry=list.getJSONObject(i);
                if(!asset.equals(entry.opt("name")))continue;
                require(found==null);found=entry;
            }
            if(found==null)throw new Problem("此版本缺少当前架构的官方文件");
            long item=ExactJson.count(found,"id");
            String digest=ExactJson.string(found,"digest");
            bytes=ExactJson.count(found,"size");
            require(item>0&&bytes>0&&bytes<=96*1024*1024&&"uploaded".equals(found.opt("state"))&&
                (API+"assets/"+item).equals(found.opt("url"))&&url().equals(found.opt("browser_download_url"))&&
                digest.matches("sha256:[a-f0-9]{64}"));
            hash=digest.substring(7);
        }
        String url(){return REPO+"download/"+tag+"/"+asset;}
        // A release tag identifies immutable bytes for each architecture.
        // Keep this record even after a local installation is removed.
        boolean bind(Context c)throws Exception{
            JSONObject factory=new JSONObject(CoreFiles.asset(c,"official.json"));
            boolean bundled=tag.equals(factory.getString("Tag"));
            String key="verified."+abi+"."+tag;
            SharedPreferences prefs=CoreLink.store(c);
            String pinned=prefs.getString(key,"");
            if(bundled){
                JSONObject image=factory.getJSONObject("Android").getJSONObject(abi);
                require(bytes==image.getLong("Size")&&hash.equals(image.getString("Sha256")));
            }
            if(!pinned.isEmpty()&&!hash.equals(pinned))throw new Problem("同版本的官方文件已变更，保留原核验记录");
            if(pinned.isEmpty()&&!prefs.edit().putString(key,hash).commit())throw new Problem("无法保存官方文件摘要");
            return bundled;
        }
    }
    static Offer discover(String exact,Request call)throws Exception{
        require(exact==null||validTag(exact));
        String url=API+(exact==null?"latest":"tags/"+exact);
        byte[] raw=UpdateTransfer.metadata(offset->{
            HttpURLConnection response=open(url,"OneClash-Android",true,offset,null,call,
                Collections.singletonMap("Accept",Collections.singletonList("application/vnd.github+json")),Proxy.NO_PROXY);
            if(!url.equals(response.getURL().toString())){response.disconnect();throw new Problem("官方版本地址不符");}
            return response;
        },call,2*1024*1024);
        return new Offer(ExactJson.read(raw),exact);
    }
    static void download(MainActivity a,Offer offer){
        if(!foreground(a)||pending(a))return;
        if(!a.canInstall()){a.notice("请先允许 OneClash 安装应用");return;}
        Transfer work=begin(a.app,"正在下载官方内核");if(work==null)return;
        Request call=work.call;
        new Thread(()->{
            File archive=null,file=null;
            try{
                require(!offer.bind(a));
                String slot=CoreLink.free(a);
                archive=scratch(a);
                UpdateTransfer.receive(offset->open(offer.url(),"OneClash-Android",true,offset,null,call,
                    Collections.emptyMap(),Proxy.NO_PROXY,true),archive,offer.bytes,call,
                    (count,retry)->work.report(UpdateTransfer.status(count,offer.bytes,retry)));
                call.check();
                require(archive.length()==offer.bytes&&offer.hash.equals(EngineInstall.digest(archive)));
                work.report("已核对官方 SHA-256，正在生成本机安装包");
                file=scratch(a);
                String exe=KernelPackage.create(a,slot,offer.abi,archive,file,call);
                String name=CoreLink.packageName(a,slot);
                PackageInfo info=a.getPackageManager().getPackageArchiveInfo(file.getAbsolutePath(),
                    PackageManager.GET_SIGNING_CERTIFICATES|PackageManager.GET_PERMISSIONS);
                CoreLink.identity(a,info,name);
                try(ZipFile zip=new ZipFile(file)){
                    ZipEntry entry=zip.getEntry("lib/"+offer.abi+"/libmihomo.so");
                    require(entry!=null&&zip.size()==2);
                    MessageDigest hash=MessageDigest.getInstance("SHA-256");
                    try(InputStream input=zip.getInputStream(entry)){
                        byte[] data=new byte[65536];
                        for(int n;(n=input.read(data))!=-1;){call.check();hash.update(data,0,n);}
                    }
                    require(exe.equals(hex(hash.digest())));
                }
                call.check();
                String hash=EngineInstall.digest(file);
                CoreLink.remember(a,slot,offer,exe,hash);
                install(a,offer,file,work,slot,hash);
            }catch(Exception e){
                if(!call.stopped())a.runOnUiThread(()->{if(foreground(a))a.notice(e instanceof Problem?e.getMessage():"内核安装准备失败，请检查系统安装权限和存储空间");});
            }finally{
                if(archive!=null)archive.delete();
                if(file!=null)file.delete();
                work.finish();
            }
        },"OneClash-official-download").start();
    }
    private static void install(Context c,Offer offer,File file,Transfer work,String slot,String hash)throws Exception{
        String name=CoreLink.packageName(c,slot);
        long bytes=file.length();
        Request call=work.call;
        work.report("正在准备系统安装");
        PackageInstaller installer=c.getPackageManager().getPackageInstaller();
        PackageInstaller.SessionParams p=new PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL);
        p.setAppPackageName(name);p.setSize(bytes);
        if(Build.VERSION.SDK_INT>=31)p.setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_REQUIRED);
        int sid=installer.createSession(p);
        try(PackageInstaller.Session session=installer.openSession(sid)){
            try(InputStream in=new FileInputStream(file);OutputStream out=session.openWrite("base.apk",0,bytes)){
                Updates.copyForInstall(in,out,new Updates.Release(offer.tag,"",offer.asset,hash,bytes),call);
                session.fsync(out);
            }
            call.check();
            String token=nonce();
            Intent event=new Intent(c,CoreInstall.class).setAction(c.getPackageName()+".MIHOMO."+token);
            PendingIntent reply=PendingIntent.getBroadcast(c,sid,event,PendingIntent.FLAG_UPDATE_CURRENT|
                (Build.VERSION.SDK_INT>=31?PendingIntent.FLAG_MUTABLE:0));
            require(!CoreLink.present(c,slot)&&!state(c).contains("sid"));
            require(state(c).edit().putInt("sid",sid).putString("tag",offer.tag)
                .putString("slot",slot).putString("action",event.getAction()).commit());
            work.handOff();
            session.commit(reply.getIntentSender());
        }catch(Exception e){
            if(state(c).getInt("sid",-1)==sid)state(c).edit().clear().apply();
            try{installer.abandonSession(sid);}catch(RuntimeException ignored){}
            throw e;
        }
    }
    static boolean pending(MainActivity a){
        Transfer active=transfer.get();
        if(active!=null){
            if(!active.canStop())a.notice(active.status());
            else a.dialogs.confirm("官方内核任务进行中",active.status()+"\n取消后保留已安装的版本。","取消任务",active::stop);
            return true;
        }
        SharedPreferences prefs=state(a);int sid=prefs.getInt("sid",-1);
        if(sid<0)return false;
        PackageInstaller installer=a.getPackageManager().getPackageInstaller();
        if(installer.getSessionInfo(sid)==null){
            prefs.edit().clear().apply();consent=null;consentSession=-1;
            a.notice("安装会话已结束，请重新检查官方内核");return true;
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
        String tag=prefs.getString("tag","");
        String slot=prefs.getString("slot","");
        int status=event.getIntExtra(PackageInstaller.EXTRA_STATUS,PackageInstaller.STATUS_FAILURE);
        if(status==PackageInstaller.STATUS_PENDING_USER_ACTION){
            consent=event.getParcelableExtra(Intent.EXTRA_INTENT);consentSession=sid;
            if(a!=null&&foreground(a)&&consent!=null){
                try{a.startActivity(consent);consent=null;}catch(RuntimeException e){a.notice("请重新打开内核更新");}
            }
            return;
        }
        prefs.edit().clear().apply();consent=null;consentSession=-1;
        if(a!=null&&foreground(a)){
            if(status==PackageInstaller.STATUS_SUCCESS)new CoreUpdates(a).installed(slot,tag);
            else a.notice(status==PackageInstaller.STATUS_FAILURE_ABORTED?"安装已取消":"官方内核安装失败，请重新检查");
        }
    }
}
