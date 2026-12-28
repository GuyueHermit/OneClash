package app.oneclash;

import android.app.job.*;
import android.content.*;

public final class RefreshJob extends JobService {
    static final int ID=369;
    static void schedule(OneClash app){
        // Some OEM builds disable the scheduler. A missed refresh must
        // never make a successfully committed vault unreadable or stop the VPN.
        try { scheduleIfNeeded(app); }
        catch(RuntimeException e){app.record("系统暂时不允许定时更新，将在下次打开时检查订阅");}
    }
    private static void scheduleIfNeeded(OneClash app){
        JobScheduler js=app.getSystemService(JobScheduler.class);
        if(js==null)return;
        boolean needs=false;
        for(Profile p:app.state.profiles)if(p.remote()&&p.hours>0){needs=true;break;}
        if(!needs){if(js.getPendingJob(ID)!=null)js.cancel(ID);return;}
        if(js.getPendingJob(ID)==null&&js.schedule(new JobInfo.Builder(ID,new ComponentName(app,RefreshJob.class))
            .setPeriodic(60*60*1000L).setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY).setPersisted(true).build())!=JobScheduler.RESULT_SUCCESS)
            app.record("系统暂时不允许定时更新，将在下次打开时检查订阅");
    }
    @Override public boolean onStartJob(JobParameters params){
        OneClash app=(OneClash)getApplication();
        app.serial.execute(()->{try{app.updateDue();}finally{jobFinished(params,false);}});
        return true;
    }
    @Override public boolean onStopJob(JobParameters params){return true;}
}
