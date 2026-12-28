package app.oneclash;

import android.content.*;
import android.content.pm.PackageInstaller;

public final class InstallResult extends BroadcastReceiver {
    @Override public void onReceive(Context c,Intent result){
        if(!"app.oneclash.INSTALL".equals(result.getAction()))return;
        int status=result.getIntExtra(PackageInstaller.EXTRA_STATUS,PackageInstaller.STATUS_FAILURE);
        OneClash app=(OneClash)c.getApplicationContext();
        if(status==PackageInstaller.STATUS_PENDING_USER_ACTION){
            Intent consent=result.getParcelableExtra(Intent.EXTRA_INTENT);
            if(consent!=null&&app.screen!=null){
                try{c.startActivity(consent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK));return;}catch(Exception ignored){}
            }
            app.notice("请返回应用继续安装");
        }else if(status!=PackageInstaller.STATUS_SUCCESS)app.notice("安装未完成，已保留当前版本");
    }
}
