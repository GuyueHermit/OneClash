package app.oneclash;

import android.content.Intent;
import android.os.Build;
import android.os.SystemClock;
import android.util.Base64;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.ServerSocket;

// testOnly: keep a warmed immutable profile while making each VPN and
// Mihomo worker cold. The independent UID is armed before the VPN exists.
final class FirstRequests {
    private final MobileRegression lab;
    private final OneClash app;
    private final ComponentChecks fixture;
    FirstRequests(MobileRegression lab){
        this.lab=lab;app=lab.app;fixture=new ComponentChecks(lab);
    }
    private static void require(boolean ok,String what){
        if(!ok)throw new AssertionError("first request "+what);
    }
    private boolean released(Engine previous){
        if(app.connected!=null||app.service!=null||previous.alive()||previous.files.home.exists())return false;
        try(ServerSocket socket=new ServerSocket()){
            socket.setReuseAddress(true);
            socket.bind(new InetSocketAddress(InetAddress.getByName("127.0.0.1"),previous.port));
            return true;
        }catch(Exception occupied){return false;}
    }
    void run(Intent intent)throws Exception{
        String run=intent.getStringExtra("first");
        int count=intent.getIntExtra("rounds",0);
        if(!VpnSafety.laboratory(app)||Build.VERSION.SDK_INT!=36||run==null||!run.matches("[0-9a-f]{32}")||
            !"gvisor".equals(FactoryBuild.TUN_STACK)||count!=500&&count!=8||
            app.service!=null||app.connected!=null||app.testing)throw new SecurityException();
        String ticket=run.substring(0,12);
        boolean component=intent.hasExtra("receipt");
        String role=component?"component":"builtin";
        String pin="",proof="",version="",binary="";
        int misses=0,early=0;
        int previous=0;
        try{
            fixture.initialize(true);
            Profile source=app.state.active();
            String reads=lab.call("reads"),rules=lab.call("late-count");
            proof=fixture.stable(source);
            lab.stop();
            lab.call("set/3");
            if(component){
                pin=ComponentChecks.selectedPin(app,intent.getStringExtra("receipt"));
                final String verified=pin;lab.serial(()->app.useRuntime(source,verified));
            }
            for(int i=0;i<count;i++){
                String id=ticket+"-"+i;
                require(app.service==null&&app.connected==null&&id.equals(lab.call("audit/first/arm/"+id)),"arm "+i);
                long before=SystemClock.elapsedRealtime();
                lab.start();
                long online=SystemClock.elapsedRealtime();
                Engine live=app.connected;
                String row=lab.call("audit/first/get/"+id);
                String[] receipt=row.split(" ",-1);
                require(receipt.length==7&&id.equals(receipt[0])&&receipt[1].matches("[A-Za-z]{1,64}")&&
                    receipt[6].matches("A|B|X|OTHER|[.]"),"receipt "+i);
                long armed=Long.parseLong(receipt[2]),sent=Long.parseLong(receipt[3]),done=Long.parseLong(receipt[4]);
                int port=Integer.parseInt(receipt[5]);
                require(armed<=before&&before<=sent&&sent<=done&&done<=SystemClock.elapsedRealtime(),"timing "+i);
                if(sent<online)early++;
                boolean good="B".equals(receipt[1])&&"B".equals(receipt[6])&&port>0&&port<=65535;
                if(!good)misses++;
                int pid=live.childPid();
                if(i==0){version=live.version;binary=live.binary();}
                require(pid>1&&pid!=previous&&live.runtime.equals(pin)&&live.version.equals(version)&&live.binary().equals(binary)&&
                    "B".equals(live.get("/proxies/Main",2500).getString("now"))&&app.online()&&app.connected==live&&
                    proof.equals(fixture.stable(app.state.active())),"session "+i);
                previous=pid;
                if(i==0||i==count/2||i==count-1){
                    MobileTransport.verify(lab,"first",pin);
                    fixture.observe(run+"."+i);
                }
                lab.stop();
                require(released(live),"controller or engine retained "+i);
                fixture.sample("FIRST "+id+" "+pid+" "+port+" "+(sent-before)+" "+(done-before)+" "+(online-before)+
                    " "+app.session+" "+receipt[1]+" "+receipt[6]);
                if(i%25==24||i==count-1)lab.log("FIRST PROGRESS "+run+" "+(i+1)+" "+misses);
                require(!"DIRECT".equals(receipt[1])&&!"A".equals(receipt[6])&&!"X".equals(receipt[6]),"wrong route "+i);
            }
            require(reads.equals(lab.call("reads"))&&rules.equals(lab.call("late-count"))&&
                proof.equals(fixture.stable(app.store.load().active())),"source or asset change");
            if(misses==0)require(("verified "+count).equals(lab.call("audit/first/verify/"+ticket+"-"+count)),"late duplicate");
        }finally{
            lab.stop();
            try{lab.call("set/0");}finally{fixture.release();}
        }
        String frame="FIRST DONE "+run+" "+role+" "+version+" "+binary+" "+proof+" "+count+" "+early+" "+misses;
        fixture.receipt(run,frame);
        lab.log(frame);
    }
}
