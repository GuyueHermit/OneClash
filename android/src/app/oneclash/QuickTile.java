package app.oneclash;

import android.app.PendingIntent;
import android.app.StatusBarManager;
import android.content.*;
import android.graphics.drawable.Icon;
import android.net.VpnService;
import android.os.Build;
import android.service.quicksettings.Tile;
import android.service.quicksettings.TileService;
import android.widget.Toast;

/** The tile exposes only connection state. No profile or node names on the lock screen. */
public final class QuickTile extends TileService {
    static boolean added(Context app){return app.getSharedPreferences("tile",MODE_PRIVATE).getBoolean("added",false);}
    private void remember(boolean value){
        getSharedPreferences("tile",MODE_PRIVATE).edit().putBoolean("added",value).apply();
        ((OneClash)getApplication()).change();
    }
    @Override public void onTileAdded(){super.onTileAdded();remember(true);}
    @Override public void onTileRemoved(){remember(false);super.onTileRemoved();}
    static void add(MainActivity activity){
        if(Build.VERSION.SDK_INT>=33)try{
            StatusBarManager manager=activity.getSystemService(StatusBarManager.class);
            if(manager!=null){
                manager.requestAddTileService(new ComponentName(activity,QuickTile.class),"OneClash",
                    Icon.createWithResource(activity,R.drawable.status),activity.getMainExecutor(),result->{
                        if(activity.isDestroyed())return;
                        if(result==StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_ADDED||
                           result==StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_ALREADY_ADDED){
                            activity.getSharedPreferences("tile",MODE_PRIVATE).edit().putBoolean("added",true).apply();
                            activity.app.change();
                            activity.notice(result==StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_ADDED?"已添加快捷开关":"已在快捷设置中");
                        }else if(result!=StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_NOT_ADDED)guide(activity);
                    });
                return;
            }
        }catch(RuntimeException ignored){}
        guide(activity);
    }
    private static void guide(MainActivity activity){
        activity.dialogs.text("添加快捷开关","下拉展开系统快捷设置，点编辑，把 OneClash 拖到常用开关。首次使用需要允许系统 VPN 请求。部分平板的控制中心不支持第三方开关。");
    }
    // In standard mode System UI binds us while the panel is visible.
    // Subscribe for that entire interval: a VPN start completes asynchronously.
    @Override public void onStartListening(){
        super.onStartListening();
        OneClash app=(OneClash)getApplication();
        app.listening=this;showStatus();
        Tunnel owner=app.service;
        if(owner!=null)owner.syncNotice();
    }
    private void release(){
        OneClash app=(OneClash)getApplication();
        if(app.listening==this)app.listening=null;
    }
    @Override public void onStopListening(){release();super.onStopListening();}
    @Override public void onDestroy(){release();super.onDestroy();}
    void showStatus(){
        OneClash app=(OneClash)getApplication();
        Tile tile=getQsTile();if(tile==null)return;
        Tunnel service=app.service;
        ConnectionView view=ConnectionView.read(app);
        String text=app.awaitingPermission?view.scope:view.title;
        tile.setLabel("OneClash");
        tile.setContentDescription("OneClash，"+text+"，"+view.button);
        if(Build.VERSION.SDK_INT>=29)tile.setSubtitle(text);
        if(Build.VERSION.SDK_INT>=30)tile.setStateDescription(text);
        tile.setState(service!=null&&service.stopping()?Tile.STATE_UNAVAILABLE:
            view.online?Tile.STATE_ACTIVE:Tile.STATE_INACTIVE);
        try{tile.updateTile();}catch(RuntimeException ignored){release();}
    }
    @Override public void onClick(){
        super.onClick();
        long ticket=((OneClash)getApplication()).ticket();
        if(isLocked()){unlockAndRun(()->toggle(ticket));return;}
        toggle(ticket);
    }
    private void toggle(long ticket){
        OneClash app=(OneClash)getApplication();
        if(app.ticket()!=ticket)return;
        Tunnel service=app.service;
        if(app.pendingStart()){app.cancelStart(ticket);return;}
        if(service!=null){
            if(service.alwaysOn()||service.blocked()){open(MainActivity.vpnControls(this,ticket),ticket);return;}
            if(!service.stopping())service.requestStop();
            return;
        }
        if(app.loading){open(TileConnect.class,ticket);return;}
        if(app.failed||app.state.active()==null){open(MainActivity.class,ticket);return;}
        if(!app.working.isEmpty()){open(MainActivity.class,ticket);return;}
        // The system panel can take time to open the consent activity. The
        // original request must survive that handoff and any foreground retry.
        long issued=app.beginStart();if(issued==0)return;
        try{
            if(VpnService.prepare(this)==null){
                startForegroundService(Tunnel.connect(this,issued));return;
            }
        }catch(RuntimeException unavailable){
            if(!app.validStart(issued))return;
        }
        open(TileConnect.class,issued);
    }
    private void open(Class<?> type,long ticket){
        Intent intent=new Intent(this,type);
        if(type==TileConnect.class)intent.putExtra("ticket",ticket);
        open(intent,ticket);
    }
    private void open(Intent intent,long ticket){
        boolean consent=intent.getComponent()!=null&&TileConnect.class.getName().equals(intent.getComponent().getClassName());
        intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
        if(!consent)intent.addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP);
        try{
            if(Build.VERSION.SDK_INT>=34)startActivityAndCollapse(PendingIntent.getActivity(this,(int)ticket,intent,
                PendingIntent.FLAG_IMMUTABLE));
            else startActivityAndCollapse(intent);
        }catch(RuntimeException e){
            if(consent)((OneClash)getApplication()).cancelStart(ticket);
            Toast.makeText(this,"请打开 OneClash 完成 VPN 授权",Toast.LENGTH_SHORT).show();
        }
    }
}
