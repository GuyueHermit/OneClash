package app.oneclash;

import android.text.*;
import android.view.*;
import android.widget.*;
import java.time.LocalDate;
import java.util.*;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicInteger;
import org.json.*;
import static app.oneclash.UiSamples.*;
import static app.oneclash.UiChecks.check;
import static app.oneclash.Util.*;

final class DataChecks extends SceneDriver {
    DataChecks(MainActivity a){super(a);}
    void start(){
        new Thread(()->{
            try{axis();flows();logs();ledger();log("READY check-data");}
            catch(Throwable e){android.util.Log.e(TAG,"FAILED check-data",e);}
        },"OneClash-data").start();
    }
    void axis(){
        TrafficWindow chart=new TrafficWindow();long t=5000;
        for(int i=0;i<60;i++,t+=1200)chart.append(t,0,500);
        long now=t-1200;
        List<TrafficWindow.Point> points=chart.visible(now);
        check(points.size()==51&&points.get(0).fraction(now)==0&&points.get(50).fraction(now)==1,
            "F05 trim 70.8 seconds to 60 seconds, both boundaries inclusive");
        chart.append(now+1000,0,0);chart.append(now+4000,0,15);
        points=chart.visible(now+4000);
        int i=points.size()-1;
        check(points.get(i-1).down==0&&points.get(i-1).follows(points.get(i-2))&&
            !points.get(i).follows(points.get(i-1))&&Math.abs(points.get(i-1).fraction(now+4000)-.95)<.0001&&
            chart.visible(now+65000).isEmpty(),"F05 real zero, proportional spacing, three-second gap and long sleep");
    }
    boolean text(String value){
        return all(dialog(a),TextView.class).stream().anyMatch(t->t.getText().toString().contains(value));
    }
    void flows()throws Exception{
        Engine before=app.connected;
        FlowPanel.Visit visit=new FlowPanel.Visit(app);
        ui(()->{
            FlowPanel.open(a.dialogs,visit);
            EditText input=dialog(a).findViewWithTag("flows.search");input.setText("missing.example");
        });
        CountDownLatch release=new CountDownLatch(1);
        AtomicInteger reads=new AtomicInteger();
        ui(()->{
            FlowSnapshot.Reader injected=engine->{
                reads.incrementAndGet();release.await(3,TimeUnit.SECONDS);
                return object("connections",new JSONArray().put(object("id","seen","start","2026-01-01T01:00:00Z",
                    "metadata",object("host","missing.example","destinationPort","80"))));
            };
            visit.refresh(app,injected);visit.refresh(app,injected);
        });
        release.countDown();
        waitFor(()->!visit.loading&&dialog(a).findViewWithTag("flows.item.seen")!=null,"flow refresh");
        check(reads.get()==1&&visit.filter.equals("missing.example"),"F03 one post-click read, preserved filter and first new matching row");
        long prior=visit.sample.time;
        waitFor(()->app.flowsAt>prior,"background sample after visible result");
        ui(()->visit.refresh(app,e->{throw new java.io.IOException();}));
        waitFor(()->!visit.loading&&visit.sample.failed,"flow error");
        ui(()->{
            check(visit.sample.time==prior&&dialog(a).findViewWithTag("flows.item.seen")!=null&&text("运行诊断")&&text("读取失败")&&app.connected==before,
                "F03 failed refresh retains timestamp, data and diagnostics");
            tap(dialog(a),"刷新列表");
        });
        waitFor(()->!visit.loading&&visit.sample.time>prior&&!visit.sample.failed,"real controller read");
        check(visit.filter.equals("missing.example")&&visit.sample.current(app),"F03 explicit refresh samples the real session");
        app.onControl(()->app.service.networkChanged());
        waitFor(()->app.online()&&app.connected!=before,"controlled session replacement");
        ui(()->{
            a.tick();
            check(!visit.sample.current(app)&&text("会话已更换"),"F03 session change invalidates old row controls");
            tap(dialog(a),"刷新列表");
        });
        waitFor(()->visit.sample.current(app),"new session");
        ui(()->a.dialogs.dismiss());
        app.service.requestStop();waitFor(()->app.service==null&&app.connected==null,"stop test VPN");
        app.onControl(()->{});
        check(app.usage.missing(LocalDate.now(),true).isEmpty(),"F08 normal restart and final read leave no artificial gap");
    }
    TextView lines(){return dialog(a).findViewWithTag("logs.lines");}
    void logs()throws Exception{
        for(int i=0;i<175;i++)app.record("test-log-"+i);
        ui(()->{
            a.dialogs.logs();EditText query=dialog(a).findViewWithTag("logs.search");query.setText("test-log");
            String old=lines().getText().toString();int start=old.indexOf("test-log-151");
            Selection.setSelection((Spannable)lines().getText(),start,start+12);
            for(int i=175;i<180;i++)app.record("test-log-"+i);
            a.tick();
            check(text("新增 5 条")&&old.contentEquals(lines().getText()),"F04 reading snapshot remains stable while five entries arrive");
            tap(dialog(a),"刷新日志");
            check(text("test-log-179")&&lines().getSelectionStart()==lines().getText().toString().indexOf("test-log-151"),
                "F04 refreshed text retains the selection on the original entry");
        });
        rotated();
        ui(()->{
            check(lines().getSelectionStart()==lines().getText().toString().indexOf("test-log-151")&&
                ((EditText)dialog(a).findViewWithTag("logs.search")).getText().toString().equals("test-log"),
                "F04 rotation retains query, selected range and journal");
            EditText search=dialog(a).findViewWithTag("logs.search");search.setText("next-log");
            check(text("没有匹配"),"F04 empty filtered state");
            for(int i=0;i<185;i++)app.record("next-log-"+i);
            a.tick();tap(dialog(a),"刷新日志");
            check(text("next-log-184")&&!text("next-log-0")&&text("180 / 180"),"F04 journal rollover and fresh match");
            a.dialogs.dismiss();
        });
    }
    void ledger()throws Exception{
        LocalDate now=LocalDate.now();
        Usage ledger=app.usage;ledger.configure(1,true);
        ui(()->{a.go(0);FeedbackScreen.enter(a);});
        Object child=new Object();
        check(ledger.observe(child,"test",MobileMetrics.sample("N",Benchmark.MIB,0),now),"F07 one threshold crossing");
        app.change();ledger.flush(false);
        ui(()->{
            a.tick();
            check(a.root.findViewWithTag("usage.due")==null&&
                all(a.root,TextView.class).stream().anyMatch(v->v.getText().toString().contains("待查看")),
                "F07 generic masked reminder contains no amount");
        });
        Usage loaded=new Usage(app.store);app.usage=loaded;
        check(loaded.reminder()!=null&&loaded.reached(now),"F07 unread month persists across process recreation");
        ui(()->{
            FeedbackScreen.leave(a);
            check(a.root.findViewWithTag("usage.due")!=null,"F07 unmask exposes one pending reminder");
            a.root.findViewWithTag("usage.read").performClick();
        });
        loaded.flush(true);
        Usage after=new Usage(app.store);
        check(after.reminder()==null&&after.reached(now)&&!after.observe(new Object(),"test",MobileMetrics.sample("N",Benchmark.MIB,0),now),
            "F07 acknowledgement persists and cannot re-fire this month");
        check(after.observe(new Object(),"test",MobileMetrics.sample("N",Benchmark.MIB,0),now.plusMonths(1)),
            "F07 the following month can alert again");
        after.configure(0,true);after.begin();
        after.observe(child,"test",MobileMetrics.sample("N",246,0),now);after.flush(true);
        Usage recovered=new Usage(app.store);
        check(recovered.missing(now,false).contains("采样")&&recovered.read(now,true).total.sum()==246,
            "F08 unfinished ledger interval persists last successful sample without extrapolation");
        recovered.flush(true);
        Usage repeated=new Usage(app.store);
        check(repeated.read(now,false).total.sum()==246&&repeated.missing(now,true).contains("不完整"),
            "F08 repeated reopening never double-counts");
        repeated.configure(0,true);
    }
}
