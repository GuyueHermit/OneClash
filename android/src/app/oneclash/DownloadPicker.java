package app.oneclash;

import android.graphics.Color;
import android.text.*;
import android.widget.*;
import java.util.*;
import static app.oneclash.Design.*;

// At most one page of buttons, even when the directory has thousands of
// candidates. The accepted target is always the exact key in the frozen order.
final class DownloadPicker {
    static final int PAGE=12;
    static final class State {
        final Profile owner;
        final List<String> choices;
        final String selected;
        final MeasurementScope scope;
        int offset;
        String filter="";
        State(OneClash app,Profile owner,List<String> names,String selected){
            this.owner=owner;this.selected=selected;
            choices=Collections.unmodifiableList(new ArrayList<>(names));
            scope=new MeasurementScope(app,choices);
            offset=Math.max(0,choices.indexOf(selected))/PAGE*PAGE;
        }
    }
    private final State state;
    private final Dialogs dialogs;
    private final MainActivity a;
    private final Design d;
    private LinearLayout entries;
    private List<String> found;
    DownloadPicker(Dialogs dialogs,State state){
        this.dialogs=dialogs;this.state=state;a=dialogs.a;d=a.ui;
        if(!state.scope.current(a.app)){a.notice("配置已变化，请重新选择");return;}
        LinearLayout panel=d.col();
        EditText input=d.input("搜索本组节点",state.filter,false);input.setTag("picker.search");
        d.put(panel,input,0);entries=d.put(panel,d.col(),6);
        input.addTextChangedListener(new TextWatcher(){
            public void beforeTextChanged(CharSequence s,int start,int count,int after){}
            public void onTextChanged(CharSequence s,int start,int before,int count){}
            public void afterTextChanged(Editable text){
                String next=text.toString();
                if(!next.equals(state.filter)){state.filter=next;state.offset=0;search();}
            }
        });
        search();dialogs.sheet("选择下载节点",panel);
        dialogs.reopen=next->new DownloadPicker(next,state);
    }
    void search(){
        String term=state.filter.trim().toLowerCase(Locale.ROOT);
        if(term.isEmpty())found=state.choices;
        else{
            found=new ArrayList<>();
            Config.Index index=a.app.index();
            for(String name:state.choices){
                Config.Node node=index==null?null:index.nodes.get(name);
                if(node==null?name.toLowerCase(Locale.ROOT).contains(term):node.matches(term))found.add(name);
            }
        }
        page(state.offset);
    }
    void page(int offset){
        entries.removeAllViews();
        state.offset=offset>=found.size()?0:Math.max(0,offset);
        if(found.isEmpty())d.put(entries,d.body("没有匹配的节点",d.sub),8);
        if(found.size()>PAGE){
            a.pages.pages(entries,state.offset,found.size(),PAGE,n->{
                page(n);if(dialogs.area!=null)dialogs.area.scrollTo(0,0);
            });
        }
        for(int i=state.offset;i<Math.min(found.size(),state.offset+PAGE);i++){
            String key=found.get(i);boolean selected=key.equals(state.selected);
            TextView row=d.label(key,14,selected?d.accent:d.ink,selected);
            row.setEllipsize(TextUtils.TruncateAt.MIDDLE);row.setSelected(selected);
            row.setTag("picker.option."+i);d.pad(row,10,9,10,9);
            d.round(row,selected?d.mint:Color.TRANSPARENT,10,0);
            d.add(entries,d.click(row,()->{
                if(!state.scope.matches(a.app,key)){a.notice("节点来源已变化，请重新选择");return;}
                dialogs.benchmark(state.owner,Collections.singletonList(key),true);
            },key),MATCH,48,0,2);
        }
    }
}
