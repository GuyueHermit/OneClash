package app.oneclash;

import android.graphics.Rect;
import android.os.Build;
import android.text.TextUtils;
import android.view.*;
import android.view.accessibility.AccessibilityNodeInfo;
import android.widget.*;
import java.util.*;
import static app.oneclash.UiSamples.*;

// Inspect the actual nodes a platform accessibility service can request,
// including independently clickable sub-actions. No service is enabled.
final class AccessChecks {
    final MainActivity a;
    int total;
    AccessChecks(MainActivity a){this.a=a;}
    void run(){
        page(0,()->page(1,()->{
            a.pages.nodes.measurements();
            popup("measurements",()->{
                List<TextView> labels=all(dialog(a),TextView.class);
                int quantity=0;
                for(TextView label:labels){
                    String text=label.getText().toString();
                    if(text.contains("个节点可测"))quantity++;
                    if(text.contains("含全部分页")||text.contains("此订阅还没有可用报告")||text.contains("筛选 8 项"))
                        throw new AssertionError("Repeated or irrelevant measurement copy: "+text);
                }
                if(quantity!=1)throw new AssertionError("Missing measurement scope");
                a.dialogs.dismiss();a.pages.nodes.details(a.pages.nodes.filtered.get(0));
                popup("details",()->{
                    a.dialogs.dismiss();
                    page(2,()->{
                        a.dialogs.addProfile(0);
                        popup("import",()->{
                            a.dialogs.editor.dispose();
                            page(3,()->page(4,()->{
                                a.dialogs.diagnostics();
                                afterReport(a,()->popup("diagnostics",this::disclosure));
                            }));
                        });
                    });
                });
            });
        }));
    }
    void disclosure(){
        View button=dialog(a).findViewWithTag("diagnostics.expand");
        tap(dialog(a),"展开详情");
        popup("expanded",()->{
            AccessibilityNodeInfo info=button.createAccessibilityNodeInfo();
            if(!info.isSelected()||!"收起详情".contentEquals(info.getContentDescription())||
                Build.VERSION.SDK_INT>=30&&!"已展开".contentEquals(info.getStateDescription()))
                throw new AssertionError("expanded diagnostic accessibility state");
            a.dialogs.dismiss();
            OneClash app=a.app;
            app.testing=true;app.total=8;app.tested=3;
            app.download=new Util.Request();app.checkingUpdate=false;app.transferProgress(6*1048576,16*1048576,1);
            page(1,()->{
                requireCancellations();
                page(4,()->{
                    requireCancellations();
                    app.download=null;app.testing=false;
                    log("PASS A11 "+total+" controls at "+a.width+" dp font="+a.getResources().getConfiguration().fontScale);
                    log("READY check-access");
                });
            });
        });
    }
    void requireCancellations(){
        for(String name:new String[]{"停止测速","取消下载更新"}){
            View action=all(a.root,View.class).stream().filter(v->name.contentEquals(String.valueOf(v.getContentDescription())))
                .findFirst().orElseThrow(()->new AssertionError("missing "+name));
            Rect bounds=new Rect();
            if(!action.isEnabled()||!action.isClickable()||!action.getGlobalVisibleRect(bounds)||
                bounds.height()<a.ui.dp(48)||bounds.width()<a.ui.dp(48))
                throw new AssertionError("unreachable "+name+" on "+a.page);
        }
    }
    void page(int n,Runnable next){
        a.go(n);
        afterFrame(a.root,()->{
            if(n==0){
                StyleChecks.status(a);
                View mode=a.root.findViewWithTag("home.mode"),traffic=a.root.findViewWithTag("home.traffic");
                if(mode==null||traffic==null||!mode.isShown()||!traffic.isShown()||
                    mode.getHeight()<a.ui.dp(72)||traffic.getHeight()<a.ui.dp(72)||
                    a.split&&(mode.getHeight()!=traffic.getHeight()||mode.getRight()>traffic.getLeft()))
                    throw new AssertionError("offline mode and usage panels collapsed or overlapping");
                StyleChecks.frame(a);
                View hero=a.root.findViewWithTag("home.hero");
                View route=a.root.findViewWithTag("home.route");
                View source=a.root.findViewWithTag("home.profile");
                for(View row:new View[]{route,source}){
                    if(all(row,TextView.class).stream().anyMatch(t->t.isShown()&&t.getText().toString().matches("主策略组.*|当前配置|当前订阅"))||
                        row.getContentDescription()==null||row.getTooltipText()==null||
                        !row.getContentDescription().toString().matches(row==route?"主策略组.*":"当前(订阅|配置).*"))
                        throw new AssertionError("Home should expose context on demand without duplicate small captions");
                }
                if(hero.getHeight()>a.ui.dp(240)||hero.getHeight()!=all(hero,Design.Banner.class).get(0).getHeight()||
                    a.getResources().getConfiguration().screenHeightDp>=700&&!route.getGlobalVisibleRect(new Rect()))
                    throw new AssertionError("hero size or hidden primary route "+hero.getHeight());
                if(a.width==360&&a.getResources().getConfiguration().screenHeightDp>=800&&
                    a.getResources().getConfiguration().fontScale==1){
                    View flows=a.root.findViewWithTag("home.flows");
                    Rect clipped=new Rect();
                    if(!flows.getGlobalVisibleRect(clipped)||clipped.height()<flows.getHeight())
                        throw new AssertionError("offline active connections clipped");
                }
            }
            if(n==3){
                View owner=a.root.findViewWithTag("rules.owner");
                TextView label=all(owner,TextView.class).get(0);
                String title=a.app.state.active().title,drawn=label.getText().toString();
                boolean whole=drawn.contains(title);
                boolean preservesBoth=drawn.contains("上海")&&drawn.contains("…")&&drawn.endsWith("890")&&
                    label.getPaint().measureText(title)>a.ui.dp(a.bodyWidth-58);
                if(!owner.getContentDescription().toString().contains(title)||!whole&&!preservesBoth||
                    label.getLineCount()==0||label.getLayout().getEllipsisCount(label.getLineCount()-1)>0)
                    throw new AssertionError("rule owner truncated at "+a.width+" dp: "+drawn);
            }
            inspect(a.labels[n],a.root,true);
            next.run();
        });
    }
    void popup(String name,Runnable next){
        View root=dialog(a);
        afterFrame(root,()->{inspect(name,root,false);next.run();});
    }
    void inspect(String page,View root,boolean navigation){
        int minimum=a.ui.dp(48),count=0,selected=0;
        Map<String,Rect> bounds=new LinkedHashMap<>();
        Set<String> names=new HashSet<>();
        for(View v:all(root,View.class)){
            if(!v.isClickable())continue;
            AccessibilityNodeInfo info=v.createAccessibilityNodeInfo();
            boolean editor=v instanceof EditText;
            CharSequence title=editor?info.getHintText():info.getContentDescription();
            String where=page+" "+v.getTag()+" "+title;
            if(TextUtils.isEmpty(title)||!names.add(title.toString()))throw new AssertionError("missing/duplicate name "+where);
            if(!editor&&!Button.class.getName().contentEquals(info.getClassName())||editor&&!info.isEditable())
                throw new AssertionError("role "+where+" "+info.getClassName());
            if(!info.isFocusable()||info.isSelected()!=v.isSelected()||info.isEnabled()!=v.isEnabled())
                throw new AssertionError("accessibility state "+where);
            if(info.isSelected())selected++;
            if(!info.isEnabled()&&TextUtils.isEmpty(Build.VERSION.SDK_INT>=30?info.getStateDescription():info.getHintText()))
                throw new AssertionError("disabled reason "+where);
            if(v.getWidth()<minimum||v.getHeight()<minimum)
                throw new AssertionError("small target "+where+" "+v.getWidth()+" x "+v.getHeight()+" minimum "+minimum);
            Rect hit=new Rect();
            if(v.getGlobalVisibleRect(hit)){
                for(Map.Entry<String,Rect> prior:bounds.entrySet())
                    if(Rect.intersects(hit,prior.getValue()))throw new AssertionError("overlap "+where+" / "+prior.getKey());
                bounds.put(where,hit);
            }
            count++;
        }
        if(navigation&&selected==0||count<2)throw new AssertionError("no navigation state/actions "+page);
        total+=count;
        log("PASS A11 "+page+" controls="+count+" selected="+selected+" visible="+bounds.size());
    }
}
