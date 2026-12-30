package app.oneclash;

import android.content.*;
import android.text.*;
import android.view.*;
import android.widget.*;
import java.util.*;

final class ReportPanel {
    private ReportPanel(){}
    static void show(Dialogs owner,LocalReport report,boolean expanded){
        Design d=owner.a.ui;
        LinearLayout content=d.col(),details=d.col();
        int count=0;for(LocalReport.Finding row:report.results)if(row.impact!=null)count++;
        d.put(content,d.label(count==0?"本机检查未发现明确异常":count+" 项需要检查",16,count==0?d.accent:d.bad,true),0);
        String time=new java.text.SimpleDateFormat("HH:mm:ss",Locale.ROOT).format(new Date(report.checked));
        d.put(content,d.body(time+"  ·  仅反映本机状态，无法据此判断全部网站是否可达。",d.sub),5);
        for(LocalReport.Finding row:report.results){
            if(row.impact!=null){
                LinearLayout tip=d.round(d.col(),d.well,12,0);d.pad(tip,13,12,13,12);
                TextView problem=d.label(row.name+" · "+row.value,14,d.ink,true);
                problem.setMaxLines(Integer.MAX_VALUE);d.put(tip,problem,0);
                d.put(tip,d.body("影响 · "+row.impact,d.sub),5);
                d.put(tip,d.body("下一步 · "+row.next,d.accent),3);
                d.put(content,tip,10);
            }
            d.put(details,d.label(row.name,13,d.sub,true),10);
            d.put(details,d.body(row.value,d.ink),2);
        }
        d.put(content,d.action("断线排查","检查系统 VPN 和后台限制",null,owner::background,"info"),5);
        LinearLayout fold=d.round(d.row(),d.mint,10,0);d.pad(fold,12,6,12,6);
        ImageView arrow=d.symbol("chevron",d.accent);
        TextView label=d.label("",15,d.accent,true);
        d.add(fold,arrow,18,18);d.gap(fold,6);d.stretch(fold,label,Design.WRAP);
        class Details {
            void set(boolean open,boolean animate){
                details.setVisibility(open?View.VISIBLE:View.GONE);
                label.setText(open?"收起详情":"展开详情");fold.setContentDescription(label.getText());fold.setSelected(open);
                if(android.os.Build.VERSION.SDK_INT>=30)fold.setStateDescription(open?"已展开":"已收起");
                arrow.animate().cancel();
                float angle=open?90f:0f;
                if(animate&&arrow.isShown()&&android.animation.ValueAnimator.areAnimatorsEnabled())
                    arrow.animate().rotation(angle).setDuration(180).start();
                else arrow.setRotation(angle);
                owner.reopen=next->show(next,report,open);
            }
        }
        Details state=new Details();
        d.click(fold,()->state.set(!fold.isSelected(),true),"展开详情");fold.setTag("diagnostics.expand");
        d.put(content,fold,3);d.put(content,details,0);
        owner.dialog("运行诊断",content,"复制诊断摘要",()->preview(owner,report,details.getVisibility()==View.VISIBLE));
        state.set(expanded,false);
    }
    static void preview(Dialogs owner,LocalReport report,boolean expanded){
        Design d=owner.a.ui;LinearLayout panel=d.col();
        String safe=report.summary();
        d.put(panel,d.body("只复制下列脱敏结果，不附加原始日志、订阅、节点、进程、地址或密钥。",d.sub),0);
        TextView data=d.body(safe,d.ink);data.setTag("diagnostics.summary");
        d.put(panel,data,12);
        d.put(panel,d.button("返回诊断",false,()->show(owner,report,expanded)),14);
        owner.dialog("确认复制诊断摘要",panel,"确认复制",()->{
            try{
                owner.a.getSystemService(android.content.ClipboardManager.class).setPrimaryClip(ClipData.newPlainText("OneClash",safe));
                owner.dismiss();owner.a.notice("已复制诊断摘要");
            }catch(RuntimeException e){owner.a.notice("无法使用剪贴板");}
        });
        owner.reopen=next->show(next,report,expanded);
    }
    static void logs(Dialogs owner){
        Design d=owner.a.ui;
        LinearLayout content=d.col();
        List<String> snapshot=new ArrayList<>(owner.app.log);Collections.reverse(snapshot);
        EditText search=d.input("搜索日志","",false);search.setTag("logs.search");
        d.put(content,search,0);
        if(!snapshot.isEmpty())d.put(content,d.body((snapshot.size()==180?"最近 180 条 · ":"")+
            "日志可能含域名和应用信息，分享前请检查。",d.sub),9);
        d.put(content,d.button("运行诊断",false,owner::diagnostics),10);
        TextView lines=d.body("",d.ink);lines.setTextIsSelectable(true);d.put(content,lines,14);
        Runnable filter=()->{
            String query=search.getText().toString().trim().toLowerCase(Locale.ROOT);
            StringJoiner found=new StringJoiner("\n\n");
            for(String line:snapshot)if(line.toLowerCase(Locale.ROOT).contains(query))found.add(line);
            lines.setText(snapshot.isEmpty()?"暂无日志":found.length()==0?"没有匹配的日志":found.toString());
        };
        search.addTextChangedListener(new TextWatcher(){
            public void beforeTextChanged(CharSequence s,int b,int n,int r){}
            public void afterTextChanged(Editable s){filter.run();}
            public void onTextChanged(CharSequence s,int start,int before,int count){}
        });
        filter.run();
        owner.dialog("运行日志",content,null,null);
        owner.reopen=ReportPanel::logs;
    }
}
