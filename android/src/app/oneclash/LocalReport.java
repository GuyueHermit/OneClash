package app.oneclash;

import android.app.NotificationManager;
import android.net.*;
import android.os.*;
import java.util.*;
import static app.oneclash.Util.*;

// Only fixed descriptions, enumerated results and local build numbers reach
// the shareable summary. No exceptions, log lines, names or network endpoints.
final class LocalReport {
    static final class Finding {
        final String name,value,impact,next;
        Finding(String name,String value,String impact,String next){
            this.name=name;this.value=value;this.impact=impact;this.next=next;
        }
    }
    final List<Finding> results=new ArrayList<>();
    final long checked=System.currentTimeMillis();
    private void item(String name,String value){results.add(new Finding(name,value,null,null));}
    private void issue(String name,String value,String impact,String next){results.add(new Finding(name,value,impact,next));}
    String summary(){
        StringJoiner out=new StringJoiner("\n");
        for(Finding row:results)out.add(row.name+"    "+row.value);
        return out.toString();
    }
    static String inspect(OneClash app){return new LocalReport(app).summary();}
    static String policy(NetworkPath network,Config.Index index){
        String policy=network.describe();
        if(network.allow6()&&network!=NetworkPath.IPV6&&index!=null){
            if(index.ipv4Exit)policy="自动 · 订阅使用 IPv4 出口";
            else if(index.ipv4Dns)policy="自动 · 订阅仅返回 IPv4 解析结果";
        }
        return policy;
    }
    LocalReport(OneClash app){
        item("OneClash",version(app)+"  ·  Android API "+Build.VERSION.SDK_INT);
        try{
            EngineInstall installed=EngineInstall.verify(app);
            item("内置 Mihomo",installed.build+" · "+installed.abi+" · "+installed.sha.substring(0,12));
        }catch(Exception e){
            issue("内置 Mihomo","校验失败","内置版无法启动。","请重新安装通用版 APK。");
        }
        Engine running=app.connected;
        if(running==null)item("上次运行",CoreUpdates.previous(app));
        else{
            boolean live=running.ready();
            if(running!=app.connected||!app.online())item("运行内核","正在切换或已断开");
            else if(live&&running.alive())item("运行内核",running.identity());
            else issue("运行内核","无法核验当前服务","暂时不能确认实际运行版本。","查看连接状态，稍后重试诊断。");
        }
        Store.State state=app.state;
        String mode="global".equals(state.mode)?"全局":"direct".equals(state.mode)?"直连":"规则";
        ConnectionView access=ConnectionView.read(app);
        item("连接",access.title+(app.awaitingPermission?" · "+access.scope:"")+"  ·  "+mode);
        if(app.failed)issue("本机设置","读取失败","无法取得已保存的配置。","保留本机数据，检查存储空间并重试。");
        if(app.online()&&app.sampleFailed)issue("本地控制器","读取状态失败","流量和活动连接可能过期。","稍后刷新，必要时断开后再连接。");
        if(app.usage!=null&&app.usage.unreadable())issue("本机统计","历史读取失败","当前仅显示临时流量。","保留原文件，或在流量统计中确认清零。");
        NetworkPath network=NetworkPath.detect(app);
        Profile p=state.active();
        Config.Index index=p==null?null:p.index;
        item("网络协议",policy(network,index));
        try{
            ConnectivityManager cm=app.getSystemService(ConnectivityManager.class);
            NetworkCapabilities caps=cm.getNetworkCapabilities(cm.getActiveNetwork());
            if(caps==null||!caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED))
                issue("本机网络",caps==null?"未找到可用网络":"系统尚未验证","订阅更新和新连接可能受影响。",
                    "先检查 Wi-Fi 或移动网络，再重试。");
            else item("本机网络","系统已验证");
        }catch(RuntimeException ignored){item("本机网络","无法读取");}
        try{
            if(VpnService.prepare(app)==null)item("VPN 权限","已授权");
            else issue("VPN 权限","连接时需要确认","授权前无法建立 VPN。","回到概览，连接时在系统窗口确认。");
        }catch(RuntimeException ignored){issue("VPN 权限","暂时不可用","未能确认授权。","检查系统 VPN 设置。");}
        try{
            boolean free=app.getSystemService(PowerManager.class).isIgnoringBatteryOptimizations(app.getPackageName());
            item("电池优化",free?"已豁免":"由系统管理");
            boolean enabled=app.getSystemService(NotificationManager.class).areNotificationsEnabled();
            if(enabled)item("连接通知","已允许");
            else issue("连接通知","通知权限未开启","连接操作可能不在通知栏显示。","需要时在应用信息中允许通知。");
        }catch(RuntimeException ignored){item("后台限制","暂时无法读取");}
        if(p==null)issue("当前配置","尚未添加","尚无线路可选。","在订阅页导入可信链接或本地文件。");
        else if(p.index==null)issue("当前配置","需要修复","此配置可能无法连接。","检查订阅和个人规则后重试。");
        else if(p.expired()||p.exhausted())issue("当前配置",p.expired()?"订阅已过期":"流量已用完",
            "服务商可能拒绝请求。","向服务商核对额度或更换订阅。");
        else if(p.failures>0)issue("当前配置","上次更新失败","继续使用上次可用配置。","检查网络后，在订阅页重试更新。");
        else item("当前配置",p.staged?"更新待生效":p.remote()?"远程订阅":"本地配置");
    }
}
