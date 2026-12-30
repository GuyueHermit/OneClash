package app.oneclash;

import android.content.*;
import android.content.pm.PackageInstaller;

public final class InstallResult extends BroadcastReceiver {
    @Override public void onReceive(Context context,Intent result){
        OneClash app=(OneClash)context.getApplicationContext();
        Installation event=app.installation;
        if(event==null||!event.accepts(result,app.getPackageName()))return;
        int status=result.getIntExtra(PackageInstaller.EXTRA_STATUS,PackageInstaller.STATUS_FAILURE);
        if(status==PackageInstaller.STATUS_PENDING_USER_ACTION){
            Intent consent=result.getParcelableExtra(Intent.EXTRA_INTENT);
            try{
                if(!event.live(app)||!event.pending(consent))return;
            }catch(RuntimeException unavailable){app.change();return;}
            app.change();
            // Do not bring a background task forward, reveal a masked screen
            // or replace an editor. The same session is available in Settings.
            if(app.screen instanceof MainActivity)((MainActivity)app.screen).present(event);
            return;
        }
        app.finishInstallation(event,status==PackageInstaller.STATUS_SUCCESS);
    }
}
