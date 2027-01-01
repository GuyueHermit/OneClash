package app.oneclash;

import android.content.*;
import android.content.pm.*;
import java.io.*;
import java.util.*;
import static app.oneclash.Util.*;

// An installed slot holds only an ELF. Never run a service from the package,
// accept external paths or allow a downloaded package to declare its own trust.
final class CoreLink {
    static final String[] SLOTS={"a","b","c"};
    static boolean slot(String s){return Arrays.asList(SLOTS).contains(s);}
    static String packageName(Context c,String s){
        if(!slot(s))throw new IllegalArgumentException();
        return c.getPackageName()+".kernel."+s;
    }
    static boolean owned(Context c,String name){
        for(String s:SLOTS)if(packageName(c,s).equals(name))return true;
        return false;
    }
    static SharedPreferences store(Context c){return c.getSharedPreferences("official-mihomo-v1",Context.MODE_PRIVATE);}
    static String pin(Context c,String s){return store(c).getString(s+".pin","");}
    static String slotFor(Context c,String pin)throws Problem{
        for(int n=0;n<SLOTS.length;n++){
            String s=SLOTS[n];
            if(pin.startsWith((n+1)+":")&&pin.equals(pin(c,s)))return s;
        }
        throw new Problem("版本记录已失效，请选择内置版或重新下载");
    }
    static String version(Context c,String pin)throws Problem{
        String tag=store(c).getString(slotFor(c,pin)+".version","");
        if(!CoreInstall.validTag(tag))throw new Problem("本机内核版本记录不完整");
        return tag;
    }
    static boolean present(Context c,String s)throws Exception{
        try{c.getPackageManager().getPackageInfo(packageName(c,s),0);return true;}
        catch(PackageManager.NameNotFoundException absent){return false;}
    }
    static String free(Context c)throws Exception{
        for(String s:SLOTS)if(!present(c,s))return s;
        throw new Problem("本机已保留 3 个下载版本，请先移除未使用的版本");
    }
    static void remember(Context c,String s,CoreInstall.Offer offer,String exe,String hash)throws Exception{
        if(!slot(s)||present(c,s))throw new Problem("安装位置已变化，请重新检查");
        String pin=(Arrays.asList(SLOTS).indexOf(s)+1)+":"+exe;
        if(!store(c).edit().putString(s+".pin",pin).putString(s+".version",offer.tag)
            .putString(s+".archive",offer.hash).putString(s+".apk",hash).putString(s+".abi",offer.abi).commit())
            throw new Problem("无法保存官方版本记录");
    }
    static void identity(Context c,PackageInfo p,String name)throws Exception{
        if(p==null||!name.equals(p.packageName)||p.getLongVersionCode()!=1||p.applicationInfo==null||
            (p.applicationInfo.flags&ApplicationInfo.FLAG_HAS_CODE)!=0||
            p.applicationInfo.splitSourceDirs!=null||p.requestedPermissions!=null&&p.requestedPermissions.length!=0||
            !KernelPackage.certificate().equals(CoreInstall.signer(p)))throw new Problem("本机安装包身份不符");
    }
    static EngineInstall verified(Context c,String pin)throws Exception{
        String s=slotFor(c,pin),name=packageName(c,s);
        String version=version(c,pin),abi=CoreInstall.preferredAbi();
        if(!pin.matches("[123]:[a-f0-9]{64}")||!abi.equals(store(c).getString(s+".abi",""))||
            !store(c).getString(s+".archive","").matches("[a-f0-9]{64}"))throw new Problem("内核校验记录无效");
        PackageInfo p=c.getPackageManager().getPackageInfo(name,PackageManager.GET_SIGNING_CERTIFICATES|PackageManager.GET_PERMISSIONS);
        identity(c,p,name);
        File base=new File(p.applicationInfo.sourceDir).getCanonicalFile();
        File dir=new File(p.applicationInfo.nativeLibraryDir).getCanonicalFile();
        File bin=new File(dir,"libmihomo.so");
        if(!p.applicationInfo.enabled||!base.isFile()||base.canWrite()||!bin.isFile()||!bin.canExecute()||bin.canWrite()
            ||!bin.equals(bin.getCanonicalFile())||!dir.toPath().startsWith(base.getParentFile().toPath())
            ||!EngineInstall.digest(base).equals(store(c).getString(s+".apk",""))
            ||!EngineInstall.digest(bin).equals(pin.substring(2)))throw new Problem("官方内核文件已变化，请重新安装");
        return new EngineInstall(bin,abi,pin.substring(2),version);
    }
    private CoreLink(){}
}
