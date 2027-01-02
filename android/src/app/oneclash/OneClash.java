package app.oneclash;

import android.app.Application;
import android.os.*;
import java.io.*;
import java.util.*;
import java.util.concurrent.*;
import org.json.*;
import static app.oneclash.Util.*;
import app.oneclash.ConnectionView.Phase;

public final class OneClash extends Application {
    final CoverArt artwork=new CoverArt();
    @Override public void onTrimMemory(int level){
        super.onTrimMemory(level);
        if(level>=TRIM_MEMORY_RUNNING_LOW)artwork.clear();
    }
    @Override public void onLowMemory(){super.onLowMemory();artwork.clear();}
    interface Task {void run()throws Exception;}
    interface Events {
        void changed();void tick();void notice(String text);void checked(Updates.Release r);void ready(Updates.Pending update);
    }
    final Handler main=new Handler(Looper.getMainLooper());
    private volatile Thread control;
    final ExecutorService serial=Executors.newSingleThreadExecutor(r->control=new Thread(r,"OneClash-control"));
    final ExecutorService network=Executors.newFixedThreadPool(2);
    final Subscriptions subscriptions=new Subscriptions(this);
    void onControl(Task command)throws Exception{
        if(Thread.currentThread()==control){command.run();return;}
        try{serial.submit(()->{command.run();return true;}).get();}
        catch(ExecutionException e){if(e.getCause() instanceof Exception)throw (Exception)e.getCause();throw e;}
    }
    final ExecutorService measurements=Executors.newSingleThreadExecutor();
    final ScheduledExecutorService watch=Executors.newSingleThreadScheduledExecutor();
    final ConcurrentHashMap<String,Integer> latency=new ConcurrentHashMap<>();
    private final Map<String,Delay> measured=new HashMap<>();
    volatile long measurementRevision;
    final Measurements batches=new Measurements(this);
    volatile long measurementNumber,pathRevision;
    volatile LatencyBatch lastLatency;
    volatile boolean pendingParameters;
    // A stale value can explain the last test but never wins a new sort.
    static final class Delay {
        final int ms;
        final long stamp;
        final MeasurementScope source;
        Delay(int ms,MeasurementScope source){
            this.ms=ms;this.source=source;stamp=System.currentTimeMillis();
        }
        boolean changed(OneClash app){return source==null||source.path!=app.pathRevision;}
        boolean historical(OneClash app,long now){
            return !app.online()||changed(app)||now<stamp||now-stamp>=15*60*1000;
        }
        String value(){return format(ms);}
        static String format(int ms){return ms>0?ms+" ms":ms<0?"超时":"失败";}
        String detail(OneClash app){
            return "上次延迟 · "+value()+(source==null?"":" · "+since(stamp)+(changed(app)?" · 网络已变化":" · 网络未变"));
        }
    }
    synchronized Delay previousDelay(String name){
        Delay sample=measured.get(name);
        if(sample==null){
            Integer value=latency.get(name);
            return value==null?null:new Delay(value,null);
        }
        if(!sample.source.belongs(this,name)){measured.remove(name);latency.remove(name);return null;}
        if(sample.changed(this))latency.remove(name);
        return sample;
    }
    synchronized Integer delay(String name){
        if(measured.containsKey(name))previousDelay(name);
        return latency.get(name);
    }
    synchronized Benchmark.Report lastReport(){return batches.lastValid();}
    synchronized void pruneSamples(){
        for(String name:new ArrayList<>(measured.keySet()))delay(name);
    }
    final List<String> log=new CopyOnWriteArrayList<>();
    volatile long logRevision;
    private final java.util.concurrent.atomic.AtomicBoolean logQueued=new java.util.concurrent.atomic.AtomicBoolean();
    final TrafficWindow history=new TrafficWindow();
    volatile Store.State state=new Store.State();
    volatile Store store;
    volatile Usage usage;
    private volatile boolean usageWarning;
    volatile Engine connected;
    volatile long session;
    volatile Tunnel service;
    // Each permission prompt and foreground-service command belongs to this
    // process and to the current stop generation. Never replay old consent.
    private final java.util.concurrent.atomic.AtomicLong connectionTicket=
        new java.util.concurrent.atomic.AtomicLong(SystemClock.elapsedRealtimeNanos());
    long ticket(){return connectionTicket.get();}
    // Keep the chosen revision through both Android permission and the
    // foreground-service queue. Hold references in process only, never in
    // an Intent, Bundle or log. A later staged download is not this request.
    static final class StartPlan {
        final String id,url,body,update,engine,updateSnapshot;
        final List<String> rules;
        final int ignoredSteamRules;
        StartPlan(Profile p,boolean measuring){
            id=p==null?null:p.id;url=p==null?null:p.url;body=p==null?null:p.body;
            engine=p==null?null:p.runtime+"/"+p.snapshot;
            update=p!=null&&p.staged&&!measuring?p.alternate:null;
            updateSnapshot=update==null?null:p.alternateSnapshot;
            rules=p==null?Collections.emptyList():new ArrayList<>(p.rules);
            ignoredSteamRules=p==null?0:p.ignoredSteamRules;
        }
        boolean matches(Profile p){
            return p!=null&&p.id.equals(id)&&p.ignoredSteamRules==ignoredSteamRules&&(p.runtime+"/"+p.snapshot).equals(engine)&&p.url.equals(url)&&p.body.equals(body)&&p.rules.equals(rules)&&
                (update==null||p.staged&&update.equals(p.alternate)&&updateSnapshot.equals(p.alternateSnapshot));
        }
        static final String CHANGED="连接配置已变化，请重新确认并连接";
    }
    private volatile StartPlan requestedStart;
    volatile boolean awaitingPermission;
    boolean pendingStart(){return requestedStart!=null;}
    synchronized void invalidateStarts(){
        connectionTicket.incrementAndGet();requestedStart=null;awaitingPermission=false;
    }
    synchronized long beginStart(){
        if(service!=null||pendingStart()||loading||failed||state.active()==null||!working.isEmpty())return 0;
        Profile source=state.active();
        String caution=VpnSafety.warning(this,source);
        if(!caution.isEmpty()&&(source.review||!source.staged||measuring())){
            attention.show(Attention.Source.VPN,caution);
            return 0;
        }
        requestedStart=new StartPlan(source,measuring());
        long token=connectionTicket.incrementAndGet();
        change();return token;
    }
    synchronized boolean validStart(long token){
        return token!=0&&ticket()==token&&service==null&&requestedStart!=null&&requestedStart.matches(state.active());
    }
    synchronized void cancelStart(long token){
        if(token!=ticket()||!pendingStart())return;
        invalidateStarts();change();
    }
    synchronized void authorize(long token,boolean waiting){
        if(validStart(token)){awaitingPermission=waiting;change();}
    }
    synchronized StartPlan acceptStart(long token,Tunnel owner){
        if(token!=ticket()||service!=null||pendingStart()&&!validStart(token))return null;
        StartPlan plan=requestedStart!=null?requestedStart:new StartPlan(state.active(),measuring());
        invalidateStarts();service=owner;phase=Phase.STARTING;
        // A preview owns no samples. Only the main engine may publish the
        // live directory. Isolated samples bypass this app's VPN by UID.
        if(loadingNodes())cancelMeasurements("正在连接，已停止读取离线集合");
        return plan;
    }
    void recovery(boolean enabled)throws Exception{
        Store.State next=new Store.State(state);next.reconnect=enabled;save(next);
        Tunnel current=service;
        if(current!=null&&connected==null&&!enabled&&!current.alwaysOn())current.requestStop();
    }
    final Attention attention=new Attention(this);
    volatile String working="正在读取配置",error="";
    volatile Phase phase=Phase.IDLE;
    volatile int tested,total;
    volatile boolean testing;
    volatile Engine.Probe measurement;
    volatile Benchmark.Report results;
    volatile String benchmarkProgress="";
    volatile Events screen;
    volatile long since,down,up,rx,tx,lastSample;
    private long baseDown,baseUp;
    volatile JSONArray flows=new JSONArray();
    volatile boolean sampleFailed;
    volatile long flowsAt;
    volatile boolean failed,covered,loading=true;
    QuickTile listening;
    volatile Updates.Pending pending;
    volatile boolean restoring=true,installing;
    volatile Installation installation;
    volatile String packageIssue="";
    synchronized void releaseInstallation(Installation event){
        event.clear(this);
        if(installation!=event)return;
        installation=null;installing=false;change();
    }
    synchronized void finishInstallation(Installation event,boolean success){
        if(event!=installation)return;
        releaseInstallation(event);
        attention.resolve(Attention.Source.INSTALL);
        if(success)pending=null;
        else notice(pending!=null&&pending.available(this,offer)?"安装未完成，已保留当前版本和下载包":"安装未完成，已保留当前版本");
    }
    void cancelInstallation(Installation event){
        if(event!=installation)return;
        updater.execute(()->{
            if(event!=installation)return;
            try{
                if(event.live(this))getPackageManager().getPackageInstaller().abandonSession(event.id);
                finishInstallation(event,false);
            }catch(RuntimeException unavailable){
                attention.show(Attention.Source.INSTALL,"系统仍在处理安装，请稍后查看");
            }
        });
    }
    // A newer offer does not supersede a verified local release until
    // a full replacement is ready. A changed manifest for A invalidates A.
    void checkPackage(){
        Updates.Pending local=pending;
        if(local==null||local.available(this,offer)||installation!=null)return;
        synchronized(this){
            if(local!=pending||installation!=null)return;
            pending=null;
            packageIssue="已下载的 "+local.release.version+" 已失效，请重新下载";
            change();
        }
    }
    volatile Request download;
    volatile boolean checkingUpdate;
    volatile String transferText="";
    // A verified offer belongs to this application session, not a particular
    // Activity. A rotation or a trip to another app must not discard it.
    volatile Updates.Release offer;
    void rememberOffer(Updates.Release release){
        offer=release.newer(this)?release:null;
        Updates.Pending local=pending;
        if(local!=null&&release.version.equals(local.release.version)&&!release.matches(local))
            Updates.forgetManifest(this);
        checkPackage();
    }
    private static final java.util.regex.Pattern UNIT_SPACE=java.util.regex.Pattern.compile("(?<=\\d) (?=[KMGT]?i?B\\b)");
    void transferProgress(long count,long size,int retry){
        transferText=UNIT_SPACE.matcher(UpdateTransfer.status(count,size,retry)).replaceAll("\u00a0");
        tick();
    }
    private final ExecutorService updater=Executors.newSingleThreadExecutor();
    synchronized void checkUpdate(){
        if(installing){notice("更新包正在交给系统安装");return;}
        if(download!=null){notice(checkingUpdate?"正在检查更新":"已经在下载更新");return;}
        Request request=new Request();checkingUpdate=true;download=request;change();
        updater.execute(()->{
            ScheduledFuture<?> deadline=watch.schedule(request::stop,45,TimeUnit.SECONDS);
            Updates.Release release;
            try{
                release=Updates.latest(this,request);
                request.check();
                rememberOffer(release);attention.resolve(Attention.Source.CHECK);
                if(offer==null)notice(release.currentNotice(this));
            }catch(Exception e){
                if(request.stopped()&&!deadline.isDone())notice("已取消检查更新");
                else attention.show(Attention.Source.CHECK,request.stopped()?"检查更新超时，请检查网络后重试":problem(e));
                return;
            }finally{deadline.cancel(false);download=null;change();}
            main.post(()->{
                if(screen!=null&&offer==release&&download==null&&!request.stopped())screen.checked(release);
            });
        });
    }
    synchronized void getUpdate(Updates.Release release){
        if(installing||download!=null){notice("正在处理上一项更新");return;}
        if(offer!=release){notice("更新信息已改变，请返回设置查看");return;}
        Request request=new Request();checkingUpdate=false;transferText="正在准备下载";download=request;change();
        updater.execute(()->{
            try{
                File file=Updates.download(this,release,request);
                // Once the verified file replaces the old one, publish both
                // fields together, even if a late tap cancelled the dialog.
                Updates.Pending update=new Updates.Pending(release,file);
                pending=update;offer=null;packageIssue="";attention.resolve(Attention.Source.DOWNLOAD);
                main.post(()->{if(screen!=null&&pending==update&&!request.stopped())screen.ready(update);});
            }catch(Exception e){
                if(request.stopped())notice(pending==null?"已取消，重新下载将从头开始":"已保留 "+pending.release.version+"，新版需重新下载");
                else attention.show(Attention.Source.DOWNLOAD,problem(e)+" · 可在设置中重新下载");
            }
            finally{download=null;change();}
        });
    }
    synchronized void installUpdate(Updates.Pending update){
        if(installing||download!=null||restoring){notice("正在处理上一项更新");return;}
        if(update==null||pending!=update||!update.available(this,offer)){
            checkPackage();attention.show(Attention.Source.INSTALL,"更新包已失效，请重新检查更新");return;
        }
        installing=true;
        if(!submit(updater,"install/"+update.release.version,"正在交给系统安装",()->{
            try{Updates.install(this,update);attention.resolve(Attention.Source.INSTALL);}
            catch(Exception failure){
                if(installation==null)installing=false;
                throw failure;
            }
            // commit() is asynchronous. Only a final, matching platform
            // result can release the live installation ticket.
        },"",null))installing=false;
    }
    void stopUpdate(Request request){if(request!=null&&download==request){request.stop();tick();}}
    String downloadStatus(){
        Request request=download;
        if(request==null)return "";
        if(checkingUpdate)return request.stopped()?"正在取消检查…":"正在检查软件更新";
        return request.stopped()?"正在取消下载…":transferText;
    }
    @Override public void onCreate(){
        super.onCreate();store=new Store(this);
        installation=Installation.saved(this);installing=installation!=null;
        updater.execute(()->{
            try{
                boolean cached=new File(getCacheDir(),"update.json").isFile();
                CoreInstall.tidy(this);
                Updates.tidy(this);pending=Updates.restore(this);
                if(cached&&pending==null)packageIssue="之前下载的更新不可用，请重新检查";
                Installation prior=installation;
                if(prior!=null)try{
                    if(!prior.live(this))releaseInstallation(prior);
                }catch(RuntimeException ignored){/* retain the explicit recovery action */}
            }finally{restoring=false;change();}
        });
        serial.execute(()->{
            try{
                CoreFiles.recover(this,false);
                state=store.load();usage=new Usage(store);batches.restore();record("本机配置已就绪");
                if(state.invalidTest)attention.show(Attention.Source.MEASURE,"原响应地址无效，已恢复默认值，可在测速地址中修改");
                RefreshJob.schedule(this);loading=false;working="";change();
            }catch(Exception e){failed=true;loading=false;working="";attention.show(Attention.Source.CONFIG,"无法打开加密配置，已保留原始数据");}
        });
        signals.attach(this);
        watch.scheduleWithFixedDelay(()->{
            // An unchecked exception otherwise suppresses every future tick.
            try{sample();subscriptions.tick();}catch(RuntimeException problem){record("本次状态读取失败，将在下一轮重试");}
        },1000,1000,TimeUnit.MILLISECONDS);
    }
    void record(String message){
        synchronized(log){
            log.add(new java.text.SimpleDateFormat("HH:mm:ss",Locale.ROOT).format(new Date())+"   "+message);
            if(log.size()>180)log.remove(0);
            logRevision++;
        }
        if(screen!=null&&logQueued.compareAndSet(false,true))main.post(()->{
            logQueued.set(false);
            if(screen instanceof MainActivity)((MainActivity)screen).dialogs.tick();
        });
    }
    void notice(String s){if(s.isEmpty())return;record(s);main.post(()->{if(screen!=null)screen.notice(s);});}
    void change(){main.post(()->{
        if(listening!=null)listening.showStatus();
        if(screen!=null)screen.changed();
    });}
    void tick(){main.post(()->{if(screen!=null)screen.tick();});}
    boolean task(String title,Task t,String success){return submit(serial,title,t,success);}
    boolean remote(String title,Task t,String success){return submit(network,title,t,success);}
    private boolean submit(Executor executor,String title,Task t,String success){
        return submit(executor,title,title,t,success,null);
    }
    boolean task(String key,String title,Task work,String success){
        return submit(serial,key,title,work,success,null);
    }
    synchronized boolean submit(Executor executor,String key,String title,Task task,String success,
            java.util.function.Consumer<String> complete){
        if(failed||!working.isEmpty()){notice(failed?error:"正在处理上一项操作");return false;}
        Attention.Attempt attempt=attention.begin(key);
        working=title;change();
        executor.execute(()->{
            try{
                String failure="";
                try{task.run();}
                catch(Exception e){failure=problem(e);}
                String result=failure;
                // Queue only a model callback. A rotation can replace every View.
                if(complete!=null)main.post(()->complete.accept(result));
                attention.finish(attempt,result);
                if(result.isEmpty())notice(success);
            }finally{working="";change();}
        });
        return true;
    }
    boolean online(){
        Tunnel t=service;
        return t!=null&&!t.stopping()&&connected!=null&&phase==Phase.ONLINE;
    }
    int statusMark(){return ConnectionView.read(this).mark;}
    private volatile Config.Index loaded;
    Config.Index index(){
        Engine e=connected;Profile p=state.active();Config.Index offline=loaded;
        return e!=null?e.index:p==null?null:offline!=null?offline:p.index;
    }
    synchronized MeasurementScope probeScope(MeasurementScope request,Engine.Probe job,
            Engine probe,Collection<String> names)throws InterruptedIOException{
        if(measurement!=job||job.stopped()||!request.current(this))throw new InterruptedIOException();
        // An existing directory is the user's selected target. Do not replace
        // it with a possibly different probe directory just before comparing.
        if(connected==null&&service==null&&(job.preview||loaded==null)&&(!probe.index.providers.isEmpty()||probe.index.restricted>0)){
            loaded=probe.index;
            pruneSamples();
            if(job.preview||request.kinds.isEmpty())request=new MeasurementScope(this,names);
        }
        request.bind(probe,connected);
        return request;
    }
    void save(Store.State next)throws Exception{
        store.save(next);
        adopt(next);
        RefreshJob.schedule(this);
    }
    synchronized void adopt(Store.State next){
        boolean stale=requestedStart!=null&&!requestedStart.matches(next.active());
        if(stale||!next.activeId.equals(state.activeId))invalidateStarts();
        Profile prior=state.active(),fresh=next.active();
        boolean changed=!next.activeId.equals(state.activeId)||prior!=null&&fresh!=null&&
            (!prior.body.equals(fresh.body)||prior.ignoredSteamRules!=fresh.ignoredSteamRules||!prior.runtime.equals(fresh.runtime)||
                !prior.snapshot.equals(fresh.snapshot)||!prior.url.equals(fresh.url)||!prior.rules.equals(fresh.rules));
        if(changed)resetTests();
        else if(!next.test.equals(state.test)){
            if(measuring())pendingParameters=true;
            else renewSamples();
        }
        batches.retire(state,next);
        if(state.illustration&&!next.illustration)main.post(artwork::clear);
        state=next;
        if(changed){results=batches.lastAttempt();lastLatency=batches.history.delays(fresh);}
        if(stale)attention.show(Attention.Source.VPN,StartPlan.CHANGED);
    }
    synchronized boolean acceptDelay(MeasurementScope scope,String key,int value){
        if(!scope.matches(this,key))return false;
        measured.put(key,new Delay(value,scope));latency.put(key,value);
        return true;
    }
    Profile copy(String id)throws Problem {
        Profile p=state.profile(id);
        if(p==null)throw new Problem("订阅已移除");
        return new Profile(p);
    }
    // Only the serialized change currently being applied may inspect the
    // prepared directory. A UI preview never supplies the plan to a VPN.
    interface Review {void check(NativeGraph prepared)throws Exception;}
    void commit(Store.State next,boolean restart)throws Exception{commit(next,restart,null);}
    private void beginChange(Store.State next)throws Exception{
        store.stage(next);
        if(testing)cancelMeasurements("已应用新配置");
        phase=Phase.CHANGING;change();
    }
    private void commit(Store.State next,boolean restart,Review review)throws Exception{
        Store.State old=state;
        if(restart&&service!=null&&connected==null)throw new Problem("请等待 VPN 恢复，或先断开连接");
        for(Profile p:next.profiles){
            Profile previous=old.profile(p.id);
            if(previous==null||previous.body.equals(p.body)||p.selected.isEmpty()&&p.favorites.isEmpty())continue;
            if(p.index==null)p.index=Config.index(p);
            p.index.preserveSources(previous,p);
        }
        boolean swap=restart&&connected!=null;
        // Do not take down a working VPN or an accepted probe for an edit
        // that cannot fit. Save checks again after binding live source pins.
        if(swap||restart&&testing)Capacity.measure(next).check();
        if(swap){
            Engine previous=connected;
            Tunnel owner=service;
            if(next.active()==null||owner==null)throw new Problem("请先断开 VPN");
            if(review==null)beginChange(next);
            try{
                owner.restart(next,review==null?null:prepared->{
                    if(state!=old||connected!=previous||owner!=service||owner.stopping())
                        throw new Problem("连接状态已变化，请重新选择");
                    review.check(prepared);
                    beginChange(next);
                });
                if(owner.stopping()||owner!=service)throw new Problem("切换已取消");
                save(next);
                if(!owner.stopping()){phase=Phase.ONLINE;owner.updateNotice();}
                return;
            }catch(Exception e){
                if(owner==service&&!owner.stopping())try{
                    if(connected!=previous)owner.restart(old);
                    if(!owner.stopping()){phase=Phase.ONLINE;owner.updateNotice();}
                }catch(Exception ignored){if(!owner.stopping())owner.unavailable();}
                String outcome=online()&&state.activeId.equals(old.activeId)?"已恢复原设置":
                    connected==null?"当前未连接":"请检查连接状态";
                throw new Problem("切换失败，"+outcome+"。"+problem(e));
            }
        }
        if(review!=null)review.check(Engine.prepare(this,next.active(),next,null,false));
        if(restart&&testing)cancelMeasurements("已应用新配置");
        save(next);
    }
    private void checkUnique(Profile p)throws Problem{
        if(p.remote())for(Profile other:state.profiles)if(!other.id.equals(p.id)&&other.url.equals(p.url))
            throw new Problem("此订阅已存在，请直接更新");
    }
    static final class ImportTarget {
        final String owner;
        final long token;
        final boolean initial;
    ImportTarget(OneClash app){
        owner=app.state.activeId;token=app.ticket();
        initial=app.state.profiles.isEmpty()&&app.service==null&&!app.pendingStart();
    }
        boolean use(OneClash app,boolean requested,boolean explicit)throws Problem{
            if(!requested)return false;
            boolean same=app.ticket()==token&&owner.equals(app.state.activeId);
            if(!explicit)return initial&&same&&app.service==null&&!app.pendingStart();
            if(!same||app.pendingStart()||app.service!=null&&!app.online())
                throw new Problem("连接已变化，请仅添加，或重新确认切换");
            return true;
        }
    }
    void add(String title,String link,String yaml,boolean active,int hours)throws Exception{
        add(title,link,yaml,active,hours,null,false,new Request());
    }
    Profile add(String title,String link,String yaml,boolean active,int hours,ImportTarget target,boolean manual,Request request)throws Exception{
        if(state.profiles.size()>=40)throw new Problem("最多可保存 40 份订阅");
        Profile p=new Profile();p.url=link.trim();p.hours=hours;checkUnique(p);
        p.title=title.trim().isEmpty()?(p.remote()?secure(p.url).getHost():"本地配置 "+(state.profiles.size()+1)):title.trim();
        if(!titleError(p.title).isEmpty())throw new Problem(titleError(p.title));
        p.body=p.remote()?subscription(p,false,request):yaml.trim();p.refreshed=System.currentTimeMillis();
        try{ProviderFiles.capture(this,p,request,true);Engine.preflight(this,p,state,request);}
        catch(Exception failed){try{store.clearCache(p);}catch(IOException ignored){}throw failed;}
        onControl(()->{
            try{
                request.check();
                if(state.profiles.size()>=40)throw new Problem("最多可保存 40 份订阅");
                checkUnique(p);
                Store.State next=new Store.State(state);next.put(p,target==null?active:target.use(this,active,manual));
                commit(next,next.active()==p);
            }catch(Exception e){try{store.clearCache(p);}catch(IOException ignored){}throw e;}
        });
        return p;
    }
    static String titleError(String title){
        String value=title.trim();
        return value.isEmpty()?"请填写订阅名称":value.codePointCount(0,value.length())>70?"名称不能超过 70 个字":"";
    }
    void edit(String id,String title,String link,int hours)throws Exception{
        edit(copy(id),title,link,hours,new ApplyIntent(this));
    }
    void edit(Profile original,String title,String link,int hours,ApplyIntent intent)throws Exception{
        String id=original.id,invalid=titleError(title);
        if(!invalid.isEmpty())throw new Problem(invalid);
        boolean changed=original.remote()&&!original.url.equals(link.trim());
        Request request=new Request();
        if(changed)subscriptions.reserve(id,request);
        try{editLocked(original,title,link,hours,intent,changed,request);}
        finally{if(changed)subscriptions.finish(id,request);}
    }
    private void editLocked(Profile original,String title,String link,int hours,ApplyIntent intent,boolean changed,Request request)throws Exception{
        String id=original.id;
        Profile p=new Profile(original);
        if(changed){
            if(!original.sameSource(state.profile(id)))throw new Problem("订阅已变化，请确认新版本");
            p.url=link.trim();secure(p.url);checkUnique(p);p.clearQuota();
            p.ignoredSteamRules=0;
            p.etag="";p.modified="";
            p.body=subscription(p,false,request);p.refreshed=System.currentTimeMillis();
            p.staged=false;p.alternate="";p.alternateSnapshot="";p.alternateFeeds=FeedSchedule.EMPTY;p.feedRetry=0;
            ProviderFiles.capture(this,p,request,true);p.issue="";p.failures=0;p.lastAttempt=p.refreshed;
            Engine.preflight(this,p,state,request);
        }
        onControl(()->{
            Profile live=copy(id);
            if(!original.sameSource(live)||changed&&!p.rules.equals(live.rules)||
                !original.title.equals(title.trim())&&!original.title.equals(live.title)&&!title.trim().equals(live.title)||
                original.hours!=hours&&original.hours!=live.hours&&hours!=live.hours)
                throw new Problem("编辑期间订阅已变化，请确认新版本");
            Profile fresh=changed?p:live;
            if(changed){
                intent.check(this,id,false);checkUnique(fresh);
                fresh.selected.clear();fresh.selected.putAll(live.selected);
                fresh.favorites.clear();fresh.favorites.addAll(live.favorites);
                fresh.index=Config.index(fresh);
            }
            fresh.title=original.title.equals(title.trim())?live.title:title.trim();
            fresh.hours=original.hours==hours?live.hours:hours;
            Store.State next=new Store.State(state);next.put(fresh,false);commit(next,changed&&id.equals(state.activeId));
        });
    }
    void use(Profile chosen,ApplyIntent intent)throws Exception{
        Profile live=state.profile(chosen.id);
        if(!chosen.sameSource(live)||!chosen.rules.equals(live.rules))throw new Problem("配置已更新，请重新选择");
        intent.check(this,chosen.id,true);
        use(chosen.id,intent);
    }
    void use(String id)throws Exception{use(id,null);}
    private void use(String id,ApplyIntent intent)throws Exception{
        if(id.equals(state.activeId))return;
        Store.State next=new Store.State(state);Profile p=copy(id);
        if(p.staged){
            Profile pending=new Profile(p);pending.swap();
            try{Engine.validate(this,pending,next);pending.index.checkTargets(pending);p=pending;}
            catch(Exception invalid){
                // Rules may have changed after staging. A successful fallback
                // keeps the new body, the working body and the personal rules.
                Engine.validate(this,p,next);
                if(intent!=null)intent.check(this,id,true);
                next.put(p,true);commit(next,true);
                notice("暂存版与当前配置或规则不兼容，已使用上次有效版本。可在订阅中修正规则后重新应用");
                return;
            }
        }else Engine.validate(this,p,next);
        if(intent!=null)intent.check(this,id,true);
        next.put(p,true);commit(next,true);
    }
    void forgetRollback(Profile expected)throws Exception{
        Profile current=copy(expected.id);
        if(current.staged||current.alternate.isEmpty()||!expected.sameSource(current))
            throw new Problem("保留的版本已变化，请重新查看");
        current.alternate="";current.alternateSnapshot="";current.alternateFeeds=FeedSchedule.EMPTY;
        Store.State next=new Store.State(state);next.put(current,false);save(next);subscriptions.collect(current.id);
    }
    void remove(String id)throws Exception{
        if(testing)throw new Problem("请等测速结束后再移除");
        if(id.equals(state.activeId)&&connected!=null)throw new Problem("请先断开或切换到其他订阅");
        Profile p=state.profile(id);if(p==null)return;
        Request task=new Request();subscriptions.reserve(id,task);
        try{removeLocked(id,p);}finally{subscriptions.finish(id,task);}
    }
    private void removeLocked(String id,Profile p)throws Exception{
        Store.State next=new Store.State(state);next.profiles.remove(p);
        boolean active=id.equals(state.activeId);
        if(active)next.activeId=next.profiles.isEmpty()?"":next.profiles.get(0).id;
        commit(next,active);store.clearCache(p);
    }
    void rules(Profile expected,List<String> customs,ApplyIntent intent)throws Exception{
        rules(expected,customs,expected.ignoredSteamRules,intent);
    }
    void rules(Profile expected,List<String> customs,int steam,ApplyIntent intent)throws Exception{
        if(customs.equals(expected.rules)&&steam==expected.ignoredSteamRules)return;
        Profile probe=new Profile(expected);probe.rules.clear();probe.rules.addAll(customs);
        probe.ignoredSteamRules=steam;
        Engine.preflight(this,probe,state,new Request());
        if(probe.ignoredSteamRules!=steam)throw new Problem("Steam 规则已变化，请重新确认");
        onControl(()->{
            Profile live=state.profile(expected.id);
            if(!expected.sameSource(live)||!expected.rules.equals(live.rules))
                throw new Problem("订阅或规则已更新，请重新确认");
            intent.check(this,expected.id,false);
            if(intent.interrupts(expected.id))VpnSafety.checkMode(state.mode,probe.index.processRules&&!probe.index.guarded,false);
            Profile p=new Profile(live);
            p.rules.clear();p.rules.addAll(customs);
            p.ignoredSteamRules=steam;
            p.index=Config.index(p);
            if(probe.index.processRules&&!probe.index.guarded){p.index.processRules=true;p.index.guarded=false;}
            Store.State next=new Store.State(state);next.put(p,false);commit(next,p.id.equals(next.activeId));
        });
    }
    void rules(String id,List<String> customs)throws Exception{
        Profile p=copy(id);p.rules.clear();p.rules.addAll(customs);
        Store.State next=new Store.State(state);next.put(p,false);
        Engine.validate(this,p,next);commit(next,id.equals(state.activeId));
    }
    void favorite(String name)throws Exception{
        Profile p=copy(state.activeId);
        String key=index().storeKey(name);
        if(!p.favorites.remove(key))p.favorites.add(key);
        Store.State next=new Store.State(state);next.put(p,false);save(next);
    }
    private void liveChange(Store.State next,Engine current,Task apply,Task undo)throws Exception{
        if(current==null){save(next);return;}
        // A transport timeout can arrive after the controller accepted a change.
        // Commit only with durable storage, or restore the previous session choice.
        try{apply.run();save(next);}
        catch(Exception failure){
            if(connected==current){
                try{undo.run();}
                catch(Exception ignored){
                    Tunnel owner=service;
                    if(owner!=null)owner.engineLost(current);
                }
            }
            throw failure;
        }
    }
    private Store.State runtimeSelection(Profile expected,String pin)throws Exception{
        Store.State before=state;
        if(expected==null||before.profile(expected.id)!=expected)throw new Problem("配置已变化，请重新检查");
        Tunnel current=service;
        if(!pin.isEmpty()&&expected==before.active()&&current!=null&&current.componentRestricted())
            throw new Problem(Tunnel.BUILTIN_ONLY);
        Profile candidate=new Profile(expected);
        candidate.runtime=pin;candidate.review=false;
        Store.State next=new Store.State(before);next.put(candidate,false);
        return next;
    }
    Store.State previewRuntime(Profile expected,String pin)throws Exception{
        Store.State before=state;
        Store.State next=runtimeSelection(expected,pin);
        Engine.validate(this,next.profile(expected.id),next);
        if(state!=before)throw new Problem("配置已变化，请重新检查");
        return next;
    }
    void useRuntime(Profile expected,String pin)throws Exception{useRuntime(expected,pin,()->true);}
    void useRuntime(Profile expected,String pin,java.util.function.BooleanSupplier unchanged)throws Exception{
        Store.State before=state;
        Store.State next=runtimeSelection(expected,pin);
        boolean activate=expected.id.equals(next.activeId)&&(!expected.runtime.equals(pin)||expected.review);
        if(activate){
            commit(next,true,graph->{
                if(state!=before||!unchanged.getAsBoolean())throw new Problem("配置或连接已变化，请重新检查");
                next.active().index=graph.index;
            });
        }else{
            Engine.validate(this,next.profile(expected.id),next);
            if(state!=before||!unchanged.getAsBoolean())throw new Problem("配置或连接已变化，请重新检查");
            commit(next,false);
        }
        record(pin.isEmpty()?"已确认内置 Mihomo":"已确认官方内核，连接时将复核版本");
    }
    void choose(String group,String name)throws Exception{choose(group,name,false);}
    void choose(String group,String name,boolean grant)throws Exception{
        Profile p=copy(state.activeId);
        Config.Index catalog=index();
        Config.Node n=catalog==null?null:catalog.nodes.get(group);
        if(catalog!=null&&catalog.blocked(name))throw new Problem(catalog.nodes.get(name).restriction);
        if(n==null||!n.selectable()||(name.isEmpty()?!n.automatic:!n.members.contains(name)))throw new Problem("此分组不支持该操作");
        if(grant!=catalog.directAlias(name))throw new Problem("节点的直连类型已变化，请重新选择并确认");
        Store.State next=new Store.State(state);
        p.origins.remove(group);
        if(name.isEmpty())p.selected.remove(group);
        else p.selected.put(group,(grant?Config.Index.GRANT:"")+catalog.storeKey(name));
        next.put(p,true);
        Config.Node requested=catalog.nodes.get(name);
        commit(next,true,graph->{
            Config.Node actual=graph.index.nodes.get(name);
            if(!name.isEmpty()&&(!name.equals(graph.fixed.get(group))||requested!=null&&requested.proof!=null&&
                (actual==null||!requested.proof.equals(actual.proof))))throw new Problem("节点来源已变化，请重新选择");
            p.index=graph.index;
            String origin=graph.origin(name);
            if(origin!=null)p.origins.put(group,origin);
        });
        if(connected==null&&catalog==loaded)n.now=name;
    }
    void mode(String mode)throws Exception{
        if(!Arrays.asList("rule","global","direct").contains(mode))throw new Problem("代理模式无效");
        Store.State next=new Store.State(state);next.mode=mode;
        Engine e=connected;
        String prior=state.mode;
        if(e!=null)VpnSafety.checkMode(mode,e.index.processRules&&!e.index.guarded,false);
        if(e!=null&&"global".equals(mode)&&"REJECT".equals(e.index.nodes.get("GLOBAL").now)&&
            !"REJECT".equals(state.active().selected.get("GLOBAL")))throw new Problem("请先在 GLOBAL 分组选择可用节点");
        liveChange(next,e,()->e.mode(mode),()->e.mode(prior));
        Tunnel owner=service;
        if(owner!=null&&e!=null&&connected==e)owner.syncNotice();
    }
    void headings(boolean system)throws Exception{
        Store.State next=new Store.State(state);next.systemHeadings=system;save(next);
    }
    void illustrate(boolean show)throws Exception{
        Store.State next=new Store.State(state);next.illustration=show;save(next);
    }
    void prefs(String theme,String url)throws Exception{
        Benchmark.checkUrl(url,"响应地址");Store.State next=new Store.State(state);next.theme=theme;next.test=url;save(next);
    }
    boolean loadingNodes(){Engine.Probe job=measurement;return job!=null&&job.preview;}
    boolean measuring(){return testing&&!loadingNodes();}
    String stopLabel(){return loadingNodes()?"停止加载":"停止测速";}
    synchronized Runnable stopAction(){
        Engine.Probe expected=measurement;long number=measurementNumber;
        return ()->{synchronized(this){
            if(expected!=null&&measurement==expected&&measurementNumber==number)expected.stop();
        }};
    }
    synchronized void cancelMeasurements(){cancelMeasurements("已停止");}
    synchronized void cancelMeasurements(String reason){
        if(measurement!=null)measurement.stop(reason);
    }
    synchronized void networkBoundary(String why){
        pathRevision++;batches.changedPath();cancelMeasurements(why);loaded=null;pruneSamples();change();
    }
    synchronized void renewSamples(){
        measurementRevision++;measured.clear();latency.clear();pendingParameters=false;
        batches.changedConditions();
    }
    synchronized void resetTests(){
        cancelMeasurements("配置已变化");renewSamples();loaded=null;lastLatency=null;
    }
    synchronized void benchmark(Profile subject,Benchmark plan)throws Problem{batches.start(subject,plan);}
    synchronized void measure(List<String> names){if(!names.isEmpty())batches.start(names,false);}
    // The encrypted store contains the original rows, never cached
    // capability failures. Re-evaluate the selected artifact on first view.
    synchronized void inspectRestored(Profile owner,Config.Index raw){
        if(owner==null||owner!=state.active()||raw!=index()||!raw.restored||raw.checking||service!=null)return;
        raw.checking=true;raw.reviewIssue="";
        serial.execute(()->{
            try{
                if(owner!=state.active()||index()!=raw||service!=null)return;
                Store.State checked=previewRuntime(owner,owner.runtime);
                synchronized(this){
                    if(owner==state.active()&&index()==raw&&service==null){
                        owner.index=checked.active().index;
                        pruneSamples();
                    }
                }
            }catch(Exception error){raw.reviewIssue="离线核验未完成 · "+problem(error);}
            finally{raw.checking=false;change();}
        });
    }
    synchronized void loadNodes(){if(service==null)batches.start(Collections.emptyList(),true);}
    synchronized void resetTraffic(){
        since=SystemClock.elapsedRealtime();lastSample=since;baseDown=baseUp=down=up=rx=tx=0;
        history.clear();flows=new JSONArray();flowsAt=0;sampleFailed=false;
    }
    synchronized void continueTraffic(Engine next){
        // A new Mihomo child reports counters from zero, even if the VPN
        // descriptor and the connection timer have never stopped.
        baseDown=down;baseUp=up;lastSample=SystemClock.elapsedRealtime();
        rx=tx=0;history.clear();flows=new JSONArray();flowsAt=0;sampleFailed=false;loaded=null;session++;connected=next;pruneSamples();
        CoreUpdates.remember(next);
        if(usage!=null){usage.begin();watch.execute(()->flushUsage(false));}
    }
    synchronized boolean sampled(){return flowsAt>0;}
    synchronized boolean rates(){return history.recent(SystemClock.elapsedRealtime(),lastSample);}
    synchronized List<TrafficWindow.Point> samples(long now){return history.visible(now);}
    // Uses the existing monitor thread, without wake locks or external traffic.
    static final class Readiness {
        long next,last;
        int failures;
        boolean due(long now){return now>=next;}
        boolean observe(long now,boolean ok){
            if(ok||now-last>45000)failures=0;
            last=now;next=now+(ok?30000:4000);
            return !ok&&++failures>=3;
        }
    }
    private Engine watching;
    private Readiness readiness=new Readiness();
    private volatile Engine pendingLoss;
    private void lost(Engine e){lost(e,false);}
    private void lost(Engine e,boolean policy){
        if(pendingLoss==e)return;
        pendingLoss=e;
        serial.execute(()->{
            try{
                Tunnel t=service;
                if(connected==e&&t!=null&&!t.stopping()&&(!policy||t.componentRestricted()))t.engineLost(e);
            }finally{if(pendingLoss==e)pendingLoss=null;}
        });
    }
    private final NetworkPath.Signals signals=new NetworkPath.Signals();
    private NetworkPath.Changes paths=new NetworkPath.Changes();
    private void checkNetwork(Engine e){
        long now=SystemClock.elapsedRealtime();
        if(!paths.due(now))return;
        NetworkPath sample=NetworkPath.detect(this);
        if(!paths.observe(now,e.path,sample))return;
        serial.execute(()->{
            Tunnel t=service;
            if(connected!=e||t==null||t.stopping()||!e.alive()||NetworkPath.detect(this)!=sample)return;
            t.networkChanged();
        });
    }
    private long nextCatalog,nextBackground;
    private volatile long nextPathCheck;
    private boolean choiceAlert;
    void foreground(){
        nextPathCheck=0;
        Engine current=connected;
        Tunnel owner=service;
        if(owner!=null)owner.syncNotice();
        if(current!=null)watch.execute(()->reconcile(current));
    }
    private void reconcile(Engine current){
        if(current!=connected)return;
        nextCatalog=SystemClock.elapsedRealtime()+(screen==null?30000:5000);
        try{
            boolean changed=current.refresh(this);
            if(current!=connected)return;
            Profile p=state.active();boolean held=p!=null&&current.index.needsChoice(p);
            if(held&&!choiceAlert)notice("有手选节点需重选。请从概览查看对应组，或等待原来源恢复");
            choiceAlert=held;
            if(changed){pruneSamples();change();}
        }catch(Problem permanent){
            nextCatalog=SystemClock.elapsedRealtime()+60000;
            if(current==connected)notice(permanent.getMessage());
        }catch(Exception ignored){/* bounded retry on the next check */}
    }
    private void observeUsage(Engine child,JSONObject data){
        if(usage!=null&&usage.observe(child.meter,child.profileId,data,java.time.LocalDate.now())){
            // Posting (or masking) a notification is never proof of reading.
            Usage.Reminder due=usage.reminder();
            change();
            if(screen==null&&due!=null)main.post(()->{
                Tunnel owner=service;
                if(owner!=null&&screen==null&&usage.reminder()==due)owner.updateNotice(due.text(java.time.LocalDate.now()));
            });
        }
    }
    void readReminder(Usage.Reminder due){
        if(covered||usage==null||usage.reminder()!=due)return;
        usage.acknowledge(due);change();
        watch.execute(()->flushUsage(false));
        Tunnel owner=service;if(owner!=null)owner.updateNotice();
    }
    void flushUsage(boolean force){
        if(usage==null)return;
        try{usage.flush(force);usageWarning=false;}
        catch(Exception e){
            if(!usageWarning)record("流量统计暂未保存，将在下次写入时重试");
            usageWarning=true;
        }
    }
    void configureUsage(long threshold,boolean clear)throws Exception{
        Engine child=connected;
        if(clear&&child!=null){
            JSONObject latest=child.stats();
            synchronized(this){
                if(child!=connected)throw new Problem("连接正在变化，请稍后清零");
                usage.observe(child.meter,child.profileId,latest,java.time.LocalDate.now());
            }
        }
        usage.configure(threshold,clear);
    }
    void closeEngine(Engine old){
        if(connected!=old)return;
        subscriptions.stopFeeds();
        boolean complete=settle(old);
        synchronized(this){
            if(connected!=old)return;
            connected=null;
            if(usage!=null)usage.end(complete,java.time.LocalDate.now());
        }
        old.close();flushUsage(true);
    }
    boolean settle(Engine old){
        if(!old.alive())return false;
        try{
            JSONObject last=old.stats(1200);
            synchronized(this){
                if(connected!=old)return false;
                down=Math.max(down,baseDown+last.optLong("downloadTotal"));
                up=Math.max(up,baseUp+last.optLong("uploadTotal"));
                observeUsage(old,last);return true;
            }
        }catch(Exception ignored){record("未取得结束前的最后流量读数，已保留上次采样");return false;}
    }
    private void sample(){
        long tick=SystemClock.elapsedRealtime();
        long signal=signals.take();
        if(testing||(!latency.isEmpty()||results!=null)&&(signal!=0||screen!=null&&tick>=nextPathCheck)){
            nextPathCheck=tick+10000;
            batches.observeNetwork(signal);
        }
        Engine e=connected;
        if(watching!=e){watching=e;readiness=new Readiness();paths=new NetworkPath.Changes();nextCatalog=0;nextBackground=0;choiceAlert=false;}
        if(e==null||pendingLoss==e)return;
        // A Settings policy change may not produce an underlay event.
        Tunnel owner=service;
        if(!e.runtime.isEmpty()&&owner!=null&&owner.componentRestricted()){lost(e,true);return;}
        if(signal!=0)paths.notified();
        if(!e.alive()){lost(e);return;}
        if(readiness.due(SystemClock.elapsedRealtime())){
            boolean ok=e.ready();
            if(connected!=e)return;
            if(readiness.observe(SystemClock.elapsedRealtime(),ok)){lost(e);return;}
            if(!ok)return;
        }
        checkNetwork(e);
        if(SystemClock.elapsedRealtime()>=nextCatalog)reconcile(e);
        if(screen==null){
            if(SystemClock.elapsedRealtime()<nextBackground)return;
            nextBackground=SystemClock.elapsedRealtime()+10000;
        }
        try{
            JSONObject data=e.stats();
            long now=SystemClock.elapsedRealtime(),d=data.optLong("downloadTotal"),u=data.optLong("uploadTotal");
            synchronized(this){
                if(connected!=e)return;
                d+=baseDown;u+=baseUp;
                long elapsed=Math.max(1,now-lastSample);
                rx=Math.max(0,d-down)*1000/elapsed;tx=Math.max(0,u-up)*1000/elapsed;
                down=Math.max(d,down);up=Math.max(u,up);lastSample=now;
                observeUsage(e,data);
                flows=data.optJSONArray("connections");if(flows==null)flows=new JSONArray();
                flowsAt=System.currentTimeMillis();sampleFailed=false;
                if(elapsed>4500)rx=tx=0; // no invented zero at wake-up
                else history.append(now,rx,tx);
            }
            flushUsage(false);tick();
        }catch(Exception ignored){
            if(connected==e&&!sampleFailed){sampleFailed=true;tick();}
            if(connected==e&&readiness.failures==0)
                readiness.next=Math.min(readiness.next,SystemClock.elapsedRealtime()+2000);
        }
    }
}
