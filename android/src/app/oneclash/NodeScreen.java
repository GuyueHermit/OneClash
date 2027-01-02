package app.oneclash;

import android.graphics.*;
import android.text.*;
import android.view.*;
import android.widget.*;
import java.util.*;
import java.util.List;
import org.json.JSONObject;
import static app.oneclash.Design.MATCH;
import static app.oneclash.Design.WRAP;
import static app.oneclash.Util.*;

final class NodeScreen {
    final MainActivity a;
    final Design d;
    final OneClash app;
    final Dialogs dialogs;
    final Config.Index index;
    final Config.Node group;
    final Navigation.Visit visit;
    final Navigation.Position spot;
    final Profile owner;
    final long revision;
    final LinearLayout root;
    final Map<String,View> rows=new LinkedHashMap<>(),actionRows=new LinkedHashMap<>();
    final Map<String,TextView> delay=new LinkedHashMap<>();
    final List<String> filtered=new ArrayList<>(),targets=new ArrayList<>();
    private static final String[] ORDER={"默认排序","延迟优先","名称排序"};
    private LinearLayout cards;
    private TextView count,clearFilters;
    EditText search;
    NodeScreen(MainActivity activity,LinearLayout panel){
        a=activity;app=a.app;root=panel;d=a.ui;dialogs=a.dialogs;visit=a.nav.visit();spot=visit.here();
        index=app.index();owner=app.state.active();revision=app.measurementRevision;
        group=index==null?null:index.nodes.get(visit.group);
    }
    void capture(){a.pages.capture(spot,actionRows,search);}
    boolean restore(){a.pages.restore(spot,actionRows,search);return true;}
    void show(){
        if(index!=null&&index.restored&&app.service==null){
            if(index.reviewIssue.isEmpty()){
                app.inspectRestored(owner,index);
                d.put(root,d.body("正在离线核对当前版本的可用节点…",d.sub),8);
                return;
            }
            d.put(root,d.body(index.reviewIssue,d.bad),8);
            d.put(root,d.button("重新核验",false,()->{app.inspectRestored(owner,index);a.render(false);}),8);
        }
        if(group==null){
            d.put(root,d.body("分组目录尚未就绪。请检查订阅，或加载远程集合。",d.sub),8);
            if(index!=null&&!index.providers.isEmpty()&&app.service==null)
                d.put(root,d.button("加载节点",true,app::loadNodes),12);
            d.put(root,d.button("查看订阅",false,()->a.go(2)),12);
            return;
        }
        String saved=owner.selected.get(group.name);
        boolean pinned=group.automatic&&saved!=null;
        boolean held=index.held(group,owner.selected);
        String kind=held?"需重选":group.manual?"手动选择":group.automatic?(pinned?"已指定":"自动选择"):"仅查看";
        String current=group.now.isEmpty()?(held?"当前选择不可用":group.automatic?"自动选择中":"尚未选择"):group.now;
        LinearLayout top=d.row();
        if(visit.canReturn())d.add(top,icon("back",!visit.parents.isEmpty()?"返回上一级分组":"返回来源页",false,()->{
            a.remember();
            if(!visit.parents.isEmpty()){visit.group=visit.parents.pop();a.render(false);}
            else a.go(visit.source);
        }),48,48);
        d.put(root,top,0);
        LinearLayout tools=d.row();
        search=d.input("搜索名称、来源或协议",spot.filter,false);
        // Measure the current font, including Android nonlinear scaling. Keep
        // the full field purpose available even when its placeholder is short.
        if(search.getPaint().measureText(search.getHint().toString())>d.dp(a.bodyWidth-136)){
            search.setHint("搜索节点");search.setTooltipText("按名称、来源或协议搜索节点");
        }
        search.setTag("nodes.search");search.setMinHeight(d.dp(48));
        search.addTextChangedListener(new TextWatcher(){
            public void beforeTextChanged(CharSequence s,int b,int n,int r){}
            public void onTextChanged(CharSequence s,int start,int before,int count){}
            public void afterTextChanged(Editable value){
                spot.filter=value.toString();spot.top();paint();a.scroll.scrollTo(0,0);
            }
        });
        d.stretch(tools,search,WRAP);d.gap(tools,6);
        View sort=icon("sort","排序 · "+ORDER[spot.order],spot.order!=0,()->
            dialogs.choose("节点排序",Arrays.asList(ORDER),spot.order,i->{spot.order=i;spot.top();a.render(false);}));
        sort.setTag("nodes.order");d.add(tools,sort,48,48);d.gap(tools,6);
        View star=icon(spot.stars?"starred":"star",spot.stars?"显示全部节点":"只看收藏",spot.stars,
            ()->{spot.stars=!spot.stars;spot.top();a.render(false);});
        star.setTag("nodes.stars");d.add(tools,star,48,48);
        d.put(root,tools,8);
        if(!app.testing&&a.smallTitle())d.put(root,d.button("更多测速",false,this::measurements),8);
        LinearLayout caption=d.row();
        count=d.stretch(caption,d.body("",d.sub),WRAP);
        clearFilters=d.button("清除筛选",false,()->{
            spot.reset();a.render(false);
        });
        clearFilters.setTag("nodes.clear");d.add(caption,clearFilters,WRAP,48);
        if(pinned)d.add(caption,d.button("恢复自动",false,()->choose("",false)),WRAP,48);
        else if(!index.providers.isEmpty()&&app.service==null&&!app.testing)
            d.add(caption,d.button("加载节点",false,app::loadNodes),WRAP,48);
        d.put(root,caption,10);
        List<Integer> otherSlots=new ArrayList<>();
        for(int gi=0;gi<index.groups.size();gi++){
            String name=index.groups.get(gi);
            if(!name.equals(group.name)&&Navigation.Visit.visible(index,name))otherSlots.add(gi);
        }
        if(!otherSlots.isEmpty()){
            d.put(root,d.label("其他策略组",12.5f,d.sub,true),12);
            HorizontalScrollView scroller=new HorizontalScrollView(a);
            scroller.setHorizontalScrollBarEnabled(false);scroller.setOverScrollMode(View.OVER_SCROLL_NEVER);
            scroller.setClipToPadding(false);scroller.setTag("nodes.groups");
            LinearLayout strip=d.row();strip.setBaselineAligned(false);
            int width=Math.min(d.dp(288),Math.max(d.dp(228),a.bodyWidth-d.dp(44)));
            for(int n=0;n<otherSlots.size();n++){
                int gi=otherSlots.get(n);
                LinearLayout card=compactGroup(index.nodes.get(index.groups.get(gi)),gi);
                strip.addView(card,new LinearLayout.LayoutParams(width,WRAP));
                if(n+1<otherSlots.size())d.gap(strip,10);
            }
            scroller.addView(strip,new FrameLayout.LayoutParams(WRAP,WRAP));
            d.put(root,scroller,8);
        }
        LinearLayout active=d.round(d.col(),d.card,18,d.line);
        d.pad(active,12,12,12,10);active.setTag("nodes.group");
        LinearLayout header=d.row();
        d.add(header,artTile(artKey(group),48,36),48,48);
        d.gap(header,10);
        LinearLayout names=d.stretch(header,d.col(),WRAP);
        d.put(names,middle(group.name,17,d.ink,true),0);
        d.put(names,middle(current,13,d.sub,false),2);
        d.gap(header,6);
        d.add(header,d.chip(kind,held?d.bad:d.sub,d.well),WRAP,WRAP);
        d.put(active,header,0);
        cards=d.put(active,d.col(),10);
        d.put(root,active,8);
        paint();
    }
    private TextView middle(String name,float size,int color,boolean bold){
        TextView label=d.label(name,size,color,bold);
        label.setEllipsize(TextUtils.TruncateAt.MIDDLE);return label;
    }
    private FrameLayout icon(String key,String title,boolean selected,Runnable action){
        FrameLayout button=d.round(new FrameLayout(a),selected?d.mint:d.card,10,0);
        button.addView(d.symbol(key,selected?d.accent:d.sub),new FrameLayout.LayoutParams(d.dp(21),d.dp(21),Gravity.CENTER));
        button.setSelected(selected);
        return d.click(button,action,title);
    }
    private static String artKey(Config.Node node){
        if(node==null)return "star";
        if("GLOBAL".equals(node.name))return "badge";
        String type=node.type.toLowerCase(Locale.ROOT);
        if("fallback".equals(type))return "shield";
        if("url-test".equals(type)||"urltest".equals(type))return "wand";
        if("load-balance".equals(type)||"loadbalance".equals(type))return "target";
        if("relay".equals(type))return "cloud";
        if("direct".equals(type))return "bolt";
        if("select".equals(type)||"selector".equals(type))return "globe";
        return "star";
    }
    private static String typeName(String type){
        String value=type.toLowerCase(Locale.ROOT);
        if("select".equals(value)||"selector".equals(value))return "手动选择";
        if("fallback".equals(value))return "故障转移";
        if("url-test".equals(value)||"urltest".equals(value))return "订阅自动策略";
        if("load-balance".equals(value)||"loadbalance".equals(value))return "负载均衡";
        if("relay".equals(value))return "链式代理";
        return type;
    }
    private FrameLayout artTile(String key,int box,int iconSize){
        FrameLayout tile=new FrameLayout(a);
        d.round(tile,d.mint,Math.round(box*.3f),d.line);
        ImageView image=new ImageView(a);
        image.setImageDrawable(d.groupArt(key,iconSize));
        image.setScaleType(ImageView.ScaleType.FIT_CENTER);
        image.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        tile.addView(image,new FrameLayout.LayoutParams(d.dp(iconSize),d.dp(iconSize),Gravity.CENTER));
        return tile;
    }
    private LinearLayout compactGroup(Config.Node node,int index){
        String type=typeName(node.type);
        String now=node.now.isEmpty()?(node.automatic?"自动选择中":"尚未选择"):node.now;
        LinearLayout card=d.row();
        d.round(card,d.card,16,d.line);d.pad(card,10,10,8,10);
        d.add(card,artTile(artKey(node),40,30),40,40);
        d.gap(card,9);
        LinearLayout text=d.stretch(card,d.col(),WRAP);
        d.put(text,middle(node.name,15,d.ink,true),0);
        d.put(text,middle(now,13,d.sub,false),2);
        if(a.bodyWidth>=320){
            d.gap(card,6);
            d.add(card,d.label(type,12,d.sub,false),WRAP,WRAP);
        }
        d.gap(card,6);
        FrameLayout arrow=d.round(new FrameLayout(a),d.mint,14,0);
        arrow.addView(d.symbol("chevron",d.accent),new FrameLayout.LayoutParams(d.dp(16),d.dp(16),Gravity.CENTER));
        d.add(card,arrow,28,28);
        String description="打开策略组 · "+node.name+" · "+now+" · "+type;
        d.click(card,()->a.openGroup(node.name,false),description);
        card.setTag("nodes.group."+index);
        return card;
    }
    private void paint(){
        filtered.clear();delay.clear();rows.clear();actionRows.clear();targets.clear();cards.removeAllViews();
        String term=spot.filter.trim().toLowerCase(Locale.ROOT);
        for(String name:new LinkedHashSet<>(group.displayed())){
            Config.Node node=index.nodes.get(name);
            if(spot.stars&&!owner.favorites.contains(index.storeKey(name)))continue;
            if(!term.isEmpty()&&(node==null?!name.toLowerCase(Locale.ROOT).contains(term):!node.matches(term)))continue;
            filtered.add(name);
        }
        if(spot.order==1){
            Map<String,Integer> rank=new HashMap<>();
            for(String key:filtered)rank.put(key,a.nav.rank(app,key));
            filtered.sort(Comparator.comparingInt(rank::get));
        }else if(spot.order==2)filtered.sort(String.CASE_INSENSITIVE_ORDER);
        for(String key:filtered)if(testable(index.nodes.get(key)))targets.add(key);
        clearFilters.setVisibility(spot.stars||!term.isEmpty()?View.VISIBLE:View.GONE);
        if(a.afterSearchFilter!=null)a.afterSearchFilter.run();
        String amount=(filtered.size()==targets.size()?"":filtered.size()+" 项 · ")+targets.size()+" 项可测";
        int disabled=0;
        for(String key:filtered)if(index.blocked(key))disabled++;
        if(disabled!=0)amount+=" · "+disabled+" 项不兼容";
        count.setText(amount+(spot.order==0?"":" · "+ORDER[spot.order])+(spot.stars?" · 收藏":""));
        if(filtered.isEmpty()){
            boolean empty=group.members.isEmpty();
            String hint=empty?"此组还没有可用成员":spot.stars&&term.isEmpty()?"本组还没有收藏":"没有匹配的节点";
            if(empty&&!index.providers.isEmpty())hint+="，请检查远程集合是否已载入";
            d.put(cards,d.body(hint,d.sub),24);
            if(empty)d.put(cards,d.button("查看订阅",false,()->a.go(2)),12);
        }
        int columns=a.layout.columns,step=pageSize();
        int memberWidth=(a.bodyWidth-d.dp(24)-10*(columns-1))/columns;
        int from=spot.locate(filtered,step);
        for(int i=from;i<Math.min(from+step,filtered.size());i+=columns){
            LinearLayout row=d.row();
            for(int j=0;j<columns;j++){
                if(j!=0)d.gap(row,10);
                if(i+j>=filtered.size()){d.stretch(row,new Space(a),1);continue;}
                String name=filtered.get(i+j);
                d.stretch(row,member(name,i+j,memberWidth),WRAP);
            }
            d.put(cards,row,8);
        }
        a.pages.pages(cards,from,filtered.size(),step,start->{spot.top();spot.offset=start;paint();a.scroll.scrollTo(0,0);});
        tick();
    }
    private int pageSize(){return a.layout.columns*18;}
    private boolean testable(Config.Node node){
        return node!=null&&index.probeTarget(node.name,owner,app.connected!=null)!=null;
    }
    private LinearLayout member(String name,int position,int width){
        Config.Node node=index.nodes.get(name);
        boolean selected=group.selectable()&&name.equals(group.now)&&!index.held(group,owner.selected),child=node!=null&&node.group;
        String target=index.probeTarget(name,owner,app.connected!=null);
        boolean stacked=d.c.getResources().getConfiguration().fontScale>1.3f||width<(child&&target!=null?350:284);
        LinearLayout card=d.round(d.box(!stacked),selected?d.mint:d.well,14,selected?d.accent:d.line);
        LinearLayout body=d.row();d.pad(body,12,10,4,10);body.setMinimumHeight(d.dp(68));
        if(group.selectable()){
            FrameLayout check=d.round(new FrameLayout(a),selected?d.solid:Color.TRANSPARENT,12,selected?0:d.muted);
            if(selected)check.addView(d.symbol("check",d.onSolid),new FrameLayout.LayoutParams(d.dp(14),d.dp(14),Gravity.CENTER));
            d.add(body,check,18,18);d.gap(body,8);
        }
        LinearLayout text=d.stretch(body,d.col(),WRAP);
        d.put(text,middle(node!=null?node.raw():name,15,selected?d.accent:d.ink,true),0);
        String secondary=node==null?"尚未载入":child?(group.selectable()?"选用这个组":"订阅分组"):node.type;
        if(child&&target!=null)secondary=(node.now.isEmpty()?"离线取样":owner.selected.containsKey(name)?"已固定":
            "fallback".equalsIgnoreCase(node.type)?"故障转移":"自动优选")+" · "+target;
        if(node!=null&&node.provider!=null)secondary+=" · "+node.provider;
        if(index.blocked(name))secondary="不兼容 · "+secondary;
        if(selected)secondary=(group.automatic?(owner.selected.containsKey(group.name)?"已固定":"自动命中"):"已选")+" · "+secondary;
        d.put(text,middle(secondary,13,d.sub,false),3);
        String action=index.blocked(name)?"此版本不可选":node==null?"查看加载状态":group.selectable()?(child?"选用这个组":"选用节点"):"查看详情";
        d.click(body,()->{
            if(!group.selectable()||node==null||node.restriction!=null){details(name);return;}
            boolean direct=index.directAlias(name);
            if(direct)dialogs.confirm("确认使用直连别名？","「"+name+"」将绕过代理直接连接，并为此组保存选择。",
                "允许直连",()->choose(name,true));
            else choose(name,false);
        },action+" · "+name+" · "+secondary);
        if(index.blocked(name))d.available(body,false,node.restriction);
        body.setSelected(selected);body.setTag("node.choose."+position);rows.put(name,body);actionRows.put(name,card);
        if(stacked)d.put(card,body,0);else d.stretch(card,body,WRAP);
        LinearLayout tools=d.row();tools.setGravity(Gravity.END|Gravity.CENTER_VERTICAL);
        if(child&&!node.hidden){
            TextView enter=d.label("查看",14,d.accent,true);enter.setGravity(Gravity.CENTER);
            enter.setTag("node.open."+position);
            d.add(tools,d.click(enter,()->a.openGroup(name,true),"查看组内成员 · "+name),target!=null?52:stacked?88:64,48);
        }
        if(target!=null){
            TextView ms=d.label("",13,d.accent,true);ms.setGravity(Gravity.CENTER);delay.put(name,ms);
            android.graphics.drawable.StateListDrawable state=new android.graphics.drawable.StateListDrawable();
            state.addState(new int[]{-android.R.attr.state_enabled},d.shape(d.well,10,0));
            state.addState(new int[]{},d.shape(Color.TRANSPARENT,10,0));
            ms.setBackground(state);ms.setTag("node.delay."+position);
            d.add(tools,d.click(ms,()->run(Collections.singletonList(name)),"测延迟 · "+name),stacked&&!child?130:70,48);
        }
        boolean star=owner.favorites.contains(index.storeKey(name));
        View favorite=icon(star?"starred":"star",(star?"已收藏，取消收藏":"收藏节点")+" · "+name,star,()->
            app.task("star/"+app.state.activeId+"/"+name,"正在保存收藏",()->{check();app.favorite(name);},""));
        favorite.setBackground(iconBackground());favorite.setTag("node.star."+position);d.add(tools,favorite,48,48);
        View more=icon("more","更多操作 · "+name,false,()->details(name));more.setBackground(iconBackground());more.setTag("node.more."+position);
        d.add(tools,more,48,48);
        if(stacked)d.put(card,tools,0);else d.add(card,tools,WRAP,WRAP);
        return card;
    }

