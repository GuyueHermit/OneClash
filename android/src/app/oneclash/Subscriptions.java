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
            if(app.failed||original==null||!original.remote()||(automatic&&!original.due())||call.stopped())return;
            Profile updated=new Profile(original);
            try{
                String value=subscription(updated,automatic,call);
                if(!value.equals(original.body)&&(!original.staged||!value.equals(original.alternate))){
                    updated.body=value;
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
                    boolean changed=!value.equals(p.body),currentProfile=id.equals(app.state.activeId);
                    // A 304 refers to the staged body if there is one. A refresh
                    // after disconnect must not promote it before the next start
                    // has a chance to try it and fall back to the working body.
                    boolean defer=changed&&(p.staged||(currentProfile&&(app.service!=null||app.connected!=null||app.measuring()||app.pendingStart())));
                    if(defer){p.alternate=value;p.staged=true;}
                    else if(changed){p.alternate=p.body;p.body=value;p.staged=false;p.index=Config.index(p);}
                    else if(p.staged){p.alternate="";p.staged=false;}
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
        finally{active.remove(id,call);app.change();}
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
