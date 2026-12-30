package app.oneclash;

import android.content.Context;
import android.net.*;
import java.net.*;

// Inspect the app's underlying network, never the routes of our own VPN.
// A missing snapshot (roaming, VPN transition, restricted device) is not
// evidence that either family is disabled.
enum NetworkPath {
    UNKNOWN, IPV4, IPV6, DUAL;

    boolean allow6(){return this!=IPV4;}
    String describe(){
        switch(this){
            case IPV4:return "自动 · 当前只有 IPv4 路由";
            case IPV6:return "自动 · 当前只有 IPv6 路由";
            case DUAL:return "自动 · IPv4 和 IPv6 均有路由";
            default:return "自动 · 暂未识别到默认路由，保留双栈";
        }
    }
    // Only compare the active underlay inside this process. No SSID, IP
    // address or network handle is written to a report, log or profile.
    static long underlay(Context context){
        try{
            ConnectivityManager cm=context.getSystemService(ConnectivityManager.class);
            Network n=cm.getActiveNetwork();
            if(n==null)return 0;
            NetworkCapabilities caps=cm.getNetworkCapabilities(n);
            if(caps!=null&&caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN))return n.getNetworkHandle();
        }catch(RuntimeException ignored){}
        return 0;
    }
    static NetworkPath detect(Context context){
        try{
            ConnectivityManager cm=context.getSystemService(ConnectivityManager.class);
            Network network=cm.getActiveNetwork();
            if(network==null)return UNKNOWN;
            NetworkCapabilities caps=cm.getNetworkCapabilities(network);
            if(caps==null||!caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN))return UNKNOWN;
            LinkProperties link=cm.getLinkProperties(network);
            if(link==null)return UNKNOWN;
            boolean v4=false,v6=false;
            for(RouteInfo route:link.getRoutes()){
                if(!route.isDefaultRoute())continue;
                InetAddress address=route.getDestination().getAddress();
                if(address instanceof Inet4Address)v4=true;
                if(address instanceof Inet6Address)v6=true;
            }
            return v4?(v6?DUAL:IPV4):(v6?IPV6:UNKNOWN);
        }catch(RuntimeException ignored){return UNKNOWN;}
    }
    static final class Changes {
        private long next;
        private NetworkPath pending=UNKNOWN;
        boolean due(long now){return now>=next;}
        boolean observe(long now,NetworkPath active,NetworkPath sample){
            if(sample==UNKNOWN||active==sample){pending=UNKNOWN;next=now+10000;return false;}
            if(sample!=pending){pending=sample;next=now+3000;return false;}
            pending=UNKNOWN;next=now+30000;return true;
        }
    }
}