    private android.graphics.drawable.Drawable iconBackground(){
        return new android.graphics.drawable.RippleDrawable(android.content.res.ColorStateList.valueOf(0x28069280),null,d.shape(d.white,12,0));
    }
    void tick(){
        for(Map.Entry<String,TextView> entry:delay.entrySet()){
            String name=entry.getKey();TextView v=entry.getValue();
            if(v.length()>0&&!v.getGlobalVisibleRect(rect))continue;
            Integer ms=app.delay(name);
            String text=ms==null?"未测":OneClash.Delay.format(ms);
            if(!text.contentEquals(v.getText())){
                v.setText(text);v.setTextColor(ms==null?d.sub:d.tone(ms<=0||ms>=450?"DelaySlow":ms<200?"DelayFast":"DelayMedium"));
                v.setContentDescription("测延迟 · "+name+" · "+text);
            }
            d.available(v,!app.testing,"请先停止当前测速");
        }
    }
    private final Rect rect=new Rect();
    private void check()throws Problem{
        if(owner==null||revision!=app.measurementRevision||!owner.id.equals(app.state.activeId)||index!=app.index())
            throw new Problem("订阅或来源已更新，请重新选择");
    }
    private void choose(String name,boolean grant){
        long ticket=app.ticket();
        app.task("select/"+app.state.activeId+"/"+group.name,name.isEmpty()?"正在恢复自动选择":"正在选择节点",()->{
            check();
            if(ticket!=app.ticket())throw new Problem("连接状态已变化，请重新选择");
            app.choose(group.name,name,grant);
        },name.isEmpty()?"已恢复自动选择":"已选择 "+name);
    }
    private void run(List<String> names){
        if(app.testing){a.notice("已有测速任务正在进行");return;}
        if(names.isEmpty()){a.notice("请进入有独立节点的分组，或调整筛选");return;}
        try{check();a.nav.freeze(app);app.measure(new ArrayList<>(names));}
        catch(Problem stale){a.notice(stale.getMessage());}
    }
    void batch(){run(targets);}
    void measurements(){
        List<String> names=new ArrayList<>(targets);
        int total=filtered.size();
        LinearLayout menu=d.col();
        String range=total==names.size()?"":"筛选 "+total+" 项 · ";
        d.put(menu,d.body(range+names.size()+" 个节点可测"+(total>pageSize()?" · 含全部分页":""),d.sub),0);
        boolean allowed=!names.isEmpty()&&names.size()<=256&&!app.testing;
        String reason=app.testing?"请先停止当前测速":names.size()>256?
            "每批最多 256 个独立节点，请先筛选":"请选择包含独立节点的分组";
        if(!allowed)d.put(menu,d.body(reason,d.bad),8);
        d.available(d.put(menu,d.button("综合测速",false,()->dialogs.benchmark(owner,names,false,total)),12),allowed,reason);
        d.available(d.put(menu,d.button("下载测速",false,()->dialogs.benchmark(owner,names,true,total)),8),allowed,reason);
        if(names.size()>1)d.available(d.put(menu,d.button("单项下载",false,()->
            dialogs.downloadPicker(owner,names,group.now)),8),!app.testing,"请先停止当前测速");
        Benchmark.Report report=app.lastReport();
        d.available(d.put(menu,d.button(report==null?"上次结果 · 暂无":"上次结果",false,()->dialogs.report(report,0)),8),
            report!=null,"此订阅还没有可用报告");
        Benchmark.Report recent=app.results;
        if(recent!=null&&recent!=report)d.put(menu,d.button("最近尝试 · "+since(recent.started),false,()->dialogs.report(recent,0)),8);
        LatencyBatch batch=app.lastLatency;
        if(batch!=null)d.put(menu,d.button("上次延迟 · "+batch.count(LatencyBatch.Status.OK)+" / "+batch.rows.size(),false,
            ()->dialogs.latencies(batch,0)),8);
        String warning=app.batches.history.warning;
        if(!warning.isEmpty())d.put(menu,d.body(warning,d.bad),10);
        if(batch!=null||report!=null||recent!=null){
            d.put(menu,d.body("最近的有效报告在本机加密保存，重启后仅供回顾。",d.sub),12);
            d.available(d.put(menu,d.button("清除本订阅的测速记录",false,()->
                dialogs.confirm("清除测速记录","将清除本订阅的测速结果和历史报告。订阅与流量统计会保留。","清除",()->
                    app.task("正在清除测速记录",()->app.batches.clear(owner),"已清除本订阅的测速记录"))),8),
                !app.testing,"请先停止测速");
        }
        dialogs.sheet("更多测速",menu);
        dialogs.reopen=next->{if(next.a.pages.nodes!=null)next.a.pages.nodes.measurements();};
    }
    void details(String name){
        Config.Node node=index.nodes.get(name);
        LinearLayout panel=d.col();
        d.put(panel,d.body(name,d.ink),0);
        if(node==null){
            d.put(panel,d.body("此成员尚未载入。请检查订阅或更新远程集合。",d.sub),6);
            if(!index.providers.isEmpty()&&app.service==null&&!app.testing)
                d.put(panel,d.button("加载节点",false,()->{dialogs.dismiss();app.loadNodes();}),8);
            d.put(panel,d.button("查看订阅",false,()->{dialogs.dismiss();a.go(2);}),8);
        }else{
            d.put(panel,d.body(node.type+" · "+(node.provider==null?"订阅配置":node.provider),d.sub),6);
            if(node.restriction!=null)d.put(panel,d.body(node.restriction+"。可在内核更新中切换版本后重试。",d.bad),6);
            if(node.group&&!node.now.isEmpty())d.put(panel,d.body("当前选择 · "+node.now,d.sub),6);
            if(node.automatic&&node.now.isEmpty()&&testable(node))
                d.put(panel,d.body("离线取样 · "+index.probeTarget(name,owner,app.connected!=null),d.sub),6);
            Benchmark.Report report=app.lastReport();
            OneClash.Delay prior=app.previousDelay(name);
            if(prior!=null)d.put(panel,d.body(prior.detail(app),d.sub),6);
            if(report!=null&&report.same(app,name))for(JSONObject row:report.rows)if(name.equals(row.optString("Name")))
                d.put(panel,d.body("最近下载 · "+Benchmark.rate(row),d.sub),8);
            if(testable(node)){
                d.available(d.put(panel,d.button("测延迟",false,()->{dialogs.dismiss();run(Collections.singletonList(name));}),12),
                    !app.testing,"请先停止当前测速");
                d.available(d.put(panel,d.button("下载测速",false,()->dialogs.benchmark(owner,Collections.singletonList(name),true)),8),
                    !app.testing,"请先停止当前测速");
            }
            if(node.group&&!node.hidden){
                d.put(panel,d.button("查看组内成员",false,()->{dialogs.dismiss();a.openGroup(name,true);}),12);
            }
        }
        dialogs.sheet("节点详情",panel);
        dialogs.reopen=next->{if(next.a.pages.nodes!=null&&next.app.index()!=null&&next.app.index().nodes.containsKey(name))
            next.a.pages.nodes.details(name);};
    }
}
