package app.oneclash;

import android.widget.*;
import java.util.*;
import static app.oneclash.UiChecks.check;
import static app.oneclash.UiSamples.*;
import static app.oneclash.Util.*;

final class CapacityChecks {
    static String pad(int bytes){
        char[] text=new char[bytes];Arrays.fill(text,'x');return new String(text);
    }
    static void checkSpace(FormChecks runner)throws Exception{
        OneClash app=runner.app;
        String body=ImportChecks.FILE;
        Store.State s=new Store.State();
        Profile first=new Profile();first.title="保留当前";first.body=body;first.index=Config.index(first);first.hours=0;
        first.favorites.add("Test");s.put(first,true);
        String previous=body+"# "+pad(5*1024*1024);
        for(int n=0;n<5;n++){
            Profile p=new Profile();p.title="空间 "+n;p.body=body;p.index=first.index;
            p.alternate=previous;p.staged=n==0;s.put(p,false);
        }
        first.alternate=body+"# x \"/\r\n背影 🌿";
        long remain=Capacity.LIMIT-Capacity.measure(s).total;
        first.alternate+=pad((int)remain-4);
        Capacity space=Capacity.measure(s);
        check(space.total==Capacity.LIMIT-4&&space.near()&&space.staged>0&&space.candidates.size()==5,
            "P11 escaped UTF-8 and staged or previous slots, exactly four bytes left");
        app.onControl(()->app.save(s));
        check(app.store.load().capacity.total==space.total,"P11 near-limit authenticated store reads back the exact same total");
        for(int step=0;step<4;step++){
            Profile overflow=new Profile(first);
            switch(step){
                case 0:overflow.rules.add("DOMAIN,a.invalid,REJECT");break;
                case 1:overflow.body+=pad(256);break;
                case 2:overflow.staged=true;overflow.alternate+=pad(257);break;
                default:overflow.swap();overflow.rules.add("DOMAIN,b.invalid,DIRECT");break;
            }
            Store.State next=new Store.State(s);next.put(overflow,false);
            try{app.onControl(()->app.save(next));throw new AssertionError("capacity bypass");}
            catch(Problem expected){
                check(expected.getMessage().contains("28 MiB")&&app.state==s&&s.active().alternate.equals(first.alternate),
                    "P11 no publication after oversized rule/update/stage/rollback "+step);
            }
        }
        runner.ui(()->{
            runner.a.dialogs.rule(first,-1);runner.field("match").setText("overflow.invalid");runner.click("dialog.ok");
        });
        runner.waitFor(()->app.working.isEmpty()&&!runner.draft().working&&!runner.draft().error.isEmpty(),"capacity validation");
        runner.ui(()->{
            check(runner.draft().error.contains("28 MiB")&&runner.draft().value.equals("overflow.invalid"),
                "P11 draft survives capacity rejection");
            runner.a.dialogs.dismiss();runner.a.go(2);tap(runner.a.root,space.brief());
            check(all(dialog(runner.a),TextView.class).stream().noneMatch(t->"空间 0".contentEquals(t.getText())),
                "P11 staged slot is not offered for cleanup");
            tap(dialog(runner.a),"保留当前");tap(dialog(runner.a),"取消");
            check(app.state==s,"P11 cancelling cleanup keeps the encrypted version");
        });
        try{app.onControl(()->app.forgetRollback(s.profiles.get(1)));throw new AssertionError("staged slot removed");}
        catch(Problem expected){check(app.state==s,"P11 stale cleanup cannot remove a staged replacement");}
        runner.ui(()->{
            ProfileScreen.capacity(runner.a.dialogs);tap(dialog(runner.a),"保留当前");tap(dialog(runner.a),"清理回退版本");
        });
        runner.waitFor(()->app.working.isEmpty()&&app.state.active().alternate.isEmpty(),"explicit cleanup");
        Store.State saved=app.store.load();
        check(saved.active().body.equals(first.body)&&saved.active().favorites.equals(first.favorites)&&
            saved.active().rules.equals(first.rules)&&saved.profiles.get(1).staged&&saved.capacity.total<space.total,
            "P11 cleaning a selected rollback preserves the working body, pins, rules and other staged versions");
        check(app.attention.count()==1,"S06 unrelated cleanup leaves the rule save error pending");
        runner.ui(()->{
            runner.a.dialogs.rule(app.state.active(),-1);runner.field("match").setText("overflow.invalid");runner.click("dialog.ok");
        });
        runner.saved();
        check(app.attention.count()==0&&app.state.active().rules.size()==1,"P11 S06 successful retry after cleanup resolves the rule error");
        app.onControl(()->app.save(new Store.State()));
    }
}
