package app.oneclash;

import android.view.*;
import android.widget.*;
import java.util.*;
import java.util.function.Consumer;

// A reopener captures only identifiers or model values. Never retain a
// Window, View, Activity or submission callback through a rotation.
final class PanelState {
    private final Consumer<Dialogs> reopen;
    private final List<String> values=new ArrayList<>();
    private final List<Integer> picks=new ArrayList<>();
    private int focus=-1,start,end,y;
    PanelState(Consumer<Dialogs> open){reopen=open;}
    private static void fields(View root,List<View> out){
        if(root instanceof EditText||root instanceof Spinner)out.add(root);
        else if(root instanceof ViewGroup){
            ViewGroup group=(ViewGroup)root;
            for(int i=0;i<group.getChildCount();i++)fields(group.getChildAt(i),out);
        }
    }
    void capture(ScrollView area){
        List<View> fields=new ArrayList<>();fields(area,fields);y=area.getScrollY();
        for(int i=0;i<fields.size();i++){
            View field=fields.get(i);
            if(field instanceof Spinner)picks.add(((Spinner)field).getSelectedItemPosition());
            else {
                EditText text=(EditText)field;
                values.add(text.getText().toString());
                if(text.isFocused()){focus=i;start=text.getSelectionStart();end=text.getSelectionEnd();}
            }
        }
    }
    void restore(Dialogs dialogs){
        reopen.accept(dialogs);
        ScrollView area=dialogs.area;
        if(area==null||dialogs.visible==null)return;
        List<View> fields=new ArrayList<>();fields(area,fields);
        int s=0,t=0;
        for(int i=0;i<fields.size();i++){
            View field=fields.get(i);
            if(field instanceof Spinner){
                Spinner spinner=(Spinner)field;
                if(dialogs.form==null&&s<picks.size()&&picks.get(s)<spinner.getCount())spinner.setSelection(picks.get(s));
                s++;
            }else if(t<values.size()){
                EditText text=(EditText)field;
                // FormEditor owns its business fields, including a changed
                // period or target. Only restore focus and selection for it.
                if(dialogs.form==null)text.setText(values.get(t));
                t++;
                if(i==focus){
                    text.requestFocus();
                    text.setSelection(Math.min(Math.max(start,0),text.length()),Math.min(Math.max(end,0),text.length()));
                }
            }
        }
        values.clear();picks.clear();
        area.post(()->area.scrollTo(0,y));
    }
}
