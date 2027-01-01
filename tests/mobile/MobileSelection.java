package app.oneclash;

import android.util.Log;
import java.util.*;
import org.json.*;
import static app.oneclash.Util.*;

// Static OneVPN protocol mix. The local HTTP fixture is a positive control
// only. Naive parsing and absence here do not claim Naive peer delivery.
final class MobileSelection {
    private static final String[] NAMES={"East","West","TLS-1","TLS-2","QUIC"};
    private static final String NORMAL="proxies:\n"+
        "  - {name: East, type: http, server: 127.0.0.1, port: 18901, future: {yes-flag: true, count: 7, code: '0042'}}\n"+
        "  - {name: West, type: http, server: 127.0.0.1, port: 18902}\n";
    private static final String GROUP="proxy-groups:\n  - {name: Main, type: select, proxies: [East, West, TLS-1, TLS-2, QUIC]}\n"+
        "rules: ['MATCH,Main']\n";
    private static String body(String type){
        StringBuilder input=new StringBuilder(NORMAL);
        for(int i=2;i<NAMES.length;i++){
            boolean quic=i==4;
            input.append("  - {name: ").append(NAMES[i]).append(", type: ").append(type)
                .append(", server: 127.0.0.1, port: 32120, protocol: ").append(quic?"quic":"https")
                .append(", quic: ").append(quic).append(", udp: true, udp-over-tcp: true, udp-over-tcp-version: 2, username: onevpn, password: fixture-naive}\n");
        }
        return input.append(GROUP).toString();
    }
    static Profile profile(String pin,String type)throws Exception{
        Profile p=new Profile();
        p.body=body(type);p.title="Protocol checks";p.runtime=pin;
        p.selected.put("Main","West");p.selected.put("GLOBAL","Main");
        p.favorites.add("TLS-1");
        p=new Profile(p.encode().put("id","acd079d1-06ac-43fa-9d72-a21fa656adf3"));
        p.index=Config.index(p);
        return p;
    }
    static void verify(OneClash app,String pin,String tag,String type,int usable)throws Exception{
        Profile p=profile(pin,type);
        String original=p.encode().toString();
        Engine.validate(app,p,app.state);
        Config.Index index=p.index;
        Config.Node group=index.nodes.get("Main");
        if(index.count!=5||index.restricted!=5-usable||group.members.size()!=usable||
           !group.displayed().equals(Arrays.asList(NAMES))||!"West".equals(group.now)||!original.equals(p.encode().toString()))
            throw new AssertionError("protocol directory and preservation");
        try(Engine probe=Engine.start(app,p,app.state,null,new Engine.Probe())){
            JSONObject actual=probe.get("/proxies",9000).getJSONObject("proxies");
            if(!pin.equals(probe.runtime)||!tag.equals(probe.version)||!"West".equals(actual.getJSONObject("Main").getString("now")))
                throw new AssertionError("actual target and selected member");
            for(int i=0;i<NAMES.length;i++){
                String name=NAMES[i];
                if(actual.has(name)!=(i<usable)||index.blocked(name)!=(i>=usable)||probe.index.blocked(name)!=(i>=usable)||
                    i>=usable&&(!index.nodes.get(name).restriction.contains(tag)||probe.unchanged(name)||
                        probe.delay(name,"http://127.0.0.1:18899/delay")!=0))
                    throw new AssertionError("parser and actual membership "+i);
            }
            JSONObject extra=probe.graph.plan.getJSONArray("proxies").getJSONObject(0).getJSONObject("future");
            if(!(extra.get("count") instanceof Number)||!(extra.get("yes-flag") instanceof Boolean)||!"0042".equals(extra.get("code")))
                throw new AssertionError("raw unknown fields");
            if(probe.delay("West","http://127.0.0.1:18899/delay")<=0)throw new AssertionError("known positive proxy");
        }
        if(!original.equals(p.encode().toString())||!p.favorites.contains("TLS-1"))throw new AssertionError("profile changed");
    }
    private static void refuses(OneClash app,Profile p,String label)throws Exception{
        String original=p.encode().toString();
        try{Engine.validate(app,p,app.state);throw new AssertionError("unexpected acceptance "+label);}
        catch(Problem expected){}
        if(!original.equals(p.encode().toString()))throw new AssertionError("refusal mutated profile");
        Log.i("OneClashQA","PASS S04 "+label);
    }
    static void builtIn(OneClash app)throws Exception{
        if(!VpnSafety.laboratory(app)||app.service!=null||app.connected!=null)throw new SecurityException();
        MobileMigration.exercise(app);
        Log.i("OneClashQA","PASS U2 protected upgrade and downgrade backups");
        verify(app,"",CORE,"naive",5);
        Log.i("OneClashQA","PASS S01 native Naive 5/5");
        verify(app,"",CORE,"future-unknown",2);
        Log.i("OneClashQA","PASS S02 unknown isolated 2/5");
        Profile p=profile("","future-unknown");
        p.selected.put("Main","TLS-1");refuses(app,p,"unavailable pin");
        p=profile("","future-unknown");
        p.body=p.body.replace("type: http,","type: future-unknown,");refuses(app,p,"zero compatible");
        p=profile("","future-unknown");
        p.body=p.body.replace("port: 18901,","port: 18901, dialer-proxy: TLS-1,");refuses(app,p,"dependent exit");
        p=profile("","future-unknown");
        p.body=p.body.replace("proxies: [East, West, TLS-1, TLS-2, QUIC]","proxies: [East, West, Empty]}\n  - {name: Empty, type: select, proxies: [QUIC]");
        refuses(app,p,"empty nested selector");
        p=profile("","naive");
        p.body=p.body.replace("port: 18901,","port: 18901, ca-file: './untrusted.pem',");refuses(app,p,"local certificate");
        p=profile("","naive");p.body=body("module");refuses(app,p,"executable module");
        verify(app,"",CORE,"naive",5);
        Log.i("OneClashQA","PASS S01 fresh parser 5/5");
    }
}
