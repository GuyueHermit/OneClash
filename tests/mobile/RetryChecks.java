package app.oneclash;

import android.widget.TextView;
import java.util.*;
import static app.oneclash.UiSamples.*;
import static app.oneclash.UiChecks.check;

// Use real download confirmations and count the HTTP requests at three local proxies.
final class RetryChecks extends SceneDriver {
    final MobileRegression lab;
    RetryChecks(MainActivity initial){super(initial);lab=new MobileRegression(a,app);}
    void start(){
        new Thread(()->{
            try{exercise();log("READY check-retry");}
            catch(Throwable e){android.util.Log.e(TAG,"FAILED check-retry",e);}
        },"OneClash-check-retry").start();
    }
    Profile sample(boolean mixed)throws Exception{
        Profile p=lab.profile("original","proxies:\n"+
            "  - {name: Good, type: http, server: 127.0.0.1, port: 18901}\n"+
            "  - {name: Old, type: http, server: 127.0.0.1, port: 18902}\n"+
            (mixed?"  - {name: Keep, type: http, server: 127.0.0.1, port: 18903}\n":"")+
            "proxy-groups:\n  - {name: Main, type: select, proxies: [Good, Old]}\nrules: ['MATCH,Main']\n");
        p.url=lab.origin+"fixed";
        lab.install(p);
        List<String> keys=new ArrayList<>(Arrays.asList("Good","Old"));if(mixed)keys.add("Keep");
        app.benchmark(p,new Benchmark(keys,lab.origin+(mixed?"partial/payload":"retry/payload"),app.state.test,Benchmark.MIB,3*Benchmark.MIB,800,true));
        check(lab.waitFor(()->!app.testing,36000),"A02 wait for download timeout");
        Benchmark.Report report=app.lastReport();
        check(report!=null&&report.completed("Good")&&report.retry().equals(keys.subList(1,keys.size())),
            "A02 need one success and controlled errors "+(report==null?(app.results==null?app.error:app.results.outcome):report.retry()));
        if(!mixed)check("timeout".equals(report.byName.get("Old").optString("Status")),"A02 real timeout");
        return p;
    }
    void update(Profile p,String old,String replacement)throws Exception{
        Profile next=new Profile(p);next.title="changed";next.body=p.body.replace(old,replacement);
        next.index=Config.index(next);lab.install(next);
    }
    boolean has(String label){
        return all(dialog(a),TextView.class).stream().anyMatch(t->t.getText().toString().contains(label));
    }
    final String action="仅重测未完成项 · ";
    void preview(Benchmark.Report report,String only){
        a.dialogs.report(report,0);
        tap(dialog(a),action+"1");
        check(has(only)&&has("预计最多")&&has("开始测速"),"A02 reconfirm "+only);
    }
    void exercise()throws Exception{
        Profile p=sample(false);
        Benchmark.Report report=app.lastReport();
        update(p,"18902","18903");
        int[] before=lab.counts();boolean[] blocked={false};
        ui(()->{
            a.dialogs.report(report,0);
            check(report==app.lastReport()&&has("历史"),"A02 keep history");
            blocked[0]=!has(action)&&has("重新选择");
            if(has(action)){tap(dialog(a),action+"1");if(has("开始测速"))tap(dialog(a),"开始测速");}
        });
        waitFor(()->!app.testing,"replacement");
        int sent=lab.counts()[2]-before[2];
        check(blocked[0]&&sent==0,"A02 same name and kind, replacement requests="+sent);
        log("PASS A02 changed endpoint excluded, replacement requests="+sent);
        update(p,"Old, type: http","Old, type: socks5");
        ui(()->{a.dialogs.report(report,0);check(!has(action)&&has("重新选择"),"A02 changed protocol");});
        update(p,"18902","18902");
        ui(()->{preview(report,"Old");a.dialogs.dismiss();});
        app.networkBoundary("test");
        ui(()->preview(report,"Old"));
        update(p,"18902","18903");
        int[] prior=lab.counts();long ticket=app.measurementNumber;
        ui(()->{tap(dialog(a),"开始测速");a.dialogs.dismiss();});
        check(ticket==app.measurementNumber&&Arrays.equals(prior,lab.counts()),"A02 stale confirmation");
        log("PASS A02 protocol, title, network, change during confirmation");
        Profile mixed=sample(true);Benchmark.Report both=app.lastReport();
        update(mixed,"18902","18901");
        int[] initial=lab.counts();
        ui(()->{preview(both,"Keep");check(has("来源")&&has("跳过"),"A02 explain excluded origin");});
        check(Arrays.equals(initial,lab.counts())&&!app.testing,"A02 no transfer before budget confirmation");
        ui(()->tap(dialog(a),"开始测速"));
        waitFor(()->!app.testing,"partial retry");
        int[] after=lab.counts();
        check(after[0]==initial[0]&&after[1]==initial[1]&&after[2]==initial[2]+1,"A02 retry only Keep "+Arrays.toString(after));
        log("PASS A02 mixed retry kept 1, skipped 1, replacement requests=0");
    }
}
