package app.oneclash;

import android.app.*;
import android.content.*;
import android.content.pm.PackageManager;
import android.graphics.*;
import android.net.*;
import android.os.*;
import android.provider.Settings;
import android.view.*;
import android.widget.*;
import java.util.*;
import static app.oneclash.Design.MATCH;
import static app.oneclash.Design.WRAP;
import static app.oneclash.Util.*;

public final class MainActivity extends Activity implements OneClash.Events {
    static final class Memory {
        ImportEditor.Draft add;
        PanelState panel,coveredPanel;
        final Navigation nav=new Navigation();
        Attention.Issue announced;
        ConnectionView.Phase lastPhase;
    }
    Memory memory;
    @Override public Object onRetainNonConfigurationInstance(){
        remember();
        if(app.covered)memory.coveredPanel=dialogs==null?null:dialogs.capture();
        else if(dialogs!=null&&dialogs.editor!=null)dialogs.editor.capture();
        else if(dialogs!=null)memory.panel=dialogs.capture();
        return memory;
    }
    OneClash app;
    Design ui;
    Pages pages;
    FeedbackScreen feedback;
    Toast currentNotice;
    Dialogs dialogs;
    FrameLayout root;
    ScrollView scroll;
    Navigation nav;
    LayoutPlan layout;
    boolean wide,split;
    private BackNavigation back;
    private boolean touching,deferred;
    private TextView testStatus;
    // Only the UI benchmark attaches this observer on a disposable screen.
    Runnable afterSearchFilter;
    int page=0,width,bodyWidth;
    final String[] labels={"概览","节点","订阅","规则","设置"};
    final String[] icons={"headset","globe","bow","score","mixer"};
    final String[] titles={"概览","节点","订阅","规则","设置"};
    final String[] modes={"rule","global","direct"};
    final String[] modeLabels={"规则","全局","直连"};
    private boolean fresh=true;
    private long vpnRequest;
    private String requestedHash="";
    private Updates.Pending requestedPackage;
    private boolean resumed;
    TextView progress;
    private boolean foreground;
    @Override protected void onCreate(Bundle saved){
        super.onCreate(saved);
        app=(OneClash)getApplication();
        memory=(Memory)getLastNonConfigurationInstance();
        if(memory==null)memory=new Memory();
        nav=memory.nav;
        if(Build.VERSION.SDK_INT>=33)back=new BackNavigation(this);
        root=new FrameLayout(this);
        if(saved!=null){
            vpnRequest=saved.getLong("vpnRequest");
            page=saved.getInt("page",0);requestedHash=saved.getString("installHash","");
        }
        Window w=getWindow();
        if(Build.VERSION.SDK_INT>=30)w.setDecorFitsSystemWindows(false);
        else w.getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN|View.SYSTEM_UI_FLAG_LAYOUT_STABLE);
        w.setStatusBarColor(Color.TRANSPARENT);w.setNavigationBarColor(Color.TRANSPARENT);
        root.setOnApplyWindowInsetsListener((v,i)->{
            if(Build.VERSION.SDK_INT>=30){
                Insets a=i.getInsets(WindowInsets.Type.systemBars()|WindowInsets.Type.displayCutout()|WindowInsets.Type.ime());
                v.setPadding(a.left,a.top,a.right,a.bottom);
            }else v.setPadding(i.getSystemWindowInsetLeft(),i.getSystemWindowInsetTop(),i.getSystemWindowInsetRight(),i.getSystemWindowInsetBottom());
            return i;
        });
        setContentView(root);
        root.addOnLayoutChangeListener((v,l,t,r,b,ol,ot,or,ob)->{
            int value=Math.round((r-l-v.getPaddingLeft()-v.getPaddingRight())/getResources().getDisplayMetrics().density);
            if(value>0&&width!=value){width=value;root.post(()->{if(width==value)render(true);});}
        });
        width=getResources().getConfiguration().screenWidthDp;
        render(false);restorePanel();
        if(saved==null)incoming(getIntent());
    }
    void restorePanel(){
        if(app.covered){
            PanelState safe=memory.coveredPanel;memory.coveredPanel=null;
            if(safe!=null)safe.restore(dialogs);
            return;
        }
        if(memory.add!=null)ImportEditor.open(this,memory.add);
        else if(memory.panel!=null){
            PanelState savedPanel=memory.panel;memory.panel=null;
            savedPanel.restore(dialogs);
        }
    }
    @Override protected void onNewIntent(Intent intent){super.onNewIntent(intent);incoming(intent);}
    // A managed VPN action is navigation only. Never replace an editor or
    // turn a delayed notification into a start, stop or permission request.
    private static final String VIEW_VPN="app.oneclash.VIEW_VPN";
    static Intent vpnControls(Context context,long ticket){
        return new Intent(context,MainActivity.class).setAction(VIEW_VPN)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK|Intent.FLAG_ACTIVITY_SINGLE_TOP).putExtra("ticket",ticket);
    }
    void incoming(Intent intent){
        if(intent==null)return;
        if(VIEW_VPN.equals(intent.getAction())){
            long token=intent.getLongExtra("ticket",0);
            root.post(()->{
                if(isFinishing()||isDestroyed()||app.screen!=this||token==0||token!=app.ticket()||
                    ConnectionView.read(app).action!=ConnectionView.Action.MANAGE)return;
                if(app.covered){notice("遮罩已开启");return;}
                if(dialogs.visible!=null&&dialogs.visible.isShowing()){notice("请先完成当前操作");return;}
                dialogs.recovery();
            });
            return;
        }
        if(!Intent.ACTION_VIEW.equals(intent.getAction()))return;
        if(app.covered){notice("遮罩已开启");return;}
        Uri u=intent.getData();
        try{
            if(u==null||u.toString().length()>9600||!"oneclash".equals(u.getScheme())||
                !"install-config".equals(u.getEncodedAuthority())||u.getEncodedFragment()!=null||
                (u.getPath()!=null&&!u.getPath().isEmpty()&&!u.getPath().equals("/"))||
                u.getQueryParameters("url").size()!=1)throw new IllegalArgumentException();
            String link=u.getQueryParameter("url");
            if(link==null||link.length()>4096||link.matches("(?s).*[\\s\\p{Cntrl}\\\\].*"))throw new IllegalArgumentException();
            java.net.URL target=secure(link);
            String host=target.getHost();
            if(!host.matches("[A-Za-z0-9.\\-\\[\\]:]+"))throw new IllegalArgumentException();
            String name="OneVPN".equals(u.getQueryParameter("name"))?"OneVPN":host;
            root.post(()->{
                if(isFinishing()||isDestroyed())return;
                if(dialogs.visible!=null&&dialogs.visible.isShowing()){notice("请先完成当前操作，再从网页导入");return;}
                if(app.covered)return;
                ImportEditor.web(this,link,name,target.getProtocol()+"://"+target.getAuthority());
            });
        }catch(Exception e){root.post(()->notice("导入链接无效，请从订阅页重新复制"));}
    }
    @Override protected void onSaveInstanceState(Bundle data){
        remember();
        super.onSaveInstanceState(data);data.putLong("vpnRequest",vpnRequest);data.putInt("page",page);
        data.putString("installHash",requestedHash);
    }
    @Override protected void onStart(){
        super.onStart();foreground=true;app.screen=this;
        if(!app.restoring)app.checkPackage();
        if(!fresh)render(true);
        fresh=false;updateBack();app.foreground();
        app.subscriptions.due(new Request(),()->{});
    }
    @Override protected void onPostResume(){
        super.onPostResume();resumed=true;continueInstall();
    }
    @Override protected void onPause(){resumed=false;super.onPause();}
    @Override protected void onStop(){
        remember();foreground=false;touching=false;deferred=false;updateBack();
        if(app.screen==this)app.screen=null;super.onStop();
    }
    @Override protected void onDestroy(){
        if(dialogs!=null){
            if(!isChangingConfigurations()&&dialogs.editor!=null)dialogs.editor.dispose();
            if(!isChangingConfigurations()&&memory.add!=null){memory.add.clear();memory.add=null;}
            dialogs.dismiss();
        }
        super.onDestroy();
    }
    private void updateBack(){if(back!=null)back.enable(foreground&&!app.covered&&page!=0);}
    boolean returnInside(){
        if(dialogs.visible!=null&&dialogs.visible.isShowing()){dialogs.requestDismiss();return true;}
        remember();
        if(app.covered)return false;
        int target=nav.back(page);
        if(target<0)return false;
        nav.leave(target);page=target;render(false);return true;
    }
    @Override public void onBackPressed(){if(!returnInside())super.onBackPressed();}
    @Override public boolean dispatchTouchEvent(MotionEvent event){
        int action=event.getActionMasked();
        if(action==MotionEvent.ACTION_DOWN)touching=true;
        try{return super.dispatchTouchEvent(event);}
        finally{
            if(action==MotionEvent.ACTION_UP||action==MotionEvent.ACTION_CANCEL){
                touching=false;
                if(deferred){deferred=false;root.post(this::changed);}
            }
        }
    }
    private void announceResult(){
        Attention.Issue current=app.attention.latest();
        ConnectionView view=ConnectionView.read(app);
        boolean result=view.resultAfter(memory.lastPhase);
        boolean problem=current!=null&&memory.announced!=current;
        memory.lastPhase=view.phase;memory.announced=current;
        if(!foreground||!problem&&!result)return;
        String message=problem?(app.covered?"有操作需要处理，请关闭遮罩后查看。":current.text):
            view.online||view.phase==ConnectionView.Phase.BLOCKED?view.title+"，"+view.scope:"VPN 已停止";
        // Use the real, visible status text as the live region. Avoid making the
        // whole page live, since that would also announce every traffic tick.
        TextView status=root.findViewWithTag(problem?"issue.text":"home.status");
        if(status!=null&&dialogs.visible==null){
            status.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
            status.post(()->{
                if(status.isShown()&&!app.covered)status.sendAccessibilityEvent(
                    android.view.accessibility.AccessibilityEvent.TYPE_WINDOW_CONTENT_CHANGED);
            });
        }else root.announceForAccessibility(message);
    }
    @Override public void changed(){
        if(!foreground)return;
        if(touching){deferred=true;tick();return;}
        render(true);continueInstall();
    }
    private TextView downloadInfo;
    @Override public void tick(){
        if(!foreground)return;
        if(feedback!=null){feedback.tick();return;}
        if(progress!=null)progress.setText(app.working);
        if(testStatus!=null)testStatus.setText(measurementText());
        if(downloadInfo!=null)downloadInfo.setText(app.downloadStatus());
        if(pages!=null)pages.tick();
        if(dialogs!=null)dialogs.tick();
    }
    @Override public void notice(String message){
        if(!foreground)return;
        if(app.covered){
            if(feedback!=null)feedback.status.setText("已复制诊断摘要".equals(message)||"无法使用剪贴板".equals(message)?message:
                "已遮盖通知详情，关闭遮罩后可查看日志或继续操作。");
            return;
        }
        if(currentNotice!=null)currentNotice.cancel();
        currentNotice=Toast.makeText(this,message,Toast.LENGTH_SHORT);currentNotice.show();
    }
    boolean canPresent(Installation event){
        return app.installation==event&&event!=null&&event.waiting()&&(event.core?app.service==null&&!app.pendingStart()&&!app.testing:event.matches(app.pending))&&
            !app.restoring&&app.screen==this&&!app.covered&&foreground&&resumed&&!touching&&
            !isFinishing()&&!isDestroyed()&&page==4&&dialogs.visible==null&&app.download==null&&
            app.working.isEmpty()&&requestedHash.isEmpty();
    }
    void present(Installation event){
        if(!canPresent(event))return;
        try{
            if(!event.live(app)){app.finishInstallation(event,false);return;}
            Intent consent=event.take();
            if(consent==null)return;
            try{startActivity(consent);}
            catch(RuntimeException unavailable){event.retry(consent);throw unavailable;}
            app.change();
        }catch(RuntimeException unavailable){
            app.attention.show(Attention.Source.INSTALL,"无法打开系统确认，请在设置中重试");
        }
    }
    private void review(Installation event){
        if(event!=app.installation||app.covered||dialogs.visible!=null)return;
        if(canPresent(event)){present(event);return;}
        dialogs.confirm("系统安装 · "+event.version,event.core?"撤销本次内核安装，保留现用版本。":"仅撤销这次安装请求。已下载的更新仍可在设置中查看。",
            "撤销安装请求",()->app.cancelInstallation(event));
    }
    private void transferDetails(Util.Request transfer){
        if(app.download!=transfer||app.covered||dialogs.visible!=null)return;
        boolean checking=app.checkingUpdate;
        String extra=checking?"取消检查会保留已下载的更新。":"取消后已下载的完整版本会保留，再次下载新版将从头开始。";
        dialogs.text(checking?"检查更新":"下载更新",app.downloadStatus()+"\n"+extra);
    }
    private void updateBar(LinearLayout content,int margin){
        downloadInfo=null;
        Util.Request transfer=app.download;
        Updates.Pending local=app.pending;
        Updates.Release offer=app.offer;
        Installation event=app.installation;
        if(transfer!=null){
            LinearLayout row=ui.row();ui.pad(row,margin,0,margin,8);
            downloadInfo=ui.chip(app.downloadStatus(),ui.accent,ui.mint);
            downloadInfo.setTag("update.progress");downloadInfo.setMinHeight(ui.dp(48));downloadInfo.setMaxLines(4);
            ui.stretch(row,ui.click(downloadInfo,()->transferDetails(transfer),"查看更新进度"),WRAP);ui.gap(row,8);
            TextView cancel=ui.button("取消",false,()->app.stopUpdate(transfer));
            cancel.setContentDescription(app.checkingUpdate?"取消检查更新":"取消下载更新");
            cancel.setTag("update.cancel");ui.add(row,cancel,WRAP,WRAP);ui.put(content,row,0);
            return;
        }
        if(page!=4)return;
        LinearLayout bar=ui.col();ui.pad(bar,margin,0,margin,8);
        if(event!=null){
            String label=event.waiting()&&(event.core||event.matches(local))?"继续系统确认":"系统安装待处理";
            TextView pending=ui.button(label+(event.core?" · Mihomo ":" · ")+event.version,false,()->review(event));
            pending.setTag("update.session");ui.put(bar,pending,0);
        }else if(!app.installing&&!app.restoring){
            boolean available=local!=null&&local.available(app,offer);
            if(offer!=null&&(!available||!offer.matches(local))){
                TextView next=ui.button("可下载  "+offer.version,false,()->checked(offer));
                next.setTag("update.offer");next.setContentDescription("查看更新 "+offer.version);ui.put(bar,next,0);
            }
            if(available){
                TextView resume=ui.button("已下载  "+local.release.version+" · 继续安装",false,()->ready(local));
                resume.setTag("update.local");resume.setContentDescription("安装已下载的更新 "+local.release.version);
                ui.put(bar,resume,bar.getChildCount()==0?0:6);
            }else if(local!=null||!app.packageIssue.isEmpty())
                ui.put(bar,ui.body(local!=null?"已下载的更新已失效，请重新下载":app.packageIssue,ui.warn),4);
        }
        if(bar.getChildCount()>0)ui.put(content,bar,0);
    }
    @Override public void checked(Updates.Release release){
        if(app.covered||!foreground||app.offer!=release||app.download!=null||app.installing)return;
        if(page!=4||dialogs.visible!=null&&dialogs.visible.isShowing()){
            notice("发现 OneClash "+release.version+"，可在设置中查看");return;
        }
        Updates.Pending local=app.pending;
        if(release.matches(local)&&local.available(app,release)){
            ready(local);return;
        }
        dialogs.confirm("发现 OneClash "+release.version,release.notes+"\n\n签名已验证 · "+size(release.size),"下载更新",()->{
            app.getUpdate(release);
        });
    }
    @Override public void ready(Updates.Pending update){
        if(app.covered||!foreground||app.pending!=update||app.installing||app.download!=null)return;
        if(!update.available(app,app.offer)){app.checkPackage();return;}
        if(page!=4||!resumed||dialogs.visible!=null&&dialogs.visible.isShowing()){notice("更新包已就绪，可在设置中继续安装");return;}
        String tip=canInstall()?"":"首次授权安装时，部分系统会重启应用，返回设置可继续安装。";
        dialogs.confirm("更新包已就绪","OneClash "+update.release.version+" 已通过文件、版本与签名校验。"+tip+
            "安装会暂时断开 VPN，系统会再次请你确认。","继续安装",()->install(update));
    }
    private void install(Updates.Pending update){
        if(app.pending!=update||app.download!=null||app.installing||app.covered||!resumed||page!=4||
            !update.available(app,app.offer)){app.checkPackage();notice("更新状态已改变，请返回设置查看");return;}
        if(!canInstall()){
            try{
                requestedPackage=update;requestedHash=update.release.hash;
                startActivityForResult(new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,Uri.parse("package:"+getPackageName())),14);
            }catch(Exception e){requestedHash="";requestedPackage=null;app.attention.show(Attention.Source.INSTALL,"请在系统设置中允许 OneClash 安装更新");}
            return;
        }
        app.installUpdate(update);
    }
    void offerCore(Mihomo release,boolean installed){
        if(app.screen!=this||!foreground||app.covered||page!=4||!resumed||dialogs.visible!=null)return;
        if(installed){
            if(app.core!=null&&app.core.hash.equals(release.hash)){notice("已是最新独立版 · "+release.label);return;}
            dialogs.confirm("Mihomo "+release.label,"已安装此组件，可直接验证并切换。请先断开 VPN 并停止测速。","使用独立内核",()->
                app.task("正在验证独立内核",()->Mihomo.activate(app,release),"已选用独立内核"));
            return;
        }
        dialogs.confirm("Mihomo "+release.label,"组件大小 "+size(release.size)+"。只更新内核，无需更换 OneClash。"+
            (release.tag.equals(app.core==null?CORE:app.core.tag)?"与当前内核的上游版本相同。":"")+
            "请断开 VPN，按系统提示安装后回到这里选择「使用独立内核」。", "下载并安装",()->{
                if(!canInstall()){
                    try{
                        notice("请授权安装来源，返回后再次检查内核更新");
                        startActivity(new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,Uri.parse("package:"+getPackageName())));
                    }catch(Exception e){notice("请在系统设置中允许 OneClash 安装更新");}
                    return;
                }
                app.updateCore(release);
            });
    }
    private boolean canInstall(){
        try{return getPackageManager().canRequestPackageInstalls();}
        catch(SecurityException restricted){return false;}
    }
    enum InstallNext { DENIED, CHANGED, CONFIRM, INSTALL }
    static InstallNext installNext(boolean allowed,String hash,Updates.Pending requested,Updates.Pending current,boolean clear){
        if(!allowed)return InstallNext.DENIED;
        if(current==null||!hash.equals(current.release.hash))return InstallNext.CHANGED;
        return requested==current&&clear?InstallNext.INSTALL:InstallNext.CONFIRM;
    }
    private void continueInstall(){
        // The permission change can restart our process on Android 11.
        // Await local verification and the foreground before using the result.
        if(app.covered||!resumed||requestedHash.isEmpty()||app.restoring||app.loading||app.installing)return;
        Updates.Pending original=requestedPackage,update=app.pending;
        String hash=requestedHash;requestedHash="";requestedPackage=null;
        boolean clear=page==4&&app.download==null&&(dialogs.visible==null||!dialogs.visible.isShowing());
        switch(installNext(canInstall(),hash,original,update,clear)){
            case DENIED:app.attention.show(Attention.Source.INSTALL,"未授权安装，已保留下载的更新");return;
            case CHANGED:app.attention.show(Attention.Source.INSTALL,"请重新检查软件更新");return;
            case CONFIRM:ready(update);return;
            case INSTALL:app.installUpdate(update);return;
        }
    }
    java.lang.ref.WeakReference<View> spokenControl;
    boolean canRecycle(View row){
        return !touching&&!row.hasFocus()&&!row.isPressed()&&(spokenControl==null||spokenControl.get()!=row);
    }
    void remember(){
        if(scroll==null||!scroll.isLaidOut()||pages==null)return;
        nav.profile.scroll[page]=scroll.getScrollY();
        pages.capture();
    }
    void go(int area){
        remember();
        if(page!=area)nav.leave(area);
        page=area;render(false);
    }
    void openGroup(String name,boolean child){
        remember();
        if(!nav.visit().open(name,child)){notice("分组已在返回路径中，或嵌套过深");return;}
        page=1;render(false);
    }
    void rulesFor(String id){
        if(app.state.profile(id)==null){notice("订阅已移除");return;}
        remember();
        if(page!=3)nav.profile.ruleSource=page;
        nav.profile.ruleId=id;page=3;render(false);
    }
    ConnectionView.Route route(){return ConnectionView.route(app.index(),app.state.active(),app.state.mode);}
    void repair(ConnectionView.Affected requested){
        List<ConnectionView.Affected> affected=route().affected;
        if(affected.isEmpty()){notice("策略组已更新，无需重选");return;}
        if(requested==null&&affected.size()>1){
            List<String> labels=new ArrayList<>();
            for(ConnectionView.Affected g:affected)labels.add(g.name+" · "+(g.destination.isEmpty()?"查看诊断":g.canReset?"选择节点或恢复自动":"重选节点"));
            dialogs.choose("选择需要处理的组",labels,-1,i->repair(affected.get(i)));return;
        }
        for(ConnectionView.Affected group:affected){
            if(requested!=null&&(!requested.owner.equals(group.owner)||!requested.name.equals(group.name)))continue;
            if(group.destination.isEmpty())dialogs.diagnostics();else jump(group.destination,"");
            return;
        }
        notice("该组已更新，请检查最新选择");
    }
    void jump(String target,String member){
        remember();nav.jump(page,target,member);page=1;render(false);
    }
    Runnable power(ConnectionView access){
        long version=app.ticket();String owner=app.state.activeId;
        Tunnel service=app.service;
        return ()->{
            if(version!=app.ticket()||!owner.equals(app.state.activeId))return;
            ConnectionView now=ConnectionView.read(app);
            if(now.action!=access.action){
                // A held stop remains a stop during a network restart on
                // this exact VPN lease. It never becomes a new start.
                if(service==null||service!=app.service||!stops(access.action)||!stops(now.action))return;
            }
            connect();
        };
    }
    private static boolean stops(ConnectionView.Action action){
        return action==ConnectionView.Action.CANCEL||action==ConnectionView.Action.STOP;
    }
    void connect(){
        ConnectionView view=ConnectionView.read(app);
        Tunnel service=app.service;
        switch(view.action){
            case MANAGE:dialogs.recovery();return;
            case CANCEL:
            case STOP:
                if(service!=null){if(service.alwaysOn()||service.blocked())dialogs.recovery();else service.requestStop();}
                else app.cancelStart(app.ticket());
                return;
            case ADD:dialogs.addProfile(0);return;
            case WAIT:if(app.failed)dialogs.diagnostics();else notice(view.scope);return;
            default:break;
        }
        long ticket=app.beginStart();if(ticket==0)return;
        try{
            Intent prompt=android.net.VpnService.prepare(this);
            if(prompt!=null){vpnRequest=ticket;app.authorize(ticket,true);startActivityForResult(prompt,requestCode(ticket));}
            else launchTunnel(ticket);
        }catch(Exception e){app.cancelStart(ticket);app.attention.show(Attention.Source.VPN,"系统未提供 VPN 授权，请检查设备兼容性或系统限制");}
    }
    // A denial from an older Android permission dialog may arrive after
    // the tile has cancelled its operation and the user has tapped again.
    static int requestCode(long token){return 1024+(int)(token&0x7fff);}
    void launchTunnel(long ticket){
        if(!app.validStart(ticket))return;
        app.authorize(ticket,false);
        try{
            startForegroundService(Tunnel.connect(this,ticket));
        }catch(Exception e){app.cancelStart(ticket);app.attention.show(Attention.Source.VPN,"无法启动 VPN 服务，请检查系统权限");return;}
        if(Build.VERSION.SDK_INT>=33&&checkSelfPermission(android.Manifest.permission.POST_NOTIFICATIONS)!=PackageManager.PERMISSION_GRANTED
            &&!getPreferences(MODE_PRIVATE).getBoolean("notification",false)){
            getPreferences(MODE_PRIVATE).edit().putBoolean("notification",true).apply();
            try{requestPermissions(new String[]{android.Manifest.permission.POST_NOTIFICATIONS},11);}
            catch(RuntimeException unavailable){notice("请在系统设置中管理通知权限");}
        }
    }
    void pick(){
        if(dialogs.editor==null)dialogs.addProfile(2);
        if(dialogs.editor!=null)dialogs.editor.pick();
    }
    @Override protected void onActivityResult(int request,int result,Intent data){
        super.onActivityResult(request,result,data);
        if(vpnRequest!=0&&request==requestCode(vpnRequest)){
            long ticket=vpnRequest;vpnRequest=0;
            if(result==RESULT_OK)launchTunnel(ticket);
            else if(app.validStart(ticket)){app.cancelStart(ticket);app.attention.show(Attention.Source.VPN,"未授权 VPN，网络未变更");}
        }
        if(memory.add!=null&&memory.add.picking&&request==memory.add.pickerCode)
            ImportEditor.document(this,!app.covered&&result==RESULT_OK&&data!=null?data.getData():null);
        if(request==14)continueInstall();
    }
    private LinearLayout brand(){
        LinearLayout brand=ui.row();ui.add(brand,ui.mark(),34,34);ui.gap(brand,9);
        ui.add(brand,ui.heading("OneClash",22,ui.ink),WRAP,WRAP);return brand;
    }
    private LinearLayout navigation(){
        LinearLayout nav=ui.box(!wide);nav.setBackgroundColor(ui.card);nav.setGravity(Gravity.CENTER_VERTICAL);
        boolean expanded=layout.rail==192;
        boolean shortRail=wide&&getResources().getConfiguration().screenHeightDp<430;
        if(expanded){
            ui.pad(nav,15,shortRail?4:22,15,shortRail?4:16);ui.put(nav,brand(),0);ui.space(nav,shortRail?4:32);
        }else if(wide){
            ui.pad(nav,4,shortRail?4:16,4,shortRail?4:8);ui.add(nav,ui.mark(),MATCH,36);
            if(!shortRail)ui.space(nav,16);
        }
        else ui.pad(nav,4,4,4,4);
        for(int i=0;i<labels.length;i++){
            final int pos=i;
            boolean yes=i==page;
            int tint=yes?ui.accent:ui.sub;
            LinearLayout item=ui.box(expanded);
            item.setGravity(Gravity.CENTER);
            if(expanded){
                item.setGravity(Gravity.CENTER_VERTICAL);ui.pad(item,16,0,6,0);
                if(yes)item.setBackground(new InkPaper(ui,InkPaper.NAV));
                ui.add(item,ui.sticker(icons[i]),25,25);ui.gap(item,12);
                ui.add(item,ui.controlText(titles[i],15,tint,yes),WRAP,WRAP);
                if(yes){ui.stretch(item,new Space(this),1);ui.add(item,ui.sticker("spark"),15,15);ui.gap(item,4);}
                ui.add(nav,item,MATCH,48,0,6);
            }else{
                FrameLayout icon=ui.round(new FrameLayout(this),yes?ui.mint:Color.TRANSPARENT,15,0);
                if(yes)icon.setBackground(new InkPaper(ui,InkPaper.NAV));
                icon.addView(ui.sticker(icons[i]),new FrameLayout.LayoutParams(ui.dp(24),ui.dp(24),Gravity.CENTER));
                ui.add(item,icon,48,28);ui.add(item,ui.controlText(labels[i],12,tint,yes),WRAP,WRAP);
                if(wide)ui.add(nav,item,MATCH,WRAP,0,shortRail?3:10);else ui.stretch(nav,item,MATCH);
                item.setMinimumHeight(ui.dp(52));
            }
            item.setSelected(yes);ui.click(item,()->go(pos),labels[i]);
        }
        if(expanded){
            ui.add(nav,new Space(this),MATCH,0,1,0);ui.divider(nav);ui.space(nav,14);
            ui.put(nav,ui.label(app.online()?"●   Mihomo 运行中":"○   Mihomo 待机",13,app.online()?ui.accent:ui.muted,false),0);
        }
        return nav;
    }
    String measurementText(){
        if(app.total==0)return "读取集合中";
        return "测速 "+app.tested+" / "+app.total+(app.benchmarkProgress.isEmpty()?"":" · "+app.benchmarkProgress);
    }
    boolean smallTitle(){return bodyWidth<310||getResources().getConfiguration().fontScale>1.3f;}
    private LinearLayout header(){
        LinearLayout top=ui.row();ui.pad(top,wide?24:18,0,wide?18:12,0);
        if(!wide&&page==0)ui.add(top,brand(),WRAP,WRAP);
        else {
            TextView title=ui.heading(titles[page],wide?22:21,ui.ink);
            title.setBackground(new InkPaper(ui,InkPaper.MARK));ui.add(top,title,WRAP,WRAP);
        }
        ui.stretch(top,new Space(this),1);
        if(page==0){
            if(!smallTitle()){
                FrameLayout shield=new FrameLayout(this);
                shield.addView(ui.symbol("privacy",ui.sub),new FrameLayout.LayoutParams(ui.dp(21),ui.dp(21),Gravity.CENTER));
                shield.setTag("privacy.enter");
                ui.add(top,ui.click(shield,()->FeedbackScreen.enter(this),"开启临时遮罩"),48,48);
            }
            FrameLayout theme=new FrameLayout(this);
            theme.addView(ui.symbol(ui.dark?"sun":"moon",ui.sub),new FrameLayout.LayoutParams(ui.dp(21),ui.dp(21),Gravity.CENTER));
            String[] values={"system","light","dark"};
            java.util.List<String> labels=java.util.Arrays.asList("跟随系统","浅色","深色");
            int selected=Math.max(0,java.util.Arrays.asList(values).indexOf(app.state.theme));
            String tip="主题 · "+labels.get(selected);
            theme.setTag("home.theme");theme.setTooltipText(tip);
            ui.add(top,ui.click(theme,()->dialogs.choose("主题",labels,selected,i->{
                if(!values[i].equals(app.state.theme))setPrefs(values[i],app.state.test);
            }),tip),48,48);
        }else if(page==2&&app.state.active()!=null)ui.add(top,ui.button("添加订阅",true,"add",()->dialogs.addProfile(0)),WRAP,40);
        else if(page==3&&app.state.active()!=null)ui.add(top,ui.button("添加规则",true,"add",()->dialogs.rule(pages.ruleOwner(),-1)),WRAP,40);
        else if(page==4)ui.add(top,ui.chip("v"+version(this),ui.accent,ui.mint),WRAP,WRAP);
        else if(page==1&&app.state.active()!=null){
            if(!smallTitle()&&!app.testing){
                ui.add(top,ui.button("更多测速",false,()->{if(pages.nodes!=null)pages.nodes.measurements();}),WRAP,48);
                ui.gap(top,8);
            }
            boolean active=app.testing;
            long launch=app.measurementNumber;
            Runnable command=active?app.stopAction():()->{
                if(launch==app.measurementNumber&&!app.testing&&pages.nodes!=null)pages.nodes.batch();
            };
            TextView start=ui.button(active?app.stopLabel():"测延迟",!active,command);
            start.setTag("nodes.test");ui.add(top,start,WRAP,48);
        }
        return top;
    }
    void setPrefs(String theme,String test){app.task(!theme.equals(app.state.theme)?"theme":"test-url","正在保存设置",()->app.prefs(theme,test),"");}
    void render(boolean keep){
        if(isFinishing()||isDestroyed())return;
        if(keep)remember();
        nav.bind(app);updateBack();
        int y=nav.profile.scroll[page];
        ui=new Design(this,app.state.theme);
        if(dialogs==null)dialogs=new Dialogs(this);
        TextView sample=ui.label("设置",13,ui.ink,true);
        int label=(int)Math.ceil(sample.getPaint().measureText("设置")/ui.density);
        layout=new LayoutPlan(width,label,getResources().getConfiguration().fontScale);
        wide=layout.rail>0;
        int margin=layout.margin;
        bodyWidth=layout.body;
        split=layout.split;
        if(Build.VERSION.SDK_INT>=30){
            int flags=WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS|WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS;
            getWindow().getInsetsController().setSystemBarsAppearance(ui.dark?0:flags,flags);
        }else getWindow().getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN|View.SYSTEM_UI_FLAG_LAYOUT_STABLE|
            (ui.dark?0:View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR|View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR));
        if(Build.VERSION.SDK_INT<30)getWindow().setNavigationBarColor(ui.card);
        root.removeAllViews();root.setBackgroundColor(ui.bg);
        if(app.covered){
            pages=null;progress=testStatus=downloadInfo=null;
            feedback=new FeedbackScreen(this);feedback.show();announceResult();return;
        }
        feedback=null;
        LinearLayout outer=ui.box(wide);root.addView(outer,new FrameLayout.LayoutParams(MATCH,MATCH));
        if(wide){
            ScrollView rail=new ScrollView(this);rail.setFillViewport(true);rail.setVerticalScrollBarEnabled(false);
            rail.addView(navigation(),new FrameLayout.LayoutParams(MATCH,WRAP));
            ui.add(outer,rail,layout.rail,MATCH);
        }
        LinearLayout content=ui.col();
        if(wide)ui.stretch(outer,content,MATCH);else ui.add(outer,content,MATCH,0,1,0);
        LinearLayout barTitle=header();barTitle.setMinimumHeight(ui.dp(wide?72:64));
        ui.put(content,barTitle,0);
        updateBar(content,margin);
        testStatus=null;
        if(app.testing){
            LinearLayout tools=ui.row();ui.pad(tools,margin,0,margin,6);
            testStatus=ui.stretch(tools,ui.body(measurementText(),ui.accent),WRAP);
            if(page!=1)ui.add(tools,ui.button(app.stopLabel(),false,app.stopAction()),WRAP,48);
            ui.put(content,tools,0);
        }
        if(page==2)ProfileScreen.pin(this,content);
        if(page==3)Pages.ruleHeader(this,content);
        scroll=new ScrollView(this);scroll.setVerticalScrollBarEnabled(false);scroll.setClipToPadding(false);
        ui.add(content,scroll,MATCH,0,1,0);
        scroll.setOnScrollChangeListener((v,x,yNow,oldX,oldY)->{
            if(v==scroll&&pages!=null&&pages.nodes!=null)pages.nodes.tick();
        });
        LinearLayout panel=ui.col();ui.pad(panel,margin,0,margin,16);
        scroll.addView(panel,new FrameLayout.LayoutParams(MATCH,WRAP));
        pages=new Pages(this,panel);progress=null;
        if(!app.working.isEmpty()){
            progress=ui.chip(app.working,ui.accent,ui.mint);
            ui.add(panel,progress,MATCH,34);ui.space(panel,10);
        }
        app.attention.add(this,panel);
        UsagePanel.reminder(this,panel);
        if(!app.failed)pages.show();
        if(!wide){ui.divider(outer);ui.add(outer,navigation(),MATCH,getResources().getConfiguration().fontScale>1.4?78:66);}
        ScrollView current=scroll;
        current.post(()->{if(scroll==current&&!pages.restore()&&y>0)current.scrollTo(0,y);});
        tick();
        if(dialogs.editor!=null)dialogs.editor.refresh();
        if(dialogs.form!=null)dialogs.form.refresh();
        announceResult();
    }
}
