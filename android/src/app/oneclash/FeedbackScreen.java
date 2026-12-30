package app.oneclash;

import android.os.Build;
import android.view.*;
import android.widget.*;
import static app.oneclash.Design.MATCH;
import static app.oneclash.Design.WRAP;
import static app.oneclash.Util.*;

// An allow-list, not a filter applied to arbitrary user text. The ordinary
// page, popups, hints, text inputs and accessibility nodes leave the window.
final class FeedbackScreen {
    final MainActivity a;
    final Design d;
    final OneClash app;
    TextView rate,activity,status;
    LinearLayout metrics,live;
    Design.Plot plot;

    FeedbackScreen(MainActivity activity){a=activity;app=a.app;d=a.ui;}
    static void enter(MainActivity a){
        if(a.app.covered)return;
        a.remember();
        Dialogs owner=a.dialogs;
        if(owner.editor!=null){
            ImportEditor editor=owner.editor;
            editor.capture();
            if(editor.window!=null)editor.window.setOnDismissListener(null);
            owner.editor=null;
        }else a.memory.panel=owner.capture();
        owner.dismiss();
        if(a.currentNotice!=null)a.currentNotice.cancel();
        a.app.covered=true;
        refreshNotice(a.app);
        a.render(false);
    }
    static void leave(MainActivity a){
        if(!a.app.covered)return;
        a.dialogs.dismiss();
        a.app.covered=false;refreshNotice(a.app);
        a.render(false);a.restorePanel();
    }
    static void refreshNotice(OneClash app){
        Tunnel service=app.service;
        if(service!=null&&!service.stopping())service.updateNotice();
    }
    void show(){
        LinearLayout outer=d.col();
        a.root.addView(outer,new FrameLayout.LayoutParams(MATCH,MATCH));
        LinearLayout top=d.row();d.pad(top,16,8,12,8);
        d.add(top,d.mark(),32,32);d.gap(top,9);
        TextView title=d.label("临时遮罩",17,d.ink,true);title.setMaxLines(2);title.setAccessibilityHeading(true);
        d.stretch(top,title,WRAP);
        TextView back=d.button("关闭遮罩",false,()->leave(a));back.setTag("privacy.leave");
        d.add(top,back,WRAP,WRAP);d.put(outer,top,0);
        ScrollView scroll=a.scroll=new ScrollView(a);scroll.setFillViewport(true);
        d.add(outer,scroll,MATCH,0,1,0);
        LinearLayout body=d.col();
        int inset=Math.max(12,(a.width-680)/2);
        d.pad(body,inset,6,inset,20);scroll.addView(body,new FrameLayout.LayoutParams(MATCH,WRAP));
        ConnectionView view=ConnectionView.read(app);
        LinearLayout summary=d.panel();
        TextView phase=d.label(view.title,22,d.ink,true);phase.setMaxLines(3);
        phase.setAccessibilityHeading(true);d.put(summary,phase,0);
        if(view.phase==ConnectionView.Phase.RETRY||view.phase==ConnectionView.Phase.BLOCKED||
            app.awaitingPermission||app.failed)d.put(summary,d.body(view.scope,d.sub),3);
        int mode=java.util.Arrays.asList(a.modes).indexOf(app.state.mode);
        String route=view.online&&mode>=0?"  ·  "+a.modeLabels[mode]+"模式":"";
        d.put(summary,d.body("OneClash "+version(a)+"  ·  Android API "+Build.VERSION.SDK_INT+route,d.muted),6);
        if(view.action==ConnectionView.Action.STOP||view.action==ConnectionView.Action.CANCEL||view.action==ConnectionView.Action.MANAGE)
            d.put(summary,d.button(view.button,false,a.power(view)),10);
        Request transfer=app.download;
        if(transfer!=null)d.put(summary,d.button(app.checkingUpdate?"取消检查更新":"取消下载更新",false,()->app.stopUpdate(transfer)),8);
        if(app.testing)d.put(summary,d.button(app.stopLabel(),false,app.stopAction()),8);
        d.put(body,summary,0);

        metrics=d.panel();
        Config.Index index=app.index();
        int affected=ConnectionView.route(index,app.state.active(),app.state.mode).affected.size();
        String count=app.state.profiles.size()+" 份配置"+(index==null?"  ·  目录未就绪":
            "  ·  "+index.count+" 个节点  ·  "+index.rules.size()+" 条订阅规则");
        if(!app.state.profiles.isEmpty())d.put(metrics,d.body(count,d.ink),0);
        if(affected>0)d.put(metrics,d.body(affected+" 个组需重选",d.bad),5);
        d.put(metrics,activity=d.body("",d.sub),app.state.profiles.isEmpty()?0:6);
        live=d.col();d.space(live,12);d.divider(live);
        d.put(live,rate=d.body("",d.accent),12);
        plot=d.new Plot();d.add(live,plot,MATCH,76);
        d.put(metrics,live,0);
        d.put(body,metrics,12);

        LinearLayout footer=d.panel();
        d.put(footer,d.body("已隐藏节点、订阅、地址、域名、进程、路径、日志和弹窗。遮罩仅在应用内生效，不能阻止系统截屏。",d.sub),0);
        TextView diagnostics=d.button("运行诊断",true,"diagnostics",a.dialogs::diagnostics);
        diagnostics.setTag("privacy.diagnostics");d.put(footer,diagnostics,12);
        d.put(body,footer,12);
        status=d.body("",d.sub);status.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        d.put(body,status,10);
        tick();
    }
    void tick(){
        boolean online=app.online(),sampled=online&&app.sampled();
        java.util.StringJoiner stats=new java.util.StringJoiner("  ·  ");
        if(sampled)stats.add(app.flows.length()+" 条活动连接");
        if(!app.log.isEmpty())stats.add(app.log.size()+" 条日志");
        if(app.usage!=null&&app.usage.reminder()!=null)stats.add("有待查看的提醒");
        if(app.testing)stats.add(app.loadingNodes()?"正在读取集合":"测速 "+app.tested+" / "+app.total);
        activity.setText(stats.toString());
        activity.setVisibility(stats.length()>0?View.VISIBLE:View.GONE);
        metrics.setVisibility(online||!app.state.profiles.isEmpty()||stats.length()>0?View.VISIBLE:View.GONE);
        live.setVisibility(online?View.VISIBLE:View.GONE);
        if(!online)return;
        rate.setText(sampled&&app.rates()?"下载 "+size(app.rx)+"/s    上传 "+size(app.tx)+"/s"+
            (app.sampleFailed?"  ·  读取失败，显示上次结果":""):app.sampleFailed?"读取失败":"等待首次采样");
        plot.setVisibility(sampled?View.VISIBLE:View.GONE);if(sampled)plot.invalidate();
    }
}
