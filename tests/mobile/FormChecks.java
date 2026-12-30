package app.oneclash;

import android.app.job.*;
import android.os.SystemClock;
import android.view.*;
import android.widget.*;
import java.util.*;
import java.util.concurrent.*;
import static app.oneclash.UiSamples.*;
import static app.oneclash.UiChecks.check;
import static app.oneclash.ImportChecks.source;

/** Actual Views and activity recreation. Only the test-only emulator runs this. */
final class FormChecks {
    final OneClash app;
    MainActivity a;
    FormChecks(MainActivity initial){a=initial;app=a.app;}
    void start(){
        new Thread(()->{
            try{exercise();log("READY check-forms");}
            catch(Throwable e){android.util.Log.e(TAG,"FAILED check-forms",e);}
        },"OneClash-check-forms").start();
    }
    void ui(Runnable action)throws Exception{
        FutureTask<Void> task=new FutureTask<>(action,null);
        app.main.post(task);task.get(8,TimeUnit.SECONDS);
    }
    void waitFor(Callable<Boolean> test,String what)throws Exception{
        long end=SystemClock.elapsedRealtime()+15000;
        while(SystemClock.elapsedRealtime()<end){
            FutureTask<Boolean> probe=new FutureTask<>(test);app.main.post(probe);
            if(probe.get(4,TimeUnit.SECONDS))return;
            Thread.sleep(35);
        }
        throw new AssertionError("Timeout "+what+" / "+app.working+" / "+app.error);
    }
    void rotated()throws Exception{
        MainActivity old=a;ui(old::recreate);
        waitFor(()->app.screen instanceof MainActivity&&app.screen!=old&&((MainActivity)app.screen).root.isLaidOut(),"rotation");
        a=(MainActivity)app.screen;
    }
    void saved()throws Exception{
        waitFor(()->app.working.isEmpty()&&a.dialogs.form==null,"save");
    }
    EditText field(String id){return dialog(a).findViewWithTag("form."+id);}
    TextView label(String id){return dialog(a).findViewWithTag("form."+id);}
    Spinner pick(String id){return dialog(a).findViewWithTag("form."+id);}
    void click(String tag){
        View button=dialog(a).findViewWithTag(tag);
        if(button==null||!button.isEnabled()||!button.performClick())throw new AssertionError("control "+tag);
    }
    FormEditor.Draft draft(){return a.dialogs.form.draft;}
    void exercise()throws Exception{
        app.onControl(()->{app.save(new Store.State());});
        Profile p=app.add("编辑前",source+"a","",true,6,null,false,new Util.Request());
        String name=String.join("",Collections.nCopies(70,"名"));
        ui(()->{
            a.go(2);a.dialogs.edit(p);
            field("title").setText("   ");click("dialog.ok");
            check(draft().error.contains("填写")&&field("title").length()==3,"P01 empty subscription name stays editable");
            field("title").setText(name+"长");click("dialog.ok");
            check(draft().error.contains("70")&&field("title").length()==71,"P01 distinguish an overlong title");
            field("title").setText(name);field("title").requestFocus();field("title").setSelection(2,5);
            ((LinearLayout)dialog(a).findViewWithTag("form.period")).getChildAt(0).performClick();
            check(draft().hours==0,"P02 changed 6h to off");
        });
        // Refresh only headers with 304. It is a different profile object.
        app.subscriptions.run(p.id,true,new Util.Request());
        app.onControl(()->{
            Profile data=app.copy(p.id);
            data.refreshed=System.currentTimeMillis()-7*3600000L;
            Store.State s=new Store.State(app.state);s.put(data,false);app.save(s);
        });
        app.subscriptions.run(p.id,true,new Util.Request());
        check(app.state.active()!=p&&app.state.active().used==30&&p.sameSource(app.state.active()),"P03 real 304 preserves the source revision");
        rotated();rotated();
        ui(()->{
            check(draft().hours==0&&field("title").getSelectionStart()==2&&field("title").getSelectionEnd()==5&&
                ((LinearLayout)dialog(a).findViewWithTag("form.period")).getChildAt(0).isSelected(),
                "P02 two recreations preserve the actual period, text and selection");
            click("dialog.ok");
            check(!dialog(a).findViewWithTag("dialog.ok").isEnabled(),"P01 repeat submit locked");
            dialog(a).findViewWithTag("dialog.ok").performClick();
        });
        saved();
        Profile changed=app.store.load().active();
        JobScheduler jobs=app.getSystemService(JobScheduler.class);
        check(changed.hours==0&&changed.title.equals(name)&&changed.used==30&&jobs.getPendingJob(RefreshJob.ID)==null,
            "P02 P03 70 characters and OFF persisted, 304 quota retained, wakeup removed");
        ui(()->{a.dialogs.edit(app.state.active());tap(dialog(a),"12h");field("title").setText("改名");});
        app.subscriptions.run(p.id,false,new Util.Request());
        rotated();
        ui(()->{check(draft().hours==12&&field("title").getText().toString().equals("改名"),"P03 identical HTTP 200 keeps draft");click("dialog.ok");});
        saved();
        JobInfo job=jobs.getPendingJob(RefreshJob.ID);
        check(app.store.load().active().hours==12&&job!=null&&job.getExtras().getLong(RefreshJob.NEXT)==app.state.active().next()&&
            app.state.active().used==28,"P02 12h persisted and matches the newly scheduled refresh");
        ui(()->{
            a.dialogs.edit(app.state.active());tap(dialog(a),"1h");
            field("url").setText(source+"unavailable");click("dialog.ok");click("form.confirm");
        });
        waitFor(()->app.working.isEmpty()&&!draft().working&&!draft().error.isEmpty(),"provider error");
        rotated();
        ui(()->{
            check(draft().error.contains("503")&&draft().hours==1&&field("url").getText().toString().endsWith("unavailable")&&
                app.state.active().hours==12&&app.attention.count()==1,"P01 provider failure retains draft, current subscription and error");
            field("url").setText(p.url);((LinearLayout)dialog(a).findViewWithTag("form.period")).getChildAt(0).performClick();click("dialog.ok");
        });
        saved();
        check(app.attention.count()==0&&app.state.active().hours==0,"S06 successful retry resolves the right operation");
        ui(()->{a.dialogs.edit(app.state.active());field("title").setText("保留草稿");});
        app.onControl(()->{
            Profile newer=app.copy(p.id);newer.body+="\n# changed\n";
            Store.State next=new Store.State(app.state);next.put(newer,false);app.save(next);app.change();
        });
        rotated();
        ui(()->{
            check(!dialog(a).findViewWithTag("dialog.ok").isEnabled()&&draft().title.equals("保留草稿"),
                "P03 new body blocks silent overwrite, preserves draft");
            click("form.merge");click("dialog.ok");
        });
        saved();
        check(app.state.active().title.equals("保留草稿")&&app.state.active().body.endsWith("# changed\n"),
            "P03 explicit rebase keeps the newer body");
        rules();
        ui(()->{a.dialogs.edit(app.state.active());field("title").setText("未提交");});
        app.onControl(()->{
            Profile sameName=new Profile();sameName.title=app.state.active().title;sameName.body=p.body;sameName.index=p.index;
            Store.State next=new Store.State();next.put(sameName,true);app.save(next);app.change();
        });
        rotated();
        ui(()->{
            check(!dialog(a).findViewWithTag("dialog.ok").isEnabled()&&!app.state.active().title.equals("未提交"),
                "P03 removed ID cannot mutate its namesake");
            a.returnInside();click("form.confirm");
        });
        CapacityChecks.checkSpace(this);
        errors();
    }
    void rules()throws Exception{
        check(RuleInput.problem(3,"192.0.2.0/24").isEmpty()&&RuleInput.problem(4,"2001:db8::/32").isEmpty()&&
            RuleInput.problem(5,"443/8000-8100").isEmpty()&&!RuleInput.problem(3,"10.1.1.1/33").isEmpty()&&
            !RuleInput.problem(4,":::/0").isEmpty()&&!RuleInput.problem(4,"::1/129").isEmpty()&&
            !RuleInput.problem(5,"8080-80").isEmpty()&&!RuleInput.problem(5,"65536").isEmpty(),
            "R04 IPv4, IPv6 and port range validation");
        app.onControl(()->app.rules(app.state.activeId,Collections.singletonList("DOMAIN-SUFFIX,test.example,REJECT")));
        ui(()->{
            a.dialogs.rule(app.state.active(),0);field("match").setText("draft.example");
            field("match").requestFocus();field("match").setSelection(2,4);
            click("form.delete");click("form.resume");
            check(draft().value.equals("draft.example")&&field("match").hasFocus()&&field("match").getSelectionStart()==2,
                "R03 cancelling deletion keeps field, focus and caret");
            for(int exit=0;exit<3;exit++){
                if(exit==0)tap(dialog(a),"关闭");
                if(exit==1)a.returnInside();
                if(exit==2)a.dialogs.visible.cancel();
                check(draft().value.equals("draft.example")&&label("confirm").getText().toString().equals("放弃修改"),
                    "R03 dismiss path "+exit+" guards unsaved text");
                click("form.resume");
            }
            click("form.delete");
        });
        rotated();
        ui(()->{
            check(draft().value.equals("draft.example")&&label("confirm").getText().toString().equals("确认删除"),
                "R03 inline confirmation survives rotation");
            click("form.resume");click("dialog.cancel");click("form.confirm");
            a.dialogs.rule(app.state.active(),-1);field("match").setText("TEST.example");
            check(label("hint").getText().toString().contains("优先使用 DIRECT")&&
                label("hint").getText().toString().contains("第 1 条为 REJECT"),"R04 duplicate precedence, named targets and position");
            tap(dialog(a),"修改现有规则");
            check(draft().index==0&&draft().value.equals("TEST.example"),"R04 edit existing avoids another duplicate");
            pick("type").setSelection(4);
        });
        waitFor(()->draft().type==4,"type changed");
        ui(()->{
            field("match").setText("2001:db8::/129");click("dialog.ok");
            check(draft().error.contains("网段")&&field("match").getHint().toString().contains("2001:db8"),
                "P01 R04 IPv6 example, inline invalid prefix");
            pick("type").setSelection(5);
        });
        waitFor(()->draft().type==5,"port type changed");
        ui(()->{
            field("match").setText("8000-8100");
            check(field("match").getHint().toString().contains("8000-8100"),"R04 port example");
            click("dialog.ok");
        });
        saved();
        check(app.store.load().active().rules.equals(Collections.singletonList("DST-PORT,8000-8100,DIRECT")),
            "P01 R04 engine accepts and persists the edited range once");
        ui(()->{
            Profile live=app.state.active();
            live.index.groups.add("NotAnActualGroup");
            a.dialogs.rule(live,-1);field("match").setText("actual.example");
            pick("target").setSelection(pick("target").getCount()-1);
            click("dialog.ok");
        });
        waitFor(()->app.working.isEmpty()&&!draft().working&&!draft().error.isEmpty(),"engine validation failure");
        ui(()->{
            check("actual.example".contentEquals(field("match").getText())&&field("match").isEnabled()&&
                app.state.active().rules.size()==1,"P01 background validation failure leaves the input editable");
            pick("target").setSelection(0);click("dialog.ok");
        });
        saved();
        check(app.attention.count()==0&&app.state.active().rules.size()==2,"P01 S06 retry saves once and clears validation error");
        ui(()->{a.dialogs.rule(app.state.active(),0);click("form.delete");});
        app.onControl(()->{
            Profile newer=app.copy(app.state.activeId);Collections.reverse(newer.rules);
            Store.State next=new Store.State(app.state);next.put(newer,false);app.save(next);
        });
        ui(()->{
            click("form.confirm");
            check(app.state.active().rules.size()==2&&!dialog(a).findViewWithTag("dialog.ok").isEnabled(),
                "R03 stale confirmation does not remove a different rule");
            a.dialogs.dismiss();
            a.dialogs.rule(app.state.active(),0);click("form.delete");click("form.confirm");
        });
        saved();
        check(app.store.load().active().rules.size()==1,"R03 current confirmed removal committed once");
    }
    void errors()throws Exception{
        Attention log=app.attention;
        Attention.Attempt first=log.begin("A");log.finish(first,"A failed");
        log.finish(log.begin("B"),"B failed");
        Attention.Attempt old=log.begin("A");
        log.finish(log.begin("A"),"");log.finish(old,"late A");
        check(log.count()==1&&app.error.equals("B failed"),"S06 A retry and a delayed older failure both preserve B");
        log.show(Attention.Source.CONFIG,"critical");
        for(int i=0;i<18;i++)log.finish(log.begin("op"+i),"issue");
        check(log.count()==Attention.LIMIT,"S06 problem history bounded");
        while(log.latest()!=null&&log.latest().source!=Attention.Source.CONFIG)log.dismiss(log.latest());
        check(log.latest()!=null&&log.latest().source==Attention.Source.CONFIG,"S06 critical configuration warning retained");
    }
}
