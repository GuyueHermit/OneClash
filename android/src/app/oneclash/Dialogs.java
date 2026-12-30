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
        TextView close=d.label("×",24,d.muted,false);close.setGravity(Gravity.CENTER);
        d.add(heading,d.click(close,this::dismiss,"关闭"),36,36);d.put(panel,heading,0);d.space(panel,11);
        area=new ScrollView(a){
            @Override protected void onMeasure(int w,int h){
                int limit=(int)(a.getResources().getDisplayMetrics().heightPixels*.66f);
                super.onMeasure(w,MeasureSpec.makeMeasureSpec(Math.min(MeasureSpec.getSize(h),limit),MeasureSpec.AT_MOST));
            }
        };
        area.setVerticalScrollBarEnabled(true);area.addView(content,new FrameLayout.LayoutParams(MATCH,WRAP));
        d.add(panel,area,MATCH,WRAP,1,0);
        if(fn!=null){
            LinearLayout buttons=d.row();
            d.stretch(buttons,d.button(cancel,false,this::dismiss),WRAP);d.gap(buttons,10);
            d.stretch(buttons,d.button(ok,true,fn),WRAP);d.put(panel,buttons,12);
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
    void usage(){usage(false,false,0);}
    private void usage(boolean monthly,boolean applications,int page){
        Usage ledger=app.usage;
        if(ledger==null){a.notice("请等待本机统计就绪");return;}
        java.time.LocalDate now=java.time.LocalDate.now();
        Usage.Period period=ledger.read(now,monthly);
        Design d=a.ui;LinearLayout v=d.col();
        d.put(v,d.segment(new String[]{"今日","本月"},monthly?1:0,n->usage(n==1,applications,0)),0);
        if(ledger.unreadable())d.put(v,d.body("旧统计文件无法读取，已保留。当前仅显示临时数据，确认清零后可重新保存。",d.bad),8);
        String local=monthly?now.toString().substring(0,7):now.toString();
        d.put(v,d.body(local+"  ·  本地时间",d.muted),13);
        d.put(v,d.header("合计  "+Benchmark.binary(period.total.sum())),2);
        d.put(v,d.body("下载 "+Benchmark.binary(period.total.down)+"    上传 "+Benchmark.binary(period.total.up),d.accent),3);
        d.put(v,d.body("仅统计此设备经 OneClash VPN 观测的流量。订阅额度和服务器账单请分别查看提供方数据。",d.sub),9);
        d.put(v,d.segment(new String[]{"按节点","按应用"},applications?1:0,n->usage(monthly,n==1,0)),13);
        if(applications)d.put(v,d.body("当前 VPN 无法可靠归属应用，全部列为未知。",d.sub),8);
        else d.put(v,d.body("节点后附订阅标识。名称含网址等信息时用摘要代替。",d.sub),8);
        List<Map.Entry<String,Usage.Amount>> rows=new ArrayList<>(period.nodes.entrySet());
        rows.sort((l,r)->{int n=Long.compare(r.getValue().sum(),l.getValue().sum());return n!=0?n:l.getKey().compareTo(r.getKey());});
        if(applications&&period.total.sum()>0)rows=Collections.singletonList(new AbstractMap.SimpleEntry<>(Usage.UNKNOWN,period.total));
        if(rows.isEmpty())d.put(v,d.body("该时段还没有观测流量。",d.muted),12);
        int end=Math.min(rows.size(),page+10);
        for(int i=page;i<end;i++){
            Map.Entry<String,Usage.Amount> row=rows.get(i);Usage.Amount b=row.getValue();
            d.put(v,d.body(row.getKey(),d.ink),13);
            d.put(v,d.body("↓ "+Benchmark.binary(b.down)+"   ↑ "+Benchmark.binary(b.up)+"  ·  "+
                String.format(Locale.ROOT,"%.1f%%",100.0*b.sum()/Math.max(1,period.total.sum())),d.accent),2);
        }
        if(page>0||end<rows.size()){
            LinearLayout nav=d.row();
            if(page>0)d.stretch(nav,d.button("上一页",false,()->usage(monthly,applications,page-10)),44);
            if(end<rows.size()){d.gap(nav,8);d.stretch(nav,d.button("下一页",false,()->usage(monthly,applications,end)),44);}
            d.put(v,nav,12);
        }
        d.space(v,14);d.divider(v);
        d.put(v,d.action("每月流量提醒","本机每月最多提醒一次",ledger.limit()==0?"关闭":ledger.limit()+" MiB",()->{
            LinearLayout panel=d.col();
            d.put(panel,d.body("输入每月总量（MiB），0 为关闭。达到阈值后提醒一次，不会断开连接。",d.sub),0);
            EditText setting=number(Long.toString(ledger.limit()));d.put(panel,setting,9);
            dialog("每月流量提醒",panel,"保存",()->{
                try{
                    long threshold=Long.parseLong(setting.getText().toString());
                    if(threshold>Usage.MAX)throw new NumberFormatException();
                    if(app.task("正在保存提醒",()->app.configureUsage(threshold,false),threshold==0?"已关闭提醒":"已保存提醒"))dismiss();
                }catch(NumberFormatException invalid){a.notice("请输入 0 至 10,485,760 之间的整数");}
            });
        }),0);
        d.put(v,d.body("只在本机加密保存最近 64 个有流量的日期。通常每 30 秒写入一次，异常退出可能丢失尾差。",d.muted),3);
        d.put(v,d.button("清零本机统计",false,()->confirm("确认清零","将清除所有日期的流量和提醒记录。订阅、连接与提醒上限保持不变。","清零",
            ()->app.task("正在清零",()->app.configureUsage(ledger.limit(),true),"已清零本机统计"))),12);
        dialog("流量统计",v,null,null);
        reopen=next->next.usage(monthly,applications,page);
    }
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
    void benchmark(Profile profile,List<String> names,boolean download){
        benchmark(profile,names,download,names.size());
    }
    void benchmark(Profile profile,List<String> names,boolean download,int matched){
        MeasurementScope scope=new MeasurementScope(app,names);
        Design d=a.ui;LinearLayout v=d.col();
        String target=app.state.test;
        d.put(v,d.body(names.size()==1&&matched==1?names.get(0):"当前筛选共 "+matched+" 项，其中 "+names.size()+" 个独立节点可测，最多同时测 2 个",d.ink),0);
        TextView estimate=d.body("",d.accent);d.put(v,estimate,7);
        d.put(v,d.body("移动网络可能产生额外费用。预算只计下载正文，另有探测、协议、重传和缓冲开销。可随时停止。",d.bad),7);
        LinearLayout limits=d.row(),left=d.stretch(limits,d.col(),WRAP);
        d.gap(limits,10);LinearLayout right=d.stretch(limits,d.col(),WRAP);
        EditText cap=number("5"),batch=number(names.size()==1?"5":"20");
        d.put(left,d.body("单节点 1–32 MiB",d.sub),0);d.put(left,cap,4);
        d.put(right,d.body("全批 1–128 MiB",d.sub),0);d.put(right,batch,4);
        d.put(v,limits,14);
        TextWatcher watch=new TextWatcher(){
            public void beforeTextChanged(CharSequence s,int start,int count,int after){}
            public void onTextChanged(CharSequence s,int start,int before,int count){}
            public void afterTextChanged(Editable text){
                long node=limit(cap,32),pool=limit(batch,128);
                estimate.setText(node*pool>0?names.size()+" 项  ·  预计最多 "+Benchmark.estimate(names.size(),node,pool)+
                    " MiB 正文\n中止时未计的在途正文最多 "+Math.min(pool,node*Math.min(names.size(),2))+" MiB":"请填写范围内的整数");
            }
        };
        cap.addTextChangedListener(watch);batch.addTextChangedListener(watch);watch.afterTextChanged(null);
        d.put(v,d.body("下载文件地址",d.sub),13);
        EditText file=d.input("HTTPS 文件地址",Benchmark.FILE,false);d.put(v,file,5);
        if(!download)d.put(v,d.body("空闲和负载时使用同一地址，各最多 3 次 HTTP 探测。\n"+target,d.sub),9);
        d.put(v,d.body("独立测速，不切换当前节点。预算用完后跳过剩余节点。",d.sub),9);
        dialog(download?names.size()==1?"单节点下载测速":"下载测速":"综合测速",v,"开始测速",()->{
            try{
                Benchmark plan=new Benchmark(names,file.getText().toString().trim(),target,
                    limit(cap,32)*Benchmark.MIB,limit(batch,128)*Benchmark.MIB,6000,download);
                if(!scope.matchesAll(app))throw new Problem("订阅或节点来源已变化，请重新选择");
                a.nav.freeze(app);app.benchmark(profile,plan);dismiss();
            }catch(Exception e){a.notice(problem(e));}
        });
        reopen=next->{
            if(scope.matchesAll(next.app))next.benchmark(profile,names,download,matched);
            else next.a.notice("订阅或节点来源已变化，请重新选择");
        };
    }
    void report(Benchmark.Report result,int offset){
        if(result==null||result!=app.lastReport()){dismiss();a.notice("结果已过期，请重新测速");return;}
        Design d=a.ui;LinearLayout v=d.col();
        d.put(v,d.body(result.summary(),d.accent),0);
        if(!result.plan.download)d.put(v,d.body("响应取中位数。波动取连续成功样本相邻绝对差的中位数。两组各至少 2 个有效样本才计算差值。",d.sub),7);
        d.put(v,d.body("Mbps 按十进制换算。不足 128 KiB 或 250 ms 时不估算速率。用量只含下载正文。",d.sub),6);
        int stop=Math.min(result.rows.size(),offset+12);
        for(int i=offset;i<stop;i++){
            JSONObject row=result.rows.get(i);d.space(v,13);d.divider(v);
            d.put(v,d.body(row.optString("Name"),d.ink),12);
            d.put(v,d.body(Benchmark.rate(row),"ok".equals(row.optString("Status"))?d.accent:d.bad),4);
            d.put(v,d.body(Benchmark.detail(row,result.plan.download),d.sub),5);
        }
        if(offset>0||stop<result.rows.size()){
            LinearLayout nav=d.row();
            if(offset>0)d.stretch(nav,d.button("上一页",false,()->report(result,offset-12)),44);
            if(stop<result.rows.size()){d.gap(nav,8);d.stretch(nav,d.button("下一页",false,()->report(result,stop)),44);}
            d.put(v,nav,13);
        }
        dialog(result.plan.download?"下载结果":"综合测速结果",v,null,null);
        reopen=next->next.report(result,offset);
    }
    void testUrl(){
        Design d=a.ui;LinearLayout v=d.col();
        EditText link=d.input("HTTPS 地址",app.state.test,false);d.put(v,link,0);
        d.put(v,d.button("恢复默认",false,()->link.setText(TEST_URL)),10);
        d.put(v,d.body("请选择能快速响应的小页面。测试只记录耗时，结果不会写入自动组的健康检查。",d.muted),12);
        dialog("测速地址",v,"保存",()->{
            String value=link.getText().toString().trim();
            try{secure(value);}catch(Exception e){link.setError(problem(e));return;}
            dismiss();a.setPrefs(app.state.theme,value);
        });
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
        boolean always=owner!=null&&owner.alwaysOn(),strict=owner!=null&&owner.lockdown();
        if(owner!=null&&owner.blocked()){
            d.put(v,d.body("已阻止流量。内核未能恢复，VPN 设备仍保留。请检查订阅后重试。",d.sub),0);
            d.put(v,d.button("重新连接",true,()->{dismiss();owner.retry();}),10);
            if(!always)d.put(v,d.button("断开并恢复网络",false,()->{dismiss();owner.requestStop();}),10);
        }
        if(!always){
            d.put(v,d.segment(new String[]{"普通恢复","自动重连"},app.state.reconnect?1:0,i->{
                dismiss();app.task("正在保存设置",()->app.recovery(i==1),"");
            }),8);
            d.put(v,d.body("普通恢复会在内核异常后断开，等待你重新连接。自动重连最多尝试三次。主动断开会取消重试。",d.sub),12);
        }else d.put(v,d.body("系统正在管理常开 VPN。要手动断开，请先在系统设置中退出常开。",d.sub),10);
        d.divider(v);
        String detail=strict?"系统已开启常开 VPN 和阻止绕过。":owner==null?
            "保护不可用 · 当前未连接，无法核实系统状态。":"保护不可用 · 系统未开启阻止绕过。";
        d.put(v,d.body(detail,d.ink),8);
        d.put(v,d.body("严格保护由 Android 管理。受保护应用在 VPN 外的连接将被阻止。VPN 内明确的直连和局域网规则仍生效。OneClash 自身需在 VPN 外建立连接。",d.sub),10);
        d.put(v,d.body("仅在 Android 16 模拟器核验。开启前先确认代理可用。若网络不可用，点下方入口，关闭「阻止未使用 VPN 的连接」和「始终开启」。",d.muted),10);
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
        d.put(v,d.body("连接后会自动保持 VPN，锁屏、切换应用或划走主界面都不需要额外设置。内核意外退出后是否重试取决于断线恢复设置。",d.sub),0);
        d.put(v,d.action("始终开启的 VPN",always?"系统正管理连接。如需断开，请先在系统设置中关闭常开。":"在系统 VPN 设置中点击 OneClash 旁的齿轮，可让系统在开机时启动 VPN。",
            always?"已开启":"设置",()->system(android.provider.Settings.ACTION_VPN_SETTINGS,false)),0);d.divider(v);
        d.put(v,d.action("电池优化","若锁屏后断线，可在系统设置中将 OneClash 设为不优化。",free?"已豁免":"查看",
            ()->system(android.provider.Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS,false)),0);d.divider(v);
        d.put(v,d.action("应用信息","查看通知权限和后台耗电设置。",null,()->system(android.provider.Settings.ACTION_APPLICATION_DETAILS_SETTINGS,true)),0);
        TextView tip=d.round(d.body("华为手机与平板\n设置中搜索「应用启动管理」，找到 OneClash，关闭自动管理并允许后台活动。菜单名称因系统版本而异。",d.sub),d.mint,12,0);
        d.pad(tip,13,12,13,12);d.put(v,tip,5);
        d.put(v,d.body("强行停止、撤销 VPN 授权或系统限制可能中断连接。开启「阻止非 VPN 连接」前，请先确认订阅可用。",d.muted),13);
        dialog("断线排查",v,null,null);
        reopen=Dialogs::background;
    }
    void diagnostics(){
        String info=LocalReport.inspect(app);
        Design d=a.ui;
        LinearLayout content=d.col();
        d.put(content,d.body("摘要不含订阅地址、节点和日志。",d.sub),0);
        LinearLayout rows=d.round(d.col(),d.well,13,0);
        d.pad(rows,12,6,12,9);
        for(String entry:info.split("\n")){
            String[] pair=entry.split("    ",2);
            LinearLayout row=d.row();
            d.add(row,d.label(pair[0],12.5f,d.sub,true),77,WRAP);
            d.stretch(row,d.body(pair.length==2?pair[1]:"",d.ink),WRAP);
            d.put(rows,row,5);
        }
        d.put(content,rows,12);
        d.put(content,d.action("断线排查","查看系统 VPN 和后台限制",null,this::background,"info"),10);
        dialog("运行诊断",content,"复制摘要",()->{
            try{
                a.getSystemService(android.content.ClipboardManager.class).setPrimaryClip(ClipData.newPlainText("OneClash",info));
                a.notice("已复制诊断摘要");
            }catch(RuntimeException e){a.notice("无法使用剪贴板");}
        });
    }
    void logs(){
        List<String> items=new ArrayList<>(app.log);Collections.reverse(items);text("运行日志",items.isEmpty()?"暂无记录":TextUtils.join("\n\n",items));
    }
    void flows(){
        Design d=a.ui;LinearLayout v=d.col();
        JSONArray list=app.flows;
        if(list.length()==0)d.put(v,d.body("当前没有活动连接。",d.sub),0);
        for(int i=0;i<Math.min(list.length(),150);i++){
            JSONObject f=list.optJSONObject(i);if(f==null)continue;JSONObject meta=f.optJSONObject("metadata");if(meta==null)continue;
            String id=f.optString("id"),host=meta.optString("host");
            if(host.isEmpty())host=meta.optString("destinationIP");
            String label=host+":"+meta.optString("destinationPort");
            String info=f.optString("rule")+"  ·  "+size(f.optLong("download")+f.optLong("upload"));
            if(i!=0)d.divider(v);
            d.put(v,d.action(label,info,"关闭",()->confirm("关闭连接",label,"断开连接",()->{
                app.task("正在关闭连接",()->{if(app.connected!=null)app.connected.closeConnection(id);},"已关闭");
            })),0);
        }
        dialog("活动连接 · "+list.length(),v,null,null);
        reopen=Dialogs::flows;
    }
    void licenses(){
        List<String> titles=Arrays.asList("Mihomo · GPL-3.0","gVisor 许可","SnakeYAML · Apache-2.0","GEO 数据来源与许可");
        String[] files={"LICENSE-mihomo.txt","LICENSE-gVisor.txt","LICENSE-SnakeYAML.txt","NOTICES-geodata.txt"};
        choose("开源组件",titles,-1,i->{
            try{text(titles.get(i),asset(a,files[i]));}
            catch(Exception e){a.notice(problem(e));}
        });
    }
    void help(){
        dialog("使用帮助",a.ui.body("1. 在订阅页添加可信的链接，或从本机导入 YAML。\n\n2. 在节点页手动选择策略组和节点，点击概览中的电源并允许系统 VPN。Android 同一用户一次只能使用一个 VPN。\n\n3. 点击节点右侧的测速或批量测速，结果不会替你切换节点。远程订阅内置的自动策略仍按它本身的设置执行。\n\n4. 规则按订阅分别保存。连接时修改当前订阅的规则会重新加载内核。\n\n5. 切换应用、锁屏、划走主界面后，连接会自动保持。可从通知或概览断开。若特定设备锁屏后断线，请查看断线排查。\n\nOneClash 不提供线路。请勿分享含有凭据的订阅链接。",a.ui.sub),"断线排查",this::background);
    }
}
