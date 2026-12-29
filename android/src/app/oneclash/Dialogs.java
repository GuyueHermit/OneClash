package app.oneclash;

import android.app.*;
import android.content.*;
import android.graphics.*;
import android.graphics.drawable.ColorDrawable;
import android.text.*;
import android.text.method.PasswordTransformationMethod;
import android.view.*;
import android.view.inputmethod.EditorInfo;
import android.widget.*;
import java.util.*;
import java.util.function.*;
import org.json.*;
import static app.oneclash.Design.MATCH;
import static app.oneclash.Design.WRAP;
import static app.oneclash.Util.*;

final class Dialogs {
    final MainActivity a;
    final OneClash app;
    Dialog visible;
    Dialogs(MainActivity owner){a=owner;app=a.app;}
    void dismiss(){if(visible!=null){visible.dismiss();visible=null;}}
    private void dialog(String title,View content,String ok,Runnable fn){
        dismiss();Design d=a.ui;
        Dialog window=new Dialog(a,android.R.style.Theme_Material_Light_Dialog_NoActionBar);
        visible=window;window.requestWindowFeature(Window.FEATURE_NO_TITLE);
        LinearLayout panel=d.round(d.col(),d.card,21,0);d.pad(panel,20,19,20,19);
        LinearLayout heading=d.row();d.stretch(heading,d.label(title,18,d.ink,true),WRAP);
        TextView close=d.label("×",24,d.muted,false);close.setGravity(Gravity.CENTER);
        d.add(heading,d.click(close,this::dismiss,"关闭"),36,36);d.put(panel,heading,0);d.space(panel,11);
        ScrollView area=new ScrollView(a){
            @Override protected void onMeasure(int w,int h){
                int limit=(int)(a.getResources().getDisplayMetrics().heightPixels*.54f);
                super.onMeasure(w,MeasureSpec.makeMeasureSpec(Math.min(MeasureSpec.getSize(h),limit),MeasureSpec.AT_MOST));
            }
        };
        area.setVerticalScrollBarEnabled(false);area.addView(content,new FrameLayout.LayoutParams(MATCH,WRAP));d.put(panel,area,0);
        if(fn!=null){
            LinearLayout buttons=d.row();d.stretch(buttons,d.button("取消",false,this::dismiss),45);d.gap(buttons,10);
            d.stretch(buttons,d.button(ok,true,fn),45);d.put(panel,buttons,18);
        }
        window.setContentView(panel);window.setCanceledOnTouchOutside(true);
        Window w=window.getWindow();w.setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));w.setDimAmount(.34f);
        w.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE);window.show();
        w.setLayout(d.dp(Math.min(490,a.width-32)),WindowManager.LayoutParams.WRAP_CONTENT);
    }
    void confirm(String title,String message,String ok,Runnable fn){dialog(title,a.ui.body(message,a.ui.sub),ok,()->{dismiss();fn.run();});}
    void text(String title,String message){TextView v=a.ui.body(message,a.ui.sub);v.setTextIsSelectable(true);dialog(title,v,null,null);}
    void choose(String title,List<String> list,int selected,IntConsumer choose){
        Design d=a.ui;LinearLayout menu=d.col();
        for(int i=0;i<list.size();i++){
            int n=i;boolean yes=i==selected;
            TextView v=d.label(list.get(i),14,yes?d.accent:d.ink,yes);
            d.pad(v,12,0,12,0);d.round(v,yes?d.mint:Color.TRANSPARENT,11,0);
            d.add(menu,d.click(v,()->{dismiss();choose.accept(n);},list.get(i)),MATCH,47,0,3);
        }
        dialog(title,menu,null,null);
    }
    void pick(String title,List<String> list,String selected,Consumer<String> action){
        choose(title,list,list.indexOf(selected),i->action.accept(list.get(i)));
    }
    private EditText secret(EditText edit){
        edit.setTransformationMethod(PasswordTransformationMethod.getInstance());
        edit.setImeOptions(EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING|EditorInfo.IME_ACTION_DONE);
        return edit;
    }
    void addProfile(int tab){importForm(tab==0,"");}
    void importForm(boolean remote,String initial){
        Design d=a.ui;LinearLayout panel=d.col();
        final EditText name=d.input("订阅名称（可选）","",false);
        final EditText body=d.input(remote?"https://…":"粘贴 YAML 或节点链接",initial,!remote);
        if(remote)secret(body);
        d.put(panel,d.segment(new String[]{"订阅链接","粘贴配置","本地文件"},remote?0:1,i->{
            if(i==2){dismiss();a.pick();}
            else if((i==0)!=remote)importForm(i==0,"");
        }),0);
        d.put(panel,name,14);d.put(panel,body,10);
        final boolean[] use={app.state.active()==null||!app.online()};
        if(app.state.active()!=null){
            TextView on=d.button("导入后"+(use[0]?"使用此订阅":"保留当前订阅"),false,()->{});
            on.setOnClickListener(v->{use[0]=!use[0];on.setText(use[0]?"导入后使用此订阅":"导入后保留当前订阅");});
            d.put(panel,on,10);
        }
        d.put(panel,d.body(remote?"仅导入可信的 HTTPS 订阅。默认每 6 小时检查，可在订阅管理中更改。":"先由 Mihomo 校验，配置通过后再保存。",d.muted),11);
        dialog("添加订阅",panel,"导入",()->{
            String value=body.getText().toString().trim(),label=name.getText().toString().trim();
            if(value.isEmpty()){body.setError(remote?"请填写订阅链接":"请先粘贴配置");return;}
            if(remote)try{secure(value);}catch(Exception e){body.setError(problem(e));return;}
            if(app.remote("正在导入并校验配置",()->app.add(label,remote?value:"",remote?"":value,use[0],remote?6:0),"导入成功"))dismiss();
        });
    }
    void edit(Profile p){
        Design d=a.ui;LinearLayout panel=d.col();
        EditText name=d.input("订阅名称",p.title,false),link=secret(d.input("订阅地址",p.url,false));d.put(panel,name,0);
        Integer[] hours={0,1,6,12,24};int[] selection={p.hours};
        if(p.remote()){
            d.put(panel,link,10);d.put(panel,d.label("自动更新",14,d.ink,true),16);
            d.put(panel,d.segment(new String[]{"关闭","1h","6h","12h","24h"},Arrays.asList(hours).indexOf(p.hours),i->{
                selection[0]=hours[i];((LinearLayout)panel.getChildAt(3)).post(()->{
                    LinearLayout group=(LinearLayout)panel.getChildAt(3);
                    for(int j=0;j<group.getChildCount();j++){
                        TextView v=(TextView)group.getChildAt(j);v.setBackground(d.shape(i==j?d.card:Color.TRANSPARENT,9,0));
                        v.setTextColor(i==j?d.accent:d.sub);v.setElevation(i==j?d.dp(1):0);v.setSelected(i==j);
                    }
                });
            }),7);
        }
        TextView remove=d.button("移除这份订阅",false,()->confirm("移除订阅","本机保存的规则、节点选择与收藏也会一起移除。","确认移除",
            ()->app.task("正在移除订阅",()->app.remove(p.id),"已移除")));
        remove.setTextColor(d.bad);remove.setBackground(d.shape(d.well,11,0));d.put(panel,remove,16);
        dialog("管理订阅",panel,"保存",()->{
            String title=name.getText().toString(),url=link.getText().toString();
            if(app.remote("正在保存订阅",()->app.edit(p.id,title,url,selection[0]),"已保存"))dismiss();
        });
    }
    void rule(Profile p,int edit){
        if(p==null||p.index==null){a.notice("请先导入有效配置");return;}
        Design d=a.ui;LinearLayout panel=d.col();
        d.put(panel,d.body("仅对「"+p.title+"」生效，自定义规则优先匹配。",d.sub),0);
        List<String> labels=Arrays.asList("域名后缀","完整域名","域名关键词","目标 IPv4 网段","目标 IPv6 网段","目标端口");
        List<String> keys=Arrays.asList("DOMAIN-SUFFIX","DOMAIN","DOMAIN-KEYWORD","IP-CIDR","IP-CIDR6","DST-PORT");
        List<String> outputs=new ArrayList<>(Arrays.asList("DIRECT","REJECT"));
        for(String s:p.index.groups)if(!s.equals("GLOBAL")&&!s.contains(","))outputs.add(s);
        String[] parts=edit<0?new String[]{keys.get(0),"","DIRECT"}:p.rules.get(edit).split(",",3);
        if(!outputs.contains(parts[2]))outputs.add(parts[2]);
        Spinner types=spinner(labels,keys.indexOf(parts[0])),target=spinner(outputs,outputs.indexOf(parts[2]));
        d.add(panel,types,MATCH,48,0,12);EditText match=d.input("例如 example.com",parts[1],false);d.put(panel,match,10);
        d.put(panel,d.label("处理方式",14,d.ink,true),16);d.add(panel,target,MATCH,48,0,6);
        if(edit>=0)d.put(panel,d.button("删除此规则",false,()->{
            List<String> rules=new ArrayList<>(p.rules);rules.remove(edit);
            if(app.task("正在校验规则",()->app.rules(p.id,rules),"已删除"))dismiss();
        }),15);
        dialog(edit<0?"添加规则":"编辑规则",panel,"保存规则",()->{
            String value=match.getText().toString().trim();
            if(value.isEmpty()||value.length()>240||value.matches("(?s).*[\\r\\n,].*")){match.setError("请填写一个匹配值");return;}
            String rule=keys.get(types.getSelectedItemPosition())+","+value+","+outputs.get(target.getSelectedItemPosition());
            List<String> rules=new ArrayList<>(p.rules);
            if(edit<0)rules.add(0,rule);else rules.set(edit,rule);
            if(app.task("正在校验规则",()->app.rules(p.id,rules),"规则已保存"))dismiss();
        });
    }
    Spinner spinner(List<String> labels,int selected){
        Design d=a.ui;Spinner spinner=new Spinner(a,Spinner.MODE_DIALOG);
        spinner.setAdapter(new ArrayAdapter<String>(a,android.R.layout.simple_spinner_dropdown_item,labels){
            public View getView(int pos,View convert,ViewGroup parent){
                TextView v=d.label(labels.get(pos)+"    ▾",14,d.ink,true);d.pad(v,13,0,13,0);v.setMinHeight(d.dp(47));return v;
            }
        });
        d.round(spinner,d.well,12,0);spinner.setSelection(Math.max(0,selected));return spinner;
    }
    void testUrl(){
        Design d=a.ui;LinearLayout v=d.col();
        EditText link=d.input("HTTPS 地址",app.state.test,false);d.put(v,link,0);
        d.put(v,d.button("恢复默认",false,()->link.setText(TEST_URL)),10);
        d.put(v,d.body("请选择能快速响应的小页面。测试只记录耗时，结果不会写入自动组的健康检查。",d.muted),12);
        dialog("测速地址",v,"保存",()->{
            String value=link.getText().toString().trim();
            try{secure(value);}catch(Exception e){link.setError(problem(e));return;}
            dismiss();a.setPrefs(app.state.theme,value);
        });
    }
    void system(String action,boolean detail){
        try{
            Intent intent=new Intent(action);
            if(detail)intent.setData(android.net.Uri.parse("package:"+a.getPackageName()));
            dismiss();a.startActivity(intent);
        }catch(Exception e){a.notice("请在系统设置中手动查找此选项");}
    }
    void background(){
        Design d=a.ui;LinearLayout v=d.col();
        Tunnel service=app.service;
        boolean always=service!=null&&service.alwaysOn();
        android.os.PowerManager pm=a.getSystemService(android.os.PowerManager.class);
        boolean free=pm.isIgnoringBatteryOptimizations(a.getPackageName());
        d.put(v,d.body("连接后会自动保持 VPN，锁屏、切换应用或划走主界面都不需要额外设置。如果系统回收进程，服务重建时会恢复连接。",d.sub),0);
        d.put(v,d.action("始终开启的 VPN",always?"系统正管理连接。如需断开，请先在系统设置中关闭常开。":"在系统 VPN 设置中点击 OneClash 旁的齿轮，可让系统在开机时启动 VPN。",
            always?"已开启":"设置",()->system(android.provider.Settings.ACTION_VPN_SETTINGS,false)),0);d.divider(v);
        d.put(v,d.action("电池优化","若锁屏后断线，可在系统设置中将 OneClash 设为不优化。",free?"已豁免":"查看",
            ()->system(android.provider.Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS,false)),0);d.divider(v);
        d.put(v,d.action("应用信息","查看通知权限和后台耗电设置。",null,()->system(android.provider.Settings.ACTION_APPLICATION_DETAILS_SETTINGS,true)),0);
        TextView tip=d.round(d.body("华为手机与平板\n设置中搜索「应用启动管理」，找到 OneClash，关闭自动管理并允许后台活动。菜单名称因系统版本而异。",d.sub),d.mint,12,0);
        d.pad(tip,13,12,13,12);d.put(v,tip,5);
        d.put(v,d.body("强行停止、撤销 VPN 授权或系统限制可能中断连接。开启「阻止非 VPN 连接」前，请先确认订阅可用。",d.muted),13);
        dialog("断线排查",v,null,null);
    }
    void diagnostics(){
        String info=LocalReport.inspect(app);
        Design d=a.ui;
        LinearLayout content=d.col();
        d.put(content,d.body("摘要不含订阅地址、节点和日志。",d.sub),0);
        LinearLayout rows=d.round(d.col(),d.well,13,0);
        d.pad(rows,12,6,12,9);
        for(String entry:info.split("\n")){
            String[] pair=entry.split("    ",2);
            LinearLayout row=d.row();
            d.add(row,d.label(pair[0],12.5f,d.sub,true),77,WRAP);
            d.stretch(row,d.body(pair.length==2?pair[1]:"",d.ink),WRAP);
            d.put(rows,row,5);
        }
        d.put(content,rows,12);
        d.put(content,d.action("断线排查","查看系统 VPN 和后台限制",null,this::background,"headset"),10);
        dialog("运行诊断",content,"复制摘要",()->{
            try{
                a.getSystemService(android.content.ClipboardManager.class).setPrimaryClip(ClipData.newPlainText("OneClash",info));
                a.notice("已复制诊断摘要");
            }catch(RuntimeException e){a.notice("无法使用剪贴板");}
        });
    }
    void logs(){
        List<String> items=new ArrayList<>(app.log);Collections.reverse(items);text("运行日志",items.isEmpty()?"暂无记录":TextUtils.join("\n\n",items));
    }
    void flows(){
        Design d=a.ui;LinearLayout v=d.col();
        JSONArray list=app.flows;
        if(list.length()==0)d.put(v,d.body("当前没有活动连接。",d.sub),0);
        for(int i=0;i<Math.min(list.length(),150);i++){
            JSONObject f=list.optJSONObject(i);if(f==null)continue;JSONObject meta=f.optJSONObject("metadata");if(meta==null)continue;
            String id=f.optString("id"),host=meta.optString("host");
            if(host.isEmpty())host=meta.optString("destinationIP");
            String label=host+":"+meta.optString("destinationPort");
            String info=f.optString("rule")+"  ·  "+size(f.optLong("download")+f.optLong("upload"));
            if(i!=0)d.divider(v);
            d.put(v,d.action(label,info,"关闭",()->confirm("关闭连接",label,"断开连接",()->{
                app.task("正在关闭连接",()->{if(app.connected!=null)app.connected.closeConnection(id);},"已关闭");
            })),0);
        }
        dialog("活动连接 · "+list.length(),v,null,null);
    }
    void licenses(){
        List<String> titles=Arrays.asList("Mihomo · GPL-3.0","gVisor 许可","SnakeYAML · Apache-2.0","GEO 数据来源与许可");
        String[] files={"LICENSE-mihomo.txt","LICENSE-gVisor.txt","LICENSE-SnakeYAML.txt","NOTICES-geodata.txt"};
        choose("开源组件",titles,-1,i->{
            try{text(titles.get(i),asset(a,files[i]));}
            catch(Exception e){a.notice(problem(e));}
        });
    }
    void help(){
        dialog("使用帮助",a.ui.body("1. 在订阅页添加可信的链接，或从本机导入 YAML。\n\n2. 在节点页手动选择策略组和节点，点击概览中的电源并允许系统 VPN。Android 同一用户一次只能使用一个 VPN。\n\n3. 点击节点右侧的测速或批量测速，结果不会替你切换节点。远程订阅内置的自动策略仍按它本身的设置执行。\n\n4. 规则按订阅分别保存。连接时修改当前订阅的规则会重新加载内核。\n\n5. 切换应用、锁屏、划走主界面后，连接会自动保持。可从通知或概览断开。若特定设备锁屏后断线，请查看断线排查。\n\nOneClash 不提供线路。请勿分享含有凭据的订阅链接。",a.ui.sub),"断线排查",this::background);
    }
}
