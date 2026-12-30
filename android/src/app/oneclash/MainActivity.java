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
    OneClash app;
    Design ui;
    Bitmap art;
    Pages pages;
    Dialogs dialogs;
    FrameLayout root;
    ScrollView scroll;
    boolean wide,split;
    int page=0,width,bodyWidth;
    final String[] labels={"概览","节点","订阅","规则","设置"};
    final String[] icons={"headset","globe","bow","score","mixer"};
    final String[] titles={"概览","代理节点","订阅管理","规则","设置"};
    final String[] modes={"rule","global","direct"};
    final String[] modeLabels={"规则","全局","直连"};
    String group="",filter="",owner="",rulesFilter="";
    int offset,ruleOffset;
    boolean starred;
    private long vpnRequest;
    private String requestedHash="";
    private Updates.Pending requestedPackage;
    private boolean resumed;
    TextView progress;
    private boolean foreground;
    @Override protected void onCreate(Bundle saved){
        super.onCreate(saved);
        app=(OneClash)getApplication();
        art=BitmapFactory.decodeResource(getResources(),R.drawable.breeze);
        root=new FrameLayout(this);
        if(saved!=null){
            vpnRequest=saved.getLong("vpnRequest");
            page=saved.getInt("page",0);owner=saved.getString("owner","");group=saved.getString("group","");
            filter=saved.getString("filter","");starred=saved.getBoolean("starred");requestedHash=saved.getString("installHash","");
        }
        Window w=getWindow();
        if(Build.VERSION.SDK_INT>=30)w.setDecorFitsSystemWindows(false);
        else w.getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN|View.SYSTEM_UI_FLAG_LAYOUT_STABLE);
        w.setStatusBarColor(Color.TRANSPARENT);w.setNavigationBarColor(Color.TRANSPARENT);
        root.setOnApplyWindowInsetsListener((v,i)->{
            if(Build.VERSION.SDK_INT>=30){
                Insets a=i.getInsets(WindowInsets.Type.systemBars()|WindowInsets.Type.displayCutout()|WindowInsets.Type.ime());
                v.setPadding(a.left,a.top,a.right,a.bottom);
            }else v.setPadding(i.getSystemWindowInsetLeft(),i.getSystemWindowInsetTop(),i.getSystemWindowInsetRight(),0);
            return i;
        });
        setContentView(root);
        root.addOnLayoutChangeListener((v,l,t,r,b,ol,ot,or,ob)->{
            int value=Math.round((r-l-v.getPaddingLeft()-v.getPaddingRight())/getResources().getDisplayMetrics().density);
            if(value>0&&width!=value){width=value;root.post(()->render(false));}
        });
        width=getResources().getConfiguration().screenWidthDp;
        render(false);
        if(saved==null)incoming(getIntent());
    }
    @Override protected void onNewIntent(Intent intent){super.onNewIntent(intent);incoming(intent);}
    void incoming(Intent intent){
        if(intent==null||!Intent.ACTION_VIEW.equals(intent.getAction()))return;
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
                dialogs.confirm("导入订阅","来自 "+target.getProtocol()+"://"+target.getAuthority()+"\n\n仅在信任这个来源时继续。已有相同订阅将更新，正在使用的其他订阅不会自动切换。","确认导入",()->{
                    for(Profile p:app.state.profiles)if(link.equals(p.url)){
                        app.subscriptions.refresh(p.id);return;
                    }
                    app.remote("正在导入并校验配置",()->app.add(name,link,"",app.service==null,6),"订阅已导入");
                });
            });
        }catch(Exception e){root.post(()->notice("导入链接无效，请从订阅页重新复制"));}
    }
    @Override protected void onSaveInstanceState(Bundle data){
        super.onSaveInstanceState(data);data.putLong("vpnRequest",vpnRequest);data.putInt("page",page);data.putString("owner",owner);data.putString("group",group);
        data.putString("filter",filter);data.putBoolean("starred",starred);data.putString("installHash",requestedHash);
    }
    @Override protected void onStart(){
        super.onStart();foreground=true;app.screen=this;render(true);app.foreground();
        app.subscriptions.due(new Request(),()->{});
    }
    @Override protected void onPostResume(){
        super.onPostResume();resumed=true;continueInstall();
    }
    @Override protected void onPause(){resumed=false;super.onPause();}
    @Override protected void onStop(){
        foreground=false;if(app.screen==this)app.screen=null;super.onStop();
    }
    @Override protected void onDestroy(){
        if(dialogs!=null)dialogs.dismiss();super.onDestroy();
    }
    @Override public void onBackPressed(){
        if(page==1&&(!filter.isEmpty()||starred)){filter="";starred=false;offset=0;render(false);}
        else if(page!=0)go(0);
        else super.onBackPressed();
    }
    @Override public void changed(){if(foreground){render(true);continueInstall();}}
    private TextView downloadInfo;
    @Override public void tick(){
        if(!foreground)return;
        if(progress!=null)progress.setText(app.working);
        if(downloadInfo!=null)downloadInfo.setText(app.downloadStatus());
        if(pages!=null)pages.tick();
    }
    @Override public void notice(String message){
        if(foreground)Toast.makeText(this,message,Toast.LENGTH_SHORT).show();
    }
    @Override public void checked(Updates.Release release){
        if(!foreground||app.offer!=release||app.download!=null||app.installing)return;
        if(page!=4||dialogs.visible!=null&&dialogs.visible.isShowing()){
            notice("发现 OneClash "+release.version+"，可在设置中查看");return;
        }
        Updates.Pending local=app.pending;
        if(release.matches(local)){
            ready(local);return;
        }
        dialogs.confirm("发现 OneClash "+release.version,release.notes+"\n\n签名已验证 · "+size(release.size),"下载更新",()->{
            app.getUpdate(release);
        });
    }
    @Override public void ready(Updates.Pending update){
        if(!foreground||app.pending!=update)return;
        if(page!=4||dialogs.visible!=null&&dialogs.visible.isShowing()){notice("更新包已就绪，可在设置中继续安装");return;}
        String tip=getPackageManager().canRequestPackageInstalls()?"":"首次授权安装时，部分系统会重启应用，返回设置可继续安装。";
        dialogs.confirm("更新包已就绪","OneClash "+update.release.version+" 已通过文件、版本与签名校验。"+tip+
            "安装会暂时断开 VPN，系统会再次请你确认。","继续安装",()->install(update));
    }
    private void install(Updates.Pending update){
        if(app.pending!=update||app.download!=null||app.installing){notice("更新状态已改变，请返回设置查看");return;}
        if(!getPackageManager().canRequestPackageInstalls()){
            try{
                requestedPackage=update;requestedHash=update.release.hash;
                startActivityForResult(new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,Uri.parse("package:"+getPackageName())),14);
            }catch(Exception e){requestedHash="";requestedPackage=null;notice("请在系统设置中允许 OneClash 安装更新");}
            return;
        }
        app.installUpdate(update);
    }
    private void continueInstall(){
        // The permission change can restart our process on Android 11.
        // Await local verification and the foreground before using the result.
        if(!resumed||requestedHash.isEmpty()||app.restoring||app.loading)return;
        Updates.Pending original=requestedPackage,update=app.pending;
        String hash=requestedHash;requestedHash="";requestedPackage=null;
        if(!getPackageManager().canRequestPackageInstalls()){notice("未授权安装，已保留下载的更新");return;}
        if(update==null||!hash.equals(update.release.hash)){notice("请重新检查软件更新");return;}
        if(original!=update||page!=4||app.download!=null||dialogs.visible!=null&&dialogs.visible.isShowing()){
            ready(update);return;
        }
        app.installUpdate(update);
    }
    void go(int area){
        if(page!=area){filter="";rulesFilter="";offset=ruleOffset=0;starred=false;group="";owner="";}
        page=area;render(false);
    }
    void rulesFor(String id){page=3;owner=id;rulesFilter="";ruleOffset=0;render(false);}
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
        page=1;filter="";starred=false;group=target;offset=0;render(false);
    }
    Runnable power(ConnectionView access){
        long version=app.ticket();String owner=app.state.activeId;
        return ()->{
            if(version!=app.ticket()||!owner.equals(app.state.activeId)||ConnectionView.read(app).action!=access.action)return;
            connect();
        };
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
        }catch(Exception e){app.cancelStart(ticket);notice("系统未提供 VPN 授权，请检查设备兼容性或系统限制");}
    }
    // A denial from an older Android permission dialog may arrive after
    // the tile has cancelled its operation and the user has tapped again.
    static int requestCode(long token){return 1024+(int)(token&0x7fff);}
    void launchTunnel(long ticket){
        if(!app.validStart(ticket))return;
        app.authorize(ticket,false);
        try{
            startForegroundService(Tunnel.connect(this,ticket));
        }catch(Exception e){app.cancelStart(ticket);notice("无法启动 VPN 服务，请检查系统权限");return;}
        if(Build.VERSION.SDK_INT>=33&&checkSelfPermission(android.Manifest.permission.POST_NOTIFICATIONS)!=PackageManager.PERMISSION_GRANTED
            &&!getPreferences(MODE_PRIVATE).getBoolean("notification",false)){
            getPreferences(MODE_PRIVATE).edit().putBoolean("notification",true).apply();
            try{requestPermissions(new String[]{android.Manifest.permission.POST_NOTIFICATIONS},11);}
            catch(RuntimeException unavailable){notice("请在系统设置中管理通知权限");}
        }
    }
    void pick(){
        try{
            Intent i=new Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*");
            startActivityForResult(i,12);
        }catch(Exception e){notice("无法打开文件选择器，请粘贴配置");}
    }
    @Override protected void onActivityResult(int request,int result,Intent data){
        super.onActivityResult(request,result,data);
        if(vpnRequest!=0&&request==requestCode(vpnRequest)){
            long ticket=vpnRequest;vpnRequest=0;
            if(result==RESULT_OK)launchTunnel(ticket);
            else if(app.validStart(ticket)){app.cancelStart(ticket);notice("未授权 VPN，网络未变更");}
        }
        if(request==12&&result==RESULT_OK&&data!=null&&data.getData()!=null){
            Uri uri=data.getData();
            if(!"content".equals(uri.getScheme())){notice("请选择本机文档");return;}
            app.remote("正在读取文件",()->{
                String body=text(read(getContentResolver().openInputStream(uri),MAX_CONFIG));
                app.main.post(()->{if(!isFinishing()&&!isDestroyed())dialogs.importForm(false,body);});
            },"");
        }
        if(request==14)continueInstall();
    }
    private LinearLayout brand(){
        LinearLayout brand=ui.row();ui.add(brand,ui.mark(),34,34);ui.gap(brand,9);
        ui.add(brand,ui.label("OneClash",21,ui.ink,true),WRAP,WRAP);return brand;
    }
    private LinearLayout navigation(){
        LinearLayout nav=ui.box(!wide);nav.setBackgroundColor(ui.card);nav.setGravity(Gravity.CENTER_VERTICAL);
        if(wide){
            ui.pad(nav,15,22,15,16);ui.put(nav,brand(),0);ui.space(nav,32);
        }else ui.pad(nav,6,6,6,7);
        for(int i=0;i<labels.length;i++){
            final int pos=i;
            boolean yes=i==page;
            int tint=yes?ui.accent:ui.sub;
            LinearLayout item=ui.box(wide);
            item.setGravity(Gravity.CENTER);
            if(wide){
                item.setGravity(Gravity.CENTER_VERTICAL);ui.pad(item,16,0,6,0);
                if(yes)item.setBackground(new InkPaper(ui,InkPaper.NAV));
                ui.add(item,ui.symbol(icons[i],tint),25,25);ui.gap(item,12);
                ui.add(item,ui.label(titles[i],15,tint,yes),WRAP,WRAP);
                if(yes){ui.stretch(item,new Space(this),1);ui.add(item,ui.symbol("spark",tint),15,15);ui.gap(item,4);}
                ui.add(nav,item,MATCH,48,0,6);
            }else{
                FrameLayout icon=ui.round(new FrameLayout(this),yes?ui.mint:Color.TRANSPARENT,15,0);
                if(yes)icon.setBackground(new InkPaper(ui,InkPaper.NAV));
                icon.addView(ui.symbol(icons[i],tint),new FrameLayout.LayoutParams(ui.dp(24),ui.dp(24),Gravity.CENTER));
                ui.add(item,icon,52,29);ui.add(item,ui.label(labels[i],11.5f,tint,yes),WRAP,20);ui.stretch(nav,item,54);
            }
            item.setSelected(yes);ui.click(item,()->go(pos),labels[i]);
        }
        if(wide){
            ui.add(nav,new Space(this),MATCH,0,1,0);ui.divider(nav);ui.space(nav,14);
            ui.put(nav,ui.label(app.online()?"●   Mihomo 运行中":"○   Mihomo 待机",13,app.online()?ui.accent:ui.muted,false),0);
        }
        return nav;
    }
    private LinearLayout header(){
        LinearLayout top=ui.row();ui.pad(top,wide?24:18,0,wide?18:12,0);
        if(!wide&&page==0)ui.add(top,brand(),WRAP,WRAP);
        else {
            TextView title=ui.label(titles[page],wide?22:21,ui.ink,true);
            title.setBackground(new InkPaper(ui,InkPaper.MARK));ui.add(top,title,WRAP,WRAP);
            ui.gap(top,7);ui.add(top,ui.symbol("spark",ui.accent),17,17);
        }
        ui.stretch(top,new Space(this),1);
        if(page==0){
            FrameLayout button=new FrameLayout(this);
            button.addView(ui.symbol("mic",ui.sub),new FrameLayout.LayoutParams(ui.dp(23),ui.dp(23),Gravity.CENTER));
            ui.add(top,ui.click(button,dialogs::flows,"活动连接"),42,42);
            FrameLayout theme=new FrameLayout(this);
            theme.addView(ui.symbol(ui.dark?"sun":"moon",ui.sub),new FrameLayout.LayoutParams(ui.dp(21),ui.dp(21),Gravity.CENTER));
            ui.add(top,ui.click(theme,()->setPrefs(ui.dark?"light":"dark",app.state.test),"切换明暗主题"),42,42);
        }else if(page==2)ui.add(top,ui.button("＋ 添加订阅",true,()->dialogs.addProfile(0)),WRAP,40);
        else if(page==3&&app.state.active()!=null)ui.add(top,ui.button("＋ 添加规则",true,()->dialogs.rule(pages.ruleOwner(),-1)),WRAP,40);
        else if(page==4)ui.add(top,ui.chip("v"+version(this),ui.accent,ui.mint),WRAP,WRAP);
        else if(page==1&&app.state.active()!=null)ui.add(top,ui.button(app.testing?"停止测速":"批量测速",!app.testing,()->pages.batch()),WRAP,40);
        return top;
    }
    void setPrefs(String theme,String test){app.task("正在保存设置",()->app.prefs(theme,test),"");}
    void render(boolean keep){
        if(isFinishing()||isDestroyed())return;
        int y=keep&&scroll!=null?scroll.getScrollY():0;
        ui=new Design(this,app.state.theme);
        if(dialogs==null)dialogs=new Dialogs(this);
        wide=width>=760;
        int margin=wide?24:width<360?12:16;
        bodyWidth=width-(wide?192:0)-margin*2;
        split=bodyWidth>=640;
        if(Build.VERSION.SDK_INT>=30){
            int flags=WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS|WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS;
            getWindow().getInsetsController().setSystemBarsAppearance(ui.dark?0:flags,flags);
        }else getWindow().getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN|View.SYSTEM_UI_FLAG_LAYOUT_STABLE|
            (ui.dark?0:View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR|View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR));
        if(Build.VERSION.SDK_INT<30)getWindow().setNavigationBarColor(ui.card);
        root.removeAllViews();root.setBackgroundColor(ui.bg);
        LinearLayout outer=ui.box(wide);root.addView(outer,new FrameLayout.LayoutParams(MATCH,MATCH));
        if(wide)ui.add(outer,navigation(),192,MATCH);
        LinearLayout content=ui.col();
        if(wide)ui.stretch(outer,content,MATCH);else ui.add(outer,content,MATCH,0,1,0);
        ui.add(content,header(),MATCH,wide?73:65);
        // Keep the cancel action reachable even with Settings scrolled to the bottom.
        Util.Request transfer=app.download;
        Updates.Pending update=app.pending;
        Updates.Release offer=app.offer;
        downloadInfo=null;
        if(transfer!=null){
            LinearLayout bar=ui.col();ui.pad(bar,margin,0,margin,10);
            downloadInfo=ui.chip(app.downloadStatus(),ui.accent,ui.mint);
            ui.add(bar,ui.click(downloadInfo,()->app.stopUpdate(transfer),app.checkingUpdate?"取消检查更新":"取消下载更新"),MATCH,40);
            ui.put(content,bar,0);
        }else if(page==4&&offer!=null&&!app.installing&&!offer.matches(update)){
            LinearLayout bar=ui.col();ui.pad(bar,margin,0,margin,10);
            TextView view=ui.chip("发现新版  "+offer.version+"    ·    查看更新",ui.accent,ui.mint);
            ui.add(bar,ui.click(view,()->checked(offer),"查看更新"),MATCH,40);
            ui.put(content,bar,0);
        }else if(page==4&&update!=null&&!app.installing&&update.file.isFile()){
            LinearLayout bar=ui.col();ui.pad(bar,margin,0,margin,10);
            TextView resume=ui.chip("安装已下载的更新    ·    "+update.release.version,ui.accent,ui.mint);
            ui.add(bar,ui.click(resume,()->ready(update),"安装已下载的更新"),MATCH,40);
            ui.put(content,bar,0);
        }
        if(page!=1&&app.testing){
            LinearLayout tools=ui.col();ui.pad(tools,margin,0,margin,10);
            ui.add(tools,ui.button("停止测速",false,app::cancelMeasurements),MATCH,42);
            ui.put(content,tools,0);
        }
        scroll=new ScrollView(this);scroll.setVerticalScrollBarEnabled(false);scroll.setClipToPadding(false);scroll.setFillViewport(true);
        ui.add(content,scroll,MATCH,0,1,0);
        LinearLayout panel=ui.col();ui.pad(panel,margin,0,margin,16);
        scroll.addView(panel,new FrameLayout.LayoutParams(MATCH,WRAP));
        pages=new Pages(this,panel);progress=null;
        if(!app.working.isEmpty()){
            progress=ui.chip(app.working,ui.accent,ui.mint);
            ui.add(panel,progress,MATCH,34);ui.space(panel,10);
        }
        if(!app.error.isEmpty()){
            TextView error=ui.round(ui.body(app.error,ui.bad),ui.card,12,ui.line);ui.pad(error,12,9,12,9);
            ui.put(panel,ui.click(error,()->{app.error="";render(true);},"关闭提示"),0);ui.space(panel,10);
        }
        if(!app.failed)pages.show();
        if(!wide){ui.divider(outer);ui.add(outer,navigation(),MATCH,67);}
        ScrollView current=scroll;
        if(y>0)current.post(()->{if(scroll==current)current.scrollTo(0,y);});
        tick();
    }
}
