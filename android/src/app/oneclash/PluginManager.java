package app.oneclash;

import android.content.*;
import android.content.pm.*;
import android.os.*;
import android.net.Uri;
import app.oneclash.ipc.ICore;
import java.util.*;
import org.json.JSONObject;

final class PluginManager {
    private static final String[] IDS={"concord","singbox","xray"};
    private static final String[] NAMES={"Concord","sing-box","Xray"};
    private static final String SERVICE="app.oneclash.plugin.CoreService";
    private final MainActivity a;
    private final PackageManager packages;
    private final Handler main=new Handler(Looper.getMainLooper());
    PluginManager(MainActivity activity){a=activity;packages=a.getPackageManager();}
    private String name(int i){
        return "app.oneclash.core."+IDS[i]+(a.getPackageName().endsWith(".dev")?".dev":"");
    }
    private ComponentName service(int i){return new ComponentName(name(i),SERVICE);}
    PackageInfo verified(int i)throws PackageManager.NameNotFoundException{
        String pkg=name(i);
        PackageInfo info=packages.getPackageInfo(pkg,PackageManager.GET_SIGNING_CERTIFICATES);
        if(!pkg.equals(info.packageName)||!info.applicationInfo.enabled||info.getLongVersionCode()<1||
           packages.checkSignatures(a.getPackageName(),pkg)!=PackageManager.SIGNATURE_MATCH)throw new SecurityException();
        ServiceInfo s;
        try{s=packages.getServiceInfo(service(i),0);}
        catch(PackageManager.NameNotFoundException noService){throw new SecurityException();}
        String[] owners=packages.getPackagesForUid(s.applicationInfo.uid);
        if(owners==null||owners.length!=1||!pkg.equals(owners[0])||!s.exported||!s.enabled||
           !pkg.equals(s.packageName)||!SERVICE.equals(s.name)||!s.applicationInfo.sourceDir.equals(info.applicationInfo.sourceDir)||
           !(a.getPackageName()+".permission.CORE").equals(s.permission))throw new SecurityException();
        return info;
    }
    void list(){
        List<String> rows=new ArrayList<>();
        rows.add("Mihomo · "+Util.CORE_BUILD+" · 内置");
        for(int i=0;i<IDS.length;i++){
            String status;
            try{PackageInfo info=verified(i);status="已安装 · "+info.versionName+" ("+info.getLongVersionCode()+")";}
            catch(PackageManager.NameNotFoundException missing){status="未安装";}
            catch(Exception invalid){status="不可用 · 身份不符";}
            rows.add(NAMES[i]+" · "+status);
        }
        a.dialogs.choose("内核管理",rows,-1,index->{
            if(index==0){a.dialogs.text("Mihomo","随主应用更新 · 含 Route4 适配");return;}
            open(index-1);
        });
    }
    private void open(int i){
        if(PluginInstall.pending(a,IDS[i]))return;
        try{verified(i);}
        catch(PackageManager.NameNotFoundException missing){
            a.dialogs.confirm(NAMES[i],"检查独立插件的签名目录。","检查安装包",()->PluginInstall.check(a,IDS[i]));return;
        }
        catch(Exception invalid){a.notice("插件身份校验失败");return;}
        a.dialogs.choose(NAMES[i],Arrays.asList("检查运行环境","检查更新","检查恢复包","卸载"),-1,index->{
            if(index==0)new Probe(i).start();
            else if(index==1||index==2)PluginInstall.check(a,IDS[i],index==2);
            else try{
                verified(i);
                a.startActivity(new Intent(Intent.ACTION_DELETE,Uri.parse("package:"+name(i))));
            }catch(Exception invalid){a.notice("请在系统设置中检查插件");}
        });
    }
    void installed(String id,long code,String tag){
        int i=Arrays.asList(IDS).indexOf(id);
        if(i<0)return;
        try{
            PackageInfo actual=verified(i);
            if(actual.getLongVersionCode()!=code||!tag.equals(actual.versionName))throw new SecurityException();
            new Probe(i).start();
        }catch(Exception e){a.notice("系统包已变化，请重新验证插件");}
    }
    private final class Probe implements ServiceConnection {
        final int index;
        final IBinder lease=new Binder();
        final String nonce=Util.nonce();
        final Runnable deadline=()->finish("插件响应超时");
        volatile boolean closed;
        boolean bound;
        Probe(int i){index=i;}
        void start(){
            try{
                verified(index);
                bound=a.bindService(new Intent().setComponent(service(index)),this,Context.BIND_AUTO_CREATE);
                if(!bound){finish("无法连接插件");return;}
                main.postDelayed(deadline,15000);
            }catch(Exception e){finish("无法验证插件");}
        }
        void finish(String result){
            if(closed)return;
            closed=true;main.removeCallbacks(deadline);
            if(bound)try{a.unbindService(this);}catch(IllegalArgumentException ignored){}
            if(!a.isDestroyed()&&!a.isFinishing())a.notice(result);
        }
        public void onServiceConnected(ComponentName component,IBinder binder){
            if(closed||!service(index).equals(component)){finish("组件不匹配");return;}
            new Thread(()->{
                boolean ok=false;
                ICore plugin=ICore.Stub.asInterface(binder);
                try{
                    PackageInfo info=verified(index);
                    String response=plugin.hello(1,nonce,lease);
                    if(response==null||response.length()>1024)throw new SecurityException();
                    JSONObject hello=new JSONObject(response);
                    if(hello.getInt("protocol")!=1||!nonce.equals(hello.getString("nonce"))||
                       !IDS[index].equals(hello.getString("id"))||!info.versionName.equals(hello.getString("version"))||
                       !hello.getBoolean("probe"))throw new SecurityException();
                    ok=!closed&&plugin.probe(nonce)&&verified(index).getLongVersionCode()==info.getLongVersionCode();
                }catch(Exception ignored){}
                finally{try{plugin.close(nonce);}catch(Exception ignored){}}
                final boolean verified=ok;
                main.post(()->finish(verified?"本地入口已验证 · VPN 未验证":"插件检查失败"));
            },"OneClash-plugin-check").start();
        }
        public void onServiceDisconnected(ComponentName name){finish("插件已断开");}
        public void onBindingDied(ComponentName name){finish("插件已变更，请重新检查");}
        public void onNullBinding(ComponentName name){finish("插件不可用");}
    }
}
