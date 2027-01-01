package app.oneclash;

import android.app.*;
import android.content.Intent;
import android.os.*;
import android.view.*;
import android.widget.*;
import java.io.*;
import java.lang.ref.WeakReference;
import java.util.*;
import org.json.*;

// Compiled only into Android's test-only app. The sandbox launches the actual
// MainActivity. No profile, measurement or selected group comes from the host.
public final class UiSamples extends Activity {
    static final String TAG="OneClashUI";
    OneClash app;
    Store original;
    String initialId;
    String scene;
    JSONObject data;
    long end;
    boolean live;
    static void log(String text){android.util.Log.i(TAG,text);}
    @Override public void onCreate(Bundle saved){
        super.onCreate(saved);
        if(!"app.oneclash.sandbox".equals(getPackageName())||!"ranchu".equals(Build.HARDWARE)||
            !"x86_64".equals(Build.SUPPORTED_ABIS[0])||saved!=null){finish();return;}
        String run=getIntent().getStringExtra("run");
        if(run!=null&&run.matches("[0-9a-f]{32}"))log("BEGIN "+run);
        scene=getIntent().getStringExtra("scene");
        if(scene==null)scene="home";
        live=getIntent().getBooleanExtra("live",false);
        app=(OneClash)getApplication();end=SystemClock.uptimeMillis()+45000;
        start();
    }
    static void afterReport(MainActivity a,Runnable next){
        awaitReport(a,next,SystemClock.uptimeMillis()+10000);
    }
    private static void awaitReport(MainActivity a,Runnable next,long end){
        if(SystemClock.uptimeMillis()>end)throw new AssertionError("diagnostic timeout");
        if(a.dialogs.visible!=null&&dialog(a).findViewWithTag("diagnostics.expand")!=null)next.run();
        else a.app.main.postDelayed(()->awaitReport(a,next,end),30);
    }
    void retry(Runnable action){
        if(SystemClock.uptimeMillis()>end)throw new AssertionError("fixture timeout "+scene);
        app.main.postDelayed(action,50);
    }
    void start(){
        if(app.loading||app.restoring){retry(this::start);return;}
        if(app.service!=null||app.failed)throw new AssertionError("expected a fresh sandbox process");
        try(InputStream in=getAssets().open("UiScenario.json")){
            ByteArrayOutputStream dst=new ByteArrayOutputStream();byte[] buf=new byte[4096];
            for(int n;(n=in.read(buf))>0;)dst.write(buf,0,n);
            original=app.store;initialId=app.state.activeId;
            data=new JSONObject(dst.toString("UTF-8"));app.state=model();
            app.store=sampleStore(app);
            app.usage=new Usage(app.store);
            if(!live&&app.state.active()!=null){
                JSONObject row=Util.object("Node",data.getString("selected"),"Down",data.getLong("down"),"Up",data.getLong("up"));
                app.usage.observe(new Object(),"sample",Util.object("downloadTotal",row.getLong("Down"),"uploadTotal",row.getLong("Up")),java.time.LocalDate.now());
            }
        }catch(Exception e){throw new AssertionError(e);}
        if(live){
            if(android.net.VpnService.prepare(this)!=null)throw new AssertionError("run sandbox VPN checks first");
            startForegroundService(Tunnel.connect(this,app.ticket()));
        }
        show();
    }
    // A screenshot may save a favorite, change modes or start a real loopback
    // session. Never overwrite the service suite's profiles, watermarks or files.
    static Store sampleStore(OneClash app){
        File space=new File(app.getCacheDir(),"ui-scene-"+UUID.randomUUID());
        return new Store(new android.content.ContextWrapper(app){
            @Override public File getNoBackupFilesDir(){return space;}
        });
    }
    Store.State model()throws Exception{
        Store.State s=new Store.State();s.illustration=!scene.equals("plain")&&!scene.startsWith("check-plain");
        s.systemHeadings=getIntent().getBooleanExtra("system",false);s.theme=scene.contains("dark")?"dark":"light";
        if(scene.equals("empty")||scene.equals("import-error")||scene.equals("check-import")||scene.equals("check-drafts"))return s;
        boolean reject=scene.equals("reject")||scene.equals("check-repair"),held=reject||scene.equals("held");
        Profile p=new Profile();p.title=data.getString("title");p.hours=0;p.url="https://source.invalid";
        p.refreshed=System.currentTimeMillis()-1800000;
        String main=data.getString("group"),other=data.getString("other");
        String selected=reject?"REJECT":data.getString("selected");
        p.selected.put(main,selected);p.selected.put(other,held?data.getString("missing"):data.getString("selected"));
        Config.Index index=new Config.Index();p.index=index;
        JSONArray nodes=data.getJSONArray("nodes"),names=new JSONArray();
        StringBuilder yaml=new StringBuilder("proxies:\n");
        int count=scene.equals("perf")||scene.equals("large")||scene.equals("check-navigation")?1000:nodes.length();
        for(int i=0;i<count;i++){
            JSONArray row=nodes.optJSONArray(i);
            String name=row!=null?row.getString(0):String.format(Locale.ROOT,"线路 %04d",i+1);
            if(row!=null&&row.getBoolean(3))p.favorites.add(name);
            app.latency.put(name,row!=null?row.getInt(2):i%320+2);
            index.put(new Config.Node(name,row!=null?row.getString(1):"http",null,null,false));names.put(name);
            yaml.append("  - {name: '").append(name).append("', type: http, server: 127.0.0.1, port: 18083}\n");
        }
        index.put(new Config.Node("DIRECT","Direct",null,null,false));
        index.put(new Config.Node("REJECT","Reject",null,null,false));
        JSONArray direct=new JSONArray(names.toString()).put("DIRECT");
        if(reject)names.put("REJECT");
        index.put(new Config.Node(main,"Selector",names,selected,false));
        Config.Node aux=new Config.Node(other,"Selector",direct,data.getString("selected"),false);
        if(held)aux.now="REJECT";
        index.put(aux);
        index.put(new Config.Node("GLOBAL","Selector",new JSONArray().put(main).put(other).put("DIRECT"),main,false));
        for(int i=0;i<(count==1000?10000:6);i++)
            index.rules.add(String.format(Locale.ROOT,"DOMAIN-SUFFIX,demo%04d.example,%s",i,i%3==0?other:main));
        p.body=yaml.append("proxy-groups:\n  - {name: ").append(main).append(", type: select, proxies: ").append(names)
            .append("}\n  - {name: ").append(other).append(", type: select, proxies: ").append(direct)
            .append("}\nrules:\n  - MATCH,REJECT\n").toString();
        if(scene.startsWith("profiles")){
            Profile second=new Profile();second.title="本地备用 · 配置 02";second.body=p.body;
            second.index=Config.index(second);second.refreshed=p.refreshed;s.put(second,false);
            p.staged=true;p.alternate=p.body+"\n";p.hours=6;
            p.refreshed=System.currentTimeMillis()-60000;
        }
        if(scene.equals("check-access")||scene.startsWith("pending")){
            p.title="上海 · 繁體 日本語 🇭🇰 東京 02 · Example 线路组后缀 1234567890";
            p.staged=true;p.alternate=p.body+"\\n";
        }
        s.put(p,true);return s;
    }
    void show(){
        if(live&&!app.online()){retry(this::show);return;}
        startActivity(new Intent(this,MainActivity.class));
        retry(this::ready);
    }
    void ready(){
        if(!(app.screen instanceof MainActivity)){retry(this::ready);return;}
        MainActivity a=(MainActivity)app.screen;
        if(!a.root.isLaidOut()){retry(this::ready);return;}
        if(live)app.since=SystemClock.elapsedRealtime()-data.optInt("seconds")*1000L;
        if(live||scene.equals("empty")||scene.equals("home")||scene.equals("dark"))StyleChecks.frame(a);
        if(scene.equals("check-starting")){
            StyleChecks.starting(a);return;
        }
        if(scene.equals("check-home")){
            View home=a.root;
            View power=home.findViewWithTag("home.power"),route=home.findViewWithTag("home.route");
            if(power==null||route==null||!power.isClickable()||!route.isClickable())throw new AssertionError("A11 missing controls");
            if(!"开始连接".contentEquals(power.getContentDescription()))throw new AssertionError("A05 offline power");
            if(!all(home,Design.Plot.class).isEmpty())throw new AssertionError("A10 empty chart");
            View hero=home.findViewWithTag("home.hero");
            if(all(hero,TextView.class).stream().filter(t->t.getVisibility()==View.VISIBLE).count()!=1||
                MobileMetrics.find(home,"实时流量")!=null||MobileMetrics.find(home,"Android VPN")!=null)
                throw new AssertionError("A10 ordinary offline home must not repeat the action or show a live placeholder");
            long bytes=data.optLong("down")+data.optLong("up");
            if(all(home,TextView.class).stream().noneMatch(t->("今日   "+Util.size(bytes)).contentEquals(t.getText())))
                throw new AssertionError("A10 fixed offline usage unavailable");
            if(!new Store.State(app.state).illustration||!app.state.json().optBoolean("illustration"))
                throw new AssertionError("A10 illustration default");
            if(!route.getContentDescription().toString().contains("上次"))throw new AssertionError("V12 route lacks age");
            View theme=home.findViewWithTag("home.theme");
            theme.performClick();
            List<TextView> menu=all(a.dialogs.area,TextView.class);
            if(menu.stream().noneMatch(t->"跟随系统".contentEquals(t.getText()))||menu.stream().filter(View::isSelected).count()!=1)
                throw new AssertionError("V13 missing system or selected theme");
            a.dialogs.dismiss();
            log("PASS V12 V13 offline sample and three-way quick theme menu");
            log("PASS A05 A10 A11 initial frame has power, selectable group, usage and no empty plot");
        }
        if(scene.startsWith("controls")){new ControlSamples(a,scene);return;}
        if(scene.equals("check-soak")){new UiStability(a).check();return;}
        if(scene.equals("check-access")){new AccessChecks(a).run();return;}
        if(scene.startsWith("check-art")||scene.startsWith("check-plain")){
            new StyleChecks(a).begin(scene);return;
        }
        if(scene.startsWith("spinner")){
            a.go(3);a.dialogs.rule(app.state.active(),-1);
            View field=dialog(a).findViewWithTag("form.type");
            afterFrame(field,()->{field.requestFocus();field.performClick();log("READY "+scene);});
            return;
        }
        if(scene.equals("check-navigation")){new NavigationChecks(this).begin(a);return;}
        if(scene.equals("busy")){
            app.testing=true;app.total=8;app.tested=3;
            app.download=new Util.Request();app.checkingUpdate=false;app.transferProgress(6*1048576,16*1048576,1);
            a.go(1);
        }
        if(scene.equals("back-stack")){
            a.go(1);a.openGroup("GLOBAL",false);a.openGroup(app.index().primary(),true);
            a.pages.nodes.search.setText("东京");a.pages.nodes.measurements();
        }
        if(scene.equals("check-repair")){
            try{UiChecks.repair(a,data);}catch(Exception e){throw new AssertionError(e);}
        }
        if(scene.equals("check-errors")){
            Attention issues=app.attention;
            issues.show(Attention.Source.CHECK,"请检查网络 https://example.invalid/?token=CANARY");
            Attention.Issue first=issues.latest();
            issues.show(Attention.Source.CHECK,"网络错误，稍后重试");
            issues.dismiss(first);
            UiChecks.check(!first.text.contains("CANARY")&&app.error.contains("网络错误"),"stale action or URL");
            a.go(4);a.go(0);a.tick();
            TextView current=a.root.findViewWithTag("issue.text");
            UiChecks.check(current.getText().toString().contains("网络错误")&&
                "重试检查".contentEquals(a.root.findViewWithTag("issue.action").getContentDescription()),"check persists across navigation");
            issues.show(Attention.Source.VPN,"VPN 未就绪");a.changed();
            a.root.findViewWithTag("issue.action").performClick();
            UiChecks.check(dialog(a)!=null,"diagnosis from error");a.dialogs.dismiss();
            a.root.findViewWithTag("issue.dismiss").performClick();
            UiChecks.check(app.error.contains("网络错误"),"dismissing one problem must keep other errors");
            issues.resolve(Attention.Source.CHECK);a.changed();
            UiChecks.check(a.root.findViewWithTag("issue.text")==null,"resolved issue");
            log("PASS A11 A12 scoped error lifetime, retry, diagnosis, safe dismissal");
        }
        if(scene.equals("issue"))app.attention.show(Attention.Source.VPN,"系统未允许启动 VPN 前台服务，请从 OneClash 主界面重新连接");
        if(scene.equals("check-privacy")){
            new PrivacyChecks(this).run(a);return;
        }
        if(scene.equals("covered"))FeedbackScreen.enter(a);
        if(scene.equals("check-update")){
            try{new UpdateUiChecks(this).run(a);}catch(IOException e){throw new AssertionError(e);}
            return;
        }
        if(scene.equals("check-report")){
            app.record("canary.example demo.exe https://secret.invalid/token");
            a.dialogs.logs();EditText query=dialog(a).findViewWithTag("logs.search");query.setText("canary");
            UiChecks.check(all(dialog(a),TextView.class).stream().anyMatch(t->t.getText().toString().contains("canary.example")),
                "local logs remain searchable and separate");
            tap(dialog(a),"运行诊断");
            afterReport(a,()->{
                View fold=dialog(a).findViewWithTag("diagnostics.expand");
                tap(dialog(a),"展开详情");
                UiChecks.check(fold==dialog(a).findViewWithTag("diagnostics.expand")&&fold.isSelected()&&
                    "收起详情".contentEquals(fold.getContentDescription()),"A11 report toggle keeps its accessible target");
                tap(dialog(a),"复制诊断摘要");
                TextView summary=dialog(a).findViewWithTag("diagnostics.summary");
                String copy=summary.getText().toString();
                UiChecks.check(copy.contains("Mihomo")&&!copy.contains(app.state.active().title)&&!copy.contains("source.invalid")&&
                    !copy.contains("demo.exe")&&!copy.contains("canary")&&!copy.contains("secret")&&!copy.contains("127.0.0.1"),
                    "A11 summary preview excludes host, process, source, log, token and profile");
                tap(dialog(a),"返回诊断");tap(dialog(a),"收起详情");
                afterFrame(a.root,()->log("READY "+scene));
            });
            return;
        }
        if(scene.equals("diagnose-empty")){
            app.state=new Store.State();a.dialogs.diagnostics();
            afterReport(a,()->afterFrame(a.root,()->log("READY "+scene)));return;
        }
        if(scene.equals("check-flows")){
            try{checkFlows(a);}catch(Exception ex){throw new AssertionError(ex);}
        }
        if(scene.equals("usage"))a.dialogs.usage();
        if(scene.equals("check-usage")){
            long before=app.usage.limit(),total=app.usage.read(java.time.LocalDate.now(),true).total.sum();
            a.dialogs.usage();
            View root=dialog(a);EditText amount=root.findViewWithTag("usage.threshold");
            amount.requestFocus();amount.setText("123");amount.setSelection(1,2);
            tap(root,"本月");tap(root,"按应用 · 不可用");tap(root,"清零本机统计");tap(root,"取消清零");
            if(amount!=root.findViewWithTag("usage.threshold")||amount.getSelectionStart()!=1||
                !amount.getText().toString().equals("123"))throw new AssertionError("A09 draft control");
            afterFrame(root,()->{a.recreate();retry(()->afterUsage(a,before,total));});return;
        }
        if(scene.equals("check-import")){new ImportChecks(app).start(a);return;}
        if(scene.equals("check-data")){new DataChecks(a).start();return;}
        if(scene.equals("check-selection")){new SelectionUiChecks(a).start();return;}
        if(scene.equals("check-retry")){new RetryChecks(a).start();return;}
        if(scene.equals("check-drafts")){new DraftChecks(a).start();return;}
        if(scene.equals("check-forms")){new FormChecks(a).start();return;}
        if(scene.equals("check-state")){
            try{UiChecks.visuals(a,data);UiChecks.state(a);}catch(Exception e){throw new AssertionError(e);}
        }
        if(scene.equals("perf")){
            for(int i=0;i<800;i++)app.record("event-"+i+".example");
            bench(a,1);return;
        }
        if(scene.contains("nodes")||scene.equals("large"))a.go(1);
        else if(scene.startsWith("profiles")){
            a.go(2);
            if(a.root.findViewWithTag("home.route")!=null||all(a.root,TextView.class).stream().noneMatch(v->"立即应用".contentEquals(v.getText())))
                throw new AssertionError("A09 staged update not visible");
            if(scene.equals("profiles-more"))tap(a.root,"更多");
        }
        else if(scene.equals("rules"))a.go(3);
        else if(scene.startsWith("settings")){
            a.go(4);
            for(String key:new String[]{"diagnostics","flows","logs","recovery","background","speed","usage","art","quick","update","licenses","help"})
                if(a.root.findViewWithTag("settings."+key)==null)throw new AssertionError("missing setting "+key);
            if(scene.equals("settings-end"))a.scroll.post(()->a.scroll.fullScroll(View.FOCUS_DOWN));
        }
        else if(scene.equals("import-error")){
            a.dialogs.addProfile(0);
            View root=dialog(a);
            EditText link=all(root,EditText.class).get(1);link.requestFocus();link.setText("invalid");
            tap(root,"导入");
        }
        else if(scene.equals("observe")){
            a.dialogs.addProfile(0);
            all(dialog(a),EditText.class).get(1).setText("invalid");
            tap(dialog(a),"粘贴配置");tap(dialog(a),"订阅链接");
            log("OBS retained link="+all(dialog(a),EditText.class).get(1).length());
            a.dialogs.dismiss();a.go(1);all(a.root,EditText.class).get(0).setText("东京");
            a.go(4);a.go(1);log("OBS retained filter="+a.nav.visit().here().filter);
        }
        afterFrame(a.root,()->{
            if(scene.equals("profiles")){
                TextView current=a.root.findViewWithTag("profiles.current");
                if(current==null||current.getLineCount()<1||current.getLayout().getEllipsisCount(current.getLineCount()-1)>0)
                    throw new AssertionError("A09 sample profile name truncated");
            }
            log("READY "+scene+" width="+a.width+" body="+a.bodyWidth+" split="+a.split);
        });
    }
    void checkFlows(MainActivity a)throws Exception{
        if(!app.online())throw new AssertionError("needs the disposable VPN fixture");
        Engine original=app.connected;
        long now=System.currentTimeMillis();
        JSONObject target=new JSONObject().put("id","first").put("start",java.time.Instant.ofEpochMilli(now-37000).toString())
            .put("metadata",new JSONObject().put("network","tcp").put("host","demo.example").put("destinationIP","192.0.2.2")
                .put("destinationPort","443")).put("chains",new JSONArray().put("Tokyo").put("Main"))
            .put("rule","DomainSuffix").put("rulePayload","example").put("download",1048576).put("upload",0);
        JSONObject second=new JSONObject(target.toString()).put("id","second");
        second.getJSONObject("metadata").put("host","other.example");
        synchronized(app){app.flows=new JSONArray().put(target).put(second);app.flowsAt=now;app.sampleFailed=false;}
        synchronized(app){
            app.sampleFailed=true;a.tick();
            UiChecks.check(all(a.root,TextView.class).stream().anyMatch(t->t.getText().toString().contains("上次采样")),
                "A12 unsuccessful read dates the last sample");
            app.sampleFailed=false;a.tick();
        }
        FlowSnapshot.Item item=new FlowSnapshot.Item(target);
        UiChecks.check(FlowSnapshot.contains(app.flows,item)&&!FlowSnapshot.contains(new JSONArray().put(second),item)&&
            !FlowSnapshot.contains(new JSONArray().put(new JSONObject(target.toString()).put("start","later")),item)&&
            !FlowSnapshot.contains(new JSONArray().put(new JSONObject()),new FlowSnapshot.Item(new JSONObject())),
            "flow identity requires a nonempty ID, original host and start instant");
        a.dialogs.flows();View root=dialog(a);EditText search=root.findViewWithTag("flows.search");
        search.setText("demo");
        View row=root.findViewWithTag("flows.item.first");
        app.flows=new JSONArray().put(second);
        UiChecks.check(row!=null&&root.findViewWithTag("flows.item.second")==null,"flow filter freezes the original target");
        tap(root,"关闭全部连接");
        UiChecks.check(all(dialog(a),TextView.class).stream().anyMatch(t->t.getText().toString().contains("筛选以外")),
            "all connections confirmation includes hidden rows");
        tap(dialog(a),"取消");tap(dialog(a),"清空筛选");
        UiChecks.check(dialog(a).findViewWithTag("flows.item.second")!=null&&app.connected==original,
            "clearing filter and cancelling close-all leave engine unchanged");
        dialog(a).findViewWithTag("flows.item.first").performClick();
        tap(dialog(a),"关闭此连接");tap(dialog(a),"取消");
        UiChecks.check(all(dialog(a),TextView.class).stream().anyMatch(t->"demo.example:443".contentEquals(t.getText()))&&
            "00:00:37".equals(item.duration(now))&&"Main  ›  Tokyo".equals(item.chain)&&app.connected==original,
            "single detail and cancel retain the intended target, duration, route and original tunnel");
    }
    void afterUsage(MainActivity old,long before,long total){
        if(!(app.screen instanceof MainActivity)||old==app.screen){retry(()->afterUsage(old,before,total));return;}
        MainActivity a=(MainActivity)app.screen;
        if(a.dialogs.visible==null){retry(()->afterUsage(old,before,total));return;}
        View root=dialog(a);
        afterFrame(root,()->{
            EditText amount=root.findViewWithTag("usage.threshold");
            if(!amount.getText().toString().equals("123")||amount.getSelectionStart()!=1||amount.getSelectionEnd()!=2||
                all(root,TextView.class).stream().filter(v->v.isSelected()&&
                    ("本月".contentEquals(v.getText())||"按应用 · 不可用".contentEquals(v.getText()))).count()!=2||
                app.usage.limit()!=before||app.usage.read(java.time.LocalDate.now(),true).total.sum()!=total)
                throw new AssertionError("A09 usage restore");
            log("PASS A09 period, dimension, cancel, recreation retain draft, caret and unmodified ledger");
            log("READY check-usage");
        });
    }
    static View dialog(MainActivity a){return a.dialogs.visible.getWindow().getDecorView();}
    static <T> List<T> all(View v,Class<T> type){
        List<T> list=new ArrayList<>();
        collect(v,type,list);return list;
    }
    static <T> void collect(View v,Class<T> type,List<T> list){
        if(v.getVisibility()!=View.VISIBLE)return;
        if(type.isInstance(v))list.add(type.cast(v));
        if(v instanceof ViewGroup){
            ViewGroup g=(ViewGroup)v;
            for(int i=0;i<g.getChildCount();i++)collect(g.getChildAt(i),type,list);
        }
    }
    static void tap(View root,String text){
        for(View v:all(root,View.class)){
            if(!text.contentEquals(String.valueOf(v.getContentDescription()))&&
                (!(v instanceof TextView)||!text.contentEquals(((TextView)v).getText())))continue;
            while(v!=null&&!v.isClickable())v=v.getParent() instanceof View?(View)v.getParent():null;
            if(v!=null&&v.performClick())return;
        }
        throw new AssertionError("button "+text);
    }
    static void afterFrame(View v,Runnable action){
        v.getViewTreeObserver().addOnDrawListener(new ViewTreeObserver.OnDrawListener(){
            boolean posted;
            public void onDraw(){
                if(posted)return;posted=true;
                v.post(()->{v.getViewTreeObserver().removeOnDrawListener(this);action.run();});
            }
        });
        v.invalidate();
    }
    private static final class Phases {
        final long[][] readings=new long[7][30];
        long filtered,frameStart,layoutEnd;
        void report(String label){
            String[] names={"total","filter","views","layout","draw","wait","bytes"};
            for(int j=0;j<readings.length;j++){
                long[] row=readings[j];Arrays.sort(row);
                String tag=j==0?"PERF "+label:"PHASE "+label+" "+names[j];
                boolean bytes=j==6;
                double factor=bytes?1:1e6;
                log(String.format(Locale.ROOT,"%s n=30 median=%.2f p95=%.2f %s",
                    tag,row[14]/factor,row[28]/factor,bytes?"bytes":"ms"));
            }
        }
        static long allocated(){
            return Long.parseLong(android.os.Debug.getRuntimeStat("art.gc.bytes-allocated"));
        }
    }
    void bench(MainActivity a,int page){
        a.go(page);
        afterFrame(a.root,()->sample(a,page,a.root,all(a.root,EditText.class).get(0),-4,new Phases()));
    }
    void sample(MainActivity a,int page,View root,EditText input,int i,Phases p){
        boolean logs=page<0;
        app.record((logs?"log-":"event-")+i+".example");
        String text=logs?"event-"+(i+10)%10:String.format(Locale.ROOT,page==1?"线路 %02d":"demo%02d",(i+10)%10);
        p.filtered=p.frameStart=p.layoutEnd=0;
        a.afterSearchFilter=()->p.filtered=System.nanoTime();
        long bytes=Phases.allocated();
        long start=System.nanoTime();
        try{input.setText(text);}finally{a.afterSearchFilter=null;}
        long built=System.nanoTime();
        if(p.filtered<start||p.filtered>built)throw new AssertionError("missing filter boundary "+page);
        // A frame callback runs before traversal. Keep the wait for that frame
        // separate from measure/layout and dispatch-to-post-draw time.
        Choreographer.getInstance().postFrameCallback(unused->p.frameStart=System.nanoTime());
        root.getViewTreeObserver().addOnPreDrawListener(new ViewTreeObserver.OnPreDrawListener(){
            public boolean onPreDraw(){
                p.layoutEnd=System.nanoTime();
                root.getViewTreeObserver().removeOnPreDrawListener(this);return true;
            }
        });
        afterFrame(root,()->{
            long end=System.nanoTime(),allocated=Phases.allocated()-bytes;
            if(!input.isAttachedToWindow()||!text.contentEquals(input.getText())||
                p.frameStart<built||p.layoutEnd<p.frameStart||end<p.layoutEnd)
                throw new AssertionError("detached field or missing traversal "+page);
            if(i>=0){
                long[] values={end-start,p.filtered-start,built-p.filtered,p.layoutEnd-p.frameStart,
                    end-p.layoutEnd,p.frameStart-built,allocated};
                for(int j=0;j<values.length;j++)p.readings[j][i]=values[j];
            }
            if(i<29){sample(a,page,root,input,i+1,p);return;}
            p.report(page==1?"Nodes":logs?"Logs":"Rules");
            if(page==1)bench(a,3);
            else if(!logs){
                verifyRuleRows(a,input);
                a.dialogs.logs();
                View panel=dialog(a);
                afterFrame(panel,()->sample(a,-1,panel,panel.findViewWithTag("logs.search"),-4,new Phases()));
            }else{
                a.dialogs.dismiss();cycle(a,0,new ArrayList<>());
            }
        });
    }
    void verifyRuleRows(MainActivity a,EditText input){
        input.setText("demo00");
        View first=a.root.findViewWithTag("rules.item");
        UiChecks.check(first.getContentDescription().toString().contains("demo0000.example"),"F09 initial rule");
        input.setText("no-such-rule");
        UiChecks.check(a.root.findViewWithTag("rules.item")==null,"F09 empty search detaches former results");
        input.setText("DEMO01");input.setSelection(1,3);
        View next=a.root.findViewWithTag("rules.item");
        UiChecks.check(next==first&&next.getContentDescription().toString().contains("demo0100.example")&&
            input.getSelectionStart()==1&&input.getSelectionEnd()==3,"F09 rebound label and selection");
        next.performClick();
        UiChecks.check(all(dialog(a),TextView.class).stream().anyMatch(t->t.getText().toString().contains("demo0100.example")),
            "F09 rebound rule opens the current detail");a.dialogs.dismiss();
        a.spokenControl=new java.lang.ref.WeakReference<>(next);
        input.setText("demo02");
        UiChecks.check(next.getParent()==null&&next!=a.root.findViewWithTag("rules.item")&&
            next.getContentDescription().toString().contains("demo0100.example"),"F09 never reassign a spoken result");
        a.spokenControl=null;
        List<String> data=new ArrayList<>(Arrays.asList("ONE","日本語","three")),matches=new ArrayList<>();
        RuleFilter cache=new RuleFilter(2);
        cache.find(data,"one",matches);
        data.set(0,"FOUR");cache.find(data,"one",matches);cache.find(data,"four",matches);cache.find(data,"three",matches);
        UiChecks.check(matches.equals(Arrays.asList("ONE","FOUR","three")),"F09 changed rules and uncached tail");
    }
    void settle(MainActivity a,List<WeakReference<View>> editors,long finished,int index){
        int[] at={250,750,1750,3000};
        // Retain the immediate samples as well as the count after pending window
        // callbacks have run. Only weak references cross the measurement interval.
        app.main.postDelayed(()->{
            System.gc();System.runFinalization();System.gc();
            int live=0;
            for(WeakReference<View> v:editors)if(v.get()!=null)live++;
            log("SETTLED "+(SystemClock.elapsedRealtime()-finished)+" ms liveEditors="+live);
            if(index+1<at.length)settle(a,editors,finished,index+1);
            else{
                if(live>1||a.dialogs.visible!=null||a.dialogs.editor!=null||a.memory.add!=null)
                    throw new AssertionError("editor or draft still retained");
                log("READY perf");
            }
        },Math.max(0,finished+at[index]-SystemClock.elapsedRealtime()));
    }
    void cycle(MainActivity a,int i,List<WeakReference<View>> editors){
        a.go(i%2==0?1:0);a.dialogs.addProfile(0);
        editors.add(new WeakReference<>(all(dialog(a),EditText.class).get(0)));
        afterFrame(dialog(a),()->{
            a.dialogs.dismiss();
            afterFrame(a.root,()->{
                if((i+1)%10==0){
                    System.gc();System.runFinalization();System.gc();
                    int live=0;for(WeakReference<View> v:editors)if(v.get()!=null)live++;
                    log("LIFE "+(i+1)+" liveEditors="+live+" visualCount="+all(a.root,View.class).size());
                }
                if(i<49)cycle(a,i+1,editors);
                else settle(a,editors,SystemClock.elapsedRealtime(),0);
            });
        });
    }
}
