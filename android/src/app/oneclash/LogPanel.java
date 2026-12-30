package app.oneclash;

import android.text.*;
import android.view.*;
import android.widget.*;
import java.util.*;
import static app.oneclash.Design.WRAP;

/** A dated snapshot remains selectable while the journal advances. Use
 * sequence numbers because different entries may have identical text. */
final class LogPanel {
    static final class Visit {
        List<String> lines,search;
        String stamp,query="";
        long newest;
        int start=-1,end=-1;
        Visit(OneClash app){capture(app);}
        void capture(OneClash app){
            synchronized(app.log){lines=new ArrayList<>(app.log);newest=app.logRevision;}
            Collections.reverse(lines);search=new ArrayList<>(lines.size());
            for(String s:lines)search.add(s.toLowerCase(Locale.ROOT));
            stamp=new java.text.SimpleDateFormat("HH:mm:ss",Locale.ROOT).format(new Date());
        }
        void reopen(Dialogs dialogs){new LogPanel(dialogs,this);}
    }
    private final OneClash app;
    private final Dialogs dialogs;
    private final Visit visit;
    private final TextView status,out;
    private long displayed=-1;
    private final TreeMap<Integer,Long> ids=new TreeMap<>();
    private static final class Mark {
        final long id;final int column;
        Mark(long id,int column){this.id=id;this.column=column;}
    }
    LogPanel(Dialogs owner,Visit state){
        app=owner.app;dialogs=owner;visit=state;Design d=owner.a.ui;
        LinearLayout content=d.col(),buttons=d.row();
        EditText search=d.input("搜索日志",state.query,false);search.setTag("logs.search");d.put(content,search,0);
        status=d.body("",d.sub);status.setTag("logs.status");
        status.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);d.put(content,status,8);
        TextView refresh=d.button("刷新日志",false,this::update);refresh.setTag("logs.refresh");
        d.stretch(buttons,refresh,WRAP);d.gap(buttons,8);
        d.stretch(buttons,d.button("运行诊断",false,owner::diagnostics),WRAP);d.put(content,buttons,9);
        d.put(content,d.body("日志可能含域名和应用信息，分享前请检查。",d.sub),10);
        out=d.body("",d.ink);out.setTag("logs.lines");out.setTextIsSelectable(true);d.put(content,out,10);
        search.addTextChangedListener(new TextWatcher(){
            public void beforeTextChanged(CharSequence s,int b,int n,int r){}
            public void afterTextChanged(Editable s){
                if(state.query.contentEquals(s))return;
                state.query=s.toString();state.start=state.end=-1;filter();
            }
            public void onTextChanged(CharSequence s,int start,int before,int count){}
        });
        filter();
        owner.dialog("运行日志",content,null,null);
        owner.reopen=state::reopen;owner.pulse=this::pulse;owner.captureReading=this::selection;
        select(state.start,state.end);
    }
    private void pulse(){
        long latest=app.logRevision;
        if(latest==displayed)return;
        displayed=latest;long delta=latest-visit.newest;
        status.setText(visit.stamp+" · "+ids.size()+" / "+visit.lines.size()+" 条"+(delta>0?" · 新增 "+delta+" 条":""));
    }
    private void filter(){
        String query=visit.query.trim().toLowerCase(Locale.ROOT);
        StringBuilder found=new StringBuilder();
        ids.clear();
        for(int i=0;i<visit.lines.size();i++){
            if(!visit.search.get(i).contains(query))continue;
            if(found.length()>0)found.append("\n\n");
            ids.put(found.length(),visit.newest-i);
            found.append(visit.lines.get(i));
        }
        if(dialogs.a.afterSearchFilter!=null)dialogs.a.afterSearchFilter.run();
        out.setText(visit.lines.isEmpty()?"暂无日志":found.length()==0?"没有匹配的日志":found.toString());
        displayed=-1;pulse();
    }
    private void selection(){visit.start=out.getSelectionStart();visit.end=out.getSelectionEnd();}
    private void select(int start,int end){
        if(start<0||end<0||start>out.length()||end>out.length()||!(out.getText() instanceof Spannable))return;
        Selection.setSelection((Spannable)out.getText(),start,end);
    }
    private Mark at(int index){
        Map.Entry<Integer,Long> row=ids.floorEntry(index);
        return row==null?null:new Mark(row.getValue(),index-row.getKey());
    }
    private int offset(Mark point){
        if(point!=null)for(Map.Entry<Integer,Long> row:ids.entrySet())
            if(point.id==row.getValue())return Math.min(out.length(),row.getKey()+point.column);
        return -1;
    }
    private void update(){
        selection();
        Mark start=at(visit.start),end=at(visit.end),anchor=null;
        ScrollView area=dialogs.area;Layout before=out.getLayout();
        int top=area.getScrollY()-out.getTop(),pad=0;
        if(top>0&&before!=null){
            int line=before.getLineForVertical(top);
            anchor=at(before.getLineStart(line));pad=top-before.getLineTop(line);
        }
        visit.capture(app);filter();select(offset(start),offset(end));
        int index=offset(anchor),delta=pad;
        if(anchor!=null&&index<0)status.append(" · 早期日志已移出");
        if(anchor!=null)out.post(()->{
            if(dialogs.area!=area||out.getLayout()==null)return;
            Layout layout=out.getLayout();
            area.scrollTo(0,index<0?0:out.getTop()+layout.getLineTop(layout.getLineForOffset(index))+delta);
        });
    }
}
