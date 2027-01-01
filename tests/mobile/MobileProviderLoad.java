package app.oneclash;

import android.content.Intent;
import android.os.Build;
import android.os.SystemClock;
import android.util.Base64;
import android.view.View;
import java.net.*;
import java.util.concurrent.*;
import static app.oneclash.MobileRegression.*;
import static app.oneclash.Util.*;

// Supply both real providers through the capture path. The first and last
// entries have separate recorders. Every other entry goes to a third one.
final class MobileProviderLoad {
    final MobileRegression lab;
    final OneClash app;
    final ComponentChecks observer;
    final String pad=new String(new char[240]).replace('\0','x');
    final String first="⟦Alpha⟧ a0"+pad,last="⟦Beta⟧ b10499"+pad;
    String run,id,snapshot,pin;
    int reads;
    MobileProviderLoad(MobileRegression lab){
        this.lab=lab;app=lab.app;observer=new ComponentChecks(lab);
    }
    static void require(boolean value,String label){
        if(!value)throw new AssertionError("load "+label);
    }
    static long now(){return SystemClock.elapsedRealtime();}
    static long hostCpu(){return android.os.Process.getElapsedCpuTime();}
    private void frame(MainActivity window,Runnable task)throws Exception{
        CompletableFuture<Void> ready=new CompletableFuture<>();
        window.runOnUiThread(()->{
            try{
                task.run();
                UiSamples.afterFrame(window.root,()->ready.complete(null));
            }catch(Throwable error){ready.completeExceptionally(error);}
        });
        ready.get(15,TimeUnit.SECONDS);
    }
    private void tap(String role,String target)throws Exception{
        require(app.screen==null&&app.working.isEmpty(),"activity idle");
        MobileChecks current=MobileChecks.loadScreen(run);
        current.runOnUiThread(()->current.startActivity(new Intent(current,MainActivity.class)));
        require(lab.waitFor(()->app.screen instanceof MainActivity,10000),"open");
        MainActivity window=(MainActivity)app.screen;
        try{
            frame(window,()->{});
            long start=now();
            frame(window,()->window.openGroup("M",false));
            long visible=now()-start;
            int[] rows=new int[1];
            start=now();
            frame(window,()->{
                NodeScreen page=window.pages.nodes;
                require(page!=null&&page.index==app.index()&&page.filtered.size()==21000&&page.targets.size()==21000&&
                    first.equals(page.filtered.get(0))&&last.equals(page.filtered.get(20999)),"live rows");
                rows[0]=page.rows.size();
                require(rows[0]==window.layout.columns*18&&page.rows.containsKey(first),"bounded page");
                page.search.setText(target.equals(last)?"b10499":"a0x");
            });
            long filtered=now()-start;
            Engine previous=app.connected;
            FutureTask<Boolean> click=new FutureTask<>(()->{
                NodeScreen page=window.pages.nodes;
                View row=page.rows.get(target);
                return page.filtered.size()==1&&page.targets.size()==1&&page.rows.size()==1&&
                    row!=null&&row.isLaidOut()&&row.isEnabled()&&!row.isSelected()&&row.performClick();
            });
            window.runOnUiThread(click);
            require(click.get(5,TimeUnit.SECONDS),"node tap");
            require(lab.waitFor(()->app.working.isEmpty()&&app.online()&&previous!=app.connected,60000),"node switch");
            require(target.equals(app.state.active().selected.get("M"))&&target.equals(app.index().selected("rule")),"selection");
            observer.sample("LOAD PAGE "+role+" "+rows[0]+" "+visible+" "+filtered);
        }finally{
            window.runOnUiThread(window::finish);
            require(lab.waitFor(()->app.screen==null,5000),"window release");
        }
    }
    private void closed(Engine prior)throws Exception{
        require(!prior.alive()&&!prior.files.home.exists(),"worker release");
        if(app.connected==null||app.connected.port!=prior.port){
            try(ServerSocket socket=new ServerSocket()){
                socket.setReuseAddress(true);
                socket.bind(new InetSocketAddress(InetAddress.getByName("127.0.0.1"),prior.port));
            }
        }
    }
    private static Object field(Object owner,String name)throws Exception{
        java.lang.reflect.Field f=owner.getClass().getDeclaredField(name);
        f.setAccessible(true);return f.get(owner);
    }
    private static void released(Engine live)throws Exception{
        require(field(live.files,"config")==null&&((java.util.Map<?,?>)field(live.files,"resources")).isEmpty()&&
            ((java.util.Map<?,?>)field(live.graph.files,"files")).isEmpty()&&
            ((java.util.Map<?,?>)field(live.graph,"directory")).isEmpty(),"retained startup data");
        try{
            live.graph.files.attach(live.files);
            throw new AssertionError("released graph was reusable");
        }catch(Problem expected){require(expected.getMessage().contains("已释放"),"release guard");}
    }
    private void stage(int n,boolean component,boolean tail,OneClash.Task action)throws Exception{
        Engine previous=app.connected;
        long start=now(),cpuStart=hostCpu();
        action.run();
        long elapsed=now()-start,used=hostCpu()-cpuStart;
        Engine live=app.connected;
        boolean changed=live!=null&&live!=previous&&app.online();
        String key=tail?last:first,role=component?"component":"builtin";
        require(changed&&live.childPid()>1&&live.runtime.equals(component?pin:"")&&
            (!live.runtime.isEmpty())==component&&CoreInstall.busy(app)==component,"live identity "+n);
        if(previous!=null)closed(previous);
        released(live);
        MobileTransport.verify(lab,"load",live.runtime);
        Config.Index index=app.index();
        Profile stored=app.store.load().active();
        require(index.count==21000&&index.restricted==0&&index.providers.size()==2&&
            index.nodes.get("M").members.size()==21000&&key.equals(index.selected("rule"))&&
            index.nodes.get(key).raw().equals(live.get("/proxies/M",3000).getString("now"))&&
            id.equals(stored.id)&&snapshot.equals(stored.snapshot)&&live.runtime.equals(stored.runtime)&&
            key.equals(stored.selected.get("M"))&&stored.favorites.contains(last),"frozen selection "+n);
        int[] before=lab.counts();
        String response=lab.call("vpn/load-"+run.substring(0,12)+"-"+n);
        int[] after=lab.counts();
        require(response.equals(tail?"verified 18902":"verified 18901")&&after[3]==reads+2,"actual route "+n);
        for(int slot=0;slot<3;slot++)require(after[slot]-before[slot]==(slot==(tail?1:0)?1:0),"receipt count");
        int pid=live.childPid();
        long peak=memory("self"),sealed=disk(app.store.profileDir(stored)),runtime=disk(live.files.home);
        int fds=MobileSoak.handles("self");
        require(peak>0&&sealed>0&&fds>0,"app counters");
        // Android does not give the host access to the component's /proc.
        // Keep unavailable counters explicit. The shell checks the live UID.
        String child="na na na";
        if(!component){
            long rss=memory(""+pid),process=cpu(pid);
            int count=MobileSoak.handles(""+pid);
            require(rss>0&&count>0&&process>=0,"child counters");
            child=rss+" "+process+" "+count;
        }
        observer.sample("LOAD STEP "+n+" "+role+" "+live.version+" "+live.binary()+" "+pid+" "+
            (tail?"B":"A")+" "+elapsed+" "+used+" "+peak+" "+fds+" "+sealed+" "+runtime+" "+child+" released");
        observer.observe(run+"."+n);
    }
    private void refused(String reason,OneClash.Task attempted,String message)throws Exception{
        Store.State kept=app.state;
        Engine live=app.connected;
        int pid=live.childPid();
        String stored=app.store.load().json().toString();
        try{
            lab.serial(attempted);
            throw new AssertionError("load accepted "+reason);
        }catch(Problem rejected){
            require(rejected.getMessage().contains(message),"unrelated failure "+reason);
        }
        require(app.state==kept&&app.online()&&app.connected==live&&pid==live.childPid()&&live.alive()&&
            !CoreInstall.busy(app)&&stored.equals(app.store.load().json().toString()),"retained worker "+reason);
        int[] before=lab.counts();
        String response=lab.call("vpn/load-"+run.substring(0,12)+"-"+reason);
        int[] after=lab.counts();
        require("verified 18901".equals(response)&&after[0]==before[0]+1&&after[1]==before[1]&&
            after[2]==before[2]&&after[3]==reads+2,"retained receiver "+reason);
        observer.sample("LOAD GUARD "+reason+" "+pid+" A");
    }
    private void guards()throws Exception{
        int[] checks={0};
        Profile selected=app.state.active();
        refused("cancel",()->app.useRuntime(selected,pin,()->{checks[0]++;return false;}),"配置或连接已变化");
        require(checks[0]==1,"late cancellation");
        Config.Node seen=app.index().nodes.get(last);
        String proof=seen.proof;
        require(proof!=null&&proof.length()==64,"source proof");
        try{
            seen.proof=CoreFiles.hash(bytes("changed"));
            refused("changed",()->app.choose("M",last),"节点来源已变化");
        }finally{seen.proof=proof;}
    }
    void run(Intent intent)throws Exception{
        run=intent.getStringExtra("load");
        if(!VpnSafety.laboratory(app)||run==null||!run.matches("[a-f0-9]{32}")||Build.VERSION.SDK_INT!=36||
           app.service!=null||app.connected!=null||app.testing||app.screen!=null)throw new SecurityException();
        Store.State before=app.state;
        for(Profile profile:before.profiles)
            if(!profile.url.isEmpty()&&!profile.url.startsWith(lab.origin))throw new SecurityException();
        pin=ComponentChecks.selectedPin(app,intent.getStringExtra("receipt"));
        long capture;
        try{
            Profile p=lab.profile("Load","proxy-providers:\n  Alpha: {type: http, proxy: DIRECT, url: '"+lab.origin+"big/a', interval: 86400}\n"+
                "  Beta: {type: http, proxy: DIRECT, url: '"+lab.origin+"big/b', interval: 86400}\n"+
                "proxy-groups: [{name: M, type: select, use: [Alpha, Beta]}]\n"+
                "dns: {enable: true, enhanced-mode: redir-host, nameserver: ['127.0.0.1:18892']}\n"+
                "rules: ['MATCH,M']\n");
            p.selected.put("M",last);p.selected.put("GLOBAL","M");p.favorites.add(last);
            id=p.id;
            reads=lab.counts()[3];
            long begin=now();
            ProviderFiles.capture(app,p,new Request(),true);
            capture=now()-begin;
            snapshot=p.snapshot;
            require(!snapshot.isEmpty()&&lab.counts()[3]==reads+2,"capture");
            Store.State next=new Store.State(before);
            next.put(p,true);next.mode="rule";next.test=lab.origin+"delay";
            lab.serial(()->app.save(next));
            stage(0,false,true,lab::start);
            stage(1,false,false,()->tap("builtin",first));
            guards();
            stage(2,true,false,()->lab.serial(()->app.useRuntime(app.state.active(),pin)));
            stage(3,true,true,()->tap("component",last));
            stage(4,false,true,()->lab.serial(()->app.useRuntime(app.state.active(),"")));
            Engine worker=app.connected;
            lab.stop();closed(worker);
            stage(5,false,true,lab::start);
            require(lab.counts()[3]==reads+2,"unexpected refresh");
        }finally{
            Engine end=app.connected;
            lab.stop();
            if(end!=null)closed(end);
            lab.serial(()->{
                app.save(before);
                lab.releaseFixtures(before);
            });
            require(before.json().toString().equals(app.store.load().json().toString()),"restore");
        }
        String frame="LOAD DONE "+run+" 21000 2 0 "+capture+" "+CoreFiles.hash(bytes(id+" "+snapshot));
        observer.receipt(run,frame);
        lab.log(frame);
    }
}
