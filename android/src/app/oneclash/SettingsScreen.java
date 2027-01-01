package app.oneclash;

import android.view.*;
import android.widget.*;
import java.util.*;
import static app.oneclash.Design.WRAP;
import static app.oneclash.Util.*;

final class SettingsScreen {
    final MainActivity a;
    final OneClash app;
    final Design d;
    final Dialogs dialogs;
    final Map<String,View> rows=new LinkedHashMap<>();
    SettingsScreen(MainActivity activity){
        a=activity;app=a.app;d=a.ui;dialogs=a.dialogs;
    }
    void show(LinearLayout parent){
        Store.State s=app.state;
        LinearLayout first=parent,last=parent;
        if(a.split&&a.bodyWidth>=660&&a.getResources().getConfiguration().fontScale<=1.4f){
            LinearLayout pair=d.row();pair.setGravity(Gravity.TOP);
            first=d.stretch(pair,d.col(),WRAP);d.gap(pair,14);last=d.stretch(pair,d.col(),WRAP);d.put(parent,pair,0);
        }
        LinearLayout general=section(first,"常用","general");
        row(general,"privacy","临时遮罩",null,()->FeedbackScreen.enter(a),"privacy");
        row(general,"diagnostics","运行诊断",null,dialogs::diagnostics,"diagnostics");
        row(general,"flows","活动连接",null,dialogs::flows,"connections");
        row(general,"logs","运行日志",null,dialogs::logs,"terminal");

        LinearLayout network=section(first,"网络与恢复","network");
        Tunnel owner=app.service;
        String recovery=owner!=null&&owner.lockdown()?"系统常开，已阻止绕过 VPN":owner!=null&&owner.alwaysOn()?
            "常开 VPN 由系统管理":s.reconnect?"自动重连":"普通恢复";
        row(network,"recovery","断线恢复与严格保护",recovery,dialogs::recovery,"shield");
        row(network,"background","断线排查",null,dialogs::background,"info");
        row(network,"protocol","网络协议","IPv4 / IPv6 自动",null,"network");

        LinearLayout measure=section(first,"测速与统计","measure");
        row(measure,"speed","测速地址",TEST_URL.equals(s.test)?"默认地址":"自定义地址",dialogs::testUrl,"speed");
        Usage ledger=app.usage;
        String limit=ledger==null?"正在读取本机统计":ledger.unreadable()?"历史统计无法读取，原文件已保留":
            ledger.limit()==0?null:"每月提醒 "+ledger.limit()+" MiB";
        row(measure,"usage","流量统计",limit,dialogs::usage,"wave");

        LinearLayout appearance=section(last,"外观与快捷操作","appearance");
        String[] themes={"system","light","dark"};
        d.put(appearance,d.segment(new String[]{"跟随系统","浅色","深色"},Arrays.asList(themes).indexOf(s.theme),
            i->a.setPrefs(themes[i],s.test)),12);
        d.space(appearance,8);
        row(appearance,"headings","界面字体",s.systemHeadings?"系统":"圆润",
            ()->dialogs.choose("界面字体",Arrays.asList("系统","圆润"),s.systemHeadings?0:1,i->{
                if((i==0)!=app.state.systemHeadings)app.task("正在保存外观",()->app.headings(i==0),"");
            }),"type");
        row(appearance,"art","显示首页插画",s.illustration?"已开启":"已关闭",
            ()->app.task("正在保存外观",()->app.illustrate(!s.illustration),""),"image");
        String tile=ConnectionView.read(app).action==ConnectionView.Action.MANAGE?"，点按可管理系统 VPN":"";
        row(appearance,"quick","快捷开关",(QuickTile.added(a)?"已添加":"未添加")+tile,()->QuickTile.add(a),"power");

        LinearLayout about=section(last,"维护与关于","about");
        row(about,"update","检查软件更新",null,app::checkUpdate,"refresh");
        row(about,"core","Mihomo 内核",Mihomo.label(app),this::cores,"download");
        row(about,"licenses","开源组件",null,dialogs::licenses,"list");
        row(about,"help","使用帮助",null,dialogs::help,"info");
    }
    void cores(){
        dialogs.choose("Mihomo · "+Mihomo.label(app),Arrays.asList("检查独立内核更新","使用独立内核","切回随附版 "+CORE,"内核与分流说明"),
            app.core==null?2:1,i->{
            if(i==0){app.updateCore(null);return;}
            if(i==3){dialogs.text("内核与分流说明","独立内核由 OneClash 基于 Mihomo 稳定版构建。安装组件后，选择「使用独立内核」才会切换。随附版可随时离线恢复。切换前请断开 VPN 并停止测速。\n\nAndroid 无法可靠识别进程名。进程规则可能导致不同出口时，会拒绝该连接以避免意外直连。");return;}
            if(i==2&&app.core==null){app.notice("当前正在使用随附版");return;}
            if(i==2){app.task("正在切回随附内核",()->Mihomo.activate(app,null),"已恢复随附内核");return;}
            dialogs.confirm("使用独立内核","将核对已安装的 OneClash 内核组件、签名与架构，并使用当前订阅验证。首次连接失败会恢复随附版。","校验并切换",()->
                app.task("正在验证独立内核",()->Mihomo.activate(app,Mihomo.known(app)),"已选用独立内核"));
        });
    }
    LinearLayout section(LinearLayout parent,String name,String id){
        LinearLayout card=d.panel();d.pad(card,16,14,16,4);
        TextView head=d.controlText(name,16,d.ink,true);
        head.setMaxLines(2);head.setAccessibilityHeading(true);d.put(card,head,0);
        d.put(parent,card,parent.getChildCount()==0?0:14);
        rows.put(id,head);return card;
    }
    void row(LinearLayout parent,String id,String label,String detail,Runnable action,String icon){
        if(parent.getChildCount()>1)d.divider(parent);
        LinearLayout line=d.action(label,detail,null,action,icon);
        line.setTag("settings."+id);rows.put(id,line);d.put(parent,line,0);
    }
}
