package app.oneclash;

import android.app.Activity;
import android.content.Intent;
import android.net.VpnService;
import android.os.Bundle;
import android.widget.Toast;

// Not exported. Only a tap on the system tile can enter this consent path.
// A regular launcher/deep-link intent is never treated as a connection request.
public final class TileConnect extends Activity {
    @Override protected void onCreate(Bundle saved){
        super.onCreate(saved);
        ticket=saved==null?getIntent().getLongExtra("ticket",0):saved.getLong("ticket");
        if(saved!=null&&saved.getBoolean("prompt")){prompt=true;return;}
        OneClash app=(OneClash)getApplication();
        if(app.loading)app.serial.execute(()->app.main.post(this::connect));else connect();
    }
    private boolean prompt;
    private long ticket;
    @Override protected void onSaveInstanceState(Bundle state){
        super.onSaveInstanceState(state);state.putBoolean("prompt",prompt);state.putLong("ticket",ticket);
    }
    private void connect(){
        if(isFinishing()||isDestroyed())return;
        OneClash app=(OneClash)getApplication();
        try{
            if(app.ticket()!=ticket){finish();return;}
            if(app.failed||app.state.active()==null){startActivity(new Intent(this,MainActivity.class));finish();return;}
            if(app.service==null){
                // A cold process may still have been loading when tapped.
                // Otherwise the tile already captured the measured revision.
                if(!prompt&&!app.pendingStart())ticket=app.beginStart();
                if(!app.validStart(ticket)){finish();return;}
                Intent request=VpnService.prepare(this);
                if(request!=null){
                    if(prompt){app.cancelStart(ticket);finish();return;}
                    prompt=true;app.authorize(ticket,true);startActivityForResult(request,1);return;
                }
                app.authorize(ticket,false);startForegroundService(Tunnel.connect(this,ticket));
            }
        }catch(RuntimeException e){if(app.validStart(ticket)){app.cancelStart(ticket);app.attention.show(Attention.Source.VPN,"无法启动 VPN，请检查权限");}Toast.makeText(this,"无法启动 VPN，请打开 OneClash 检查权限",Toast.LENGTH_SHORT).show();}
        finish();
    }
    @Override protected void onActivityResult(int request,int result,Intent data){
        super.onActivityResult(request,result,data);
        if(request==1&&result==RESULT_OK)connect();else{
            OneClash app=(OneClash)getApplication();
            if(app.validStart(ticket)){app.cancelStart(ticket);app.attention.show(Attention.Source.VPN,"未授权 VPN，网络未变更");}
            finish();
        }
    }
}
