package app.oneclash;

import android.os.SystemClock;
import android.view.View;
import android.widget.TextView;
import java.io.BufferedReader;
import java.io.FileReader;
import static app.oneclash.UiSamples.*;
import static app.oneclash.UiChecks.check;

final class StyleChecks extends SceneDriver {
    StyleChecks(MainActivity activity){super(activity);}
    private static int highWater(){
        try(BufferedReader in=new BufferedReader(new FileReader("/proc/self/status"))){
            for(String line;(line=in.readLine())!=null;)
                if(line.startsWith("VmHWM:"))return Integer.parseInt(line.replaceAll("[^0-9]",""));
        }catch(Exception ignored){}
        return -1;
    }
    private void verifyFont(boolean system){
        android.graphics.Typeface regular=a.getResources().getFont(R.font.controls);
        android.graphics.Typeface strong=a.getResources().getFont(R.font.title);
        Design d=a.ui;
        check(regular.equals(d.controlText("概览",14,d.ink,false).getTypeface())!=system&&
            strong.equals(d.controlText("概览",14,d.ink,true).getTypeface())!=system&&
            strong.equals(d.button("测延迟",true,()->{}).getTypeface())!=system&&
            !Ink.hasLabel("0/O 1/l/I")&&!Ink.hasLabel("日本語🍃")&&
            !regular.equals(d.label("节点",15,d.ink,true).getTypeface()),"V03 actual font roles system="+system);
    }
    void begin(String scene){
        long first=SystemClock.elapsedRealtime()-android.os.Process.getStartElapsedRealtime();
        int width=a.width;float font=a.getResources().getConfiguration().fontScale;
        boolean visible=all(a.root,Design.Banner.class).get(0).artWidth>0;
        new Thread(()->{
            try{
                CoverArt art=app.artwork;
                if(visible)waitFor(()->art.bytes()>0,"first visible image");
                else Thread.sleep(280);
                ui(()->{
                    log("PASS V08 cold "+scene+" width="+width+" scale="+font+" first="+first+
                        "ms decode="+art.decodes+" bytes="+art.bytes()+" maxRSS="+highWater()+"KiB");
                    check(art.bytes()<=1700000&&art.decodes==(visible?1:0),"V08 visibility-gated sampled decode");
                    check(visible||art.bytes()==0,"V08 no cache for hidden artwork");
                });
                if(scene.endsWith("-cold")){log("READY "+scene);return;}
                for(int i=0;i<5;i++)rotated();
                ui(()->{
                    check(art.decodes==(visible?1:0),"V08 no additional decode on five recreations");
                    a.go(1);app.onTrimMemory(android.content.ComponentCallbacks2.TRIM_MEMORY_RUNNING_LOW);
                    check(art.bytes()==0,"V08 discarded on memory pressure");
                    a.go(0);
                });
                if(visible)waitFor(()->art.decodes==2&&art.bytes()>0,"reload after trim");
                ui(()->{
                    check(art.decodes==(visible?2:0),"V08 visible-only reload after memory pressure");
                    log("PASS V08 restored "+scene+" decode="+art.decodes+" bytes="+art.bytes()+" maxRSS="+highWater()+"KiB");
                });
                if(scene.equals("check-art")){
                    for(String option:new String[]{"深色","跟随系统"}){
                        ui(()->{
                            a.root.findViewWithTag("home.theme").performClick();
                            tap(dialog(a),option);
                        });
                        String theme=option.equals("深色")?"dark":"system";
                        waitFor(()->app.working.isEmpty()&&theme.equals(app.state.theme)&&
                            a.root.findViewWithTag("home.theme").getContentDescription().toString().contains(option),option);
                        check(app.store.load().theme.equals(theme),"V13 persisted "+option);
                    }
                    ui(()->{a.go(4);a.root.findViewWithTag("settings.headings").performClick();tap(dialog(a),"系统");});
                    waitFor(()->app.working.isEmpty()&&app.state.systemHeadings,"system headings");
                    check(app.store.load().systemHeadings,"V03 system headings persist");ui(()->verifyFont(true));
                    ui(()->{a.root.findViewWithTag("settings.headings").performClick();tap(dialog(a),"圆润");});
                    waitFor(()->app.working.isEmpty()&&!app.state.systemHeadings,"rounded headings");
                    check(!app.store.load().systemHeadings,"V03 rounded headings persist");ui(()->verifyFont(false));
                    ui(()->{a.root.findViewWithTag("settings.art").performClick();});
                    waitFor(()->app.working.isEmpty()&&!app.state.illustration&&art.bytes()==0,"hide and release");
                    ui(()->a.go(0));rotated();
                    ui(()->check(art.bytes()==0,"V08 artwork remains off on return"));
                }
                log("READY "+scene);
            }catch(Throwable failure){log("FAILED "+scene+" "+android.util.Log.getStackTraceString(failure));}
        },"style-check").start();
    }
    static void status(MainActivity a){
        TextView pending=a.root.findViewWithTag("home.pending"),status=a.root.findViewWithTag("home.status");
        for(TextView view:new TextView[]{pending,status}){
            if(view==null||!view.isShown()||view.getLineCount()==0||view.getHeight()<view.getLayout().getHeight())
                throw new AssertionError("V09 missing or clipped status");
            for(int i=0;i<view.getLineCount();i++)if(view.getLayout().getEllipsisCount(i)>0)
                throw new AssertionError("V09 status truncated "+view.getText());
        }
        View owner=a.root.findViewWithTag("home.profile");
        check("待生效".contentEquals(pending.getText())&&owner.isClickable()&&owner.isEnabled()&&
            owner.getContentDescription().toString().contains("待生效"),"V09 pending status remains visible and actionable");
        float scale=a.getResources().getConfiguration().fontScale;
        if(scale>1.3f&&a.app.artwork.decodes!=0)throw new AssertionError("V08 hidden hero decoded at "+scale);
    }
}
