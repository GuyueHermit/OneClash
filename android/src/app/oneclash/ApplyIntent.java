package app.oneclash;

import static app.oneclash.Util.Problem;

/** What the user saw when confirming an operation that could restart a VPN. */
final class ApplyIntent {
    final String owner;
    final long ticket,session;
    final boolean online;
    ApplyIntent(OneClash app){
        owner=app.state.activeId;ticket=app.ticket();session=app.session;online=app.online();
    }
    void check(OneClash app,String target,boolean switching)throws Problem{
        if(!switching&&!target.equals(owner)&&!target.equals(app.state.activeId))return;
        if(!owner.equals(app.state.activeId)||ticket!=app.ticket()||session!=app.session||
            app.pendingStart()||online!=app.online()||!online&&app.service!=null)
            throw new Problem("连接状态已变化，请重新确认");
    }
    boolean interrupts(String target){return online&&owner.equals(target);}
}
