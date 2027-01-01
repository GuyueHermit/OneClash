package app.oneclash;

import android.app.*;
import android.content.Intent;
import android.net.VpnService;
import android.os.*;
import static app.oneclash.Util.*;
import app.oneclash.ConnectionView.Phase;

public final class Tunnel extends VpnService {
    static final String START="app.oneclash.CONNECT",STOP="app.oneclash.DISCONNECT";
    private static final String CHANNEL="connection";
    private static final int ID=11;
    private OneClash app;
    private ParcelFileDescriptor device;
    private volatile boolean closing,systemStarted,holding;
    static Intent connect(android.content.Context context,long ticket){
        return new Intent(context,Tunnel.class).setAction(START).putExtra("ticket",ticket);
    }
    static Intent disconnect(android.content.Context context,long token){
        return new Intent(context,Tunnel.class).setAction(STOP).putExtra("ticket",token);
    }
    boolean lockdown(){
        if(Build.VERSION.SDK_INT>=29)try{return isAlwaysOn()&&isLockdownEnabled();}catch(RuntimeException ignored){}
        return false;
    }
    boolean blocked(){return holding&&!closing;}
    boolean auto(){return app.state.reconnect||alwaysOn();}
    int restartPolicy(){return auto()?START_STICKY:START_NOT_STICKY;}
    private volatile int recoveryAttempts;
    int attempt(){return recoveryAttempts;}
    private long lastFailure;
    private int generation;
    boolean stopping(){return closing;}
    boolean alwaysOn(){
        if(Build.VERSION.SDK_INT>=29)try{return isAlwaysOn();}catch(RuntimeException ignored){}
        return systemStarted;
    }
    private void wanted(boolean desired){
        getSharedPreferences("session",MODE_PRIVATE).edit().putBoolean("requested",desired).apply();
    }
    @Override public void onCreate(){super.onCreate();app=(OneClash)getApplication();}
    private PendingIntent mainIntent(){
        return PendingIntent.getActivity(this,1,new Intent(this,MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP),
            PendingIntent.FLAG_IMMUTABLE);
    }
    Notification build(String text){return build(text,app.ticket(),ConnectionView.read(app));}
    private Notification build(String text,long token,ConnectionView view){
        boolean managed=view.action==ConnectionView.Action.MANAGE;
        if(app.covered)text=view.title+" · 临时遮罩已开启";
        else if(text==null)text=view.title+" · "+view.scope;
        NotificationManager manager=getSystemService(NotificationManager.class);
        manager.createNotificationChannel(new NotificationChannel(CHANNEL,"VPN 连接",NotificationManager.IMPORTANCE_LOW));
        PendingIntent open=managed?PendingIntent.getActivity(this,(int)token,MainActivity.vpnControls(this,token),
            PendingIntent.FLAG_IMMUTABLE):mainIntent();
        Notification.Builder builder=new Notification.Builder(this,CHANNEL).setSmallIcon(R.drawable.status).setContentTitle("OneClash")
            .setLargeIcon(android.graphics.drawable.Icon.createWithResource(this,view.mark))
            .setContentText(text).setContentIntent(open).setOngoing(true).setOnlyAlertOnce(true)
            .setCategory(Notification.CATEGORY_SERVICE).setColor(0xff00a69c);
        if(!closing&&app.service==this&&app.ticket()==token){
            if(managed)builder.addAction(new Notification.Action.Builder(null,view.button,open).build());
            else if(view.action==ConnectionView.Action.STOP||view.action==ConnectionView.Action.CANCEL){
                PendingIntent stop=PendingIntent.getService(this,(int)token,disconnect(this,token),PendingIntent.FLAG_IMMUTABLE);
                builder.addAction(new Notification.Action.Builder(null,view.button,stop).build());
            }
        }
        return builder.build();
    }
    // Remember only the last posted presentation, never use it to control
    // the VPN. Returning from Settings can change the permitted action.
    private volatile ConnectionView posted;
    boolean noticeMatches(ConnectionView current){
        ConnectionView last=posted;
        return last!=null&&last.action==current.action&&last.phase==current.phase&&last.scope.equals(current.scope);
    }
    void syncNotice(){publish(null,true);}
    void updateNotice(){updateNotice(null);}
    void updateNotice(String text){publish(text,false);}
    private synchronized void publish(String text,boolean onlyChanges){
        // A vendor notification failure must not roll back a saved profile
        // or interrupt a healthy foreground VPN.
        if(closing||app.service!=this)return;
        try{
            long token=app.ticket();
            ConnectionView view=ConnectionView.read(app);
            if(onlyChanges&&noticeMatches(view))return;
            Notification next=build(text,token,view);
            if(app.service!=this||app.ticket()!=token||closing)return;
            getSystemService(NotificationManager.class).notify(ID,next);
            posted=view;
        }
        catch(RuntimeException denied){app.record("无法更新 VPN 通知，请检查系统通知权限");}
    }
    @Override public int onStartCommand(Intent intent,int flags,int id){
        String action=intent==null?null:intent.getAction();
        if(STOP.equals(action)){
            if(app.service!=this){stopSelfResult(id);return START_NOT_STICKY;}
            if(intent.getLongExtra("ticket",0)!=app.ticket())return restartPolicy();
            if(alwaysOn()){syncNotice();return START_STICKY;}
            if(blocked()){syncNotice();return restartPolicy();}
            requestStop();return START_NOT_STICKY;
        }
        if(app.service==this){syncNotice();return closing?START_NOT_STICKY:restartPolicy();}
        OneClash.StartPlan request=START.equals(action)?app.acceptStart(intent.getLongExtra("ticket",0),this):null;
        if(START.equals(action)&&request==null){
            // A queued startForegroundService must still be acknowledged
            // before stopping. Never acquire a VPN device for a stale start.
            try{startForeground(ID,build("已取消连接"));}
            catch(RuntimeException denied){app.record("系统未允许启动 VPN 前台服务");}
            if(stopSelfResult(id))stopForeground(STOP_FOREGROUND_REMOVE);
            return START_NOT_STICKY;
        }
        boolean recovery=intent==null;
        systemStarted=!recovery&&!START.equals(action);
        if(recovery&&!alwaysOn()&&!getSharedPreferences("session",MODE_PRIVATE).getBoolean("requested",false)){
            stopSelf(id);return START_NOT_STICKY;
        }
        if(!START.equals(action)&&app.acceptStart(app.ticket(),this)==null){stopSelfResult(id);return START_NOT_STICKY;}
        closing=false;holding=false;wanted(true);
        if(recovery||systemStarted)app.record("系统正在恢复 VPN 服务");
        try{startForeground(ID,build("正在连接…"));}
        catch(RuntimeException denied){
            app.attention.show(Attention.Source.VPN,"系统未允许启动 VPN 前台服务，请从 OneClash 主界面重新连接");
            stopEngine();return START_NOT_STICKY;
        }
        app.change();
        app.serial.execute(()->{
            try{
                Store.State s=app.state;
                if(recovery&&!auto()){stopEngine();return;}
                if(request!=null&&!request.matches(s.active()))throw new Problem(OneClash.StartPlan.CHANGED);
                if(s.active()==null)throw new Problem("请先导入订阅");
                if(prepare(this)!=null)throw new Problem("请先允许 OneClash 使用系统 VPN");
                if(closing){stopEngine();return;}
                Builder b=new Builder().setSession("OneClash").setMtu(1500).setConfigureIntent(mainIntent())
                    .addAddress("198.18.0.1",30).addRoute("0.0.0.0",0).addDnsServer("198.18.0.2")
                    .addDisallowedApplication(getPackageName()).setBlocking(false);
                // Keep both capture routes on the same VPN descriptor as Wi-Fi
                // and mobile networks change. Outbound families are independent.
                b.addAddress("fdfe:dcba:9876::1",126).addRoute("::",0);
                if(Build.VERSION.SDK_INT>=29)b.setMetered(false);
                device=b.establish();
                if(device==null)throw new Problem("未获得系统 VPN 授权");
                app.resetTraffic();
                initialStart(s,request);
                if(closing){stopEngine();return;}
                app.phase=Phase.ONLINE;app.attention.resolve(Attention.Source.VPN);app.record("系统 VPN 已连接");updateNotice();app.change();
            }catch(Exception e){
                if(!closing&&app.service==this)app.attention.show(Attention.Source.VPN,problem(e));
                unavailable();
            }
        });
        return restartPolicy();
    }
    private void initialStart(Store.State current,OneClash.StartPlan request)throws Exception{
        Profile active=current.active();
        if(request!=null&&active.staged&&request.update==null)app.record("已沿用连接时的配置，新订阅仍待生效");
        if(request!=null&&request.update!=null){
            try{
                Profile fresh=new Profile(active);fresh.swap();
                // Preflight already checked this payload before staging. Rebuild
                // with today's rules and filters and require real VPN readiness
                // before recording it as the active version.
                fresh.index=Config.index(fresh);
                fresh.index.preserveSources(active,fresh);
                Store.State next=new Store.State(current);next.put(fresh,false);
                restart(next);
                if(closing)throw new Problem("连接已取消");
                app.save(next);
                app.record("已应用待生效的订阅更新");return;
            }catch(Exception e){
                if(closing)throw e;
                app.notice("暂存的配置未能启动，将沿用上次可用版本");
            }
        }
        restart(current);
    }
    // Keep the VpnService descriptor while only the child recovers. Avoid
    // restarting the app, mutating routing preferences or looping forever.
    void engineLost(Engine previous){
        if(closing||app.service!=this||app.connected!=previous)return;
        app.closeEngine(previous);
        long now=SystemClock.elapsedRealtime();
        if(now-lastFailure>120000)recoveryAttempts=0;
        lastFailure=now;
        if(!auto()||recoveryAttempts>=3){giveUp();return;}
        scheduleRecovery(++generation);
    }
    private void giveUp(){
        app.attention.show(Attention.Source.VPN,"内核已停止，请检查订阅后重新连接");
        unavailable();
    }
    // Keep the descriptor open after the retry budget is exhausted under
    // system lockdown. Do not infer system protection from a dead child.
    void unavailable(){
        if(!closing&&app.service==this&&device!=null&&lockdown()&&prepare(this)==null){
            generation++;holding=true;
            app.phase=Phase.BLOCKED;app.rx=app.tx=0;
            updateNotice("已阻止流量 · 轻触重试或退出系统保护");app.change();
        }else stopEngine();
    }
    void retry(){
        app.serial.execute(()->{
            if(!blocked()||app.service!=this)return;
            if(prepare(this)!=null){stopEngine();return;}
            holding=false;recoveryAttempts=0;lastFailure=SystemClock.elapsedRealtime();
            scheduleRecovery(++generation);
        });
    }
    private void scheduleRecovery(int request){
        if(closing||generation!=request||app.service!=this)return;
        if(!auto()||recoveryAttempts>=3){giveUp();return;}
        int delay=1<<recoveryAttempts++;
        app.phase=Phase.RETRY;app.record("内核中断，正在重试 "+recoveryAttempts+" / 3");app.change();
        updateNotice();
        app.watch.schedule(()->app.serial.execute(()->{
            if(closing||generation!=request||app.service!=this)return;
            if(prepare(this)!=null||!auto()){stopEngine();return;}
            try{
                restart(app.state);
                if(closing||app.service!=this)return;
                app.phase=Phase.ONLINE;app.attention.resolve(Attention.Source.VPN);app.record("VPN 已恢复");updateNotice();app.change();
            }catch(Exception e){
                if(closing)return;
                if(recoveryAttempts<3)scheduleRecovery(request);else giveUp();
            }
        }),delay,java.util.concurrent.TimeUnit.SECONDS);
    }
    void networkChanged(){
        if(closing||app.service!=this||app.connected==null)return;
        app.phase=Phase.ADJUSTING;updateNotice();app.change();
        app.networkBoundary("网络已切换");
        try{
            restart(app.state);
            synchronized(this){
                if(closing||app.service!=this)return;
                app.phase=Phase.ONLINE;
            }
            app.record("网络协议已自动调整");updateNotice();app.change();
        }catch(Exception e){
            if(!closing&&app.connected==null){
                long now=SystemClock.elapsedRealtime();
                if(now-lastFailure>120000)recoveryAttempts=0;
                lastFailure=now;scheduleRecovery(++generation);
            }
        }
    }
    void restart(Store.State s)throws Exception{
        if(device==null||closing)throw new Problem("VPN 已关闭");
        Engine old=app.connected;
        if(old!=null)app.closeEngine(old);
        boolean trial=Mihomo.trial(app);
        Engine next;
        try{next=Engine.start(app,s.active(),s,device);}
        catch(Exception failure){
            if(trial||app.core!=null&&!app.core.available(app))Mihomo.fallback(app);
            throw failure;
        }
        if(closing){next.close();throw new Problem("连接已取消");}
        try{
            Profile active=s.active(),bound=next.index.bind(active);
            if(bound!=active){
                if(s==app.state){
                    Store.State upgraded=new Store.State(s);upgraded.put(bound,false);app.save(upgraded);
                }else s.put(bound,false);
            }
            if(closing)throw new Problem("连接已取消");
            synchronized(this){
                if(closing||app.service!=this)throw new Problem("连接已取消");
                if(trial)Mihomo.confirmed(app);
                app.continueTraffic(next);
            }
        }catch(Exception failure){next.close();if(trial)Mihomo.fallback(app);throw failure;}
    }
    synchronized void requestStop(){
        if(closing)return;
        closing=true;
        if(app.service==this||app.service==null){
            app.invalidateStarts();wanted(false);app.cancelMeasurements("已断开连接");
        }
        if(app.service==this){app.phase=Phase.ENDING;app.change();}
        app.serial.execute(this::stopEngine);
    }
    void stopEngine(){
        closing=true;holding=false;generation++;
        if(app.service==this){
            wanted(false);
            Engine e=app.connected;
            if(e!=null)app.closeEngine(e);
            app.invalidateStarts();app.phase=Phase.STOPPED;app.resetTraffic();app.record("VPN 已断开");
        }
        if(device!=null){try{device.close();}catch(Exception ignored){}device=null;}
        if(app.service==this||app.service==null){
            stopForeground(STOP_FOREGROUND_REMOVE);stopSelf();
            if(app.service==this)app.service=null;
            app.change();
        }
        app.flushUsage(true);
    }
    @Override public void onRevoke(){requestStop();}
    @Override public void onDestroy(){
        if(app.service==this&&!closing)requestStop();
        super.onDestroy();
    }
}
