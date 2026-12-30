package app.oneclash;

import android.annotation.TargetApi;
import android.window.*;

@TargetApi(33)
final class BackNavigation {
    private final OnBackInvokedDispatcher dispatcher;
    private final OnBackInvokedCallback callback;
    private boolean registered;
    BackNavigation(MainActivity a){
        dispatcher=a.getOnBackInvokedDispatcher();
        callback=a::returnInside;
    }
    void enable(boolean needed){
        if(registered==needed)return;
        if(needed)dispatcher.registerOnBackInvokedCallback(OnBackInvokedDispatcher.PRIORITY_DEFAULT,callback);
        else dispatcher.unregisterOnBackInvokedCallback(callback);
        registered=needed;
    }
}
