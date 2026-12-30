package app.oneclash;

import java.util.*;
import org.json.JSONArray;
import static app.oneclash.ConnectionView.*;

final class UiChecks {
    static void check(boolean pass,String message){
        if(!pass)throw new AssertionError(message);
        UiSamples.log("PASS "+message);
    }
    static void visuals(MainActivity a,org.json.JSONObject scenario)throws Exception{
        org.json.JSONObject choices=scenario.getJSONObject("tones");
        for(String name:Util.names(choices)){
            JSONArray colors=choices.getJSONArray(name);
            for(int i=0;i<2;i++)if(Ink.tone(name,i==1)!=android.graphics.Color.parseColor("#"+colors.getString(i)))
                throw new AssertionError("color "+name);
        }
        JSONArray actions=scenario.getJSONArray("actions");
        int illustrated=0;
        for(int i=0;i<actions.length();i++){
            String name=actions.getString(i);
            if(Ink.action(name)==0||a.ui.actionIcon(name,18,a.ui.accent)==null||
                a.ui.actionIcon(name,16,a.ui.onSolid)==null)throw new AssertionError("missing outline "+name);
            int light=Ink.actionArt(name,false),dark=Ink.actionArt(name,true);
            if(light!=0||dark!=0){
                if(light==0||dark==0||light==dark||a.getDrawable(light)==null||a.getDrawable(dark)==null)
                    throw new AssertionError("missing drawing "+name);
                illustrated++;
            }
        }
        check(actions.length()>=58&&illustrated>=40&&choices.length()>=14,"P1 pen outlines and day/night actions share the same control set");
        check(Util.size(1048576).equals("1.00 MiB")&&Util.size(1022976).equals("999 KiB")&&Util.size(0).equals("0 B"),
            "A10 binary size labels, true zero and unit boundaries");
    }
    static void state(MainActivity a)throws Exception{
        OneClash app=a.app;
        long t=app.beginStart();
        app.authorize(t,true);
        check(t!=0&&app.validStart(t)&&app.beginStart()==0&&read(app).scope.contains("授权"),"A05 one outstanding request");
        a.connect();
        check(!app.validStart(t)&&!app.pendingStart()&&app.ticket()!=t,"A05 cancel invalidates delayed permission");
        long next=app.beginStart();
        a.launchTunnel(t);app.cancelStart(t);
        check(next!=t&&app.service==null&&app.validStart(next),"A05 stale grant and stale denial are ignored");
        app.cancelStart(next);
        check(read(app).mark==R.drawable.mark_idle,"A05 cancellation restores offline mark");
        check(map(true,Phase.RETRY,"rule",true,false,false,false,false,2,false,false,false,false,"",false)
            .scope.contains("第 2 次"),"A05 retry number comes from the service");
        check(!map(true,Phase.ONLINE,"rule",true,true,true,false,false,0,false,false,false,false,"",false)
            .online,"A05 late ready cannot supersede stopping");
        check(map(true,Phase.BLOCKED,"rule",true,false,false,true,true,3,false,false,false,false,"",false)
            .action==Action.MANAGE,"A05 always-on management replaces manual disconnect");
        ConnectionView stopping=map(true,Phase.ONLINE,"rule",true,true,true,false,false,0,false,false,false,false,"",false);
        ConnectionView stopped=map(true,Phase.STOPPED,"rule",false,false,false,false,false,0,false,false,false,false,"",false);
        check(!stopping.resultAfter(Phase.ONLINE)&&stopped.resultAfter(stopping.phase)&&!stopped.resultAfter(stopped.phase),
            "A05 A11 announce a completed stop once, never while releasing VPN");
        Config.Index index=new Config.Index();
        Profile p=new Profile();
        JSONArray list=new JSONArray().put("REJECT").put("DIRECT").put("Video").put("Series").put("Alt")
            .put("⟦One⟧ HK").put("⟦Two⟧ HK");
        Config.Node main=new Config.Node("Main","select",list,"REJECT",false);
        Config.Node video=new Config.Node("Video","select",list,"REJECT",false);
        index.put(main);index.put(video);p.selected.put("Main","REJECT");p.selected.put("Video","missing");
        Route route=route(index,p,"rule");
        check(route.choice.contains("拒绝")&&route.affected.size()==1&&"Video".equals(route.affected.get(0).destination)&&
            !route.affected.get(0).onPath&&!route.warning(false).contains("受阻"),"A03 unrelated rejection is not a fault in Main");
        Config.Node global=new Config.Node("GLOBAL","select",list,"DIRECT",false);
        index.put(global);
        check(route(index,p,"direct").warning(true).equals("「Video」组需重选")&&
            route(index,p,"global").warning(true).equals("「Video」组需重选"),
            "A03 direct mode and unrelated GLOBAL selections retain only the repair reminder");
        global.now="Video";
        check(route(index,p,"global").warning(true).contains("GLOBAL 的新连接受阻"),"A03 GLOBAL follows the affected path");
        index.nodes.remove("GLOBAL");index.groups.remove("GLOBAL");
        main.now="Video";p.selected.put("Main","Video");
        Config.Node auto=new Config.Node("Series","fallback",list,"REJECT",false);
        index.put(auto);p.selected.put("Series","missing");
        route=route(index,p,"rule");
        check(route.affected.size()==2&&route.affected.get(0).onPath&&route.affected.get(1).canReset,
            "A03 nested and automatic groups are individually actionable");
        index.nodes.put("Video",new Config.Node("Video","select",list,"REJECT",true));
        check("Main".equals(route(index,p,"rule").affected.get(0).destination),"A03 hidden failure uses reachable parent");
        index.nodes.put("Video",video);
        video.now="Series";auto.now="Video";
        check(route(index,p,"rule").leaf.isEmpty(),"A04 cycles stop at a safe limit");
        main.now="DIRECT";
        check(route(index,p,"rule").choice.contains("本组直连")&&route(index,p,"direct").group.isEmpty(),
            "A04 DIRECT member and direct routing are distinct");
        main.now="Alt";index.put(new Config.Node("Alt","direct",null,null,false));
        check(route(index,p,"rule").choice.contains("直连别名"),"A04 direct alias labelled");
        index.put(new Config.Node("GLOBAL","select",list,"DIRECT",false));p.selected.put("GLOBAL","removed");
        check(route(index,p,"global").affected.isEmpty(),"A04 static GLOBAL fallback is not held");
        index.providers.add("One");index.providers.add("Two");
        p.selected.put("Main","⟦One⟧ HK");
        // Withdraw the member from the group as well as the provider.
        index.nodes.put("Main",new Config.Node("Main","select",new JSONArray().put("⟦Two⟧ HK"),null,false));
        index.nodes.get("Main").now="REJECT";
        index.put(new Config.Node("⟦Two⟧ HK","http",null,null,false,"Two"));
        check(route(index,p,"rule").affected.size()==1,"A03 other provider cannot satisfy a pin");
        index.put(new Config.Node("⟦One⟧ HK","http",null,null,false,"One"));main.now="⟦One⟧ HK";
        index.nodes.put("Main",main);
        check(route(index,p,"rule").affected.isEmpty(),"A03 original source recovery clears the warning");
        measurements(app);
    }
    static void repair(MainActivity a,org.json.JSONObject data)throws Exception{
        Config.Index index=a.app.index();
        String other=data.getString("other"),key=data.getString("group");
        Profile p=a.app.state.active();
        JSONArray members=new JSONArray().put("REJECT").put(data.getString("selected"));
        Config.Node video=new Config.Node(other,"select",members,"REJECT",false);
        index.nodes.put(other,video);
        a.go(0);
        a.root.findViewWithTag("home.repair").performClick();
        check(a.page==1&&a.pages.nodes.group==video&&!a.root.findViewWithTag("node.choose.0").isSelected()&&
            p.selected.get(other).equals(data.getString("missing")),"A03 directly repair one group without marking protective REJECT as chosen");
        a.returnInside();a.root.findViewWithTag("home.route").performClick();
        check(a.page==1&&a.pages.nodes.group.name.equals(key)&&a.pages.nodes.rows.get("REJECT").isSelected(),
            "A03 deliberate REJECT is checked in the main group");
        a.returnInside();
        Config.Node series=new Config.Node("Series","fallback",members,"REJECT",false);
        index.put(series);p.selected.put("Series","absent");a.changed();
        a.root.findViewWithTag("home.repair").performClick();
        UiSamples.tap(UiSamples.dialog(a),"Series · 选择节点或恢复自动");
        check(a.page==1&&a.pages.nodes.group==series&&p.selected.get("Series").equals("absent")&&
                p.selected.get(key).equals("REJECT")&&UiSamples.all(a.root,android.widget.TextView.class).stream()
                .anyMatch(v->"恢复自动".contentEquals(v.getText())),
            "A03 one chooser reaches automatic group, no selection made");
        a.returnInside();
        video.now=series.now=data.getString("selected");
        a.changed();
        check(a.root.findViewWithTag("home.repair")==null,"A03 latest directory clears the prompt");
    }
    static void measurements(OneClash app)throws Exception{
        Store.State original=app.state;
        String name=original.active().index.nodes.values().stream().filter(n->!n.group&&!Config.BUILT_INS.contains(n.name))
            .findFirst().get().name;
        List<String> names=Collections.singletonList(name);
        MeasurementScope scope=new MeasurementScope(app,names);
        check(app.acceptDelay(scope,name,27),"A06 explicit measurement accepted");
        Profile p=new Profile(original.active());p.title="Updated";
        Store.State metadata=new Store.State(original);metadata.put(p,true);
        app.adopt(metadata);
        check(app.delay(name)==27&&scope.matches(app,name),"A06 harmless title change preserves measurement");
        OneClash.Delay prior=app.previousDelay(name);
        check(prior!=null&&prior.historical(app,prior.stamp)&&!prior.changed(app)&&prior.detail(app).contains("27 ms")&&
            OneClash.Delay.format(-1).equals("超时")&&OneClash.Delay.format(0).equals("失败"),"V12 offline delay marked as history");
        app.networkBoundary("test");
        check(app.delay(name)==null&&app.previousDelay(name)==prior&&prior.detail(app).contains("网络已变化")&&
            !app.acceptDelay(scope,name,34),"V12 path change removes live delay and keeps the matching archive");
        scope=new MeasurementScope(app,names);
        check(app.acceptDelay(scope,name,35),"V12 measuring on the new path replaces history");
        Profile changed=new Profile(p);changed.body=p.body.replace("18083","18084");
        Store.State revision=new Store.State(metadata);revision.put(changed,true);
        app.adopt(revision);
        check(app.delay(name)==null&&app.previousDelay(name)==null&&!app.acceptDelay(scope,name,34),"A06 same name at a different address rejects late completion");
        scope=new MeasurementScope(app,names);
        Store.State newTest=new Store.State(revision);newTest.test="https://latency.invalid";
        app.adopt(newTest);
        check(!app.acceptDelay(scope,name,-1),"A06 test endpoint change rejects old sample");
        scope=new MeasurementScope(app,names);
        Store.State another=new Store.State(newTest);Profile other=new Profile();other.index=p.index;other.body=p.body;another.put(other,true);
        app.adopt(another);
        check(!app.acceptDelay(scope,name,0)&&app.delay(name)==null,"A06 subscription switch rejects old sample");
        check(Benchmark.estimate(12,5*Benchmark.MIB,20*Benchmark.MIB)==20*Benchmark.MIB&&
            Benchmark.estimate(2,5*Benchmark.MIB,20*Benchmark.MIB)==10*Benchmark.MIB,"A07 shared and per-node body limits");
        app.adopt(original);
    }
}
