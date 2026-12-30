package app.oneclash;

import android.content.res.Resources;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.os.Handler;
import android.os.Looper;
import android.view.View;
import java.lang.ref.WeakReference;
import java.util.concurrent.*;

// Main-thread ownership. One sampled image per process and at most one
// pending decode. Never keep the Activity, canvas or a retired view alive.
final class CoverArt {
    static float aspect(boolean night){return (night?1704f:1705f)/923f;}
    private final ThreadPoolExecutor worker=new ThreadPoolExecutor(0,1,15,TimeUnit.SECONDS,new LinkedBlockingQueue<>());
    private final Handler main=new Handler(Looper.getMainLooper());
    private Bitmap image;
    private int wanted,scale;
    private volatile long generation;
    private WeakReference<View> latest=new WeakReference<>(null);
    int decodes;
    int bytes(){return image==null?0:image.getAllocationByteCount();}
    static int sample(int height){
        // Both illustrations are ~1705 x 923. A cap of 853 x 462 is
        // sufficient even for a tablet and limits retained ARGB to 1.6 MiB.
        // Keep some oversampling for the eyes and fine pencil contours.
        return height<=74?8:height<=148?4:2;
    }
    Bitmap request(View owner,boolean night,int height){
        int id=night?R.drawable.night:R.drawable.morning,step=sample(height);
        if(latest.get()!=owner)latest=new WeakReference<>(owner);
        if(id==wanted&&step==scale)return image;
        wanted=id;scale=step;image=null;
        long ticket=++generation;
        Resources source=owner.getContext().getApplicationContext().getResources();
        worker.getQueue().clear();
        worker.execute(()->{
            if(ticket!=generation)return;
            BitmapFactory.Options options=new BitmapFactory.Options();
            options.inScaled=false;options.inSampleSize=step;
            Bitmap decoded;
            try{decoded=BitmapFactory.decodeResource(source,id,options);}
            catch(Resources.NotFoundException|OutOfMemoryError failure){decoded=null;}
            Bitmap frame=decoded;
            main.post(()->{
                decodes++;
                if(ticket!=generation)return;
                image=frame;
                View current=latest.get();
                if(current!=null&&current.isAttachedToWindow())current.invalidate();
            });
        });
        return null;
    }
    void clear(){
        generation++;worker.getQueue().clear();latest.clear();
        wanted=0;scale=0;image=null;
    }
}
