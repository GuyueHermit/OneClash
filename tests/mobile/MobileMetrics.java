package app.oneclash;

import android.os.SystemClock;
import android.view.*;
import android.widget.TextView;
import java.util.concurrent.*;
import java.util.*;
import java.time.LocalDate;
import org.json.*;
import static app.oneclash.Util.*;
import static app.oneclash.Benchmark.MIB;

final class MobileMetrics {
    final MobileRegression lab;
    final OneClash app;
    MobileMetrics(MobileRegression suite){lab=suite;app=lab.app;}
    Benchmark plan(List<String> names,String path,String target,long pool,boolean single)throws Exception{
        return new Benchmark(names,lab.origin+path,lab.origin+target,MIB,pool,300,single);
    }
    Benchmark.Report run(Benchmark plan)throws Exception{
        app.benchmark(app.state.active(),plan);
        if(!lab.waitFor(()->!app.testing,18000)||app.results==null||!app.results.end)
            throw new AssertionError("measurement "+(app.results==null?"incomplete":app.results.summary()));
        return app.results;
    }
    static View find(View current,String text){
        if(current instanceof TextView&&((TextView)current).getText().toString().contains(text))return current;
        if(current instanceof ViewGroup){
            ViewGroup group=(ViewGroup)current;
            for(int i=0;i<group.getChildCount();i++){
                View match=find(group.getChildAt(i),text);
                if(match!=null)return match;
            }
        }
        return null;
    }
    static boolean click(View view,String text){
        View match=find(view,text);return match!=null&&match.performClick();
    }
    static View dialog(MainActivity screen){return screen.dialogs.visible.getWindow().getDecorView();}
    void controls(MainActivity screen)throws Exception{
        FutureTask<Boolean> trial=new FutureTask<>(()->{
            try{
                screen.go(1);screen.openGroup("Main",false);
                boolean button=find(screen.root,"测延迟")!=null&&click(screen.root,"更多测速")&&
                    find(dialog(screen),"下载测速")!=null&&click(dialog(screen),"综合测速");
                if(!button)return false;
                View form=dialog(screen);
                lab.check(find(form,"2 项")!=null&&find(form,"预计最多 10 MiB")!=null&&find(form,"移动网络")!=null&&
                    find(form,"单节点 1–32")!=null&&find(form,"全批 1–128")!=null&&find(form,"开始测速")!=null&&
                    click(form,"取消")&&!app.testing,"native benchmark consent, estimate, warning and cancel without traffic");
                screen.go(0);
                long before=app.usage.read(LocalDate.now(),true).total.sum();
                if(!click(screen.root,"流量统计"))return false;
                lab.check(find(dialog(screen),"今日")!=null&&click(dialog(screen),"本月")&&click(dialog(screen),"按应用 · 不可用")&&
                    find(dialog(screen),"未启用应用识别")!=null&&find(dialog(screen),"100.0%")==null&&find(dialog(screen),"每月流量提醒")!=null&&
                    click(dialog(screen),"清零本机统计")&&click(dialog(screen),"取消")&&
                    before>0&&app.usage.read(LocalDate.now(),true).total.sum()>=before,
                    "native usage periods, no artificial app ranking, optional alert and cancel reset");
                return !app.testing;
            }finally{screen.dialogs.dismiss();screen.go(0);}
        });
        screen.runOnUiThread(trial);
        lab.check(trial.get(8,TimeUnit.SECONDS),"native metrics are reachable from the current Android activity");
    }
    void measure(String one,String two)throws Exception{
        Engine online=app.connected;int[] before;
        List<String> nodes=Arrays.asList(one,two,"HK");
        for(int n=0;n<nodes.size();n++){
            String key=nodes.get(n);
            before=lab.counts();
            Benchmark.Report single=run(plan(Collections.singletonList(key),"paced-payload","delay",MIB,true));
            int[] after=lab.counts();
            boolean exact=single.rows.size()==1&&key.equals(single.rows.get(0).optString("Name"))&&
                "ok".equals(single.rows.get(0).optString("Status"))&&single.used==MIB;
            for(int i=0;i<3;i++)exact&=(after[i]-before[i])==(i==n?1:0);
            lab.check(exact,"P1-02 download "+key+" "+Arrays.toString(before)+" -> "+Arrays.toString(after));
        }
        before=lab.counts();
        Benchmark.Report batch=run(plan(nodes,"paced-payload","delay",MIB+MIB/2,false));
        int[] after=lab.counts();
        boolean complete=batch.rows.size()==2&&batch.skipped==1&&batch.used==1572864&&
            after[0]>before[0]&&after[1]>before[1]&&after[2]==before[2];
        for(JSONObject row:batch.rows){
            JSONObject idle=row.getJSONObject("Idle"),loaded=row.getJSONObject("Loaded");
            complete&=idle.getInt("Valid")==3&&loaded.getInt("Valid")>=2&&!idle.isNull("Jitter")&&!row.isNull("Delta")&&
                row.getDouble("Elapsed")>=1000&&Math.abs(row.getDouble("Mbps")-8.388608*row.getDouble("MiBs"))<0.01;
        }
        lab.check(complete,"composite concurrent budget used="+batch.used+" skipped="+batch.skipped+" rows="+batch.rows);
        List<String> name=Collections.singletonList(one);
        JSONObject shortRow=run(plan(name,"short","slow",MIB,false)).rows.get(0);
        lab.check("short".equals(shortRow.optString("Status"))&&shortRow.isNull("Mbps")&&
            shortRow.getJSONObject("Idle").getInt("Timeouts")==3,"short response and timed-out samples");
        JSONObject redirect=run(plan(name,"redirect","delay",MIB,true)).rows.get(0);
        lab.check("HTTP 302".equals(redirect.getString("Status"))&&redirect.getInt("Bytes")==0,"no redirects or fabricated throughput");
        app.benchmark(app.state.active(),plan(name,"hold","delay",MIB,true));
        Thread.sleep(650);long begin=SystemClock.elapsedRealtime();app.cancelMeasurements();
        lab.check(lab.waitFor(()->!app.testing,1800)&&app.results!=null&&!app.results.end&&app.results.rows.isEmpty(),
            "cancel isolated probe ms="+(SystemClock.elapsedRealtime()-begin));
        lab.check(run(plan(name,"short","delay",MIB,true)).rows.size()==1&&online==app.connected&&
            two.equals(app.index().selected("global"))&&"verified 18902".equals(lab.call("vpn/after-cancel")),
            "immediate retry keeps live VPN and manual selection");
    }
    void missing(String two)throws Exception{
        int[] before=lab.counts();boolean rejected=false;
        try{run(plan(Collections.singletonList(two),"short","delay",MIB,true));}catch(Problem e){rejected=true;}
        lab.check(rejected&&Arrays.equals(lab.counts(),before),"P1-02 no download to a different homonym after source removal");
    }
    String paced(String name)throws Exception{
        FutureTask<String> response=new FutureTask<>(()->lab.call("vpn/"+name+"/paced-payload"));
        new Thread(response,"test-usage").start();
        while(!response.isDone()){
            lab.serial(()->app.settle(app.connected));Thread.sleep(100);
        }
        lab.serial(()->app.settle(app.connected));
        return response.get();
    }
    void live(String one,String two)throws Exception{
        lab.serial(()->app.configureUsage(0,true));
        long down=app.connected.stats().getLong("downloadTotal");
        String a=paced("source-two");
        long first=app.connected.stats().getLong("downloadTotal")-down;
        lab.serial(()->app.choose("M",one));
        String b=paced("source-one");
        long second=app.connected.stats().getLong("downloadTotal");
        lab.serial(()->{app.choose("M",two);app.settle(app.connected);app.settle(app.connected);app.flushUsage(true);});
        Usage.Period result=new Usage(app.store).read(LocalDate.now(),false);
        long real=first+second+app.connected.stats().getLong("downloadTotal");
        boolean hitOne=false,hitTwo=false;
        for(Map.Entry<String,Usage.Amount> r:result.nodes.entrySet()){
            if(r.getKey().startsWith(one)&&r.getValue().down>=32768)hitOne=true;
            if(r.getKey().startsWith(two)&&r.getValue().down>=32768)hitTwo=true;
        }
        lab.check("1048576".equals(a)&&a.equals(b)&&hitOne&&hitTwo&&result.total.down==real,
            "active VPN bytes by provider plus unobserved tails, repeated poll ledger="+result.total.down+" core="+real+" nodes="+result.nodes.keySet());
        lab.serial(()->{app.configureUsage(0,true);app.settle(app.connected);});
        lab.check(app.usage.read(LocalDate.now(),true).total.sum()==0,"no pre-clear bytes reimported");
    }
    static JSONObject sample(String alias,long d,long u){
        return object("downloadTotal",d,"uploadTotal",u,"connections",new JSONArray().put(object("id","row","start","start",
            "chains",new JSONArray().put(alias),"providerChains",new JSONArray().put("Feed"),"download",d,"upload",u)));
    }
    static JSONObject flow(String id,String node,long down,long up){
        return object("id",id,"start","t","chains",new JSONArray().put(node),"download",down,"upload",up);
    }
    static void expect(Usage.Period period,String prefix,long down,long up){
        for(Map.Entry<String,Usage.Amount> row:period.nodes.entrySet())if(row.getKey().startsWith(prefix)){
            if(row.getValue().down==down&&row.getValue().up==up)return;
        }
        throw new AssertionError("usage "+prefix+" expected "+down+"/"+up);
    }
    static void churn(Usage ledger){
        Config.Index index=new Config.Index();
        for(String name:Arrays.asList("Short","Keep"))
            index.nodes.put(name,new Config.Node(name,"socks5",null,null,false));
        LocalDate date=LocalDate.of(2026,7,30);
        Usage.Meter child=new Usage.Meter(index);
        for(int i=1;i<=8194;i++){
            JSONArray rows=new JSONArray().put(flow("s"+i,"Short",3,1)).put(flow("k","Keep",2*i,i));
            JSONObject sample=object("downloadTotal",6*i,"uploadTotal",2*i,"connections",rows);
            ledger.observe(child,"p",sample,date);
            if(i==1||i>=8190){
                ledger.observe(child,"p",sample,date);
                Usage.Period period=ledger.read(date,false);
                expect(period,"Short · ",3*i,i);expect(period,"Keep · ",2*i,i);expect(period,Usage.UNKNOWN,i,0);
                if(period.total.down!=6*i||period.total.up!=2*i)throw new AssertionError("usage total "+i);
            }
        }
        JSONObject next=object("downloadTotal",4,"uploadTotal",2,"connections",new JSONArray().put(flow("k","Keep",4,2)));
        ledger.observe(new Usage.Meter(index),"p",next,date);
        ledger.observe(child,"p",object("downloadTotal",99999,"uploadTotal",99999),date);
        Usage.Period period=ledger.read(date,false);
        expect(period,"Keep · ",2*8194+4,8194+2);
        if(period.total.sum()!=8*8194+6)throw new AssertionError("usage across engines");
    }
    void calendar()throws Exception{
        Usage ledger=app.usage;ledger.configure(0,true);
        churn(ledger);ledger.configure(0,true);
        LocalDate july=LocalDate.of(2026,7,31),august=july.plusDays(1);
        Object child=new Object();
        ledger.observe(child,"profile",sample("HK",100,20),july);
        ledger.observe(child,"profile",sample("HK",100,20),july);
        ledger.observe(child,"profile",sample("HK",250,30),august);
        ledger.observe(child,"profile",sample("HK",100,20),july);
        ledger.observe(child,"profile",sample("HK",260,30),july);
        ledger.observe(child,"profile",sample("HK",300,30),august);
        lab.check(ledger.read(july,true).total.sum()==130&&ledger.read(august,false).total.sum()==200,
            "midnight, month, sleep, local date reversal and stale sample");
        Object next=new Object();
        ledger.observe(next,"other",sample("https://secret.invalid/hidden",10,2),august);
        ledger.flush(true);
        String persisted=app.store.openUsage().toString();
        lab.check(!persisted.contains("secret")&&!persisted.contains("profile")&&!persisted.contains("hidden")&&
            new Usage(app.store).read(august,true).total.sum()==212,"encrypted aggregate excludes addresses and profile IDs");
        ledger.configure(1,true);
        boolean first=ledger.observe(next,"other",sample("HK",MIB+10,2),august);
        boolean again=ledger.observe(next,"other",sample("HK",MIB+11,2),august);
        ledger.flush(false);
        Usage loaded=new Usage(app.store);
        lab.check(first&&!again&&!loaded.observe(new Object(),"other",sample("HK",MIB,0),august),"monthly reminder survives restart");
        ledger.configure(0,false);
        lab.check(!ledger.observe(next,"other",sample("HK",MIB*3,0),august.plusMonths(1))&&
            new Usage(app.store).read(august.plusMonths(1),true).total.sum()==0,
            "disabled alert and simulated loss of an unflushed tail");
        ledger.configure(0,true);
    }
}
