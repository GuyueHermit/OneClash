package app.oneclash;

import android.os.SystemClock;
import android.view.*;
import android.widget.*;
import java.util.*;
import static app.oneclash.UiChecks.check;
import static app.oneclash.UiSamples.*;

final class NavigationChecks {
    final UiSamples sample;
    final OneClash app;
    String main;
    long down;
    int saved;
    NavigationChecks(UiSamples owner){sample=owner;app=owner.app;}
    void begin(MainActivity a){
        for(float scale:new float[]{1,1.3f,1.6f,2}){
            int last=0;
            for(int width=300;width<=1500;width++){
                LayoutPlan p=new LayoutPlan(width,(int)Math.ceil(28*scale),scale);
                if(p.columns<last||p.body<=0)throw new AssertionError("columns "+width+" at "+scale);
                last=p.columns;
            }
        }
        check(new LayoutPlan(759,28,1).columns==new LayoutPlan(760,28,1).columns,
            "P1 monotone columns for 300..1500dp at four font scales");
        main=app.index().primary();
        long previous=app.ticket();
        a.go(1);
        check(a.root.findViewWithTag("nodes.groups")!=null&&a.root.findViewWithTag("nodes.group")!=null&&
            a.root.findViewWithTag("nodes.group.1")!=null&&a.root.findViewWithTag("nodes.group.2")!=null,
            "W04 active group card, member subcards and compact other-group cards replace the group picker");
        a.pages.nodes.search.setText("线路 09");
        afterFrame(a.root,()->{
            a.scroll.scrollTo(0,a.ui.dp(485));saved=a.scroll.getScrollY();
            a.go(4);a.go(1);
            afterFrame(a.root,()->{
                check(saved>0&&a.scroll.getScrollY()==saved&&"线路 09".contentEquals(a.pages.nodes.search.getText()),
                    "A08 switching pages restores the scoped query and visible row");
                a.go(0);a.jump(main,"线路 0037");
                afterFrame(a.root,()->{
                    View row=a.root.findViewWithTag("node.choose.36");
                    check(row!=null&&row.getGlobalVisibleRect(new android.graphics.Rect())&&a.pages.nodes.search.length()==0,
                        "A08 Home jumps to filtered-out member 37");
                    check(a.returnInside()&&a.page==0&&app.ticket()==previous,"A08 temporary jump returns to Home without reconnect");
                    a.go(1);
                    check("线路 09".equals(a.pages.nodes.spot.filter)&&a.returnInside()&&a.page==1&&a.pages.nodes.search.length()==0,
                        "A08 temporary jump preserved ordinary query, Back clears it");
                    a.openGroup("GLOBAL",false);a.openGroup(main,true);
                    check(a.returnInside()&&a.page==1&&a.nav.visit().group.equals("GLOBAL"),"A08 returning to parent group");
                    a.openGroup(main,false);
                    a.pages.nodes.search.setText("线路 099");
                    a.dialogs.benchmark(app.state.active(),new ArrayList<>(a.pages.nodes.targets),false);
                    List<EditText> fields=all(dialog(a),EditText.class);
                    fields.get(0).setText("3");
                    a.recreate();
                    recreated(a);
                });
            });
        });
    }
    void recreated(MainActivity previous){
        if(!(app.screen instanceof MainActivity)||app.screen==previous){sample.retry(()->recreated(previous));return;}
        MainActivity a=(MainActivity)app.screen;
        if(!a.root.isLaidOut()){sample.retry(()->recreated(previous));return;}
        check(a.page==1&&a.nav.visit().group.equals(main)&&"线路 099".equals(a.pages.nodes.spot.filter)&&
            a.dialogs.visible!=null&&"3".contentEquals(all(dialog(a),EditText.class).get(0).getText()),
            "A08 Activity recreation restores group, query and in-memory measurement form");
        check(a.returnInside()&&a.pages.nodes.search.length()>0&&!app.testing,"A08 dialog precedes filter, no implicit test");
        a.returnInside();
        a.pages.nodes.spot.order=1;
        int rank=0;
        for(String name:app.index().nodes.get(main).members)app.latency.put(name,++rank);
        app.testing=true;app.total=1000;app.tested=12;
        a.render(false);
        afterFrame(a.root,()->{
            a.scroll.scrollTo(0,a.ui.dp(485));a.remember();
            String key=a.pages.nodes.spot.first;
            check(!key.isEmpty(),"A08 a visible measurement row is anchored");
            a.pages.nodes.details(key);
            long before=app.ticket();
            a.recreate();
            sample.retry(()->measuringAgain(a,key,before));
        });
    }
    void measuringAgain(MainActivity previous,String key,long before){
        if(!(app.screen instanceof MainActivity)||app.screen==previous){
            sample.retry(()->measuringAgain(previous,key,before));return;
        }
        MainActivity a=(MainActivity)app.screen;
        afterFrame(a.root,()->{
            View anchor=a.pages.nodes.rows.get(key);
            check(a.page==1&&main.equals(a.nav.visit().group)&&app.ticket()==before&&app.testing&&app.total==1000&&
                app.tested==12&&all(a.root,TextView.class).stream().anyMatch(t->t.getText().toString().contains("12 / 1000"))&&
                anchor!=null&&anchor.getGlobalVisibleRect(new android.graphics.Rect())&&a.dialogs.visible!=null&&
                all(dialog(a),TextView.class).stream().anyMatch(t->key.contentEquals(t.getText())),
                "A08 recreation preserves batch, anchor, group and detail without connecting");
            a.dialogs.dismiss();a.scroll.scrollTo(0,0);
            afterFrame(a.root,()->hold(a));
        });
    }
    void touch(MainActivity a,View view,int action){
        int[] xy=new int[2];view.getLocationInWindow(xy);
        if(action==MotionEvent.ACTION_DOWN)down=SystemClock.uptimeMillis();
        MotionEvent event=MotionEvent.obtain(down,SystemClock.uptimeMillis(),action,xy[0]+view.getWidth()/2f,xy[1]+view.getHeight()/2f,0);
        try{a.dispatchTouchEvent(event);}finally{event.recycle();}
    }
    void hold(MainActivity a){
        View star=a.root.findViewWithTag("node.star.2");View row=a.root.findViewWithTag("node.choose.2");
        String key=app.index().nodes.get(main).members.get(2);
        boolean was=app.state.active().favorites.contains(key);
        Map<String,String> choice=new HashMap<>(app.state.active().selected);
        int minimum=a.ui.dp(48);
        check(star.getWidth()>=minimum&&star.getHeight()>=minimum&&star.getGlobalVisibleRect(new android.graphics.Rect()),
            "A11 Android favorite has an independent 48 dp target");
        touch(a,star,MotionEvent.ACTION_DOWN);
        for(int i=0;i<6;i++){
            app.latency.put(key,34+i);app.tested++;a.tick();
        }
        app.testing=false;a.changed();
        check(star==a.root.findViewWithTag("node.star.2")&&row==a.root.findViewWithTag("node.choose.2")&&
            a.pages.nodes.filtered.get(2).equals(key),"A06 completed test cannot move controls under a held pointer");
        touch(a,star,MotionEvent.ACTION_UP);
        a.root.postDelayed(()->finish(a,key,was,choice),220);
    }
    void finish(MainActivity a,String key,boolean was,Map<String,String> choice){
        if(!app.working.isEmpty()){sample.retry(()->finish(a,key,was,choice));return;}
        check(was!=app.state.active().favorites.contains(key)&&choice.equals(app.state.active().selected)&&
            !a.pages.nodes.filtered.get(2).equals(key),"A06 original favorite toggled, new order after release, zero selection changes");
        a.pages.nodes.search.setText("线路 09");
        check(a.pages.nodes.targets.size()==100&&a.pages.nodes.rows.size()<100,"A06 filtering includes every page of eligible targets");
        try{
            Store.State stored=app.store.load();
            check(stored.activeId.equals(app.state.activeId)&&stored.active().favorites.equals(app.state.active().favorites)&&
                app.store!=sample.original&&sample.initialId.equals(sample.original.load().activeId),
                "A06 favorite persisted only in the UI scene, service fixture untouched");
        }catch(Exception failure){throw new AssertionError(failure);}
        log("READY check-navigation");
    }
}
