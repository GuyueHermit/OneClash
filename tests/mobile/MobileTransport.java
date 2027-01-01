package app.oneclash;

import android.content.Intent;
import java.util.Arrays;

// Only compiled into the testOnly emulator package. Verify the adapter is live
// and that the official engine has not attempted native VPN capture.
final class MobileTransport {
    final MobileRegression lab;
    MobileTransport(MobileRegression test){lab=test;}
    static void verify(MobileRegression lab,String mode,String runtime)throws Exception{
        Engine live=lab.app.connected;
        if(!live.ready()||!live.get("/configs",2500).getJSONObject("tun").has("enable")||live.get("/configs",2500).getJSONObject("tun").getBoolean("enable")||!runtime.equals(live.runtime)||
           !live.version.equals(live.get("/version",2500).getString("version"))||!live.alive()||lab.app.connected!=live)
            throw new AssertionError("TUN stack mismatch");
        lab.log("STACK VERIFIED "+mode+" "+FactoryBuild.TUN_STACK+" "+live.version+" "+(runtime.isEmpty()?"builtin":"component"));
    }
    void run(Intent intent)throws Exception{
        String value=intent.getStringExtra("stack"),ticket=intent.getStringExtra("datagrams");
        if(!VpnSafety.laboratory(lab.app)||!"gvisor".equals(value)||
            ticket==null||!ticket.matches("[a-f0-9]{12}"))throw new SecurityException();
        lab.stop();
        OneClash app=lab.app;Store.State before=app.state;
        String expected=intent.getStringExtra("componentVersion");
        String pin=expected==null?"":before.active().runtime;
        if(expected!=null&&(pin.isEmpty()||!expected.equals(CoreLink.verified(app,pin).build)))
            throw new SecurityException("component identity");
        FactoryBuild.TUN_STACK=value;
        try{
            Profile profile=lab.profile("TCP laboratory",intent.getBooleanExtra("intervals",false)?PortIntervals.PROFILE:
                "proxies: [{name: B, type: http, server: 127.0.0.1, port: 18902}]\nrules: ['MATCH,B']\n");
            profile.runtime=pin;
            lab.install(profile);lab.start();verify(lab,"tcp",pin);
            Engine live=app.connected;
            if(intent.getBooleanExtra("intervals",false))
                for(String row:PortIntervals.run(ticket,()->app.connected==live&&live.alive()))lab.log(row);
            for(String kind:new String[]{"reuse","active"}){
                try{
                    String totals=lab.call("port-"+kind);
                    lab.check("DONE viaB=6 repeated=2 timeout=0 bind=0 other=0".equals(totals)&&
                        app.connected==live&&live.alive(),"TCP "+kind+" "+totals);
                }catch(Exception e){lab.check(false,"TCP "+kind+" incomplete "+e.getClass().getSimpleName());}
            }
            lab.stop();lab.serial(()->{app.save(before);lab.releaseFixtures(before);});
            try(MobileDatagrams udp=new MobileDatagrams(lab,ticket)){udp.run(pin);}
        }finally{
            FactoryBuild.TUN_STACK="gvisor";lab.stop();
            lab.serial(()->{app.save(before);lab.releaseFixtures(before);});
        }
        lab.log("STACK DONE "+value+" "+ticket);
    }
}
