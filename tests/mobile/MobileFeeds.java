package app.oneclash;

import java.io.*;
import java.util.*;
import org.json.JSONObject;
import android.os.SystemClock;
import static app.oneclash.Util.*;

final class MobileFeeds {
    final MobileRegression lab;
    final OneClash app;
    MobileFeeds(MobileRegression test){lab=test;app=test.app;}
    void check(boolean ok,String title){lab.check(ok,"S05 "+title);}
    String counts()throws Exception{return lab.call("feed/count");}
    String yaml(){
        String shared="{type: http, behavior: domain, format: mrs, proxy: DIRECT, url: '"+lab.origin+
            "feed/files', header: {X-Fixture-ID: [red]}, size-limit: 512, interval: ";
        return "proxies: [{name: B, type: http, server: 127.0.0.1, port: 18902}]\n"+
            "rule-providers:\n  Red: "+shared+"3}\n  Alias: "+shared+"600}\n"+
            "  Blue: "+shared.replace("domain","ipcidr").replace("[red]","[blue]")+"3600}\n"+
            "rules: ['RULE-SET,Red,REJECT','RULE-SET,Alias,REJECT','RULE-SET,Blue,REJECT,no-resolve','MATCH,B']\n";
    }
    void run()throws Exception{
        lab.stop();lab.call("feed/reset");
        List<String> rules=Collections.singletonList("Red");
        JSONObject catalog=object("Red",object("name","Red","ruleCount",0));
        check(!NativeGraph.rulesLoaded(new JSONObject(),rules)&&!NativeGraph.rulesLoaded(catalog,rules)&&
            NativeGraph.rulesLoaded(object("Red",object("name","Red","ruleCount",1,"future",true)),rules),
            "13 pending and initialized rule directory");
        for(JSONObject invalid:Arrays.asList(object("name","Other","ruleCount",1),object("name","Red"),
            object("name","Red","ruleCount","1"),object("name","Red","ruleCount",-1))){
            try{NativeGraph.rulesLoaded(object("Red",invalid),rules);throw new AssertionError("bad rule identity");}
            catch(Problem expected){}
        }
        check(true,"14 reject missing, foreign and mistyped identities");
        Profile p=lab.profile("Timed",yaml());
        for(String bad:Arrays.asList("header: []","header: {Name: [true]}","header: {Host: [localhost]}")){
            Profile invalid=new Profile(p);
            invalid.body=invalid.body.replace("header: {X-Fixture-ID: [blue]}",bad);
            try{ProviderFiles.capture(app,invalid,new Request(),true);throw new AssertionError("invalid header accepted");}
            catch(Problem expected){}
        }
        check("0,0,0".equals(counts()),"01 invalid headers rejected before first fetch");
        Profile limit=new Profile(p);limit.body=limit.body.replace("512, interval: 600","8, interval: 600");
        try{ProviderFiles.capture(app,limit,new Request(),true);throw new AssertionError("smaller alias limit ignored");}
        catch(java.io.IOException expected){}
        check("1,0,0".equals(counts())&&limit.snapshot.isEmpty(),"02 tightest bound of all aliases");
        lab.call("feed/reset");
        Profile different=new Profile(p);
        different.body=different.body.replace("behavior: ipcidr","behavior: domain");
        ProviderFiles.capture(app,different,new Request(),true);
        check("1,1,0".equals(counts()),"12 same URL and format under two headers remain separate");
        lab.call("feed/reset");
        p.url=lab.origin+"account";p.etag="\"fixed\"";p.hours=1;
        lab.install(p);
        Profile disk=app.store.load().active();
        check("1,1,0".equals(counts())&&disk.feeds.encode().length()==2&&disk.feeds.first()==p.feeds.first()&&
            !p.snapshot.isEmpty(),"03 origin identities, MRS and deadlines sealed");
        Profile broken=new Profile(p);broken.snapshot="0000000000000000000000000000000000000000000000000000000000000000";
        try{ProviderFiles.refreshDue(app,broken,new Request(),p.feeds.first()+1);throw new AssertionError("bad receipt accepted");}
        catch(Exception expected){}
        check("1,1,0".equals(counts()),"04 missing receipt never repaired by a timer");
        lab.start();
        try{
            Profile before=app.state.active();
            Engine owner=app.connected;
            long deadline=p.feeds.first();
            boolean unchanged=lab.waitFor(()->app.state.active().feeds.first()>deadline&&!app.subscriptions.busy(p.id),12000);
            check(unchanged&&"2,1,0".equals(counts())&&!app.state.active().staged&&
                app.state.active().sameSource(before)&&app.connected==owner&&app.store.load().active().feeds.first()>deadline,
                "05 only due source checked once, equal bytes keep live identity");
            lab.call("feed/change");
            boolean staged=lab.waitFor(()->app.state.active().staged&&!app.subscriptions.busy(p.id),15000);
            Profile pending=app.state.active();
            check(staged&&"3,1,0".equals(counts())&&pending.snapshot.equals(before.snapshot)&&
                pending.body.equals(pending.alternate)&&!pending.alternateSnapshot.equals(before.snapshot)&&owner==app.connected&&
                "verified 18902".equals(lab.call("vpn/feed-stage")),"06 MRS staged after native check without disconnect");
            if(!staged)throw new AssertionError("feed did not stage");
            OneClash.StartPlan plan=new OneClash.StartPlan(pending,false);
            Profile other=new Profile(pending);other.alternateSnapshot=other.snapshot;
            check(plan.matches(pending)&&!plan.matches(other),"07 pending connect bound to exact staged receipt");
            app.subscriptions.run(p.id,true,new Request());
            Profile conditional=app.store.load().active();
            check(conditional.refreshed>0&&conditional.staged&&conditional.sameSource(pending)&&
                conditional.alternateFeeds.first()==pending.alternateFeeds.first()&&"3,1,0".equals(counts()),
                "08 conditional response retains pending receipt and schedule");
            lab.stop();
            lab.call("feed/damaged");
            lab.start();
            Profile fresh=app.state.active();
            Engine next=app.connected;
            check(fresh.snapshot.equals(pending.alternateSnapshot)&&fresh.alternateSnapshot.equals(pending.snapshot)&&
                !fresh.staged&&fresh.feeds.first()==pending.alternateFeeds.first()&&fresh.alternateFeeds.first()==pending.feeds.first()&&
                "verified 18902".equals(lab.call("vpn/feed-accept")),"09 next start swaps receipt and schedule atomically");
            boolean failed=lab.waitFor(()->app.state.active().feedRetry>0&&!app.subscriptions.busy(p.id),35000);
            check(failed&&"4,1,0".equals(counts())&&app.connected==next&&fresh.sameSource(app.store.load().active())&&
                app.state.active().feedRetry>System.currentTimeMillis()&&"verified 18902".equals(lab.call("vpn/feed-after")),
                "10 corrupt MRS retained last good session and backed off");
            File sealed=app.store.dir(p.id,"sealed");
            Set<String> kept=ProviderFiles.references(app.store,fresh);
            check(kept.size()==5&&new HashSet<>(Arrays.asList(sealed.list())).equals(kept),
                "15 corrupt candidate removed, current and rollback retained");
            Profile rollback=new Profile(fresh);rollback.swap();
            Engine.preflight(app,rollback,app.state,new Request());
            check("4,1,0".equals(counts())&&app.connected==next,"16 rollback preflight uses only authenticated local bytes");
            lab.call("feed/delay");
            lab.serial(()->{
                Profile retry=app.copy(p.id);retry.feedRetry=0;
                Store.State state=new Store.State(app.state);state.put(retry,true);app.save(state);
            });
            boolean fetching=lab.waitFor(()->{
                try{return app.subscriptions.busy(p.id)&&counts().equals("5,1,0");}catch(Exception e){return false;}
            },5000);
            long started=SystemClock.elapsedRealtime();
            lab.stop();
            long elapsed=SystemClock.elapsedRealtime()-started;
            check(fetching&&elapsed<4500&&lab.waitFor(()->!app.subscriptions.busy(p.id),7500)&&
                fresh.sameSource(app.store.load().active())&&"5,1,0".equals(counts()),"11 disconnect cancels slow timer ms="+elapsed);
            String orphan=CoreFiles.hash(bytes("unreferenced")),unknown=CoreFiles.hash(bytes("unknown"));
            app.store.capture(p,orphan,bytes("unreferenced"));
            File untouched=new File(sealed,unknown);
            try(FileOutputStream raw=new FileOutputStream(untouched)){raw.write(new byte[31]);}
            Request cleanup=new Request();app.subscriptions.reserve(p.id,cleanup);
            try{
                try{app.remove(p.id);throw new AssertionError("active lease ignored");}catch(Problem expected){}
            }finally{app.subscriptions.finish(p.id,cleanup);}
            check(untouched.length()==31&&!new File(sealed,orphan).exists()&&app.state.active().id.equals(p.id),
                "17 another writer blocked, only authenticated orphan reclaimed");
        }finally{lab.stop();lab.call("feed/reset");}
    }
}
