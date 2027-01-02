package app.oneclash;

import android.widget.EditText;
import android.content.*;
import android.content.pm.*;
import android.net.Uri;
import java.util.*;
import static app.oneclash.Util.*;

final class CoreUpdates {
    private static final int ALLOW_SOURCE=314;
    private final MainActivity a;
    CoreUpdates(MainActivity activity){a=activity;}
    private boolean visible(){return !a.isFinishing()&&!a.isDestroyed()&&a.app.screen==a&&!a.app.covered;}
    void list(){list(a.app.state.active());}
    void list(Profile profile){
        if(CoreInstall.pending(a))return;
        new Thread(()->{
            Map<String,String> installed=new LinkedHashMap<>();
            for(String slot:CoreLink.SLOTS){
                try{
                    if(!CoreLink.present(a,slot))continue;
                    String pin=CoreLink.pin(a,slot);
                    if(!slot.equals(CoreLink.slotFor(a,pin)))throw new SecurityException();
                    installed.put(slot,CoreLink.verified(a,pin).build);
                }catch(Exception failure){installed.put(slot,"");}
            }
            a.runOnUiThread(()->{if(visible())show(profile,installed);});
        },"OneClash-official-versions").start();
    }
    private void show(Profile profile,Map<String,String> installed){
        if(profile!=null&&a.app.state.profile(profile.id)!=profile){a.notice("配置已变化，请重新检查");return;}
        Engine live=a.app.connected;
        String planned=profile==null?"尚未选择订阅":profile.review?"旧记录待确认":"内置版 "+CORE;
        if(profile!=null&&profile.updated()){
            planned="原版本已变化，请重新选择";
            for(String s:installed.keySet())if(profile.runtime.equals(CoreLink.pin(a,s))&&!installed.get(s).isEmpty())planned=installed.get(s);
        }
        List<String> rows=new ArrayList<>();
        rows.add("当前运行 · "+(live==null?"未连接":a.app.online()&&live.alive()?live.identity():"正在切换"));
        rows.add("下次使用 · "+planned);
        rows.add("检查官方更新 · MetaCubeX");
        rows.add("指定官方版本");
        rows.add("使用内置官方版 · "+CORE);
        int selected=profile!=null&&!profile.updated()&&!profile.review?4:-1;
        List<String> slots=new ArrayList<>(installed.keySet());
        for(String slot:slots){
            if(profile!=null&&profile.runtime.equals(CoreLink.pin(a,slot))&&!installed.get(slot).isEmpty())selected=rows.size();
            rows.add("本地 "+slot.toUpperCase(Locale.ROOT)+" · "+(installed.get(slot).isEmpty()?"无法核验":installed.get(slot)));
        }
        a.dialogs.choose("Mihomo 内核更新",rows,selected,i->{
            if(i<2){
                String subject=profile==null?"未选择订阅":profile.title;
                a.dialogs.text("版本说明",subject+"\n"+rows.get(0)+"\n"+rows.get(1)+"\n上次运行 · "+previous(a)+
                    "\n\n只使用 MetaCubeX 官方正式版。每份订阅分别选择内核，下载不会改变当前连接。可保留三个下载版本，随时切回内置版。");
            }else if(i==2)check(null);
            else if(i==3){
                EditText input=a.ui.input("例如 "+CORE,"",false);
                a.dialogs.dialog("指定官方版本",input,"检查版本",()->{
                    String tag=input.getText().toString().trim();
                    if(!tag.startsWith("v"))tag="v"+tag;
                    if(!CoreInstall.validTag(tag)){input.setError("请输入三段式版本号");return;}
                    a.dialogs.dismiss();check(tag);
                });
            }else if(i==4)builtin(profile);
            else{
                String slot=slots.get(i-5),tag=installed.get(slot),pin=CoreLink.pin(a,slot);
                if(tag.isEmpty()){
                    a.dialogs.text("无法使用","安装身份或文件与官方记录不符，请在系统设置里检查 Mihomo · OneClash "+
                        slot.toUpperCase(Locale.ROOT)+"，移除后再从官方重新下载。");return;
                }
                a.dialogs.choose(tag,Arrays.asList("核验并使用此版本","查看官方摘要","移除未使用版本"),-1,n->{
                    if(n==0)switchTo(profile,pin,"官方版 "+tag);
                    else if(n==1)a.dialogs.text(tag,"MetaCubeX / mihomo\n\nGZip · SHA-256\n"+
                        CoreLink.store(a).getString(slot+".archive","")+"\n\n内核 · SHA-256\n"+pin.substring(2));
                    else remove(slot,pin);
                });
            }
        });
    }
    private void remove(String slot,String pin){
        for(Profile p:a.app.state.profiles)if(p.runtime.equals(pin)){a.notice("仍有订阅选用此版本，请先切换");return;}
        if(CoreInstall.busy(a)||CoreInstall.replacing(a)||a.app.connected!=null&&a.app.connected.runtime.equals(pin)){
            a.notice("当前版本正在使用，请稍后再试");return;
        }
        try{a.startActivity(new Intent(Intent.ACTION_DELETE,Uri.parse("package:"+CoreLink.packageName(a,slot))));}
        catch(RuntimeException error){a.notice("请在系统设置中移除该版本");}
    }
    private void check(String tag){
        CoreInstall.Transfer work=CoreInstall.begin(a.app,"正在检查 MetaCubeX 官方版本");if(work==null)return;
        new Thread(()->{
            try{
                CoreInstall.Offer offer=CoreInstall.discover(tag,work.call);
                boolean bundled=offer.bind(a),local=false;
                for(String slot:CoreLink.SLOTS)if(offer.hash.equals(CoreLink.store(a).getString(slot+".archive",""))&&CoreLink.present(a,slot)){
                    CoreLink.verified(a,CoreLink.pin(a,slot));local=true;
                }
                String existing=bundled?"与内置官方版一致":local?"此官方版本已安装":"";
                work.call.check();
                a.runOnUiThread(()->{
                    if(!visible()||work.call.stopped())return;
                    String heading=(tag==null?"官方最新 · ":"官方版本 · ")+offer.tag;
                    String detail="MetaCubeX / mihomo\n"+offer.asset+" · "+size(offer.bytes);
                    if(!existing.isEmpty()){a.dialogs.text(heading,detail+"\n\n"+existing+"，可在本地列表中选择。");return;}
                    a.dialogs.confirm(heading,detail+"\n\n从 GitHub 官方发布页下载并核对 SHA-256。本机会把原版文件装入无权限的安装包，由系统确认。安装后请手动切换。",
                        a.canInstall()?"下载并安装":"前往授权",()->{
                            if(a.canInstall())CoreInstall.download(a,offer);
                            else authorize(offer.tag);
                        });
                });
            }catch(Exception e){if(!work.call.stopped())a.app.notice(e instanceof Problem?e.getMessage():"无法核验官方版本，请稍后再试");}
            finally{work.finish();}
        },"OneClash-official-release").start();
    }
    private void authorize(String tag){
        a.componentPermission=new android.os.Bundle();a.componentPermission.putString("tag",tag);
        try{a.startActivityForResult(new Intent(android.provider.Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                Uri.parse("package:"+a.getPackageName())),ALLOW_SOURCE);}
        catch(RuntimeException failed){a.componentPermission=null;a.notice("请在系统设置中允许 OneClash 安装应用");}
    }
    static boolean result(MainActivity activity,int request,int result,Intent data){
        if(request!=ALLOW_SOURCE)return false;
        android.os.Bundle saved=activity.componentPermission;activity.componentPermission=null;
        String tag=saved==null?"":saved.getString("tag","");
        if(activity.canInstall()&&CoreInstall.validTag(tag)&&!activity.app.covered)new CoreUpdates(activity).check(tag);
        else activity.notice("未开始安装，可重新检查官方内核");
        return true;
    }
    void installed(String slot,String tag){
        new Thread(()->{
            try{
                if(!CoreLink.slot(slot)||!CoreLink.verified(a,CoreLink.pin(a,slot)).build.equals(tag))throw new SecurityException();
                a.runOnUiThread(()->{if(visible())a.dialogs.confirm("官方内核已安装",tag+" · 文件校验通过，当前选择未更改。","选择版本",()->list());});
            }catch(Exception failure){a.app.notice("未能核验已安装文件，当前选择保持不变");}
        },"OneClash-check-install").start();
    }
    // Public version and digest prefix only. Never use this observation as
    // a pin or as evidence that a package is still installed.
    static void remember(Engine live){
        try{
            live.app.getSharedPreferences("mihomo-releases",Context.MODE_PRIVATE).edit()
                .putString("last-running",live.identity()).apply();
        }catch(RuntimeException ignored){}
    }
    static String previous(Context app){
        try{
            String tag=app.getSharedPreferences("mihomo-releases",Context.MODE_PRIVATE).getString("last-running","");
            if(Engine.validIdentity(tag))return tag;
        }catch(RuntimeException ignored){}
        return "暂无已核验记录";
    }
    static String impact(Profile checked,String mode,NetworkPath path,boolean current,boolean reconnect,String warning){
        return impact(checked,mode,path,current,reconnect,warning,false);
    }
    private static String impact(Profile checked,String mode,NetworkPath path,boolean current,boolean reconnect,String warning,boolean restore){
        Config.Index index=checked.index;
        String policy="global".equals(mode)?"全局":"direct".equals(mode)?"直连":"规则";
        int groups=index.groups.size()-(index.groups.contains("GLOBAL")?1:0);
        StringBuilder summary=new StringBuilder(checked.title).append(" · ").append(index.summary())
            .append("\n").append(index.restricted==0?"离线已验证":"受限").append(" · 策略组 ").append(groups)
            .append(" · 手选 ").append(checked.selected.size())
            .append("\n规则 ").append(index.rules.size()).append(" · 规则集 ").append(index.sets.size())
            .append(" · 代理集 ").append(index.providers.size())
            .append("\nVPN · ").append(policy).append(" · ").append(FactoryBuild.TUN_STACK)
            .append(" · ").append(index.fakeIp?"Fake-IP":index.redirHost?"redir-host":"其他 DNS 模式")
            .append("\n").append(LocalReport.policy(path,index));
        if(index.restricted>0){
            summary.append("\n\n").append(index.restricted).append(" 个节点不兼容，原配置和收藏会保留。");
            int count=0;
            for(Config.Node node:index.nodes.values())if(node.restriction!=null&&count++<3)
                summary.append("\n· ").append(node.name).append("（").append(node.type).append("）");
            if(count>3)summary.append("\n其余 ").append(count-3).append(" 个可在节点列表查看。");
        }
        if(!warning.isEmpty())summary.append("\n\nVPN 不兼容 · ").append(warning);
        if("rule".equals(mode)&&index.processRules&&!warning.contains(VpnSafety.PROCESS))
            summary.append("\n\n").append(index.guarded?VpnSafety.GUARDED:VpnSafety.PROCESS);
        summary.append("\n\n已核对手选、规则和本地快照，未刷新订阅。");
        if(!current)summary.append("只更改这份订阅，当前连接保持不变。");
        else if(restore)summary.append(warning.isEmpty()?"严格保护保持开启。确认后切回内置版并重新连接，失败时保留原选择。":"未更改原选择。");
        else if(reconnect&&!warning.isEmpty())summary.append("当前连接保持不变。");
        else if(reconnect)summary.append("会短暂重连，失败将尝试恢复原版本。");
        else summary.append(warning.isEmpty()?"下次连接时会再次验证。":"只保存离线选择，不会启动 VPN。");
        return summary.toString();
    }
    void builtin(Profile profile){switchTo(profile,"","内置版 "+CORE);}
    private void switchTo(Profile expected,String pin,String label){
        if(expected==null){a.notice("请先导入订阅，内置版随时可用");return;}
        Store.State shown=a.app.state;
        Engine live=a.app.connected;
        long ticket=a.app.ticket();
        boolean current=expected==shown.active();
        boolean changes=expected.review||!expected.runtime.equals(pin);
        Tunnel owner=a.app.service;
        if(current&&!pin.isEmpty()&&owner!=null&&owner.componentRestricted()){
            a.notice(owner.lockdown()?Tunnel.BUILTIN_ONLY:"无法核实系统保护状态，请使用内置内核");
            return;
        }
        boolean restore=current&&pin.isEmpty()&&owner!=null&&owner.canRestoreBuiltin(expected);
        if(current&&changes&&!restore&&(a.app.pendingStart()||owner!=null&&!a.app.online())){
            a.notice("请等待 VPN 连接或恢复，或先断开连接");return;
        }
        java.util.function.BooleanSupplier same=()->shown==a.app.state&&ticket==a.app.ticket()&&live==a.app.connected&&
            a.app.service==owner&&(!current||!changes||!a.app.pendingStart()&&
                (restore?owner.canRestoreBuiltin(expected):owner==null?live==null:a.app.online()));
        a.notice("正在离线核对节点、手选和规则");
        a.app.serial.execute(()->{
            try{
                Store.State preview=a.app.previewRuntime(expected,pin);
                Profile checked=preview.profile(expected.id);
                String warning=VpnSafety.warning(a.app,checked);
                String summary=impact(checked,shown.mode,NetworkPath.detect(a),current,current&&live!=null&&changes,warning,restore);
                a.runOnUiThread(()->{
                    if(!visible())return;
                    if(!same.getAsBoolean()){a.notice("配置或连接已变化，请重新检查");return;}
                    if(current&&live!=null&&!changes){
                        a.dialogs.text("已在使用"+label,summary+"当前连接保持不变。");
                        return;
                    }
                    if(!warning.isEmpty()&&current&&(restore||live!=null)){
                        a.dialogs.text("无法切换 · "+label,summary);
                        return;
                    }
                    a.dialogs.confirm("确认使用"+label,summary,restore?"切回并重新连接":warning.isEmpty()?"确认":"仅保存离线选择",()->a.app.serial.execute(()->{
                        if(!same.getAsBoolean()){a.app.notice("配置或连接已变化，请重新检查");return;}
                        try{
                            if(restore)owner.restoreBuiltin(expected,same);
                            else a.app.useRuntime(expected,pin,same);
                            a.app.notice("已核验并选择"+label);a.app.change();
                        }
                        catch(Exception failed){a.app.notice(problem(failed));}
                    }));
                });
            }catch(Exception failed){
                String reason=problem(failed);
                a.runOnUiThread(()->{
                    if(!visible())return;
                    if(!same.getAsBoolean()){a.notice("配置或连接已变化，请重新检查");return;}
                    a.dialogs.text("未切换 · "+label,reason+"\n\n已保留原选择。");
                });
            }
        });
    }
}
