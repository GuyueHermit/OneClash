package app.oneclash;

import android.os.SystemClock;
import android.text.*;
import android.view.*;
import android.widget.*;
import java.time.LocalDate;
import java.util.Date;
import java.util.Locale;
import static app.oneclash.Design.MATCH;
import static app.oneclash.Design.WRAP;
import static app.oneclash.Util.*;

// Foreground-only presentation. The service owns connection state and sampling.
final class Home {
    private final MainActivity a;
    private final OneClash app;
    private final Design d;
    private final Profile profile;
    private final Config.Index index;
    private final ConnectionView access;
    private final float scale;
    private final boolean large;
    private TextView time,today,month,connections,waiting,lastDelay;
    private LinearLayout routeRow;
    private String leaf,summary;
    private LinearLayout chart,flows;
    private Design.Plot plot;
    private Value download,upload,total;

    Home(MainActivity owner){
        a=owner;app=a.app;d=a.ui;profile=app.state.active();index=app.index();
        scale=a.getResources().getConfiguration().fontScale;
        large=a.bodyWidth>=550;
        access=ConnectionView.read(app);
    }
    void draw(LinearLayout root){
        ConnectionView.Route route=a.route();
        d.put(root,hero(),0);
        int gap=a.split?16:10;
        d.put(root,profile==null?setup():selection(route),gap);
        if(!route.affected.isEmpty()){
            LinearLayout warning=d.round(d.row(),d.tone("Peach"),14,0);
            d.pad(warning,12,8,12,8);
            d.add(warning,d.symbol("info",d.warn),18,18);d.gap(warning,8);
            String reason=route.warning(access.online,true);
            d.stretch(warning,d.body(reason,d.warn),WRAP);d.gap(warning,8);
            TextView repair=d.label("重选节点",14,d.warn,true);repair.setMaxLines(2);
            d.add(warning,repair,scale>1.3f?66:WRAP,WRAP);
            d.put(root,d.click(warning,()->a.repair(null),reason+" · 重选节点"),gap).setTag("home.repair");
        }
        if(a.split){
            LinearLayout row=access.online?d.row():summaryRow();
            row.setGravity(Gravity.TOP);
            if(access.online){
                LinearLayout settings=d.col();
                d.put(settings,mode(),0);
                d.put(settings,connections(),gap);
                d.stretch(row,settings,WRAP);
            }else d.stretch(row,mode(),WRAP);
            d.gap(row,gap);
            d.stretch(row,traffic(),WRAP);
            d.put(root,row,gap);
            if(!access.online)d.put(root,connections(),gap);
        }else{
            d.put(root,mode(),gap);
            d.put(root,traffic(),gap);
            d.put(root,connections(),gap);
        }
        // Initial rendering can precede onResume, especially when offline.
        tick();
    }

    // Within a ScrollView, two MATCH_PARENT children have no intrinsic row height.
    // Measure both panels with their real text first, then expand the shorter one.
    private LinearLayout summaryRow(){
        LinearLayout row=new LinearLayout(a){
            @Override protected void onMeasure(int width,int height){
                super.onMeasure(width,height);
                for(int i=0;i<getChildCount();i++){
                    View child=getChildAt(i);
                    if(child instanceof Space||child.getMeasuredHeight()>=getMeasuredHeight())continue;
                    child.measure(MeasureSpec.makeMeasureSpec(child.getMeasuredWidth(),MeasureSpec.EXACTLY),
                        MeasureSpec.makeMeasureSpec(getMeasuredHeight(),MeasureSpec.EXACTLY));
                }
            }
        };
        row.setBaselineAligned(false);
        return row;
    }

