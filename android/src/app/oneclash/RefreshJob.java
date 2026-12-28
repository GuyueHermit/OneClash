package app.oneclash;

import android.app.job.*;
import android.content.*;
import android.os.PersistableBundle;

public final class RefreshJob extends JobService {
    static final int ID=369;
    static final String NEXT="next";
    private static Util.Request running;
    private Util.Request active;

    // Schedule the earliest actual deadline, not a permanent 15-minute wakeup.
    // The system may defer the job when offline, idle or battery constrained.
    static void schedule(OneClash app){schedule(app,false);}
    private static synchronized void schedule(OneClash app,boolean completed){
        if(running!=null||app.failed)return;
        try{
            JobScheduler js=app.getSystemService(JobScheduler.class);
            if(js==null)return;
            long next=Long.MAX_VALUE;
            for(Profile p:app.state.profiles){
                long due=p.next();if(due>0)next=Math.min(due,next);
            }
            JobInfo prior=js.getPendingJob(ID);
            if(next==Long.MAX_VALUE){if(prior!=null)js.cancel(ID);return;}
            if(!completed&&prior!=null&&!prior.isPeriodic()&&prior.getExtras().getLong(NEXT)==next)return;
            PersistableBundle payload=new PersistableBundle();payload.putLong(NEXT,next);
            long wait=next-System.currentTimeMillis();
            if(wait<=0)wait=completed?15*60*1000L:60000L;
            int result=js.schedule(new JobInfo.Builder(ID,new ComponentName(app,RefreshJob.class))
                .setExtras(payload).setMinimumLatency(wait).setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY)
                .setPersisted(true).build());
            if(result!=JobScheduler.RESULT_SUCCESS)app.record("系统未安排定时更新，将在下次打开时检查订阅");
        }catch(RuntimeException e){app.record("系统暂时不允许定时更新，将在下次打开时检查订阅");}
    }
    @Override public boolean onStartJob(JobParameters params){
        OneClash app=(OneClash)getApplication();
        Util.Request batch=new Util.Request();
        synchronized(RefreshJob.class){active=running=batch;}
        app.subscriptions.due(batch,()->{
            if(active!=batch)return;
            synchronized(RefreshJob.class){active=null;if(running==batch)running=null;}
            jobFinished(params,app.failed);
            if(!app.failed)app.serial.execute(()->schedule(app,true));
        });
        return true;
    }
    @Override public boolean onStopJob(JobParameters params){
        Util.Request task=active;
        synchronized(RefreshJob.class){active=null;if(running==task)running=null;}
        if(task!=null)task.stop();
        return true;
    }
}
