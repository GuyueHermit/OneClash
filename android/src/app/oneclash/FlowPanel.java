package app.oneclash;

import android.text.*;
import android.view.*;
import android.widget.*;
import java.util.*;
import org.json.*;
import static app.oneclash.Design.WRAP;
import static app.oneclash.FlowSnapshot.Item;

// A refresh is explicit so a row under a finger, a filter or an open
// detail sheet never starts referring to the next entry in a live array.
final class FlowPanel {
    static final class Visit {
        FlowSnapshot sample,next;
        boolean loading;
        void refresh(OneClash app,FlowSnapshot.Reader reader){
            if(loading)return;
            FlowSnapshot before=sample,now=new FlowSnapshot(app);
            loading=true;next=null;
            app.watch.execute(()->{
                FlowSnapshot fresh=now.read(app,before,reader);
                app.main.post(()->{
                    loading=false;next=fresh;
                    app.tick();
                });
            });
        }
        String filter="";
        int page,y;
        Item selected;
        Visit(OneClash app){sample=new FlowSnapshot(app);}
    }
    final Dialogs dialogs;
    final Design d;
    final OneClash app;
    final Visit visit;
    LinearLayout rows;
    TextView summary,refresh;
    boolean shownCurrent,shownOnline;
    static void open(Dialogs owner,Visit state){
        FlowPanel panel=new FlowPanel(owner,state);
        if(state.selected==null)panel.list();else panel.detail(state.selected);
    }
    private FlowPanel(Dialogs owner,Visit state){dialogs=owner;d=owner.a.ui;app=owner.app;visit=state;}
    void reopen(){
        Visit state=visit;
        dialogs.reopen=next->open(next,state);
    }
    void list(){
        visit.selected=null;
        LinearLayout v=d.col();
        EditText search=d.input("搜索目标、进程、规则或节点",visit.filter,false);
        search.setTag("flows.search");
        d.put(v,search,0);
        LinearLayout actions=d.row();
        d.stretch(actions,d.button("清空筛选",false,()->search.setText("")),WRAP);d.gap(actions,8);
        refresh=d.button("刷新列表",false,()->{
            if(dialogs.pulse!=null&&refresh.isShown()&&!visit.loading){visit.refresh(app,Engine::stats);pulse();}
        });
        refresh.setTag("flows.refresh");d.stretch(actions,refresh,WRAP);
        d.put(v,actions,8);
        summary=d.body("",d.sub);summary.setTag("flows.status");d.put(v,summary,11);
        rows=d.col();d.put(v,rows,3);
        search.addTextChangedListener(new TextWatcher(){
            public void beforeTextChanged(CharSequence s,int b,int n,int r){}
            public void afterTextChanged(Editable s){}
            public void onTextChanged(CharSequence s,int start,int before,int count){
                if(visit.filter.contentEquals(s))return;
                visit.filter=s.toString();visit.page=0;draw();
            }
        });
        apply();draw();dialogs.dialog("活动连接",v,null,null);reopen();dialogs.pulse=this::pulse;
        pulse();
        if(visit.y>0){
            ScrollView area=dialogs.area;int y=visit.y;visit.y=0;
            area.post(()->area.scrollTo(0,y));
        }
    }
    boolean apply(){
        if(visit.next==null)return false;
        visit.sample=visit.next;visit.next=null;return true;
    }
    void pulse(){
        if(app.covered||visit.selected!=null)return;
        d.available(refresh,!visit.loading,"正在刷新列表");
        String label=visit.loading?"刷新中…":"刷新列表";
        if(!label.contentEquals(refresh.getText())){refresh.setText(label);refresh.setContentDescription(label);}
        if(apply()||shownCurrent!=visit.sample.current(app)||shownOnline!=app.online())draw();
    }
    void draw(){
        FlowSnapshot sample=visit.sample;
        String filter=visit.filter.trim().toLowerCase(Locale.ROOT);
        rows.removeAllViews();
        boolean live=sample.current(app);shownCurrent=live;shownOnline=app.online();
        String stamp=sample.time==0?"":new java.text.SimpleDateFormat("HH:mm:ss",Locale.ROOT).format(new Date(sample.time));
        String status=!sample.online?(app.online()?"已连接，请刷新列表":"VPN 未连接"):!live?"会话已更换，请刷新列表":
            sample.failed?(sample.time==0?"读取失败":"读取失败 · 上次结果"):sample.time==0?"等待首次采样":"连接快照";
        summary.setText(status+(stamp.isEmpty()?"":"  ·  "+stamp));
        summary.setTextColor(sample.failed||!live&&sample.online?d.bad:d.sub);
        if(sample.failed||!live||sample.time==0)d.put(rows,d.button("运行诊断",false,dialogs::diagnostics),12);
        if(!sample.online||sample.time==0)return;
        ArrayList<Item> entries=new ArrayList<>();
        for(int i=0;i<sample.entries.length();i++){
            JSONObject raw=sample.entries.optJSONObject(i);if(raw==null)continue;
            Item item=new Item(raw);if(item.matches(filter))entries.add(item);
        }
        if(entries.isEmpty())d.put(rows,d.body(filter.isEmpty()?"尚无网络请求。":"没有匹配项，请清空筛选或刷新。",d.sub),16);
        else d.put(rows,d.body("显示 "+entries.size()+" / "+sample.entries.length()+" 条连接",d.sub),6);
        int step=16;
        visit.page=Math.max(0,Math.min(visit.page,(Math.max(0,entries.size()-1)/step)*step));
        for(int i=visit.page;i<Math.min(visit.page+step,entries.size());i++){
            Item entry=entries.get(i);
            String text=known(entry.process)+"  ·  "+known(entry.network)+"  ·  "+entry.duration(sample.time)+"\n"+entry.traffic();
            LinearLayout row=d.action(entry.destination(),text,null,()->{remember();detail(entry);});
            row.setTag("flows.item."+entry.id);row.setContentDescription("第 "+(i+1)+" 项，查看连接 "+row.getContentDescription());
            d.put(rows,row,0);d.divider(rows);
        }
        if(entries.size()>step){
            LinearLayout nav=d.row();
            if(visit.page>0)d.stretch(nav,d.button("上一页",false,()->page(-step)),WRAP);
            if(visit.page+step<entries.size()){d.gap(nav,8);d.stretch(nav,d.button("下一页",false,()->page(step)),WRAP);}
            d.put(rows,nav,10);
        }
        if(live&&sample.entries.length()>0&&!sample.failed){
            TextView all=d.button("关闭全部连接",false,()->{remember();confirm(null);});all.setTextColor(d.bad);
            d.put(rows,all,20);
        }
    }
    void remember(){visit.y=dialogs.area.getScrollY();}
    void page(int delta){visit.page+=delta;draw();dialogs.area.scrollTo(0,0);}
    String known(String value){return value.isEmpty()?"未知":value;}
    void field(LinearLayout panel,String name,String value){
        d.put(panel,d.label(name,13,d.sub,true),11);d.put(panel,d.body(known(value),d.ink),2);
    }
    void detail(Item entry){
        visit.selected=entry;
        LinearLayout v=d.col();
        field(v,"目标",entry.destination());field(v,"地址",entry.address);
        if(dialogs.a.width>=350&&dialogs.a.getResources().getConfiguration().fontScale<=1.3f){
            LinearLayout pair=d.row(),left=d.col(),right=d.col();
            field(left,"进程",entry.process);field(right,"协议",entry.network);
            d.stretch(pair,left,WRAP);d.gap(pair,12);d.stretch(pair,right,WRAP);d.put(v,pair,0);
        }else{field(v,"进程",entry.process);field(v,"协议",entry.network);}
        field(v,"命中规则",entry.rule);field(v,"代理链",entry.chain);
        field(v,"流量",entry.traffic());field(v,"持续时间",entry.duration(visit.sample.time));
        boolean canClose=entry.usable()&&visit.sample.current(app)&&!visit.sample.failed;
        if(!canClose)d.put(v,d.body("无法核对这条连接，请返回刷新。",d.sub),12);
        if(canClose)d.put(v,d.button("关闭此连接",false,()->confirm(entry)),12);
        d.put(v,d.button("返回列表",false,this::list),8);
        dialogs.dialog("连接详情",v,null,null);
        dialogs.visible.setOnCancelListener(ignored->{if(!dialogs.a.isFinishing())list();});reopen();
    }
    void confirm(Item item){
        FlowSnapshot original=visit.sample;
        Runnable back=item==null?this::list:()->detail(item);
        String message=item==null?"会中断当前会话的所有请求，包括筛选以外的请求。应用仍可建立新连接。":
            item.destination()+"\n"+known(item.process)+"  ·  "+item.duration(original.time);
        LinearLayout panel=d.col();
        d.put(panel,d.body(message,d.sub),0);
        d.put(panel,d.button("取消",false,back),18);
        TextView yes=d.button(item==null?"确认关闭全部":"确认关闭此连接",false,()->{
            String key="flow/"+app.session+"/"+(item==null?"all":item.id);
            if(app.task(key,"正在关闭连接",()->original.close(app,item),item==null?"已关闭全部连接":"已关闭连接"))dialogs.dismiss();
        });
        yes.setTextColor(d.bad);d.put(panel,yes,8);
        dialogs.dialog(item==null?"关闭全部连接？":"关闭此连接？",panel,null,null);
        dialogs.visible.setOnCancelListener(ignored->{if(!dialogs.a.isFinishing())back.run();});reopen();
    }
}