    private FrameLayout hero(){
        FrameLayout hero=d.round(new FrameLayout(a),d.mint,20,d.line);
        hero.setClipToOutline(true);hero.setTag("home.hero");
        int size=large?72:a.bodyWidth<312?48:54;
        int margin=large?24:14,gap=large?16:10;
        String heading=access.online?access.phase.title:
            access.action==ConnectionView.Action.ADD?"还没有订阅":access.title;
        TextView title=d.heading(heading,large?26:24,d.ink);
        if(!heading.equals(access.title))title.setContentDescription(access.title);
        title.setTag("home.status");title.setMaxLines(3);title.setAccessibilityHeading(true);
        title.setBreakStrategy(Layout.BREAK_STRATEGY_BALANCED);
        // Don't repeat the mode, the VPN type or the power action in the banner.
        boolean explain=access.phase==ConnectionView.Phase.RETRY||app.awaitingPermission||
            access.action==ConnectionView.Action.WAIT&&!app.loading&&access.phase!=ConnectionView.Phase.ENDING;
        TextView scope=explain?d.body(access.scope,d.tone("HeroSub")):null;
        float claim=title.getPaint().measureText(heading);
        if(explain)claim=Math.max(claim,scope.getPaint().measureText(access.scope));
        boolean showPower=access.action!=ConnectionView.Action.ADD;
        // A short status fits below the power button on phones. Give the
        // entire remaining width to the drawing, including both hair tips.
        int text=(int)Math.ceil(claim/d.density);
        boolean column=showPower&&!explain&&a.bodyWidth<412;
        int needed=column?Math.max(size,text)+24:margin+(showPower?size+gap:0)+6+text;
        int area=Math.min(a.bodyWidth-needed,Math.round(a.bodyWidth*(column?.67f:large?.48f:.57f)));
        if(!app.state.illustration||area<146||scale>1.3f||a.bodyWidth<288)area=0;
        column=column&&area>0;
        hero.addView(d.new Banner(area),new FrameLayout.LayoutParams(MATCH,MATCH));
        LinearLayout content=d.box(!column);
        boolean shortScreen=a.getResources().getConfiguration().screenHeightDp<650;
        int phoneHeight=Math.min(124,Math.max(106,Math.round(a.bodyWidth*.36f)));
        content.setMinimumHeight(d.dp(area==0?104:large?(shortScreen?138:170):phoneHeight));
        if(column){
            content.setGravity(Gravity.CENTER);
            d.pad(content,4,6,area,6);
        }else d.pad(content,margin,14,area>0?area:margin,14);
        if(showPower){
            FrameLayout power=new FrameLayout(a);
            power.setBackground(new InkPaper(d,InkPaper.POWER));
            int glyph=d.dp(size*.46f);
            power.addView(d.symbol("power",d.onSolid),new FrameLayout.LayoutParams(glyph,glyph,Gravity.CENTER));
            d.add(content,d.click(power,a.power(access),access.button),size,size);power.setTag("home.power");
            d.available(power,access.action!=ConnectionView.Action.WAIT,access.scope);
            if(!power.isEnabled())power.setContentDescription("暂不可用 · "+access.scope);
            if(!column)d.gap(content,gap);
        }
        LinearLayout state=d.col();
        if(column)d.put(content,state,3);else d.stretch(content,state,WRAP);
        d.put(state,title,0);
        if(scope!=null)d.put(state,scope,4);
        time=d.label("",14,d.tone("HeroSub"),false);time.setMaxLines(2);
        if(column){title.setGravity(Gravity.CENTER);time.setGravity(Gravity.CENTER);}
        d.put(state,time,column?1:4);
        if(access.action==ConnectionView.Action.MANAGE||access.action==ConnectionView.Action.CANCEL)
            d.click(state,a.power(access),access.title+" · "+access.scope+" · "+access.button);
        hero.addView(content,new FrameLayout.LayoutParams(MATCH,WRAP,Gravity.CENTER_VERTICAL));
        return hero;
    }
    private LinearLayout setup(){
        LinearLayout line=d.box(scale<=1.05f||large);
        TextView add=d.button("添加订阅",true,large?"add":null,()->a.dialogs.addProfile(0));
        TextView paste=d.button("粘贴配置",false,()->a.dialogs.addProfile(1));
        TextView file=d.button("导入文件",false,large?"folder":null,a::pick);
        if(line.getOrientation()==LinearLayout.HORIZONTAL){
            if(!large){d.pad(add,4,6,4,6);d.pad(paste,4,6,4,6);d.pad(file,4,6,4,6);}
            d.stretch(line,add,WRAP);d.gap(line,6);d.stretch(line,paste,WRAP);d.gap(line,6);d.stretch(line,file,WRAP);
        }else{
            d.put(line,add,0);d.put(line,paste,8);d.put(line,file,8);
        }
        return line;
    }
    private LinearLayout selection(ConnectionView.Route route){
        LinearLayout panel=d.round(d.box(a.split),d.card,16,d.line);
        LinearLayout node=d.row();d.pad(node,14,10,12,10);
        if(scale<=1.3f||large){
            ImageView icon=d.round(d.symbol("network",d.accent),d.mint,11,0);
            d.pad(icon,7,7,7,7);d.add(node,icon,36,36);d.gap(node,12);
        }
        LinearLayout left=d.stretch(node,d.col(),WRAP);
        TextView name=d.label(route.choice,17,d.ink,true);
        if(route.choice.length()>16)name.setEllipsize(TextUtils.TruncateAt.MIDDLE);
        else name.setMaxLines(2);
        d.put(left,name,0);
        lastDelay=d.label("",14,d.sub,true);lastDelay.setTag("home.delay");
        d.add(node,lastDelay,WRAP,WRAP);
        d.gap(node,8);d.add(node,d.symbol("chevron",d.sub),18,18);
        routeRow=node;leaf=route.leaf;summary=route.label+" · "+route.choice;
        d.click(node,()->{
            if(!profile.id.equals(app.state.activeId))return;
            ConnectionView.Route live=a.route();
            a.jump(live.group,live.member);
        },summary+" · 查看节点");
        node.setTag("home.route");node.setTooltipText(summary);
        LinearLayout sub=d.row();d.pad(sub,14,8,12,8);
        if(scale<=1.3f){d.add(sub,d.sticker("bow"),22,22);d.gap(sub,10);}
        LinearLayout names=d.stretch(sub,d.box(!a.split&&scale<=1.3f),WRAP);
        String caption=profile.url.isEmpty()?"当前配置":"当前订阅";
        TextView active=d.label(profile.title,15,d.ink,true);
        active.setEllipsize(TextUtils.TruncateAt.MIDDLE);
        if(names.getOrientation()==LinearLayout.VERTICAL)d.put(names,active,0);
        else d.stretch(names,active,WRAP);
        String info=profile.staged?"待生效":index!=null&&index.count>0?index.summary():"";
        if(profile.staged){
            TextView pending=d.label(info,13,d.warn,true);pending.setTag("home.pending");
            pending.setMaxLines(2);
            if(names.getOrientation()==LinearLayout.VERTICAL)d.put(names,pending,2);
            else {d.gap(sub,6);d.add(sub,pending,WRAP,WRAP);}
        }else if(!info.isEmpty()&&scale<=1.3f){d.gap(sub,6);d.add(sub,d.label(info,13,d.sub,false),WRAP,WRAP);}
        d.gap(sub,8);d.add(sub,d.symbol("chevron",d.sub),18,18);
        String profileInfo=caption+" · "+profile.title+(info.isEmpty()?"":" · "+info);
        d.click(sub,()->a.go(2),profileInfo);sub.setTag("home.profile");
        sub.setTooltipText(profileInfo);
        if(a.split){
            d.stretch(panel,node,WRAP);View rule=new View(a);rule.setBackgroundColor(d.line);
            d.add(panel,rule,1,38);d.stretch(panel,sub,WRAP);
        }else{d.put(panel,node,0);d.divider(panel);d.put(panel,sub,0);}
        return panel;
    }
    private LinearLayout mode(){
        LinearLayout panel=d.panel();d.pad(panel,14,12,14,12);
        panel.setTag("home.mode");panel.setGravity(Gravity.CENTER_VERTICAL);
        d.put(panel,d.controlText("代理模式",16,d.ink,true),0);
        int choice=java.util.Arrays.asList(a.modes).indexOf(app.state.mode);
        LinearLayout modes=d.segment(a.modeLabels,choice,i->{
            if(i!=choice)app.task("正在切换模式",()->app.mode(a.modes[i]),"");
        });
        for(int i=0;i<modes.getChildCount();i++)modes.getChildAt(i).setContentDescription("代理模式 · "+a.modeLabels[i]);
        d.put(panel,modes,8);
        if(index!=null&&index.processRules&&"rule".equals(app.state.mode)){
            TextView warning=d.body(index.guarded?VpnSafety.GUARDED:VpnSafety.PROCESS,d.warn);
            warning.setTag("home.processWarning");d.put(panel,warning,8);
        }
        return panel;
    }
    private LinearLayout connections(){
        flows=d.round(d.row(),d.card,16,d.line);d.pad(flows,14,12,12,12);
        d.add(flows,d.symbol("connections",d.accent),22,22);d.gap(flows,10);
        d.stretch(flows,d.controlText("活动连接",15,d.ink,true),WRAP);
        connections=d.label("—",15,d.sub,true);d.add(flows,connections,WRAP,WRAP);d.gap(flows,8);
        d.add(flows,d.symbol("chevron",d.sub),18,18);
        flows.setTag("home.flows");
        return d.click(flows,a.dialogs::flows,"活动连接");
    }
    private final class Value {
        final TextView number=d.label("—",21,d.ink,true);
        final TextView unit=d.label("",13,d.sub,false);
        Value(LinearLayout container,String key,String icon,int color,boolean column){
            LinearLayout item=d.box(!column),label=d.row();
            d.add(label,d.symbol(icon,color),16,16);d.gap(label,4);
            TextView text=d.controlText(key,13,color,true);text.setMaxLines(2);d.add(label,text,WRAP,WRAP);
            LinearLayout value=d.row();
            value.setBaselineAligned(true);value.setGravity(Gravity.TOP);
            d.add(value,number,WRAP,WRAP);d.gap(value,4);d.add(value,unit,WRAP,WRAP);
            if(column){
                d.stretch(container,item,WRAP);
                d.put(item,label,0);d.put(item,value,2);
            }else{
                d.put(container,item,2);d.stretch(item,label,WRAP);d.add(item,value,WRAP,WRAP);
            }
        }
        void show(boolean known,long amount,boolean speed){
            unit.setVisibility(known?View.VISIBLE:View.GONE);
            if(!known){number.setText("—");unit.setText("");return;}
            String raw=size(amount);int space=raw.indexOf(' ');
            number.setText(raw.substring(0,space));unit.setText(raw.substring(space+1)+(speed?"/s":""));
        }
    }
    private LinearLayout traffic(){
        LinearLayout graph=d.panel(),title=d.row();d.pad(graph,14,4,14,12);
        graph.setTag("home.traffic");
        boolean columns=scale<=1.3f||large&&!a.split;
        TextView stats=d.click(d.controlText("流量统计",access.online?14:16,access.online?d.accent:d.ink,true),
            a.dialogs::usage,"流量统计");
        if(!access.online){
            stats.setCompoundDrawables(null,null,d.actionIcon("chevron",18,d.sub),null);
            stats.setCompoundDrawablePadding(d.dp(8));d.put(graph,stats,0);
        }else{
            TextView label=d.controlText("实时流量",16,d.ink,true);label.setMaxLines(2);
            d.stretch(title,label,WRAP);d.add(title,stats,WRAP,WRAP);d.put(graph,title,0);
            // Reserve enough room for the widest value in each fixed cell.
            // Stack the three metrics, never split a number from its unit.
            int width=(a.split?(a.bodyWidth-16)/2:a.bodyWidth)-28;
            float worst=d.label("",21,d.ink,true).getPaint().measureText("1024")+
                d.label("",13,d.sub,false).getPaint().measureText("MiB/s")+d.dp(9);
            columns=columns&&d.dp(width)>=3*worst;
            LinearLayout metrics=d.box(columns);d.put(graph,metrics,2);
            download=new Value(metrics,"下载","down",d.accent,columns);
            upload=new Value(metrics,"上传","up",d.pink,columns);
            total=new Value(metrics,"本次合计","refresh",d.sub,columns);
            chart=d.col();plot=d.new Plot();d.add(chart,plot,MATCH,a.split?76:60);
            LinearLayout axis=d.row();d.stretch(axis,d.label("60 秒前",13,d.sub,false),WRAP);
            d.add(axis,d.label("现在",13,d.sub,false),WRAP,WRAP);d.put(chart,axis,4);
            d.put(graph,chart,8);
            waiting=d.body("等待首次采样",d.muted);d.put(graph,waiting,8);
            d.space(graph,8);
        }
        d.divider(graph);
        LinearLayout totals=d.box(columns);
        today=d.label("",13,d.sub,true);month=d.label("",13,d.sub,true);
        if(columns){d.stretch(totals,today,WRAP);d.stretch(totals,month,WRAP);}
        else{d.put(totals,today,0);d.put(totals,month,6);}
        d.put(graph,totals,8);
        if(a.split&&!access.online)graph.setGravity(Gravity.CENTER_VERTICAL);
        return graph;
    }
    private void updateDelay(){
        if(lastDelay==null)return;
        OneClash.Delay sample=leaf.isEmpty()?null:app.previousDelay(leaf);
        boolean old=sample!=null&&sample.historical(app,System.currentTimeMillis());
        String rate=sample==null?"":(old?"上次 ":"")+sample.value();
        if(!rate.contentEquals(lastDelay.getText())||rate.isEmpty()&&lastDelay.getVisibility()!=View.GONE){
            lastDelay.setText(rate);
            lastDelay.setTextColor(sample==null||old?d.sub:sample.ms>0?d.accent:d.bad);
            int rowWidth=a.split?(a.bodyWidth-1)/2:a.bodyWidth;
            boolean fits=scale<=1.3f&&rowWidth>=190+lastDelay.getPaint().measureText(rate)/d.density;
            lastDelay.setVisibility(!rate.isEmpty()&&fits?View.VISIBLE:View.GONE);
            String spoken=summary+(rate.isEmpty()?"":" · "+rate);
            routeRow.setContentDescription(spoken+" · 查看节点");
            routeRow.setTooltipText(spoken);
        }
    }
    void tick(){
        updateDelay();
        String detail=access.online&&app.online()?clock(Math.max(0,SystemClock.elapsedRealtime()-app.since)/1000):
            access.action==ConnectionView.Action.MANAGE||access.action==ConnectionView.Action.CANCEL?access.button:"";
        time.setVisibility(detail.isEmpty()?View.GONE:View.VISIBLE);time.setText(detail);
        boolean sampled=access.online&&app.online()&&app.sampled();
        if(download!=null){
            boolean rates=sampled&&app.rates();
            download.show(rates,app.rx,true);upload.show(rates,app.tx,true);total.show(sampled,app.down+app.up,false);
            boolean failed=app.online()&&app.sampleFailed;
            waiting.setVisibility(sampled&&!failed?View.GONE:View.VISIBLE);
            waiting.setTextColor(failed?d.bad:d.muted);
            String state=failed?"读取失败 · "+(app.flowsAt==0?"":("上次采样 "+
                new java.text.SimpleDateFormat("HH:mm:ss",Locale.ROOT).format(new Date(app.flowsAt))+" · "))+"正在重试":
                "等待首次采样";
            if(!state.contentEquals(waiting.getText()))waiting.setText(state);
            chart.setVisibility(sampled?View.VISIBLE:View.GONE);
            if(sampled)plot.invalidate();
        }
        String count=sampled?String.valueOf(app.flows.length()):"";
        if(!count.contentEquals(connections.getText())){
            connections.setText(count);
            flows.setContentDescription("活动连接 · "+(sampled?count+" 个":"暂未获取"));
        }
        Usage ledger=app.usage;
        long[] sums=ledger==null||ledger.unreadable()?null:ledger.totals(LocalDate.now());
        today.setText("今日   "+(sums==null?"未知":size(sums[0])));
        month.setText("本月   "+(sums==null?"未知":size(sums[1])));
    }
}
