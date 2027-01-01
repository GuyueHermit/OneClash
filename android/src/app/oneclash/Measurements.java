package app.oneclash;

import java.util.*;
import java.util.concurrent.*;
import java.io.InterruptedIOException;
import org.json.*;
import static app.oneclash.Util.*;
import static app.oneclash.LatencyBatch.Status;

// State commits use the application monitor. All network, process startup,
// stream reads and joins stay on the dedicated measurement executor.
final class Measurements {
    private final OneClash app;
    private final Map<String,Benchmark.Report> valid=new HashMap<>(),attempts=new HashMap<>();
    private volatile long network;
    private volatile NetworkPath family=NetworkPath.UNKNOWN;
    Measurements(OneClash app){this.app=app;}
    Benchmark.Report lastValid(){return valid.get(app.state.activeId);}
    Benchmark.Report lastAttempt(){return attempts.get(app.state.activeId);}
    void changedPath(){
        for(Benchmark.Report report:attempts.values())report.networkChanged=true;
        for(Benchmark.Report report:valid.values())report.networkChanged=true;
        family=NetworkPath.UNKNOWN;network=0;
    }
    void changedConditions(){
        Benchmark.Report prior=lastValid(),recent=lastAttempt();
        if(prior!=null)prior.conditionsChanged=true;
        if(recent!=null)recent.conditionsChanged=true;
    }
    void retire(Store.State old,Store.State next){
        for(Profile prior:old.profiles){
            Profile replaced=next.profile(prior.id);
            if(replaced==null||!replaced.url.equals(prior.url)){
                valid.remove(prior.id);attempts.remove(prior.id);
            }
        }
    }
    void observeNetwork(){
        long now=NetworkPath.underlay(app);NetworkPath type=NetworkPath.detect(app);
        synchronized(app){
            if(now!=0&&network!=0&&network!=now||type!=NetworkPath.UNKNOWN&&family!=NetworkPath.UNKNOWN&&family!=type)
                app.networkBoundary("网络已切换");
            if(now!=0)network=now;
            if(type!=NetworkPath.UNKNOWN)family=type;
        }
    }
    private Engine.Probe begin(int size,boolean preview,String progress){
        Engine.Probe job=new Engine.Probe(preview);
        app.measurement=job;app.measurementNumber++;
        app.total=size;app.tested=0;app.benchmarkProgress=progress;app.testing=true;app.change();
        return job;
    }
    private void end(Engine.Probe job){
        if(app.measurement!=job)return;
        if(app.pendingParameters)app.renewSamples();
        app.benchmarkProgress="";app.measurement=null;app.testing=false;app.change();
    }
    private void guard(Engine.Probe job,MeasurementScope scope)throws InterruptedIOException{
        job.check();
        if(app.measurement!=job||!scope.current(app))throw new InterruptedIOException();
    }
    void start(Profile subject,Benchmark plan)throws Problem{
        if(app.testing)throw new Problem("已有测速任务正在进行");
        Store.State snapshot=app.state;Profile p=snapshot.active();
        if(p==null||!p.sameSource(subject)||!p.rules.equals(subject.rules)||!app.working.isEmpty()||app.index()==null)
            throw new Problem("订阅已变化，请重新选择节点");
        for(String key:plan.names){
            Config.Node node=app.index().nodes.get(key);
            if(node==null||node.group||Config.BUILT_INS.contains(key)||app.index().directAlias(key))
                throw new Problem("测速节点已变化，请重新选择");
        }
        Benchmark.Report report=new Benchmark.Report(p.id,plan);report.coreLabel=Mihomo.label(app);
        report.scope=new MeasurementScope(app,plan.names);report.online=app.online();
        Engine.Probe job=begin(plan.names.size(),false,Benchmark.binary(0));
        app.measurements.execute(()->download(snapshot,p,job,report));
    }
    private void download(Store.State snapshot,Profile profile,Engine.Probe job,Benchmark.Report report){
        Benchmark plan=report.plan;
        try{
            observeNetwork();job.check();
            try(Engine probe=Engine.start(app,profile,snapshot,null,job)){
                observeNetwork();
                MeasurementScope scope=app.probeScope(report.scope,job,probe,plan.names);
                report.scope=scope;report.path=probe.path;
                Map<String,String> guards=scope.guards(app,probe.index,plan.names);
                guard(job,scope);
                report.dispatched=true;
                probe.run(plan,job,guards,frame->{
                    observeNetwork();
                    synchronized(app){
                        if(app.measurement!=job)throw new InterruptedIOException();
                        // Account the complete frame once even if a directory
                        // changed in transit. An invalid row is history only.
                        report.accept(frame);
                        JSONObject row=frame.optJSONObject("Item");
                        if(row!=null){
                            String key=row.getString("Name");
                            if(!scope.matches(app,key)||!scope.sameMember(probe.index,key)||
                                "missing".equals(row.optString("Status")))report.invalid.add(key);
                        }
                        app.tested=report.rows.size();app.benchmarkProgress=Benchmark.binary(report.used);
                        guard(job,scope);
                    }
                    app.tick();
                });
                report.outcome="测速完成";
            }
        }catch(Exception failure){report.outcome=problem(failure);}
        finally{
            synchronized(app){
                Profile current=app.state.profile(profile.id);
                if(app.measurement==job&&current!=null&&current.url.equals(profile.url)){
                    if(job.stopped()&&!report.end)report.outcome=job.reason;
                    report.networkChanged=report.scope.path!=app.pathRevision;
                    report.conditionsChanged=app.pendingParameters||report.scope.revision!=app.measurementRevision;
                    attempts.put(profile.id,report);
                    if(report.valid())valid.put(profile.id,report);
                    if(profile.id.equals(app.state.activeId)){
                        app.results=report;
                        app.notice(report.outcome+" · 已计 "+Benchmark.binary(report.used)+"，可查看结果");
                    }
                }
                end(job);
            }
        }
    }
    void start(List<String> names,boolean preview){
        if(app.testing||app.state.active()==null||!app.working.isEmpty())return;
        Store.State snapshot=app.state;Profile p=snapshot.active();
        List<String> requests=new ArrayList<>(new LinkedHashSet<>(names));
        MeasurementScope request=new MeasurementScope(app,requests);
        Engine.Probe job=begin(requests.size(),preview,"");
        boolean online=app.online();
        app.measurements.execute(()->latency(snapshot,p,job,request,requests,online));
    }
    static final class Sample {
        final String name;final Status status;final Integer value;
        Sample(String name,Status status,Integer value){this.name=name;this.status=status;this.value=value;}
    }
    private Sample ping(Engine probe,Engine.Probe job,MeasurementScope scope,String name,String target)throws Exception{
        guard(job,scope);
        if(!probe.index.nodes.containsKey(name))return new Sample(name,Status.MISSING,null);
        if(!scope.sameMember(probe.index,name)||!scope.matches(app,name))return new Sample(name,Status.STALE,null);
        int ms=probe.delay(name,target);
        if(!probe.unchanged(name))return new Sample(name,Status.STALE,ms);
        return new Sample(name,ms>0?Status.OK:ms<0?Status.TIMEOUT:Status.FAILED,ms);
    }
    private void latency(Store.State snapshot,Profile p,Engine.Probe job,MeasurementScope request,List<String> requests,boolean online){
        ExecutorService pool=Executors.newFixedThreadPool(5);
        LatencyBatch report=new LatencyBatch(request,requests,snapshot.test,online);
        try{
            observeNetwork();job.check();
            try(Engine probe=Engine.start(app,p,snapshot,null,job)){
                observeNetwork();
                MeasurementScope scope=app.probeScope(request,job,probe,requests);
                if(job.preview){
                    app.attention.resolve(Attention.Source.MEASURE);
                    if(app.service==null&&!app.pendingStart())app.notice("已读取代理集合");
                    return;
                }
                report=new LatencyBatch(scope,requests,snapshot.test,online);
                CompletionService<Sample> done=new ExecutorCompletionService<>(pool);
                int sent=0;
                while(sent<Math.min(5,requests.size())){
                    String name=requests.get(sent++);done.submit(()->ping(probe,job,scope,name,snapshot.test));
                }
                for(int i=0;i<requests.size();i++){
                    guard(job,scope);
                    Future<Sample> ready;
                    while((ready=done.poll(180,TimeUnit.MILLISECONDS))==null)guard(job,scope);
                    Sample row=ready.get();
                    if(i==requests.size()-1)observeNetwork();
                    synchronized(app){
                        guard(job,scope);
                        Status outcome=row.status;
                        if(outcome!=Status.STALE&&row.value!=null&&!app.acceptDelay(scope,row.name,row.value))outcome=Status.STALE;
                        report.finish(row.name,outcome,row.value);app.tested++;
                    }
                    app.tick();
                    if(sent<requests.size()){
                        String name=requests.get(sent++);done.submit(()->ping(probe,job,scope,name,snapshot.test));
                    }
                }
                if(!job.stopped())app.attention.resolve(Attention.Source.MEASURE);
            }
        }catch(Exception e){
            if(!job.stopped()){
                report.reason=problem(e);
                app.attention.show(Attention.Source.MEASURE,report.reason);
            }
        }finally{
            pool.shutdownNow();
            try{pool.awaitTermination(1200,TimeUnit.MILLISECONDS);}catch(InterruptedException ex){Thread.currentThread().interrupt();}
            synchronized(app){
                if(app.measurement==job&&!job.preview&&p.id.equals(app.state.activeId)&&p.url.equals(app.state.active().url)){
                    if(job.stopped())report.reason=job.reason;
                    app.lastLatency=report;
                    if(report.reason.isEmpty()||job.stopped())app.notice(report.summary());
                }
                end(job);
            }
        }
    }
}
