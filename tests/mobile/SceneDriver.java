package app.oneclash;

import android.os.SystemClock;
import java.util.concurrent.*;

class SceneDriver {
    final OneClash app;
    MainActivity a;
    SceneDriver(MainActivity initial){a=initial;app=a.app;}
    void ui(Runnable action)throws Exception{
        FutureTask<Void> task=new FutureTask<>(action,null);
        app.main.post(task);task.get(8,TimeUnit.SECONDS);
    }
    void waitFor(Callable<Boolean> test,String what)throws Exception{
        long end=SystemClock.elapsedRealtime()+15000;
        while(SystemClock.elapsedRealtime()<end){
            FutureTask<Boolean> probe=new FutureTask<>(test);app.main.post(probe);
            if(probe.get(4,TimeUnit.SECONDS))return;
            Thread.sleep(35);
        }
        throw new AssertionError("Timeout "+what+" / "+app.working+" / "+app.error);
    }
    void rotated()throws Exception{
        MainActivity old=a;ui(old::recreate);
        waitFor(()->app.screen instanceof MainActivity&&app.screen!=old&&((MainActivity)app.screen).root.isLaidOut(),"rotation");
        a=(MainActivity)app.screen;
    }
}
