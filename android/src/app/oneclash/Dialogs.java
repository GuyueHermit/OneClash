package app.oneclash;

import android.app.*;
import android.content.*;
import android.graphics.*;
import android.graphics.drawable.ColorDrawable;
import android.text.*;
import android.text.method.PasswordTransformationMethod;
import android.view.*;
import android.view.inputmethod.EditorInfo;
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
    PanelState capture(){
        if(visible==null||!visible.isShowing()||reopen==null||area==null)return null;
        PanelState panel=new PanelState(reopen);panel.capture(area);return panel;
    }
    Dialogs(MainActivity owner){a=owner;app=a.app;}
    void dismiss(){
        if(visible!=null){visible.dismiss();visible=null;}
        reopen=null;area=null;
    }
    ImportEditor editor;
    void dialog(String title,View content,String ok,Runnable fn){dialog(title,content,ok,fn,"取消");}
    void dialog(String title,View content,String ok,Runnable fn,String cancel){
        dismiss();Design d=a.ui;
        Dialog window=new Dialog(a,android.R.style.Theme_Material_Light_Dialog_NoActionBar);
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
        TextView close=d.label("×",24,d.muted,false);close.setGravity(Gravity.CENTER);
        d.add(heading,d.click(close,this::dismiss,"关闭"),36,36);d.put(panel,heading,0);d.space(panel,11);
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
            LinearLayout buttons=d.row();
            d.stretch(buttons,d.button(cancel,false,this::dismiss),WRAP);d.gap(buttons,10);
            d.stretch(buttons,d.button(ok,true,fn),WRAP).setTag("dialog.ok");d.put(panel,buttons,12);
        }
        window.setContentView(panel);window.setCanceledOnTouchOutside(true);
        window.setOnDismissListener(unused->{if(visible==window){visible=null;area=null;reopen=null;}});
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
    private EditText secret(EditText edit){
        edit.setTransformationMethod(PasswordTransformationMethod.getInstance());
        edit.setImeOptions(EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING|EditorInfo.IME_ACTION_DONE);
        return edit;
    }
    void addProfile(int tab){ImportEditor.open(a,tab);}
    void edit(Profile p){
        Design d=a.ui;LinearLayout panel=d.col();
        EditText name=d.input("订阅名称",p.title,false),link=secret(d.input("订阅地址",p.url,false));d.put(panel,name,0);
        Integer[] hours={0,1,6,12,24};int[] selection={p.hours};
        if(p.remote()){
            d.put(panel,link,10);d.put(panel,d.label("自动更新",14,d.ink,true),16);
            d.put(panel,d.segment(new String[]{"关闭","1h","6h","12h","24h"},Arrays.asList(hours).indexOf(p.hours),i->{
                selection[0]=hours[i];((LinearLayout)panel.getChildAt(3)).post(()->{
                    LinearLayout group=(LinearLayout)panel.getChildAt(3);
                    for(int j=0;j<group.getChildCount();j++){
                        TextView v=(TextView)group.getChildAt(j);v.setBackground(d.shape(i==j?d.card:Color.TRANSPARENT,9,0));
                        v.setTextColor(i==j?d.accent:d.sub);v.setElevation(i==j?d.dp(1):0);v.setSelected(i==j);
                    }
                });
            }),7);
        }
        LinearLayout replace=d.col();d.put(panel,replace,8);
        dialog("管理订阅",panel,"保存",()->{
            String title=name.getText().toString(),url=link.getText().toString();
            Runnable save=()->{
                if(!url.contentEquals(link.getText())||!title.contentEquals(name.getText())){
                    replace.removeAllViews();a.notice("内容有变化，请重新确认");return;
                }
                if(!p.sameSource(app.state.profile(p.id))){a.notice("配置已更新，请重新打开编辑器");return;}
                if(app.remote("正在保存订阅",()->app.edit(p.id,title,url,selection[0]),"已保存"))dismiss();
            };
            if(p.remote()&&!url.trim().equals(p.url)){
                replace.removeAllViews();
                d.put(replace,d.body("替换来源将清除旧额度与回退版本。切换使用中的订阅可能短暂中断连接。",d.bad),0);
                d.put(replace,d.button("确认替换",false,save),8);
                replace.post(()->replace.requestRectangleOnScreen(new Rect(0,0,replace.getWidth(),replace.getHeight())));
            }else save.run();
        });
        reopen=next->{if(next.app.state.profile(p.id)==p)next.edit(p);};
    }
    void rule(Profile p,int edit){
        if(p==null||p.index==null){a.notice("请先导入有效配置");return;}
        Design d=a.ui;LinearLayout panel=d.col();
        d.put(panel,d.body("仅对「"+p.title+"」生效，自定义规则优先匹配。",d.sub),0);
        List<String> labels=Arrays.asList("域名后缀","完整域名","域名关键词","目标 IPv4 网段","目标 IPv6 网段","目标端口");
        List<String> keys=Arrays.asList("DOMAIN-SUFFIX","DOMAIN","DOMAIN-KEYWORD","IP-CIDR","IP-CIDR6","DST-PORT");
        List<String> outputs=new ArrayList<>(Arrays.asList("DIRECT","REJECT"));
        for(String s:p.index.groups)if(!s.equals("GLOBAL")&&!s.contains(","))outputs.add(s);
        String[] parts=edit<0?new String[]{keys.get(0),"","DIRECT"}:p.rules.get(edit).split(",",3);
        if(!outputs.contains(parts[2]))outputs.add(parts[2]);
        Spinner types=spinner(labels,keys.indexOf(parts[0])),target=spinner(outputs,outputs.indexOf(parts[2]));
        d.add(panel,types,MATCH,WRAP,0,12);EditText match=d.input("例如 example.com",parts[1],false);d.put(panel,match,10);
        match.setContentDescription("匹配内容");types.setContentDescription("规则类型");target.setContentDescription("处理方式");
        TextView duplicate=d.body("",d.warn);d.put(panel,duplicate,6);
        Runnable check=()->{
            String value=match.getText().toString().trim();
            int index=types.getSelectedItemPosition();
            String prefix=index<0?"":keys.get(index)+","+value+",";
            String warning="";
            for(int i=0;i<p.rules.size();i++)
                if(i!=edit&&!prefix.isEmpty()&&p.rules.get(i).startsWith(prefix)){
                    warning="与第 "+(i+1)+" 条个人规则条件相同，采用第一条命中的规则。";break;
                }
            duplicate.setText(warning);duplicate.setVisibility(warning.isEmpty()?View.GONE:View.VISIBLE);
        };
        match.addTextChangedListener(new TextWatcher(){
            public void beforeTextChanged(CharSequence s,int start,int count,int after){}
            public void onTextChanged(CharSequence s,int start,int before,int count){}
            public void afterTextChanged(Editable s){check.run();}
        });
        types.setOnItemSelectedListener(new AdapterView.OnItemSelectedListener(){
            public void onItemSelected(AdapterView<?> parent,View item,int position,long id){check.run();}
            public void onNothingSelected(AdapterView<?> parent){}
        });
        check.run();
        d.put(panel,d.label("处理方式",14,d.ink,true),16);d.add(panel,target,MATCH,WRAP,0,6);
        if(edit>=0)d.put(panel,d.button("删除此规则",false,()->{
            List<String> rules=new ArrayList<>(p.rules);rules.remove(edit);
            confirm("删除这条个人规则？","仅从「"+p.title+"」移除这条规则，其他规则保持顺序。","删除",
                ()->app.task("正在校验规则",()->app.rules(p,rules),"已删除"));
        }),15);
        dialog(edit<0?"添加规则":"编辑规则",panel,"保存规则",()->{
            String value=match.getText().toString().trim();
            if(value.isEmpty()||value.length()>240||value.matches("(?s).*[\\r\\n,].*")){match.setError("请填写一个匹配值");return;}
            String rule=keys.get(types.getSelectedItemPosition())+","+value+","+outputs.get(target.getSelectedItemPosition());
            List<String> rules=new ArrayList<>(p.rules);
            if(edit<0)rules.add(0,rule);else rules.set(edit,rule);
            if(app.task("正在校验规则",()->app.rules(p,rules),"规则已保存"))dismiss();
        });
        reopen=next->{
            Profile live=next.app.state.profile(p.id);
            if(live!=null&&live.url.equals(p.url)&&live.rules.equals(p.rules))next.rule(p,edit);
            else next.text("规则已更新","来源或个人规则已变化，请重新选择编辑对象。");
        };
    }
    Spinner spinner(List<String> labels,int selected){
        Design d=a.ui;Spinner spinner=new Spinner(a,Spinner.MODE_DIALOG);
        spinner.setAdapter(new ArrayAdapter<String>(a,android.R.layout.simple_spinner_dropdown_item,labels){
            public View getView(int pos,View convert,ViewGroup parent){
                TextView v=d.label(labels.get(pos)+"    ▾",14,d.ink,true);d.pad(v,12,6,12,6);v.setMinHeight(d.dp(48));v.setMaxLines(3);return v;
            }
        });
        d.round(spinner,d.well,12,0);spinner.setSelection(Math.max(0,selected));return spinner;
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
    private void benchmark(Profile profile,List<String> names,boolean download,int matched,Benchmark retry){
        MeasurementScope scope=new MeasurementScope(app,names);
        Design d=a.ui;LinearLayout v=d.col();
        String target=app.state.test;
        String range=matched==names.size()?"":"筛选 "+matched+" 项 · ";
        String count=names.size()==1&&matched==1?names.get(0):range+names.size()+" 项可测";
        d.put(v,d.body(count+(names.size()>1?" · 最多并行 2 项":""),d.ink),0);
        if(matched>names.size())d.put(v,d.body("跳过 "+(matched-names.size())+" 项分组、内置策略或不可测成员",d.sub),5);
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
                if(!scope.matchesAll(app)||!download&&!target.equals(app.state.test))throw new Problem("来源或测速条件已变化，请重新选择");
                a.nav.freeze(app);app.benchmark(profile,plan);dismiss();
            }catch(Exception e){a.notice(problem(e));}
        });
        reopen=next->{
            if(scope.matchesAll(next.app))next.benchmark(profile,names,download,matched,retry);
            else next.a.notice("订阅或节点来源已变化，请重新选择");
        };
    }
    void latencies(LatencyBatch report,int offset){
        if(report==null||app.lastLatency!=report||!report.scope.owner.equals(app.state.activeId)){dismiss();return;}
        Design d=a.ui;LinearLayout v=d.col();
        d.put(v,d.body(report.summary(),d.accent),0);
        d.put(v,d.body(since(report.scope.started)+" · "+(report.online?"VPN 在线":"离线")+" · "+report.target+" · 6 秒"+
            (report.scope.path==app.pathRevision?"":" · 网络已变化")+
            (report.scope.revision==app.measurementRevision?"":" · 条件已变化"),d.sub),8);
        int i=0;List<String> pending=new ArrayList<>();
        for(Map.Entry<String,LatencyBatch.Status> item:report.rows.entrySet()){
            String key=item.getKey();LatencyBatch.Status status=item.getValue();
            if(status!=LatencyBatch.Status.OK)pending.add(key);
            if(i++<offset||i>offset+18)continue;
            Integer value=report.values.get(key);
            d.put(v,d.body(key+"  ·  "+(value!=null&&value>0?value+" ms  ":"")+status.label,d.ink),9);
        }
        a.pages.pages(v,offset,report.rows.size(),18,start->latencies(report,start));
        if(!pending.isEmpty())d.put(v,d.button("仅重测未完成项",false,()->{
            if(report!=app.lastLatency||app.testing||app.index()==null||!report.scope.owner.equals(app.state.activeId)){
                a.notice("测速环境已变化，请重新选择");return;
            }
            pending.removeIf(name->!report.scope.sameMember(app.index(),name));
            if(pending.isEmpty()){a.notice("原节点来源已变化，请重新选择");return;}
            dismiss();a.nav.freeze(app);app.measure(pending);
        }),12);
        dialog("延迟测试结果",v,null,null);
        reopen=next->next.latencies(report,offset);
    }
    void report(Benchmark.Report result,int offset){
        if(result==null||result!=app.lastReport()&&result!=app.results||!result.profile.equals(app.state.activeId)){
            dismiss();a.notice("结果已过期，请重新测速");return;
        }
        Design d=a.ui;LinearLayout v=d.col();
        d.put(v,d.body(result.summary(),d.accent),0);
        d.put(v,d.body(result.context(),d.sub),6);
        if(!result.plan.download)d.put(v,d.body("响应取中位数。波动取连续成功样本相邻绝对差的中位数。两组各至少 2 个有效样本才计算差值。",d.sub),7);
        d.put(v,d.body("Mbps 按十进制换算。不足 128 KiB 或 250 ms 时不估算速率。用量只含下载正文。",d.sub),6);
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
        a.pages.pages(v,offset,result.plan.names.size(),12,start->report(result,start));
        List<String> pending=result.retry();
        if(!pending.isEmpty())d.put(v,d.button("仅重测未完成项 · "+pending.size(),false,()->{
            if(!result.profile.equals(app.state.activeId)||app.testing||app.index()==null||result.scope==null){
                a.notice("测速环境已变化，请重新选择");return;
            }
            int count=pending.size();
            pending.removeIf(name->!result.scope.sameMember(app.index(),name));
            if(pending.isEmpty()){a.notice("原节点来源已变化，请重新选择");return;}
            benchmark(app.state.active(),pending,result.plan.download,count,result.plan);
        }),12);
        dialog(result.plan.download?"下载结果":"综合测速结果",v,null,null);
        reopen=next->next.report(result,offset);
    }
    void testUrl(){
        Design d=a.ui;LinearLayout v=d.col();
        EditText link=d.input("HTTPS 地址",app.state.test,false);d.put(v,link,0);
        d.put(v,d.button("恢复默认",false,()->link.setText(TEST_URL)),10);
        d.put(v,d.body("延迟与综合测速超时均为 6 秒。新地址下批生效，旧报告保留。",d.muted),12);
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
        boolean blocked=owner!=null&&owner.blocked();
        if(blocked){
            d.put(v,d.body("已阻止流量。内核恢复失败，请检查订阅后重试。",d.sub),0);
            d.put(v,d.button("重新连接",true,()->{dismiss();owner.retry();}),10);
            if(!always)d.put(v,d.button("断开并恢复网络",false,()->{dismiss();owner.requestStop();}),10);
        }
        if(!always){
            d.put(v,d.segment(new String[]{"普通恢复","自动重连"},app.state.reconnect?1:0,i->{
                dismiss();app.task("正在保存设置",()->app.recovery(i==1),"");
            }),8);
            d.put(v,d.body("普通恢复需手动连接。自动重连最多尝试 3 次，主动断开即停止。",d.sub),12);
        }
        if(!always||blocked)d.divider(v);
        String detail=strict?"严格保护已开启":owner==null?
            "保护不可用 · 未连接，无法核实系统状态":always?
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
    void diagnostics(){ReportPanel.show(this,new LocalReport(app),false);}
    void logs(){ReportPanel.logs(this);}
    void flows(){FlowPanel.open(this,new FlowPanel.Visit(app));}
    void licenses(){
        List<String> titles=Arrays.asList("Mihomo · GPL-3.0","gVisor 许可","SnakeYAML · Apache-2.0","GEO 数据来源与许可");
        String[] files={"LICENSE-mihomo.txt","LICENSE-gVisor.txt","LICENSE-SnakeYAML.txt","NOTICES-geodata.txt"};
        choose("开源组件",titles,-1,i->{
            try{text(titles.get(i),asset(a,files[i]));}
            catch(Exception e){a.notice(problem(e));}
        });
    }
    void help(){
        dialog("使用帮助",a.ui.body("1. 在订阅页添加可信的链接，或从本机导入 YAML。\n\n2. 在节点页手动选择策略组和节点，点击概览中的电源并允许系统 VPN。Android 同一用户一次只能使用一个 VPN。\n\n3. 点击节点的延迟，或用「测延迟」「更多测速」测试当前筛选。下载和综合测速会消耗流量，不会替你切换节点。远程订阅内置的自动策略仍按它本身的设置执行。\n\n4. 规则按订阅分别保存。连接时修改当前订阅的规则会重新加载内核。\n\n5. 切换应用或锁屏后，系统的后台限制可能使 VPN 断开。普通连接可从通知、快捷开关或概览断开。常开 VPN 请点「管理系统 VPN」查看恢复和退出方式。若锁屏后断线，请查看「设置 → 网络与恢复 → 断线排查」。\n\n6. 在「设置 → 维护与关于」检查软件更新。下载完成后可从设置页顶部继续安装。\n\nOneClash 不提供线路。请勿分享含有凭据的订阅链接。",a.ui.sub),"断线排查",this::background);
    }
}
