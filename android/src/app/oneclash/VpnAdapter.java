package app.oneclash;

import android.os.ParcelFileDescriptor;
import java.io.File;
import java.util.UUID;
import org.json.*;
import static app.oneclash.Util.*;

// The upstream Android binary can run a normal proxy without privileged
// package-table access. Only our adapter inherits the VpnService descriptor.
final class VpnAdapter {
    private final int port,dns;
    private final String key=UUID.randomUUID().toString(),resolver=UUID.randomUUID().toString();
    private final String name="oc-"+nonce();
    VpnAdapter(int control)throws Exception{
        int p,d;
        do{p=Engine.freePort();}while(p==control);
        do{d=Engine.freePort();}while(d==p||d==control);
        port=p;dns=d;
    }
    private JSONObject inlet(String tag,int p,String uuid)throws Exception{
        return object("type","vmess","name",name+tag,"listen","127.0.0.1","port",p,
            "users",new JSONArray().put(object("username","local","uuid",uuid,"alterId",0)));
    }
    void configure(JSONObject cfg)throws Exception{
        if(cfg.has("listeners")||cfg.has("tunnels"))throw new Problem("配置含额外监听");
        JSONArray proxies=cfg.optJSONArray("proxies");
        if(proxies==null)cfg.put("proxies",proxies=new JSONArray());
        proxies.put(object("type","dns","name",name));
        cfg.put("listeners",new JSONArray().put(inlet("-traffic",port,key))
            .put(inlet("-resolver",dns,resolver).put("proxy",name)));
    }
    CoreProcess start(OneClash app,File directory,ParcelFileDescriptor fd)throws Exception{
        File binary=new File(app.getApplicationInfo().nativeLibraryDir,"libvpn.so");
        // Check the installed adapter even if the selected engine is in another package.
        EngineInstall.verify(app);
        CoreProcess worker=new CoreProcess(binary,"",directory,
            bytes(object("Port",port,"DNS",dns,"Key",key,"Resolver",resolver).toString()),fd,false);
        try{worker.awaitAdapter();return worker;}
        catch(Throwable failure){worker.close();throw failure;}
    }
}
