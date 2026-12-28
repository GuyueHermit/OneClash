package app.oneclash;

import android.graphics.*;
import android.os.SystemClock;
import android.text.*;
import android.text.style.*;
import android.util.TypedValue;
import android.view.*;
import android.widget.*;
import static app.oneclash.Design.MATCH;
import static app.oneclash.Design.WRAP;
import static app.oneclash.Util.*;

final class Home {
    private final MainActivity a;
    private final OneClash app;
    private final Design d;
    private TextView time,download,upload,total,connections;
    private Design.Plot plot;
    private final Profile profile;
    private final Config.Index index;
    private final boolean large;
    Home(MainActivity owner){
        a=owner;app=a.app;d=a.ui;profile=app.state.active();index=app.index();large=a.bodyWidth>=550;
    }
    void draw(LinearLayout root){
        int height=large?Math.min(314,Math.max(223,(int)(a.bodyWidth*.33f))):199;
        FrameLayout hero=d.round(new FrameLayout(a),d.mint,20,d.line);
        hero.setClipToOutline(true);
        hero.addView(d.new Banner(),new FrameLayout.LayoutParams(MATCH,MATCH));
        LinearLayout content=d.col();content.setGravity(Gravity.CENTER_VERTICAL);
        int horizontal=large?29:16;
        d.pad(content,horizontal,8,horizontal,8);hero.addView(content,new FrameLayout.LayoutParams(MATCH,MATCH));
        LinearLayout info=d.row();
        int diameter=large?80:a.width<355?49:57;
        FrameLayout halo=new FrameLayout(a);halo.setBackground(new InkPaper(d,InkPaper.POWER));
        int sz=d.dp(diameter*.44f);
        halo.addView(d.symbol("power",d.white),new FrameLayout.LayoutParams(sz,sz,Gravity.CENTER));
        Tunnel service=app.service;
        d.add(info,d.click(halo,a::connect,service!=null&&(service.alwaysOn()||service.blocked())?"管理常开 VPN":service!=null?"断开连接":"开始连接"),diameter,diameter);
        d.gap(info,large?17:10);
        LinearLayout state=d.col();
        d.put(state,d.label(app.phase,large?31:a.width<355?20:22,d.ink,true),0);
        time=d.label("",large?14:11.5f,d.sub,false);d.put(state,time,large?4:2);
        // Make the whole two-line prompt a touch target. A delayed tap
        // cannot start a new VPN or cancel a connection that just recovered.
        if(service!=null&&(service.blocked()||!app.online())){
            boolean manage=service.blocked()||service.alwaysOn();
            d.click(state,()->{
                if(app.service!=service)return;
                if(manage||service.blocked()||service.alwaysOn())a.dialogs.recovery();
                else if(!app.online())service.requestStop();
            },null);
        }
        d.add(info,state,large?235:141,WRAP);
        d.put(content,info,0);d.space(content,large?24:28);
        if(profile==null){
            LinearLayout buttons=d.row();d.stretch(buttons,d.button("＋ 添加订阅",true,()->a.dialogs.addProfile(0)),45);
            d.gap(buttons,10);
            TextView file=d.button("导入文件",false,a::pick);
            d.stretch(buttons,file,45);
            d.add(content,buttons,large?300:Math.min(a.bodyWidth-2*horizontal,239),WRAP);
        }else{
            LinearLayout node=d.round(d.row(),d.dark?0xef172c32:0xeeffffff,14,0);d.pad(node,13,0,10,0);
            String current=index==null?"":index.selected(app.state.mode);
            Config.Node n=index==null?null:index.nodes.get(current);
            d.add(node,d.symbol("globe",d.accent),23,23);d.gap(node,10);
            LinearLayout left=d.stretch(node,d.col(),WRAP);
            boolean held="REJECT".equals(current)&&index.needsChoice(profile);
            d.put(left,d.label(held?"节点失效 · 点此重选":current.isEmpty()?"选择节点":current,large?16:14,d.ink,true),0);
            String kind=n==null?"":n.type.toUpperCase(java.util.Locale.ROOT)+"  ·  ";
            d.put(left,d.label(kind+profile.title,12,d.muted,false),2);
            Integer latency=app.latency.get(current);
            if(latency!=null){d.gap(node,6);d.add(node,d.label(latency>0?latency+" ms":"超时",12,latency>0?d.accent:d.bad,true),WRAP,WRAP);}
            d.gap(node,5);d.add(node,d.symbol("next",d.sub),16,16);
            d.add(content,d.click(node,()->a.go(1),"当前节点 · "+current),
                large?Math.min(372,(int)(a.bodyWidth*.48)):Math.min(310,a.bodyWidth-2*horizontal),large?65:58);
        }
        d.add(root,hero,MATCH,height);
        int margin=a.split?18:14;
        if(a.split){
            LinearLayout row=d.row();row.setGravity(Gravity.TOP);
            d.add(row,traffic(),0,270,1.55f,0);d.gap(row,margin);d.add(row,mode(),0,270,1,0);d.put(root,row,margin);
        }else{
            d.put(root,traffic(),margin);d.put(root,mode(),margin);
        }
        if(profile!=null){
            LinearLayout active=d.row();d.pad(active,4,0,4,0);d.add(active,d.symbol("bow",d.muted),20,20);d.gap(active,7);
            d.stretch(active,d.label(profile.title+"  ·  "+(index==null?0:index.count)+" 个节点",12.5f,d.sub,false),WRAP);
            d.add(active,d.label(profile.staged?"有待应用更新":since(profile.refreshed),12,profile.staged?d.accent:d.muted,false),WRAP,WRAP);
            d.add(root,d.click(active,()->a.go(2),"当前订阅"),MATCH,44,0,4);
        }
    }
    private LinearLayout traffic(){
        LinearLayout graph=d.panel(),title=d.row();
        d.stretch(title,d.caption("实时流量","wave"),WRAP);
        d.add(title,d.click(d.chip("流量统计",d.accent,d.mint),a.dialogs::usage,"流量统计"),WRAP,WRAP);d.put(graph,title,0);
        LinearLayout metrics=d.row();
        download=metric(metrics,"下载","down",d.accent);
        upload=metric(metrics,"上传","up",d.pink);
        total=metric(metrics,"本次总流量","refresh",d.sub);
        d.put(graph,metrics,a.split?19:14);
        plot=d.new Plot();d.add(graph,plot,MATCH,a.split?0:77,a.split?1:0,15);
        LinearLayout scale=d.row();d.stretch(scale,d.label("60 秒前",11,d.muted,false),WRAP);
        d.add(scale,d.label("现在",11,d.muted,false),WRAP,WRAP);d.put(graph,scale,6);
        return graph;
    }
    private TextView metric(LinearLayout container,String key,String icon,int color){
        LinearLayout column=d.stretch(container,d.col(),WRAP),label=d.row();
        d.add(label,d.symbol(icon,color),14,14);d.gap(label,3);
        d.add(label,d.label(key,a.width<355?11:12,color,false),WRAP,WRAP);
        d.put(column,label,0);
        TextView value=d.label("",a.split?21:18,d.ink,true);
        value.setAutoSizeTextTypeUniformWithConfiguration(11,a.split?22:18,1,TypedValue.COMPLEX_UNIT_SP);
        d.add(column,value,MATCH,a.split?34:29,0,3);
        return value;
    }
    private LinearLayout mode(){
        LinearLayout panel=d.panel();
        d.put(panel,d.caption("代理模式","deck"),0);
        int choice=java.util.Arrays.asList(a.modes).indexOf(app.state.mode);
        d.put(panel,d.segment(a.modeLabels,choice,i->{
            if(i!=choice)app.task("正在切换模式",()->app.mode(a.modes[i]),"");
        }),a.split?20:12);
        if(a.split)d.add(panel,new Space(a),1,0,1,0);else d.space(panel,13);
        LinearLayout row=d.row();
        d.add(row,d.symbol("mic",d.accent),21,21);d.gap(row,8);
        d.stretch(row,d.label("活动连接",14,d.ink,false),WRAP);
        connections=d.label("0",13,d.sub,false);
        d.add(row,connections,WRAP,WRAP);d.gap(row,7);d.add(row,d.symbol("next",d.muted),16,16);
        d.divider(panel);d.add(panel,d.click(row,a.dialogs::flows,"查看活动连接"),MATCH,a.split?54:43);
        if(a.split){
            d.divider(panel);
            LinearLayout vpn=d.row();d.stretch(vpn,d.label("接入方式",14,d.sub,false),WRAP);
            d.add(vpn,d.chip("Android VPN",d.accent,d.mint),WRAP,WRAP);d.add(panel,vpn,MATCH,48);
        }else d.pad(panel,16,15,16,3);
        return panel;
    }
    void value(TextView label,long v,boolean speed){
        String raw=size(v)+(speed?"/s":"");
        int index=raw.indexOf(' ');
        SpannableString text=new SpannableString(raw);
        text.setSpan(new RelativeSizeSpan(.63f),index,raw.length(),Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
        text.setSpan(new ForegroundColorSpan(d.muted),index,raw.length(),Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);label.setText(text);
    }
    void tick(){
        Tunnel owner=app.service;
        time.setText(owner!=null&&owner.blocked()?"点此重试或退出保护":owner!=null&&!app.online()?
            (owner.alwaysOn()?"由系统管理":"点此断开"):app.online()?(large?"连接时长   ":"")+clock((SystemClock.elapsedRealtime()-app.since)/1000):
            profile==null?"先添加订阅":"点击电源连接");
        value(download,app.rx,true);value(upload,app.tx,true);value(total,app.down+app.up,false);
        connections.setText(String.valueOf(app.flows.length()));plot.invalidate();
    }
}
