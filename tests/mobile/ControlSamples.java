package app.oneclash;

import android.view.*;
import android.widget.*;
import static app.oneclash.Design.WRAP;
import static app.oneclash.Design.MATCH;

// Test APK only. Use native views and drawable state on an isolated Activity.
// These examples never issue network requests or invoke a production action.
final class ControlSamples {
    final Design d;
    final LinearLayout panel;
    ControlSamples(MainActivity a,String scene){
        d=a.ui;
        ScrollView scroller=new ScrollView(a);
        panel=d.col();d.pad(panel,16,16,16,16);
        scroller.addView(panel,new FrameLayout.LayoutParams(MATCH,WRAP));
        d.put(panel,d.label("操作反馈",22,d.ink,true),0);
        TextView normal=button("常态"),hover=button("悬停"),pressed=button("按下"),focus=button("键盘焦点");
        row("选中",d.segment(new String[]{"规则","全局","直连"},0,i->{}));
        row("进行中",d.button("停止测速",false,()->{}));
        TextView disabled=button("暂不可用");
        d.available(disabled,false,"当前不可用");
        d.available(disabled,false,"请先停止当前测速");
        CharSequence hint=android.os.Build.VERSION.SDK_INT>=30?disabled.getStateDescription():disabled.getTooltipText();
        if(!"请先停止当前测速".contentEquals(hint))throw new AssertionError("outdated disabled reason");
        LinearLayout error=d.round(d.row(),d.tone("Rose"),10,0);d.pad(error,12,0,8,0);
        d.stretch(error,d.label("更新失败",14,d.bad,true),WRAP);
        d.add(error,d.click(d.label("重试",14,d.bad,true),()->{},"重试更新"),60,48);
        row("失败",error);
        a.root.removeAllViews();a.root.addView(scroller,new FrameLayout.LayoutParams(MATCH,MATCH));
        UiSamples.afterFrame(panel,()->{
            hover.setHovered(true);pressed.setPressed(true);
            focus.setFocusableInTouchMode(true);focus.requestFocus();
            // Hardware focus would leave touch mode. Render the same ring without injecting device keys.
            if(focus.isInTouchMode())d.keyboardFocus(focus,true);
            if(!normal.isEnabled()||disabled.isEnabled()||!hover.isHovered()||!pressed.isPressed()||!focus.hasFocus())
                throw new AssertionError("button states");
            UiSamples.afterFrame(panel,()->UiSamples.log("READY "+scene));
        });
    }
    TextView button(String title){
        TextView control=d.button("测延迟",false,"speed",()->{});
        row(title,control);return control;
    }
    void row(String title,View v){
        LinearLayout row=d.row();
        d.add(row,d.label(title,14,d.sub,false),84,WRAP);
        d.stretch(row,v,WRAP);
        d.put(panel,row,14);
    }
}
