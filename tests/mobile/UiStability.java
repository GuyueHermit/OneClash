package app.oneclash;

import android.os.SystemClock;
import android.view.View;
import android.widget.EditText;
import java.lang.ref.WeakReference;
import java.util.*;
import java.util.concurrent.ScheduledExecutorService;
import static app.oneclash.UiSamples.*;

// Keep one real, locally configured VPN alive. Sample the public foreground
// listener and engine observations, independently of the test's own clock.
final class UiStability {
    private final MainActivity a;
    private final OneClash app;
    private final Engine engine;
    private final ScheduledExecutorService watch;
    private final long start=SystemClock.elapsedRealtime();
    private final List<WeakReference<View>> editors=new ArrayList<>(),pages=new ArrayList<>();
    private int cycles,polls,minutes,base;
    private long last;
    UiStability(MainActivity current){
        a=current;app=a.app;engine=app.connected;watch=app.watch;
        if(!app.online())throw new AssertionError("requires live sandbox");
    }
    void check(){
        if(app.screen!=a||!app.online()||app.connected!=engine||app.watch!=watch||watch.isShutdown())
            throw new AssertionError("lost listener, sampler or VPN");
        long elapsed=SystemClock.elapsedRealtime()-start;
        if(app.lastSample!=last){polls++;last=app.lastSample;}
        if(minutes<elapsed/60000){
            minutes++;
            System.gc();System.runFinalization();System.gc();
            int count=all(a.root,View.class).size(),pending=retained(editors),old=retained(pages);
            if(base==0)base=count;
            log("UI-LIFE minute="+minutes+" cycles="+cycles+" samples="+polls+
                " views="+count+" editors="+pending+" oldViews="+old+" sameScreen=true sameScheduler=true");
            if(pending>2||old>2||count>base+4||a.dialogs.visible!=null||a.memory.add!=null)
                throw new AssertionError("retained view, dialog or draft");
        }
        if(elapsed>=600000){
            if(cycles!=50||polls<500||polls>610||app.sampleFailed)throw new AssertionError("missing or excess ticks");
            log("PASS 10 min foreground VPN and 50 editor and page cycles");
            log("READY check-soak");return;
        }
        if(cycles<50&&elapsed>=cycles*12000L){cycle();return;}
        app.main.postDelayed(this::check,410);
    }
    private int retained(List<WeakReference<View>> refs){
        int count=0;
        for(WeakReference<View> ref:refs)if(ref.get()!=null)count++;
        return count;
    }
    private void cycle(){
        a.go(cycles%4+1);cycles++;
        pages.add(new WeakReference<>(a.scroll));
        app.record("local sample "+cycles);
        a.dialogs.addProfile(0);
        View root=dialog(a);
        EditText field=all(root,EditText.class).get(0);field.setText("draft "+cycles);
        editors.add(new WeakReference<>(field));
        afterFrame(root,()->{
            a.dialogs.dismiss();
            a.go(0);
            afterFrame(a.root,()->app.main.postDelayed(this::check,310));
        });
    }
}
