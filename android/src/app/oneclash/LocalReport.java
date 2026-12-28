package app.oneclash;

import android.app.NotificationManager;
import android.net.*;
import android.os.*;
import java.io.File;
import static app.oneclash.Util.*;

// Fixed messages only. No input string, exception, profile or endpoint name
// is included in text that can be copied to another app.
final class LocalReport {
    static String inspect(OneClash app){
        StringBuilder out=new StringBuilder("OneClash    ").append(version(app)).append("  ·  Android API ").append(Build.VERSION.SDK_INT);
        boolean executable=new File(app.getApplicationInfo().nativeLibraryDir,"libmihomo.so").canExecute();
        out.append("\nMihomo    ").append(Util.CORE_BUILD).append(executable?"  ·  可执行":"  ·  请重新安装");
        Store.State state=app.state;
        out.append("\n连接    ").append(app.online()?"已连接":app.service!=null?"状态切换中":"未连接");
        out.append("  ·  ").append("global".equals(state.mode)?"全局":"direct".equals(state.mode)?"直连":"规则");
        NetworkPath network=NetworkPath.detect(app);
        Profile p=state.active();
        Config.Index index=p==null?null:p.index;
        String policy=network.describe();
        if(network.allow6()&&network!=NetworkPath.IPV6&&index!=null){
            if(index.ipv4Exit)policy="自动 · 订阅使用 IPv4 出口";
            else if(index.ipv4Dns)policy="自动 · 订阅仅返回 IPv4 解析结果";
        }
        out.append("\n网络协议    ").append(policy);
        try{
            ConnectivityManager cm=app.getSystemService(ConnectivityManager.class);
            NetworkCapabilities caps=cm.getNetworkCapabilities(cm.getActiveNetwork());
            out.append("\n本机网络    ").append(caps==null?"未找到可用网络":
                caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED)?"系统已验证":"系统尚未验证");
        }catch(RuntimeException ignored){out.append("\n本机网络    无法读取");}
        try{out.append("\nVPN 权限    ").append(VpnService.prepare(app)==null?"已授权":"连接时需要确认");}
        catch(RuntimeException ignored){out.append("暂时不可用");}
        try{
            boolean free=app.getSystemService(PowerManager.class).isIgnoringBatteryOptimizations(app.getPackageName());
            out.append("\n电池优化    ").append(free?"已豁免":"由系统管理");
            boolean enabled=app.getSystemService(NotificationManager.class).areNotificationsEnabled();
            out.append("\n连接通知    ").append(enabled?"已允许":"通知权限未开启");
        }catch(RuntimeException ignored){}
        out.append("\n当前配置    ").append(p==null?"尚未添加":p.index==null?"需要修复":p.expired()?"订阅已过期":
            p.exhausted()?"流量已用完":p.failures>0?"上次更新失败":p.staged?"更新待生效":p.remote()?"远程订阅":"本地配置");
        return out.toString();
    }
    private LocalReport(){}
}
