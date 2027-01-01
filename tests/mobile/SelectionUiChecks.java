package app.oneclash;

import android.view.View;
import android.widget.TextView;
import java.util.*;
import static app.oneclash.UiSamples.*;
import static app.oneclash.UiChecks.check;

final class SelectionUiChecks extends SceneDriver {
    SelectionUiChecks(MainActivity initial){super(initial);}
    void start(){
        new Thread(()->{
            try{exercise();log("READY check-selection");}
            catch(Throwable e){android.util.Log.e(TAG,"FAILED check-selection",e);}
        },"OneClash-check-selection").start();
    }
    private static boolean contains(View root,String label){
        for(TextView t:all(root,TextView.class))if(t.getText().toString().contains(label))return true;
        return false;
    }
    private void exercise()throws Exception{
        Profile p=MobileSelection.profile("","future-unknown");
        MobileRegression lab=new MobileRegression(a,app);
        Engine.validate(app,p,app.state);
        lab.install(p);
        String before=p.encode().toString();
        Profile inactive=new Profile();
        inactive.body=p.body;inactive.title="Stored";inactive.review=true;
        lab.install(p,inactive);
        lab.serial(()->app.useRuntime(inactive,""));
        check(app.state.active()==p&&app.state.profile(inactive.id).index.restricted==3&&!app.state.profile(inactive.id).review,
            "U1 independently revalidate a stored profile without activating it");
        Store.State preview=app.previewRuntime(p,"");
        check(preview.active()!=p&&preview.active().index.restricted==3&&app.state.active()==p&&
            before.equals(p.encode().toString()),"S02 offline preview preserves live choice");
        String impact=CoreUpdates.impact(preview.active(),"rule",NetworkPath.IPV4,true,false,VpnSafety.PROCESS);
        check(impact.contains("受限")&&impact.contains("2 / 5")&&impact.contains("3 个节点不兼容")&&
            impact.contains("策略组")&&impact.contains("手选")&&impact.contains("规则集")&&impact.contains("代理集")&&
            impact.contains("VPN · 规则")&&impact.contains("Fake-IP")&&impact.contains("IPv4")&&
            impact.contains("只保存离线选择")&&!impact.contains("短暂重连"),"U1 offline review names network and blocked VPN");
        ui(()->new CoreUpdates(a).list());
        waitFor(()->a.dialogs.visible!=null&&a.dialogs.visible.isShowing()&&contains(dialog(a),"使用内置官方版 · "),"U1 version menu");
        ui(()->{
            View menu=dialog(a);
            check(contains(menu,"当前运行 · 未连接")&&contains(menu,"下次使用 · 内置版 "+Util.CORE)&&
                contains(menu,"检查官方更新 · MetaCubeX"),"U1 actual running, next and history menu");
            tap(menu,"使用内置官方版 · "+Util.CORE);
        });
        waitFor(()->a.dialogs.visible!=null&&a.dialogs.visible.isShowing()&&contains(dialog(a),"未刷新订阅"),"U1 impact dialog");
        ui(()->{
            View review=dialog(a);
            check(contains(review,"3 个节点不兼容")&&contains(review,"策略组")&&contains(review,"下次连接时会再次验证")&&
                !contains(review,"短暂重连"),"U1 confirmation describes restricted offline profile");
            review.findViewWithTag("dialog.cancel").performClick();
        });
        lab.serial(()->{});
        check(app.state.active()==p&&before.equals(p.encode().toString())&&app.connected==null,"U1 cancelling preview leaves profile and VPN untouched");
        ui(()->{a.go(1);a.openGroup("Main",false);});
        waitFor(()->a.pages.nodes!=null&&a.pages.nodes.rows.size()==5,"five visible protocol rows");
        ui(()->{
            NodeScreen list=a.pages.nodes;
            check(contains(a.root,"3 项不兼容")&&list.targets.equals(Arrays.asList("East","West")),"S02 disabled total and batch");
            for(String name:Arrays.asList("TLS-1","TLS-2","QUIC")){
                View row=list.rows.get(name);
                check(row!=null&&!row.isEnabled()&&!row.isSelected(),"S02 cannot select "+name);
                check(list.actionRows.get(name).findViewWithTag("node.delay."+row.getTag().toString().substring(12))==null,
                    "S02 no individual latency "+name);
            }
            View item=list.actionRows.get("TLS-1");
            check(item.findViewWithTag("node.star.2").isEnabled()&&p.favorites.contains("TLS-1"),"S02 favorite retained");
            item.findViewWithTag("node.more.2").performClick();
        });
        waitFor(()->a.dialogs.visible!=null&&a.dialogs.visible.isShowing(),"disabled row details");
        ui(()->{
            View panel=dialog(a);
            check(contains(panel,"不支持此协议")&&contains(panel,Util.CORE)&&!contains(panel,"下载测速")&&!contains(panel,"测延迟"),
                "S02 explains version without test actions");
            a.dialogs.dismiss();
        });
        try{app.choose("Main","TLS-1");throw new AssertionError("accepted unsupported exit");}
        catch(Util.Problem expected){check(expected.getMessage().contains("不支持此协议"),"S02 command cannot force disabled row");}
        List<String> mixed=Arrays.asList("West","TLS-1");
        try{
            app.benchmark(p,new Benchmark(mixed,lab.origin+"partial/payload",app.state.test,Benchmark.MIB,3*Benchmark.MIB,800,true));
            throw new AssertionError("accepted stale download retry");
        }catch(Util.Problem expected){check(!app.testing,"S02 rejects stale download batch before startup");}
        app.measure(mixed);
        waitFor(()->!app.testing,"latency completed");
        LatencyBatch result=app.lastLatency;
        check(result!=null&&result.rows.size()==1&&result.rows.get("West")==LatencyBatch.Status.OK,"S02 mixed latency tests West only");
        check(before.equals(app.state.active().encode().toString())&&"West".equals(p.selected.get("Main")),
            "S02 selection and raw data preserved");
        Store.State disk=app.store.load();
        check(disk.active().index.restored&&disk.active().index.restricted==0,"S02 disk has no stale exclusions");
        ui(()->{app.adopt(new Store.State());app.adopt(disk);a.go(0);a.go(1);a.openGroup("Main",false);});
        waitFor(()->!disk.active().index.restored&&app.index().restricted==3&&a.pages.nodes!=null&&a.pages.nodes.rows.size()==5&&
            !a.pages.nodes.rows.get("TLS-1").isEnabled(),"offline directory after cold read");
        check(before.equals(app.state.active().encode().toString()),"S02 encrypted reload rechecks selected artifact");
    }
}
