package app.oneclash;

import android.app.Application;
import android.os.*;
import java.io.*;
import java.util.*;
import java.util.concurrent.*;
import org.json.*;
import static app.oneclash.Util.*;

public final class OneClash extends Application {
    interface Task {void run()throws Exception;}
    interface Events {
        void changed();void tick();void notice(String text);void checked(Updates.Release r);void ready(Updates.Release r,File file);
    }
    final Handler main=new Handler(Looper.getMainLooper());
    final ExecutorService serial=Executors.newSingleThreadExecutor();
    final ExecutorService measurements=Executors.newSingleThreadExecutor();
    final ScheduledExecutorService watch=Executors.newSingleThreadScheduledExecutor();
    final ConcurrentHashMap<String,Integer> latency=new ConcurrentHashMap<>();
    final List<String> log=new CopyOnWriteArrayList<>();
    final Deque<long[]> history=new ArrayDeque<>();
    volatile Store.State state=new Store.State();
    volatile Store store;
    volatile Engine connected;
    volatile Tunnel service;
    volatile String working="正在读取配置",phase="未连接",error="";
    volatile int tested,total;
    volatile boolean testing,stopTesting;
    volatile Events screen;
    volatile long since,down,up,rx,tx,lastSample;
    volatile JSONArray flows=new JSONArray();
    volatile boolean failed;
    volatile Updates.Release available;
    volatile File packageFile;
    volatile boolean cancelled;
    @Override public void onCreate(){
        super.onCreate();store=new Store(this);
        serial.execute(()->{
            try{
                state=store.load();record("本机配置已就绪");
                RefreshJob.schedule(this);working="";change();
            }catch(Exception e){error="无法打开加密配置，已保留原始数据";failed=true;working="";change();}
        });
        watch.scheduleWithFixedDelay(this::sample,1000,1000,TimeUnit.MILLISECONDS);
    }
    void record(String message){
        log.add(new java.text.SimpleDateFormat("HH:mm:ss",Locale.ROOT).format(new Date())+"   "+message);
        if(log.size()>180)log.remove(0);
    }
    void notice(String s){if(s.isEmpty())return;record(s);main.post(()->{if(screen!=null)screen.notice(s);});}
    void change(){main.post(()->{if(screen!=null)screen.changed();});}
    void tick(){main.post(()->{if(screen!=null)screen.tick();});}
    synchronized boolean task(String title,Task t,String success){
        if(failed||!working.isEmpty()){notice(failed?error:"正在处理上一项操作");return false;}
        working=title;error="";change();
        serial.execute(()->{
            try{t.run();notice(success);}
            catch(Exception e){error=problem(e);notice(error);}
            finally{working="";change();}
        });
        return true;
    }
    boolean online(){return connected!=null&&"已连接".equals(phase);}
    int statusMark(){
        Tunnel current=service;
        if(online())return R.drawable.mark;
        return current!=null&&!current.stopping()?R.drawable.mark_linking:R.drawable.mark_idle;
    }
    Config.Index index(){Engine e=connected;Profile p=state.active();return e!=null?e.index:p==null?null:p.index;}
    void save(Store.State next)throws Exception{store.save(next);state=next;RefreshJob.schedule(this);}
    Profile copy(String id)throws Problem {
        Profile p=state.profile(id);
        if(p==null)throw new Problem("订阅已移除");
        return new Profile(p);
    }
    void commit(Store.State next,boolean restart)throws Exception{
        Store.State old=state;
        if(restart&&service!=null&&connected==null)throw new Problem("请等待 VPN 恢复，或先断开连接");
        boolean swap=restart&&connected!=null;
        if(restart){stopTesting=true;latency.clear();}
        if(swap){
            if(next.active()==null||service==null)throw new Problem("请先断开 VPN");
            phase="正在切换";change();
            try{
                service.restart(next);save(next);phase="已连接";service.updateNotice();return;
            }catch(Exception e){
                try{service.restart(old);phase="已连接";}
                catch(Exception ignored){if(service!=null)service.stopEngine();}
                throw e;
            }
        }
        save(next);
    }
    void add(String title,String link,String yaml,boolean active,int hours)throws Exception{
        if(state.profiles.size()>=40)throw new Problem("最多可保存 40 份订阅");
        Profile p=new Profile();p.url=link.trim();p.hours=hours;
        p.title=title.trim().isEmpty()?(p.remote()?secure(p.url).getHost():"本地配置 "+(state.profiles.size()+1)):title.trim();
        if(p.title.length()>70)throw new Problem("名称过长");
        p.body=p.remote()?subscription(p.url):yaml.trim();p.refreshed=System.currentTimeMillis();
        Store.State next=new Store.State(state);next.put(p,active);
        try{Engine.validate(this,p,next);commit(next,next.active()==p);}
        catch(Exception e){try{store.clearCache(p);}catch(IOException ignored){}throw e;}
    }
    void refresh(String id,boolean background)throws Exception{
        Profile p=copy(id);
        if(!p.remote()||(background&&connected!=null&&id.equals(state.activeId)))return;
        String value=subscription(p.url);
        boolean changed=!p.body.equals(value);
        p.body=value;p.refreshed=System.currentTimeMillis();
        if(changed)Engine.validate(this,p,state);
        Store.State next=new Store.State(state);next.put(p,false);
        commit(next,changed&&p.id.equals(state.activeId));
    }
    void updateDue(){
        if(failed)return;
        for(Profile item:state.profiles)if(item.due()){
            try{refresh(item.id,true);}
            catch(Exception e){record("订阅自动更新失败，保留上次有效配置");}
        }
        change();
    }
    void edit(String id,String title,String link,int hours)throws Exception{
        Profile p=copy(id);if(title.trim().isEmpty()||title.length()>70)throw new Problem("请填写订阅名称");
        p.title=title.trim();p.hours=hours;boolean changed=p.remote()&&!p.url.equals(link.trim());
        if(changed){p.url=link.trim();p.body=subscription(p.url);p.refreshed=System.currentTimeMillis();Engine.validate(this,p,state);}
        Store.State next=new Store.State(state);next.put(p,false);commit(next,changed&&id.equals(state.activeId));
    }
    void use(String id)throws Exception{
        if(id.equals(state.activeId))return;
        Store.State next=new Store.State(state);Profile p=copy(id);
        Engine.validate(this,p,next);next.put(p,true);commit(next,true);
    }
    void remove(String id)throws Exception{
        if(testing)throw new Problem("请等测速结束后再移除");
        if(id.equals(state.activeId)&&connected!=null)throw new Problem("请先断开或切换到其他订阅");
        Profile p=state.profile(id);if(p==null)return;
        Store.State next=new Store.State(state);next.profiles.remove(p);
        boolean active=id.equals(state.activeId);
        if(active)next.activeId=next.profiles.isEmpty()?"":next.profiles.get(0).id;
        commit(next,active);store.clearCache(p);
    }
    void rules(String id,List<String> customs)throws Exception{
        Profile p=copy(id);p.rules.clear();p.rules.addAll(customs);
        Store.State next=new Store.State(state);next.put(p,false);
        Engine.validate(this,p,next);commit(next,id.equals(state.activeId));
    }
    void favorite(String name)throws Exception{
        Profile p=copy(state.activeId);
        if(!p.favorites.remove(name))p.favorites.add(name);
        Store.State next=new Store.State(state);next.put(p,false);save(next);
    }
    void choose(String group,String name)throws Exception{
        Profile p=copy(state.activeId);
        Config.Node n=index().nodes.get(group);
        if(n==null||!n.manual||!n.members.contains(name))throw new Problem("请在手动选择组中选择节点");
        String prior=n.now;
        Store.State next=new Store.State(state);
        p.selected.put(group,name);p.index=Config.index(p);next.put(p,true);
        Engine e=connected;
        if(e!=null)e.select(group,name);
        try{save(next);}catch(Exception err){if(e!=null)e.select(group,prior);throw err;}
    }
    void mode(String mode)throws Exception{
        if(!Arrays.asList("rule","global","direct").contains(mode))throw new Problem("代理模式无效");
        Store.State next=new Store.State(state);next.mode=mode;
        if(connected!=null)connected.mode(mode);
        try{save(next);}catch(Exception e){if(connected!=null)connected.mode(state.mode);throw e;}
    }
    void prefs(boolean v6,String theme,String url)throws Exception{
        if(v6!=state.ipv6&&connected!=null)throw new Problem("修改 IPv6 前请先断开");
        secure(url);Store.State next=new Store.State(state);next.ipv6=v6;next.theme=theme;next.test=url;save(next);
    }
    synchronized void measure(List<String> names){
        if(testing||names.isEmpty()||state.active()==null)return;
        Store.State snapshot=state;Profile p=snapshot.active();
        final List<String> requests=new ArrayList<>(new LinkedHashSet<>(names));
        total=requests.size();tested=0;testing=true;stopTesting=false;
        for(String name:requests)latency.remove(name);
        change();
        measurements.execute(()->{
            ExecutorService pool=Executors.newFixedThreadPool(5);
            try(Engine probe=Engine.start(this,p,snapshot,null)){
                CompletionService<Map.Entry<String,Integer>> done=new ExecutorCompletionService<>(pool);
                for(String name:requests)done.submit(()->new AbstractMap.SimpleEntry<>(name,stopTesting?-1:probe.delay(name,snapshot.test)));
                for(int i=0;i<requests.size()&&!stopTesting;i++){
                    Future<Map.Entry<String,Integer>> ready;
                    while((ready=done.poll(180,TimeUnit.MILLISECONDS))==null&&!stopTesting){}
                    if(ready==null||stopTesting||!p.id.equals(state.activeId))break;
                    Map.Entry<String,Integer> result=ready.get();
                    latency.put(result.getKey(),result.getValue());tested++;tick();
                }
                if(!stopTesting)notice("测速完成 · "+tested+" 项，已保留手选节点");
            }catch(Exception e){if(!stopTesting)notice(problem(e));}
            finally{pool.shutdownNow();testing=false;change();}
        });
    }
    synchronized void resetTraffic(){
        since=SystemClock.elapsedRealtime();lastSample=since;down=up=rx=tx=0;
        history.clear();flows=new JSONArray();
    }
    synchronized List<long[]> samples(){return new ArrayList<>(history);}
    private void sample(){
        Engine e=connected;
        if(e==null)return;
        if(!e.alive()){
            serial.execute(()->{
                if(connected==e&&service!=null)service.engineLost(e);
            });
            return;
        }
        if(screen==null)return;
        try{
            JSONObject data=e.stats();
            long now=SystemClock.elapsedRealtime(),d=data.optLong("downloadTotal"),u=data.optLong("uploadTotal");
            synchronized(this){
                if(connected!=e)return;
                long elapsed=Math.max(1,now-lastSample);
                rx=Math.max(0,d-down)*1000/elapsed;tx=Math.max(0,u-up)*1000/elapsed;
                down=d;up=u;lastSample=now;
                flows=data.optJSONArray("connections");if(flows==null)flows=new JSONArray();
                if(elapsed>4500)history.clear();
                history.addLast(new long[]{rx,tx});if(history.size()>60)history.removeFirst();
            }
            tick();
        }catch(Exception ignored){}
    }
}
