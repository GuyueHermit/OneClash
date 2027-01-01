package app.oneclash;

import java.util.*;
import java.util.concurrent.*;
import static app.oneclash.Util.*;

/** Downloads and preflight checks must never sit in front of a VPN stop request.
 * The control executor alone may publish a new encrypted state. */
final class Subscriptions {
    final OneClash app;
    private final ConcurrentMap<String,Request> active=new ConcurrentHashMap<>();
    Subscriptions(OneClash app){this.app=app;}
    boolean busy(String id){return active.containsKey(id);}
    void reserve(String id,Request call)throws Problem{
        if(active.putIfAbsent(id,call)!=null)throw new Problem("这份订阅正在更新");
    }
    void finish(String id,Request call){
        try{
            Profile p=app.state.profile(id);
            if(p!=null)app.store.prune(p);
        }catch(Exception ignored){app.record("部分旧集合暂时无法清理，已保留本机文件");}
        finally{active.remove(id,call);app.change();}
    }
    void collect(String id){
        app.network.execute(()->{
            Request call=new Request();
            if(active.putIfAbsent(id,call)==null)finish(id,call);
        });
    }
    private volatile Request scheduled;
    void stopFeeds(){
        Request pending=scheduled;
        if(pending!=null)pending.stop();
    }
    private boolean eligible(Profile selected,Engine session,long now){
        return selected!=null&&session!=null&&app.online()&&session==app.connected&&selected.id.equals(session.profileId)&&
            !selected.review&&!selected.staged&&!selected.snapshot.isEmpty()&&selected.feeds.due(now)&&selected.feedRetry<=now&&
            !app.failed&&!app.loading&&!app.pendingStart()&&app.working.isEmpty()&&!app.measuring();
    }
    void tick(){
        Engine session=app.connected;
        if(session==null||scheduled!=null)return;
        Profile selected=app.state.active();
        if(!eligible(selected,session,System.currentTimeMillis()))return;
        Request call=new Request();
        if(active.putIfAbsent(selected.id,call)!=null)return;
        scheduled=call;
        app.network.execute(()->{
            try{refreshSets(selected,session,call);}
            catch(Exception problem){if(!call.stopped())app.record("无法保存集合更新，保留当前版本");}
            finally{scheduled=null;finish(selected.id,call);}
        });
    }
    private boolean matches(Profile original,Engine session,Request call){
        Profile live=app.state.active();
        return !call.stopped()&&eligible(live,session,System.currentTimeMillis())&&original.sameSource(live)&&
            live.rules.equals(original.rules)&&live.selected.equals(original.selected)&&live.origins.equals(original.origins);
    }
    private void refreshSets(Profile original,Engine session,Request call)throws Exception{
        if(!matches(original,session,call))return;
        Profile updated=new Profile(original);
        try{
            ProviderFiles.refreshDue(app,updated,call,System.currentTimeMillis());
            if(!matches(original,session,call))return;
            if(!original.snapshot.equals(updated.snapshot))Engine.preflight(app,updated,app.state,call);
            call.check();
        }catch(Exception failure){
            if(!call.stopped())app.onControl(()->{
                if(!matches(original,session,call))return;
                Profile p=app.copy(original.id);
                p.feedRetry=System.currentTimeMillis()+60000L;
                Store.State next=new Store.State(app.state);next.put(p,false);app.save(next);
                app.record("集合自动更新失败，已保留当前版本，稍后重试");
            });
            return;
        }
        app.onControl(()->{
            if(!matches(original,session,call))return;
            Profile p=app.copy(original.id);
            p.feedRetry=0;
            if(!p.snapshot.equals(updated.snapshot)){
                p.alternate=p.body;p.alternateSnapshot=updated.snapshot;p.alternateFeeds=updated.feeds;p.staged=true;
            }else p.feeds=updated.feeds;
            Store.State next=new Store.State(app.state);next.put(p,false);call.check();app.save(next);
            if(p.staged)app.record("集合已更新并校验，下次主动连接生效");
        });
    }
    void refresh(String id){
        if(app.failed){app.notice(app.error);return;}
        if(busy(id)){app.notice("这份订阅正在更新");return;}
        app.network.execute(()->run(id,false,new Request()));
    }
    void due(Request batch,Runnable finished){
        // State loading is also queued on serial. This is just a handoff,
        // never wait for the network or a second job on that thread.
        app.serial.execute(()->app.network.execute(()->{
            try{
                if(!app.failed)for(Profile p:app.state.profiles){
                    if(batch.stopped())break;
                    if(p.due())run(p.id,true,batch);
                }
            }finally{app.main.post(finished);}
        }));
    }

