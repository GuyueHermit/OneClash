package app.oneclash;

import android.os.Build;
import android.os.SystemClock;
import java.io.*;
import java.util.*;
import org.json.JSONObject;

// Uses only production APIs shared with 1.3.6, plus the test-only listener.
// One numbered request per second. The other APK binds its own socket to VPN.
final class MobileSoak {
    final MobileRegression lab;
    final OneClash app;
    final List<Long> launch=new ArrayList<>(), recovery=new ArrayList<>(), restored=new ArrayList<>();
    int sent,viaA,viaB,blocked,leaked,errors,failures,cycles,orphan,crashes,late,fg,bg;
    int handlePeak,childHandles,secondTry;
    int arrivalsA,arrivalsB,arrivalsPayload,wrongEndpoint,absent;
    void receipts(int first)throws Exception{
        String data=lab.call("audit/"+first);
        lab.log("SOAK_PATH "+first+" "+data);
        if(data.length()!=92||data.charAt(30)!='/'||data.charAt(61)!='/')throw new IOException("bad proxy receipts");
        for(int step=0;step<30;step++){
            char route=data.charAt(step),payload=data.charAt(step+31),confirm=data.charAt(step+62);
            char wanted=step==15||step==16?'A':'B';
            if(route=='A')arrivalsA++;
            if(route=='B')arrivalsB++;
            if(payload=='B')arrivalsPayload++;
            if(route!=wanted){if(route=='.')absent++;else wrongEndpoint++;}
            if(payload!=(step%6==0?'B':'.')){if(payload=='.')absent++;else wrongEndpoint++;}
            if(confirm!='.'&&confirm!=wanted)wrongEndpoint++;
        }
    }
    void miss(int id,String path,String result,String expected)throws Exception{
        errors++;
        String reason="BLOCKED".equals(result)?lab.call("last-issue"):"";
        String confirm=lab.call(path+"-verify");
        if(confirm.equals(expected))secondTry++;
        if(confirm.equals("DIRECT"))leaked++;
        lab.log("SOAK_MISS "+id+" "+result+" check="+confirm+" "+reason);
    }
    long start,peak,childPeak,body,down,up,previousDown,previousUp;
    long deltaBefore,deltaAfter,tail;
    // The process-local counter resets on each choice and restart. Compare
    // independent cumulative reads against the actual encrypted usage ledger.
    long unobserved(){return down-(total()-ledgerStart)-tail;}
    long ledgerStart;
    long total(){
        return app.usage.read(java.time.LocalDate.now(),true).total.down;
    }
    MobileSoak(MobileRegression test){lab=test;app=test.app;}
    static long now(){return SystemClock.elapsedRealtime();}
    static int pid(Engine e)throws Exception{return (Integer)MobileRegression.field(e,"pid");}
    static int handles(String pid){
        String[] files=new File("/proc/"+pid+"/fd").list();
        return files==null?-1:files.length;
    }
    static long rss(String pid){
        try(BufferedReader reader=new BufferedReader(new FileReader("/proc/"+pid+"/status"))){
            for(String line;(line=reader.readLine())!=null;)
                if(line.startsWith("VmRSS:"))return Long.parseLong(line.replaceAll("[^0-9]",""));
        }catch(IOException ignored){}
        return -1;
    }
    static String percentile(List<Long> values){
        if(values.isEmpty())return "0/0/0";
        List<Long> copy=new ArrayList<>(values);
        Collections.sort(copy);int n=copy.size();
        return n+"/"+copy.get((n-1)/2)+"/"+copy.get((int)Math.ceil(n*.95)-1);
    }
    Engine watched;
    void sample(Engine core)throws Exception{
        if(watched!=core){previousDown=0;previousUp=0;watched=core;}
        JSONObject stats=core.stats();
        long d=stats.optLong("downloadTotal"),u=stats.optLong("uploadTotal");
        down+=Math.max(0,d-previousDown);up+=Math.max(0,u-previousUp);previousDown=d;previousUp=u;
    }
    void report(String label)throws Exception{
        String child=app.connected==null?null:Integer.toString(pid(app.connected));
        lab.log(label+" "+new JSONObject().put("ms",now()-start).put("sent",sent).put("cycles",cycles)
            .put("viaA",viaA).put("viaB",viaB).put("blocked",blocked).put("leaked",leaked)
            .put("errors",errors).put("refreshFailures",failures).put("late",late).put("orphan",orphan)
            .put("receivedA",arrivalsA).put("receivedB",arrivalsB).put("receivedPayload",arrivalsPayload)
            .put("absent",absent).put("wrongEndpoint",wrongEndpoint)
            .put("retryOK",secondTry).put("crashes",crashes).put("fg",fg).put("bg",bg)
            .put("peakKiB",peak).put("coreKiB",childPeak).put("fds",handlePeak)
            .put("currentFd",handles("self")).put("coreFds",childHandles).put("body",body)
            .put("rssKiB",rss("self")).put("coreRssKiB",child==null?0:rss(child))
            .put("coreCurrentFd",child==null?0:handles(child))
            .put("down",down).put("up",up).put("ledger",total()-ledgerStart).put("displayed",app.down)
            .put("normalBefore",deltaBefore).put("normalAfter",deltaAfter).put("crashTail",tail)
            .put("unexplained",unobserved()).put("gapMarked",!app.usage.missing(java.time.LocalDate.now(),true).isEmpty())
            .put("launch",percentile(launch)).put("recovery",percentile(recovery)).put("returnOfB",percentile(restored)));
    }
    // A failed networkChanged can schedule recovery and publish null.
    // Still send that step's request before waiting. Keep its result and
    // the first restart failure, even when the automatic retry succeeds.
    Engine pending;
    long pendingStart;
    void finishPending(int id)throws Exception{
        Engine old=pending;
        if(old==null)return;
        if(!lab.waitFor(()->lab.recovered(old),12000))
            throw new AssertionError("network recovery "+app.phase+" tick="+id);
        long elapsed=now()-pendingStart;
        launch.add(elapsed);
        errors++;
        lab.log("SOAK_ERROR "+id+" network-retry ms="+elapsed);
        pending=null;
    }
    void restart(boolean crash)throws Exception{
        Engine old=app.connected;
        int child=pid(old);
        sample(old);
        long t=now(),before=unobserved();
        if(crash){
            // Reap and signal through the same native owner used by the child wrapper.
            java.lang.reflect.Method method=Engine.class.getDeclaredMethod("abort");
            method.setAccessible(true);
            if(!old.alive()||child<=1||!app.getPackageName().equals("app.oneclash.sandbox"))throw new AssertionError("child");
            method.invoke(old);crashes++;
            if(!lab.waitFor(()->lab.recovered(old),12000))
                throw new AssertionError("recovery "+app.phase+" after "+(now()-t)+" ms, old="+child+" tick="+sent);
            recovery.add(now()-t);
            long lost=unobserved();
            if(lost<0||lost>Math.max(0,before)||lost>previousDown||app.usage.missing(java.time.LocalDate.now(),true).isEmpty())errors++;
            lab.log("SOAK_INTERRUPTED "+sent+" lastDown="+previousDown+" unobserved="+lost);
            tail+=Math.max(0,lost);
        }else{
            lab.serial(()->app.service.networkChanged());
            if(lab.recovered(old))launch.add(now()-t);
            else{pending=old;pendingStart=t;}
            deltaBefore+=Math.max(0,before);
            deltaAfter+=Math.abs(unobserved());
        }
        if(old.alive()||new File("/proc/"+child).exists())orphan++;
        previousDown=previousUp=0;cycles++;
    }
    void run(int seconds)throws Exception{
        if(seconds<60||seconds>86400||!"ranchu".equals(Build.HARDWARE))throw new AssertionError("emulator only");
        lab.stop();
        Store.State before=app.state;
        try{
            lab.call("set/0");
            Profile p=lab.profile("Mixed","proxy-providers:\n  Feed: {type: http, proxy: DIRECT, url: '"+lab.origin+"dynamic', interval: 86400}\n"+
                "proxy-groups:\n  - {name: Main, type: select, proxies: [DIRECT], use: [Feed], filter: '^(A|B)$'}\n"+
                "rules: ['MATCH,Main']\n");
            lab.install(p);
            ledgerStart=total();start=now();
            lab.start();launch.add(now()-start);
            String a=MobileRegression.key(app.index(),"A"),b=MobileRegression.key(app.index(),"B");
            lab.serial(()->{app.choose("Main",b);app.choose("GLOBAL","Main");app.mode("global");});
            long next=now();
            int phase=seconds>=600?300:30;
            for(int i=0;i<seconds;i++){
                long pause=next-now();
                if(pause>0)Thread.sleep(pause);else if(pause< -1000)late++;
                next=Math.max(next+1000,now()+100);
                if(i%phase==0)lab.log("SOAK_UI "+i+" "+(i/phase%2==0?"F":"B"));
                int step=i%30;
                long back=0;
                try{
                    switch(step){
                        case 3:
                            try{lab.update(3);errors++;}
                            catch(IOException expected){failures++;}
                            finally{lab.call("set/0");}
                            break;
                        case 5:lab.update(4);lab.call("set/0");break;
                        case 8:if(lab.update(1))errors++;break;
                        case 11:back=now();lab.update(0);break;
                        case 12:lab.serial(()->app.mode("rule"));break;
                        case 13:lab.serial(()->app.mode("global"));break;
                        case 15:lab.serial(()->app.choose("Main",a));break;
                        case 17:lab.serial(()->app.choose("Main",b));break;
                        case 25:restart((i/30)%5==4);break;
                    }
                    String path="vpn/soak-"+i;
                    String result=lab.call(path);sent++;
                    if("DIRECT".equals(result)){leaked++;lab.log("SOAK_DIRECT "+i);}
                    if("verified 18901".equals(result))viaA++;
                    if("verified 18902".equals(result))viaB++;
                    if("BLOCKED".equals(result))blocked++;
                    String expected=step==15||step==16?"verified 18901":"verified 18902";
                    if(!result.equals(expected)&&!result.equals("DIRECT"))miss(i,path,result,expected);
                    if(back!=0&&expected.equals(result))restored.add(now()-back);
                    if(i%6==0){
                        String received=lab.call(path+"/payload");
                        if("1048576".equals(received))body+=1048576;
                        else{errors++;lab.log("SOAK_MISS "+i+" payload="+received+" "+lab.call("last-issue"));}
                    }
                    finishPending(i);
                    sample(app.connected);
                    if(app.screen==null)bg++;else fg++;
                    if(i%5==0){
                        String pid=""+pid(app.connected);
                        peak=Math.max(peak,MobileRegression.memory("self"));
                        childPeak=Math.max(childPeak,MobileRegression.memory(pid));
                        handlePeak=Math.max(handlePeak,handles("self"));
                        childHandles=Math.max(childHandles,handles(pid));
                    }
                }catch(Exception problem){
                    lab.log("SOAK_ERROR "+i+" "+problem.getClass().getSimpleName());
                    if(++errors>12)throw problem;
                    finishPending(i);
                }
                if(step==29){receipts(i-29);report("SOAK_TICK");}
                if(i==3599&&seconds>3600){
                    long untilHour=3600000L-(now()-start);
                    if(untilHour>0)Thread.sleep(untilHour);
                    report("SOAK_HOUR");
                }
            }
            long left=seconds*1000L-(now()-start);
            if(left>0)Thread.sleep(left);
            int last=pid(app.connected);sample(app.connected);
            report("SOAK_LAST");
            lab.stop();
            if(new File("/proc/"+last).exists())orphan++;
            lab.serial(()->app.save(before));
            report("SOAK_DONE");
        }finally{lab.stop();if(app.state!=before)lab.serial(()->app.save(before));lab.releaseFixtures(before);}
    }
}
