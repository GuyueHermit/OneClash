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
        if(saved!=null&&saved.getBoolean("prompt")){prompt=true;return;}
        OneClash app=(OneClash)getApplication();
        if(app.loading)app.serial.execute(()->app.main.post(this::connect));else connect();
    }
    private boolean prompt;
    @Override protected void onSaveInstanceState(Bundle state){
        super.onSaveInstanceState(state);state.putBoolean("prompt",prompt);
    }
    private void connect(){
        if(isFinishing()||isDestroyed())return;
        OneClash app=(OneClash)getApplication();
        try{
            if(app.failed||app.state.active()==null){startActivity(new Intent(this,MainActivity.class));finish();return;}
            if(app.service==null){
                Intent request=VpnService.prepare(this);
                if(request!=null){
                    if(prompt){finish();return;}
                    prompt=true;startActivityForResult(request,1);return;
                }
                startForegroundService(new Intent(this,Tunnel.class).setAction(Tunnel.START));
            }
        }catch(RuntimeException e){Toast.makeText(this,"无法启动 VPN，请打开 OneClash 检查权限",Toast.LENGTH_SHORT).show();}
        finish();
    }
    @Override protected void onActivityResult(int request,int result,Intent data){
        super.onActivityResult(request,result,data);
        if(request==1&&result==RESULT_OK)connect();else finish();
    }
}