    void run(String id,boolean automatic,Request call){
        if(active.putIfAbsent(id,call)!=null){
            if(!automatic)app.notice("这份订阅正在更新");
            return;
        }
        app.change();
        try{
            Store.State snapshot=app.state;
            Profile original=snapshot.profile(id);
            if(app.failed||original==null||(automatic&&!original.due())||call.stopped())return;
            Profile updated=new Profile(original);
            try{
                String value=original.remote()?subscription(updated,automatic,call):original.body;
                boolean pending=automatic&&original.staged&&value.equals(original.alternate);
                updated.body=value;
                if(pending){updated.snapshot=original.alternateSnapshot;updated.feeds=original.alternateFeeds;}
                else if(!value.equals(original.body)||!automatic||original.snapshot.isEmpty()){
                    ProviderFiles.capture(app,updated,call,true);
                    Engine.preflight(app,updated,snapshot,call);
                }
                call.check();
                app.onControl(()->{
                    Profile live=app.state.profile(id);
                    if(!current(original,live,automatic,call)||!live.rules.equals(original.rules)){
                        if(!automatic&&!call.stopped())app.notice("配置已变化，本次更新已跳过");
                        return;
                    }
                    Profile p=new Profile(live);
                    p.refreshed=p.lastAttempt=System.currentTimeMillis();p.failures=0;p.issue="";
                    p.etag=updated.etag;p.modified=updated.modified;
                    p.copyQuota(updated);
                    boolean changed=!value.equals(p.body)||!updated.snapshot.equals(p.snapshot),currentProfile=id.equals(app.state.activeId);
                    // A 304 refers to the staged body if there is one. A refresh
                    // after disconnect must not promote it before the next start
                    // has a chance to try it and fall back to the working body.
                    boolean defer=changed&&(p.staged||(currentProfile&&(app.service!=null||app.connected!=null||app.measuring()||app.pendingStart())));
                    if(defer){p.alternate=value;p.alternateSnapshot=updated.snapshot;p.alternateFeeds=updated.feeds;p.staged=true;}
                    else if(changed){
                        p.alternateSnapshot=p.snapshot;p.alternateFeeds=p.feeds;p.snapshot=updated.snapshot;
                        p.alternate=p.body;p.body=value;p.staged=false;p.index=Config.index(p);
                    }
                    else if(p.staged){p.alternateSnapshot="";p.alternate="";p.alternateFeeds=FeedSchedule.EMPTY;p.staged=false;}
                    if(!defer)p.feeds=updated.feeds;
                    if(!automatic||changed)p.feedRetry=0;
                    Store.State next=new Store.State(app.state);next.put(p,false);
                    call.check();
                    app.commit(next,changed&&currentProfile&&!defer);
                    String message=defer?"新订阅已校验，下次连接生效":changed?"订阅已更新":"已检查订阅，内容无变化";
                    if(automatic)app.record(message);else app.notice(message);
                });
            }catch(Exception e){
                if(call.stopped())return;
                // Do not persist server text or a core error that may include a URL.
                app.onControl(()->{
                    Profile live=app.state.profile(id);
                    if(!current(original,live,automatic,call))return;
                    Profile p=new Profile(live);
                    p.failures=Math.min(3,1+Math.max(0,p.failures));p.lastAttempt=System.currentTimeMillis();
                    p.issue="更新失败，已保留有效配置";
                    Store.State next=new Store.State(app.state);next.put(p,false);
                    app.save(next);
                    if(!automatic)app.notice(problem(e)+" · 已保留原配置");
                    else app.record("订阅自动更新失败，已保留有效配置");
                });
            }
        }catch(Exception e){if(!call.stopped())app.notice(problem(e));}
        finally{finish(id,call);}
    }
    private boolean current(Profile original,Profile p,boolean automatic,Request call){
        return !call.stopped()&&original.sameSource(p)&&(!automatic||p.due());
    }

    void swap(Profile expected)throws Exception{swap(expected,new ApplyIntent(app));}
    void swap(Profile expected,ApplyIntent intent)throws Exception{
        Profile p=app.copy(expected.id);
        if(!expected.sameSource(p)||p.alternate.isEmpty())throw new Problem("订阅已变化，请重新选择版本");
        p.swap();
        Engine.preflight(app,p,app.state,new Request());
        app.onControl(()->{
            Profile live=app.state.profile(expected.id);
            if(!expected.sameSource(live)||!live.rules.equals(p.rules))throw new Problem("订阅已变化，请重新选择版本");
            intent.check(app,p.id,false);
            Profile fresh=new Profile(live);fresh.swap();fresh.index=Config.index(fresh);
            Store.State next=new Store.State(app.state);next.put(fresh,false);
            app.commit(next,fresh.id.equals(next.activeId));
        });
    }
}
