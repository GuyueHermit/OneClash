package app.oneclash;

import android.app.*;
import android.content.*;
import android.graphics.*;
import android.graphics.drawable.ColorDrawable;
import android.text.*;
import android.view.*;
import android.widget.*;
import java.util.*;
import java.util.function.*;
import org.json.*;
import static app.oneclash.Design.MATCH;
import static app.oneclash.Design.WRAP;
import static app.oneclash.Util.*;

final class Dialogs {
    final MainActivity a;
    final OneClash app;
    Dialog visible;
    ScrollView area;
    Consumer<Dialogs> reopen;
    Runnable pulse,captureReading;
    private boolean touching;
    void tick(){if(!touching&&pulse!=null)pulse.run();}
    PanelState capture(){
        if(visible==null||!visible.isShowing()||reopen==null||area==null)return null;
        if(captureReading!=null)captureReading.run();
        PanelState panel=new PanelState(reopen);panel.capture(area);return panel;
    }
    Dialogs(MainActivity owner){a=owner;app=a.app;}
    void dismiss(){
        if(visible!=null){visible.dismiss();visible=null;}
        reopen=null;area=null;form=null;pulse=captureReading=null;touching=false;
    }
    ImportEditor editor;
    FormEditor form;
    void requestDismiss(){
        if(form!=null)form.close();
        else if(editor!=null&&editor.window==visible)editor.close();
        else dismiss();
    }
    void dialog(String title,View content,String ok,Runnable fn){dialog(title,content,ok,fn,"取消");}
    void dialog(String title,View content,String ok,Runnable fn,String cancel){
        dismiss();Design d=a.ui;
        Dialog window=new Dialog(a,d.dark?android.R.style.Theme_Material_Dialog_NoActionBar:
                android.R.style.Theme_Material_Light_Dialog_NoActionBar){
            @Override public boolean dispatchTouchEvent(MotionEvent event){
                int action=event.getActionMasked();
                if(visible==this&&action==MotionEvent.ACTION_DOWN)touching=true;
                try{return super.dispatchTouchEvent(event);}
                finally{
                    if(visible==this&&(action==MotionEvent.ACTION_UP||action==MotionEvent.ACTION_CANCEL)){
                        touching=false;
                        if(pulse!=null)app.main.post(Dialogs.this::tick);
                    }
                }
            }
            @Override public void cancel(){
                if(visible==this&&(form!=null||editor!=null&&editor.window==this))requestDismiss();
                else super.cancel();
            }
        };
        visible=window;window.requestWindowFeature(Window.FEATURE_NO_TITLE);
        LinearLayout panel=d.round(d.col(),d.card,21,0);d.pad(panel,20,19,20,19);
        LinearLayout heading=d.row();
        TextView name=d.stretch(heading,d.label(title,18,d.ink,true),WRAP);name.setMaxLines(3);
        name.setAccessibilityHeading(true);
        if(!app.covered){
            FrameLayout mask=new FrameLayout(a);mask.setTag("privacy.dialog");
            mask.addView(d.symbol("privacy",d.sub),new FrameLayout.LayoutParams(d.dp(21),d.dp(21),Gravity.CENTER));
            d.add(heading,d.click(mask,()->FeedbackScreen.enter(a),"遮盖当前弹窗和主界面"),48,48);
        }
        FrameLayout close=new FrameLayout(a);
        close.addView(d.symbol("close",d.muted),new FrameLayout.LayoutParams(d.dp(20),d.dp(20),Gravity.CENTER));
        d.add(heading,d.click(close,this::requestDismiss,"关闭"),48,48);d.put(panel,heading,0);d.space(panel,11);
        area=new ScrollView(a){
            @Override protected void onMeasure(int w,int h){
                int limit=(int)(a.getResources().getDisplayMetrics().heightPixels*.66f);
                super.onMeasure(w,MeasureSpec.makeMeasureSpec(Math.min(MeasureSpec.getSize(h),limit),MeasureSpec.AT_MOST));
            }
        };
        // Keep a small thumb on overflowing content. Fading schedules a delayed
        // ScrollabilityCache callback that retains the whole dismissed dialog.
        area.setVerticalScrollBarEnabled(true);area.setScrollbarFadingEnabled(false);area.setScrollBarSize(d.dp(3));
        area.addView(content,new FrameLayout.LayoutParams(MATCH,WRAP));
        d.add(panel,area,MATCH,WRAP,1,0);
        if(fn!=null){
            LinearLayout buttons=d.row();buttons.setTag("dialog.actions");
            d.stretch(buttons,d.button(cancel,false,this::requestDismiss),WRAP).setTag("dialog.cancel");d.gap(buttons,10);
            d.stretch(buttons,d.button(ok,true,fn),WRAP).setTag("dialog.ok");d.put(panel,buttons,12);
        }
        window.setContentView(panel);window.setCanceledOnTouchOutside(true);
        window.setOnDismissListener(unused->{if(visible==window){visible=null;area=null;reopen=null;form=null;pulse=captureReading=null;touching=false;}});
        Window w=window.getWindow();w.setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));w.setDimAmount(.34f);
        w.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE);window.show();
        w.setLayout(d.dp(Math.min(490,a.width-32)),WindowManager.LayoutParams.WRAP_CONTENT);
    }
    void sheet(String title,View content){
        dialog(title,content,null,null);
        if(a.width<720){
            Window window=visible.getWindow();
            WindowManager.LayoutParams params=window.getAttributes();
            params.gravity=Gravity.BOTTOM;params.y=a.ui.dp(12);window.setAttributes(params);
        }
    }
    void confirm(String title,String message,String ok,Runnable fn){dialog(title,a.ui.body(message,a.ui.sub),ok,()->{dismiss();fn.run();});}
    void text(String title,String message){TextView v=a.ui.body(message,a.ui.sub);v.setTextIsSelectable(true);dialog(title,v,null,null);}
    void choose(String title,List<String> list,int selected,IntConsumer choose){
        Design d=a.ui;LinearLayout menu=d.col();
        for(int i=0;i<list.size();i++){
            int n=i;boolean yes=i==selected;
            TextView v=d.label(list.get(i),14,yes?d.accent:d.ink,yes);
            v.setSelected(yes);v.setMaxLines(4);d.pad(v,12,8,12,8);d.round(v,yes?d.mint:Color.TRANSPARENT,11,0);
            d.add(menu,d.click(v,()->{dismiss();choose.accept(n);},list.get(i)),MATCH,47,0,3);
        }
        dialog(title,menu,null,null);
    }
    void pick(String title,List<String> list,String selected,Consumer<String> action){
        choose(title,list,list.indexOf(selected),i->action.accept(list.get(i)));
    }
    void addProfile(int tab){ImportEditor.open(a,tab);}
    void edit(Profile p){new FormEditor.Draft(p).open(this);}
    void rule(Profile p,int index){
        if(p==null||p.index==null){a.notice("请先导入有效配置");return;}
        if(index>=p.rules.size()){a.notice("规则已更新，请重新选择");return;}
        new FormEditor.Draft(p,index).open(this);
    }
    void usage(){UsagePanel.open(this);}
    private EditText number(String value){
        EditText box=a.ui.input("MiB",value,false);box.setInputType(InputType.TYPE_CLASS_NUMBER);
        box.setFilters(new InputFilter[]{new InputFilter.LengthFilter(8)});
        box.setSelectAllOnFocus(true);return box;
    }
    private static long limit(EditText input,int max){
        try{
            long n=Long.parseLong(input.getText().toString());
            if(n>=1&&n<=max)return n;
        }catch(NumberFormatException ignored){}
        return 0;
    }
    void downloadPicker(Profile profile,List<String> names,String selected){
        new DownloadPicker(this,new DownloadPicker.State(app,profile,names,selected));
    }
    void benchmark(Profile profile,List<String> names,boolean download){
        benchmark(profile,names,download,names.size());
    }
    void benchmark(Profile profile,List<String> names,boolean download,int matched){
        benchmark(profile,names,download,matched,null);
    }
    private void benchmark(Profile profile,List<String> names,boolean download,int matched,Benchmark.Report history){
        MeasurementScope scope;
        synchronized(app){
            if(history!=null&&!names.equals(history.retryable(app))){
                a.notice("节点来源已变化，请重新选择");return;
            }
            scope=new MeasurementScope(app,names);
        }
        Benchmark retry=history==null?null:history.plan;
        Design d=a.ui;LinearLayout v=d.col();
        String target=app.state.test;
        String range=matched==names.size()||retry!=null?"":"筛选 "+matched+" 项 · ";
        String count=names.size()==1?names.get(0):range+names.size()+" 项可测";
        d.put(v,d.body(count+(names.size()>1?" · 最多并行 2 项":""),d.ink),0);
        if(matched>names.size())d.put(v,d.body("跳过 "+(matched-names.size())+
            (retry==null?" 项分组、内置策略或不可测成员":" 项来源已变化的节点"),d.sub),5);
        if(names.size()>1)d.put(v,d.body("按列表顺序 · 从 "+names.get(0)+" 开始",d.sub),5);
        TextView estimate=d.body("",d.accent);d.put(v,estimate,7);
        d.put(v,d.body("移动网络可能额外收费。探测、协议和重传开销另计。",d.bad),7);
        LinearLayout limits=d.row(),left=d.stretch(limits,d.col(),WRAP);
        d.gap(limits,10);LinearLayout right=d.stretch(limits,d.col(),WRAP);
        EditText cap=number(retry==null?"5":Long.toString(Math.max(1,retry.cap/Benchmark.MIB))),
            batch=number(retry==null?(names.size()==1?"5":"20"):Long.toString(Math.max(1,retry.budget/Benchmark.MIB)));
        d.put(left,d.body("单节点 1–32 MiB",d.sub),0);d.put(left,cap,4);
        d.put(right,d.body("全批 1–128 MiB",d.sub),0);d.put(right,batch,4);
        d.put(v,limits,14);
        TextWatcher watch=new TextWatcher(){
            public void beforeTextChanged(CharSequence s,int start,int count,int after){}
            public void onTextChanged(CharSequence s,int start,int before,int count){}
            public void afterTextChanged(Editable text){
                long node=limit(cap,32),pool=limit(batch,128);
                estimate.setText(node*pool>0?"预计最多 "+Benchmark.estimate(names.size(),node,pool)+
                    " MiB 正文"+(node*names.size()>pool?"，超出预算将跳过":"")+
                    "\n中止时未计的在途正文最多 "+Math.min(pool,node*Math.min(names.size(),2))+" MiB":"请填写范围内的整数");
            }
        };
        cap.addTextChangedListener(watch);batch.addTextChangedListener(watch);watch.afterTextChanged(null);
        d.put(v,d.body("下载文件地址",d.sub),13);
        EditText file=d.input("HTTPS 文件地址",retry==null?Benchmark.FILE:retry.address,false);d.put(v,file,5);
        if(!download)d.put(v,d.body("响应 · "+Benchmark.host(target)+" · 超时 6 秒 · 空闲与负载各最多 3 次",d.sub),9);
        dialog(download?names.size()==1?"单节点下载测速":"下载测速":"综合测速",v,"开始测速",()->{
            try{
                Benchmark plan=new Benchmark(names,file.getText().toString().trim(),target,
                    limit(cap,32)*Benchmark.MIB,limit(batch,128)*Benchmark.MIB,6000,download);
                synchronized(app){
                    if(!scope.matchesAll(app)||!download&&!target.equals(app.state.test)||
                        history!=null&&!names.equals(history.retryable(app)))throw new Problem("来源或测速条件已变化，请重新选择");
                    a.nav.freeze(app);app.benchmark(profile,plan);
                }
                dismiss();
            }catch(Exception e){a.notice(problem(e));}
        });
        reopen=next->{
            if(scope.matchesAll(next.app))next.benchmark(profile,names,download,matched,history);
            else next.a.notice("订阅或节点来源已变化，请重新选择");
        };
    }
    void latencies(LatencyBatch report,int offset){
        if(report==null||app.lastLatency!=report||!report.owner.equals(app.state.activeId)){dismiss();return;}
        Design d=a.ui;LinearLayout v=d.col();
        d.put(v,d.body(report.summary(),d.accent),0);
        if(report.scope==null)d.put(v,d.body(since(report.started)+" · "+(report.online?"VPN 在线":"离线")+" · 6 秒"+
            "\n"+report.priorIdentity+" · 历史快照，仅供回顾",d.sub),8);
        else d.put(v,d.body(since(report.started)+" · "+(report.online?"VPN 在线":"离线")+" · "+report.target+" · 6 秒"+
            "\n"+report.scope.identity()+(report.scope.path==app.pathRevision?"":" · 网络已变化")+
            (report.scope.revision==app.measurementRevision?"":" · 条件已变化"),d.sub),8);
        int i=0;List<String> pending=new ArrayList<>();
        for(Map.Entry<String,LatencyBatch.Status> item:report.rows.entrySet()){
            String key=item.getKey();LatencyBatch.Status status=item.getValue();
            if(status!=LatencyBatch.Status.OK&&status!=LatencyBatch.Status.RESTRICTED)pending.add(key);
            if(i++<offset||i>offset+18)continue;
            Integer value=report.values.get(key);
            d.put(v,d.body(key+"  ·  "+(value!=null&&value>0?value+" ms  ":"")+status.label,d.ink),9);
        }
        a.pages.pages(v,offset,report.rows.size(),18,start->latencies(report,start));
        if(report.scope!=null&&!pending.isEmpty())d.put(v,d.button("仅重测未完成项",false,()->{
            if(report!=app.lastLatency||app.testing||app.index()==null||!report.owner.equals(app.state.activeId)){
                a.notice("测速环境已变化，请重新选择");return;
            }
            pending.removeIf(name->!report.scope.canRetry(app,name));
            if(pending.isEmpty()){a.notice("原节点来源已变化，请重新选择");return;}
            dismiss();a.nav.freeze(app);app.measure(pending);
        }),12);
        dialog("延迟测试结果",v,null,null);
        reopen=next->next.latencies(report,offset);
    }
    void disclosure(LinearLayout content,View details,String tag,String title,boolean expanded,Consumer<Boolean> changed){
        Design d=a.ui;
        LinearLayout fold=d.round(d.row(),d.mint,10,0);d.pad(fold,12,6,12,6);
        ImageView arrow=d.symbol("chevron",d.accent);
        TextView label=d.label("",15,d.accent,true);
        d.add(fold,arrow,18,18);d.gap(fold,6);d.stretch(fold,label,Design.WRAP);
        class Details {
            void set(boolean open,boolean animate){
                details.setVisibility(open?View.VISIBLE:View.GONE);
                label.setText(open?"收起"+title:"详情".equals(title)?"展开详情":title);fold.setContentDescription(label.getText());fold.setSelected(open);
                if(android.os.Build.VERSION.SDK_INT>=30)fold.setStateDescription(open?"已展开":"已收起");
                arrow.animate().cancel();
                float angle=open?90f:0f;
                if(animate&&arrow.isShown()&&android.animation.ValueAnimator.areAnimatorsEnabled())
                    arrow.animate().rotation(angle).setDuration(180).start();
                else arrow.setRotation(angle);
                if(animate)changed.accept(open);
            }
        }
        Details state=new Details();
        d.click(fold,()->state.set(!fold.isSelected(),true),title);fold.setTag(tag);
        d.put(content,fold,3);d.put(content,details,0);
        state.set(expanded,false);
    }
    void report(Benchmark.Report result,int offset){report(result,offset,false);}
    private void report(Benchmark.Report result,int offset,boolean expanded){
        if(result==null||result!=app.lastReport()&&result!=app.results||!result.profile.equals(app.state.activeId)){
            dismiss();a.notice("结果已过期，请重新测速");return;
        }
        Design d=a.ui;LinearLayout v=d.col();
        d.put(v,d.body(result.summary(),d.accent),0);
        d.put(v,d.body(result.context(),d.sub),6);
        LinearLayout method=d.col();
        if(!result.plan.download)d.put(method,d.body("响应取成功样本的中位数，波动取相邻成功样本绝对差的中位数。两阶段各成功至少 2 次才计算差值。",d.sub),7);
        d.put(method,d.body("Mbps 按十进制换算。不足 128 KiB 或 250 ms 时不估算速率。用量只含下载正文。",d.sub),6);
        disclosure(v,method,"benchmark.method","统计口径",expanded,
            open->reopen=next->next.report(result,offset,open));
        int stop=Math.min(result.plan.names.size(),offset+12);
        for(int i=offset;i<stop;i++){
            String name=result.plan.names.get(i);
            JSONObject row=result.byName.get(name);d.space(v,13);d.divider(v);
            d.put(v,d.body(name,d.ink),12);
            boolean current=result.same(app,name);
            String status=result.status(name);
            if(!current&&!result.invalid.contains(name))status+=" · 历史";
            d.put(v,d.body(status,result.completed(name)?current?d.accent:d.sub:d.bad),4);
            if(row!=null)d.put(v,d.body(Benchmark.detail(row,result.plan.download),d.sub),5);
        }
        a.pages.pages(v,offset,result.plan.names.size(),12,start->report(result,start,method.getVisibility()==View.VISIBLE));
        int count=result.retry().size();
        List<String> pending;
        synchronized(app){pending=result.retryable(app);}
        if(result.priorIdentity.isEmpty()&&count>pending.size())d.put(v,d.body("来源已变化，已跳过 "+(count-pending.size())+" 项",d.sub),10);
        if(!pending.isEmpty())d.put(v,d.button("仅重测未完成项 · "+pending.size(),false,()->{
            if(app.testing){a.notice("已有测速任务正在进行");return;}
            benchmark(app.state.active(),pending,result.plan.download,count,result);
        }),12);
        else if(count>0)d.put(v,d.button("重新选择节点",false,()->{dismiss();a.go(1);}),12);
        dialog(result.plan.download?"下载结果":"综合测速结果",v,null,null);
        reopen=next->next.report(result,offset,expanded);
    }
    void testUrl(){
        Design d=a.ui;LinearLayout v=d.col();
        EditText link=d.input("HTTPS 地址",app.state.test,false);d.put(v,link,0);
        d.put(v,d.button("恢复默认",false,()->link.setText(TEST_URL)),10);
        d.put(v,d.body("延迟与综合测速超时 6 秒 · 新地址下批生效",d.muted),12);
        dialog("测速地址",v,"保存",()->{
            String value=link.getText().toString().trim();
            try{Benchmark.checkUrl(value,"响应地址");}catch(Exception e){link.setError(problem(e));return;}
            dismiss();a.setPrefs(app.state.theme,value);
        });
        reopen=Dialogs::testUrl;
    }
    void system(String action,boolean detail){
        try{
            Intent intent=new Intent(action);
            if(detail)intent.setData(android.net.Uri.parse("package:"+a.getPackageName()));
            dismiss();a.startActivity(intent);
        }catch(Exception e){a.notice("请在系统设置中手动查找此选项");}
    }
    void recovery(){
        Design d=a.ui;LinearLayout v=d.col();
        Tunnel owner=app.service;
        boolean strict=owner!=null&&owner.lockdown(),always=strict||(owner!=null&&owner.alwaysOn());
        // Android 9 cannot report lockdown. A failed policy query also
        // restricts components, but does not prove that protection is on.
        boolean unknown=owner!=null&&!strict&&(android.os.Build.VERSION.SDK_INT<29||owner.componentRestricted());
        boolean blocked=owner!=null&&owner.blocked();
        if(blocked){
            Profile selected=app.state.active();
            if(strict&&selected!=null&&selected.updated()){
                d.put(v,d.body("已阻止流量。严格保护下无法使用更新组件，可切回内置版，系统保护保持开启。",d.sub),0);
                d.put(v,d.button("核验内置版",true,()->{dismiss();new CoreUpdates(a).builtin(selected);}),10);
            }else{
                d.put(v,d.body("已阻止流量。内核恢复失败，请检查订阅后重试。",d.sub),0);
                d.put(v,d.button("重新连接",true,()->{dismiss();owner.retry();}),10);
            }
            if(!always)d.put(v,d.button("断开并恢复网络",false,()->{dismiss();owner.requestStop();}),10);
        }
        if(!always){
            d.put(v,d.segment(new String[]{"普通恢复","自动重连"},app.state.reconnect?1:0,i->{
                dismiss();app.task("recovery","正在保存设置",()->app.recovery(i==1),"");
            }),8);
            d.put(v,d.body("普通恢复需手动连接。自动重连最多尝试 3 次，主动断开即停止。",d.sub),12);
        }
        if(!always||blocked)d.divider(v);
        String detail=strict?"严格保护已开启":owner==null?
            "保护不可用 · 未连接，无法核实系统状态":unknown?
            "无法核实是否已阻止绕过，请在系统 VPN 设置中确认":always?
            "常开 VPN 已开启 · 未阻止绕过":"保护不可用 · 未开启阻止绕过";
        d.put(v,d.body(detail,d.ink),8);
        d.put(v,d.body((strict?"":"启用后，")+"受保护应用只能通过 VPN 联网。直连与局域网规则仍生效，OneClash 自身需在 VPN 外连接。",d.sub),10);
        String exit="先关闭「阻止未使用 VPN 的连接」，再关闭「始终开启」。";
        d.put(v,d.body(strict?"如需断开，"+exit:always?
            "断开前请关闭「始终开启」。启用严格保护前请确认代理可用。":
            "开启前请确认代理可用。若无法联网，"+exit,d.muted),10);
        d.put(v,d.button(strict?"退出严格保护 · 打开系统设置":"打开系统 VPN 设置",false,
            ()->system(android.provider.Settings.ACTION_VPN_SETTINGS,false)),14);
        dialog("断线恢复与严格保护",v,null,null);
        reopen=Dialogs::recovery;
    }
    void background(){
        Design d=a.ui;LinearLayout v=d.col();
        Tunnel service=app.service;
        boolean always=service!=null&&service.alwaysOn();
        android.os.PowerManager pm=a.getSystemService(android.os.PowerManager.class);
        boolean free=pm.isIgnoringBatteryOptimizations(a.getPackageName());
        d.put(v,d.action("始终开启的 VPN",always?"断开前请先关闭常开。":"点 OneClash 旁的齿轮，设置开机自动连接。",
            always?"已开启":"设置",()->system(android.provider.Settings.ACTION_VPN_SETTINGS,false)),0);d.divider(v);
        d.put(v,d.action("电池优化",free?null:"若锁屏后断线，可将 OneClash 设为不优化。",free?"已豁免":"查看",
            ()->system(android.provider.Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS,false)),0);d.divider(v);
        d.put(v,d.action("应用信息","通知权限与后台耗电",null,()->system(android.provider.Settings.ACTION_APPLICATION_DETAILS_SETTINGS,true)),0);
        TextView tip=d.round(d.body("华为手机与平板\n在「应用启动管理」中关闭 OneClash 的自动管理，允许后台活动。",d.sub),d.mint,12,0);
        d.pad(tip,13,12,13,12);d.put(v,tip,5);
        d.put(v,d.body("强行停止或撤销 VPN 授权会中断连接。",d.muted),13);
        dialog("断线排查",v,null,null);
        reopen=Dialogs::background;
    }
    void diagnostics(){
        text("运行诊断","正在核对本机状态和内核文件…");
        Dialog pending=visible;
        boolean masked=app.covered;
        reopen=Dialogs::diagnostics;
        app.network.execute(()->{
            LocalReport result;
            try{result=new LocalReport(app);}
            catch(RuntimeException unavailable){result=null;}
            LocalReport completed=result;
            app.main.post(()->{
                if(visible!=pending||!pending.isShowing()||masked!=app.covered||a.isDestroyed()||a.isFinishing())return;
                if(completed!=null)ReportPanel.show(this,completed,false);
                else text("运行诊断","暂时无法读取本机状态，请稍后重试。");
            });
        });
    }
    void logs(){ReportPanel.logs(this);}
    void flows(){FlowPanel.open(this,new FlowPanel.Visit(app));}
    void licenses(){
        List<String> titles=Arrays.asList("Mihomo "+CORE_BUILD+" · GPL-3.0","gVisor 许可","Android VPN 接入组件","SnakeYAML 2.7 · Apache-2.0","GEO 数据来源与许可","资源圆体 · OFL","Nunito · OFL");
        String[] files={"LICENSE-mihomo.txt","LICENSE-gVisor.txt","NOTICES-AndroidVPN.txt","LICENSE-SnakeYAML.txt","NOTICES-geodata.txt","OFL-Rounded.txt","OFL-Nunito.txt"};
        choose("开源组件",titles,-1,i->{
            try{text(titles.get(i),asset(a,files[i]));}
            catch(Exception e){a.notice(problem(e));}
        });
    }
    void help(){
        dialog("使用帮助",a.ui.body("1. 在订阅页添加可信的链接，或从本机导入 YAML。\n\n2. 在节点页手动选择策略组和节点，点击概览中的电源并允许系统 VPN。Android 同一用户一次只能使用一个 VPN。\n\n3. 点击节点的延迟，或用「测延迟」「更多测速」测试当前筛选。下载和综合测速会消耗流量，不会替你切换节点。远程订阅内置的自动策略仍按它本身的设置执行。\n\n4. 规则按订阅分别保存。连接时修改当前订阅的规则会重新加载内核。\n\n5. 切换应用或锁屏后，系统的后台限制可能使 VPN 断开。普通连接可从通知、快捷开关或概览断开。常开 VPN 请点「管理系统 VPN」查看恢复和退出方式。若锁屏后断线，请查看「设置 → 网络与恢复 → 断线排查」。\n\n6. 在「设置 → 维护与关于 → 内核更新」可下载 Mihomo 官方正式版。确认安装后，再为当前订阅选择版本。选择内置版即可回退。「检查软件更新」单独更新 OneClash。\n\nOneClash 不提供线路。请勿分享含有凭据的订阅链接。",a.ui.sub),"断线排查",this::background);
    }
}
