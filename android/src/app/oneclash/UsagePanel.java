package app.oneclash;

import android.text.*;
import android.view.View;
import android.widget.*;
import java.time.LocalDate;
import java.util.*;
import static app.oneclash.Design.WRAP;

// The form stays attached when either selector changes. A rotation restores
// the draft from PanelState, never from the persisted reminder setting.
final class UsagePanel {
    final Dialogs dialogs;
    final Design d;
    final Usage ledger;
    final LinearLayout body,overview,details,confirm;
    final EditText amount;
    final TextView problem,clear;
    boolean monthly,apps;
    int page;

    static void open(Dialogs dialogs){
        if(dialogs.app.usage==null){dialogs.a.notice("请等待本机统计就绪");return;}
        new UsagePanel(dialogs,false,false,0);
    }
    private UsagePanel(Dialogs owner,boolean monthly,boolean apps,int page){
        dialogs=owner;d=owner.a.ui;ledger=owner.app.usage;
        this.monthly=monthly;this.apps=apps;this.page=page;
        body=d.col();overview=d.col();details=d.col();confirm=d.col();
        if(ledger.unreadable())d.put(body,d.body("旧统计读取失败，原文件已保留。当前只有临时数据。清零会覆盖旧文件。",d.bad),0);
        d.put(body,overview,0);
        d.put(body,d.body("仅含本机经 OneClash VPN 观测的流量。订阅额度和服务器账单请分别与服务商核对。",d.sub),8);
        d.put(body,details,14);
        d.space(body,16);d.divider(body);
        TextView label=d.header("每月流量提醒 · MiB");
        amount=d.input("每月提醒阈值",Long.toString(ledger.limit()),false);
        amount.setId(View.generateViewId());label.setLabelFor(amount.getId());amount.setTag("usage.threshold");
        amount.setInputType(InputType.TYPE_CLASS_NUMBER);amount.setFilters(new InputFilter[]{new InputFilter.LengthFilter(8)});
        d.put(body,label,16);d.put(body,d.body("0 表示关闭。每月最多提醒一次，不会断开连接。",d.sub),3);
        d.put(body,amount,8);
        problem=d.body("",d.bad);problem.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        problem.setVisibility(View.GONE);d.put(body,problem,6);
        d.put(body,d.body("本机加密保留最近 64 个有流量的日期，通常每 30 秒保存一次。异常退出可能丢失最后一段数据。",d.muted),12);
        clear=d.button("清零本机统计",false,()->reset(true));
        d.put(body,clear,12);
        d.put(confirm,d.body("清零所有日期的统计和提醒记录？"+(ledger.unreadable()?"将覆盖无法读取的文件。":"")+
            "已保存的提醒阈值、订阅和连接不变。",d.bad),0);
        d.put(confirm,d.button("取消清零",false,()->reset(false)),9);
        d.put(confirm,d.button("确认清零",false,()->save(true)),6);
        confirm.setVisibility(View.GONE);d.put(body,confirm,12);
        dialogs.dialog("流量统计",body,"保存提醒",()->save(false));
        display();
    }
    void reset(boolean asking){
        clear.setVisibility(asking?View.GONE:View.VISIBLE);
        confirm.setVisibility(asking?View.VISIBLE:View.GONE);
        problem.setVisibility(View.GONE);
        if(asking)confirm.post(()->{
            if(confirm.isShown())confirm.requestRectangleOnScreen(new android.graphics.Rect(0,0,confirm.getWidth(),confirm.getHeight()));
        });
    }
    void error(String message){problem.setText(message);problem.setVisibility(View.VISIBLE);}
    void save(boolean erase){
        if(!erase&&confirm.getVisibility()==View.VISIBLE){error("请先取消清零或确认清零。");return;}
        if(!erase&&ledger.unreadable()){error("请先明确清零，或保留原文件并关闭此窗口。");return;}
        try{
            long n=erase?ledger.limit():Long.parseLong(amount.getText().toString());
            if(n<0||n>Usage.MAX)throw new NumberFormatException();
            OneClash app=dialogs.app;
            if(app.task(erase?"正在清零":"正在保存提醒",()->app.configureUsage(n,erase),
                erase?"已清零本机统计":n==0?"已关闭提醒":"已保存提醒"))dialogs.dismiss();
        }catch(NumberFormatException invalid){error("请输入 0 至 10,485,760 之间的整数。");amount.requestFocus();}
    }
    void display(){
        LocalDate now=LocalDate.now();
        Usage.Period period=ledger.read(now,monthly);
        overview.removeAllViews();details.removeAllViews();
        d.put(overview,d.segment(new String[]{"今日","本月"},monthly?1:0,i->{monthly=i==1;page=0;display();}),0);
        String date=monthly?now.toString().substring(0,7):now.toString();
        d.put(overview,d.body(date+"  ·  本地时间",d.muted),12);
        d.put(overview,d.header("合计  "+Benchmark.binary(period.total.sum())),2);
        d.put(overview,d.body("下载 "+Benchmark.binary(period.total.down)+"    上传 "+Benchmark.binary(period.total.up),d.accent),4);
        d.put(details,d.segment(new String[]{"按节点","按应用"},apps?1:0,i->{apps=i==1;page=0;display();}),0);
        d.put(details,d.body(apps?"当前 VPN 无法可靠识别应用，全部列为未知。":"节点后的短编号区分订阅。名称含网址时使用摘要。",d.sub),8);
        List<Map.Entry<String,Usage.Amount>> rows=new ArrayList<>(period.nodes.entrySet());
        rows.sort((l,r)->{int n=Long.compare(r.getValue().sum(),l.getValue().sum());return n!=0?n:l.getKey().compareTo(r.getKey());});
        if(apps&&period.total.sum()>0)rows=Collections.singletonList(new AbstractMap.SimpleEntry<>(Usage.UNKNOWN,period.total));
        if(rows.isEmpty())d.put(details,d.body(period.total.sum()==0?"这段时间尚未观测到流量。":"暂未取得明细，以上为已观测总量。",d.muted),12);
        int pages=Math.max(1,(rows.size()+9)/10);page=Math.max(0,Math.min(page,pages-1));
        for(int i=page*10;i<Math.min(rows.size(),(page+1)*10);i++){
            Map.Entry<String,Usage.Amount> row=rows.get(i);Usage.Amount b=row.getValue();
            d.put(details,d.body(row.getKey(),d.ink),13);
            d.put(details,d.body("↓ "+Benchmark.binary(b.down)+"   ↑ "+Benchmark.binary(b.up)+"  ·  "+
                String.format(Locale.ROOT,"%.1f%%",100.0*b.sum()/Math.max(1,period.total.sum())),d.accent),2);
        }
        if(pages>1){
            LinearLayout nav=d.row();
            if(page>0)d.stretch(nav,d.button("上一页",false,()->{page--;display();}),WRAP);
            if(page+1<pages){d.gap(nav,8);d.stretch(nav,d.button("下一页",false,()->{page++;display();}),WRAP);}
            d.put(details,nav,12);
        }
        boolean month=monthly,byApp=apps;int position=page;
        dialogs.reopen=next->new UsagePanel(next,month,byApp,position);
    }
}
