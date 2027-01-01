package app.oneclash;

import java.util.*;
import org.json.*;
import static app.oneclash.Util.*;

// Use the same authenticated probe, byte allocator and monotonic clock as
// desktop. Only completed lines belong to the report. Results are RAM-only.
final class Benchmark {
    static final String FILE="https://speed.cloudflare.com/__down?bytes=5242880";
    static final long MIB=1L<<20;
    final List<String> names;
    final String address,target;
    final long cap,budget;
    final int timeout;
    final boolean download;
    Benchmark(List<String> names,String address,String target,long cap,long budget,int timeout,boolean download)throws Exception{
        this(names,address,target,cap,budget,timeout,download,false);
    }
    static Benchmark previous(List<String> names,long cap,long budget,int timeout,boolean download)throws Exception{
        return new Benchmark(names,"","",cap,budget,timeout,download,true);
    }
    private Benchmark(List<String> names,String address,String target,long cap,long budget,int timeout,boolean download,boolean history)throws Exception{
        this.names=Collections.unmodifiableList(new ArrayList<>(new LinkedHashSet<>(names)));
        if(this.names.isEmpty()||this.names.size()>256)throw new Problem("请选择 1 至 256 个节点，可先搜索缩小范围");
        if(cap<131072||cap>32*MIB||budget<131072||budget>128*MIB||timeout<200||timeout>15000)
            throw new Problem("测速预算或超时超出范围");
        if(!history){checkUrl(address,"下载文件地址");if(!download)checkUrl(target,"响应地址");}
        this.address=address;this.target=target;this.cap=cap;this.budget=budget;this.timeout=timeout;this.download=download;
    }
    static void checkUrl(String url,String field)throws Problem{
        if(url==null||url.trim().isEmpty())throw new Problem("请填写"+field);
        if(bytes(url).length>4096)throw new Problem(field+"不能超过 4096 字节");
        if(url.indexOf('#')>=0)throw new Problem(field+"不能包含 # 片段");
        try{
            java.net.URL u=secure(url);
            int port=u.getPort();
            if(port!=0&&port<=65535&&u.toURI().getRawAuthority()!=null&&url.equals(url.trim())&&
                url.indexOf('\\')<0&&url.chars().noneMatch(Character::isISOControl))return;
        }catch(Exception ignored){}
        throw new Problem(field+"格式有误，请使用不含账号和密码的 HTTPS 链接");
    }
    static String host(String url){
        try{return secure(url).getHost();}catch(Exception ignored){return "未知主机";}
    }
    static long estimate(int count,long cap,long budget){return Math.min(count*cap,budget);}
    static String binary(long count){
        return size(count);
    }
    static String metric(JSONObject data,String key){
        return data.isNull(key)?"—":String.format(Locale.ROOT,"%.1f ms",data.optDouble(key));
    }
    static String samples(String text,JSONObject stage){
        return text+" "+metric(stage,"Median")+"  ·  波动 "+metric(stage,"Jitter")+
            "\n有效 "+stage.optInt("Valid")+" / "+stage.optInt("Attempts")+"    超时 "+stage.optInt("Timeouts")+
            "    失败 "+stage.optInt("Failed")+"    中断 "+stage.optInt("Interrupted");
    }
    static String rate(JSONObject row){
        String status=row.optString("Status");
        switch(status){
            case "ok":return String.format(Locale.ROOT,"%.2f Mbps  ·  %.2f MiB/s",row.optDouble("Mbps"),row.optDouble("MiBs"));
            case "short":return "数据不足";
            case "html":return "返回网页";
            case "missing":return "来源失效或非代理节点";
            case "timeout":return "下载超时";
            case "range":return "分段响应不符";
            case "incomplete":return "下载未完成";
            default:return status.startsWith("HTTP ")?status:"请求失败";
        }
    }
    static String detail(JSONObject row,boolean download){
        String result=binary(row.optLong("Bytes"))+"  ·  "+metric(row,"Elapsed");
        if(download)return result;
        JSONObject idle=row.optJSONObject("Idle"),loaded=row.optJSONObject("Loaded");
        if(idle==null||loaded==null)return result;
        int valid=idle.optInt("Valid")+loaded.optInt("Valid"),attempts=idle.optInt("Attempts")+loaded.optInt("Attempts");
        return result+"\n"+samples("空闲",idle)+"\n"+samples("负载",loaded)+
            "\n差值 "+metric(row,"Delta")+"  ·  HTTP 成功 "+(attempts==0?"—":String.format(Locale.ROOT,
            "%.0f%% (%d/%d)",100.0*valid/attempts,valid,attempts));
    }
    static final class Report {
        final String profile;
        final Benchmark plan;
        final List<JSONObject> rows=new ArrayList<>();
        final long started;
        final String priorIdentity;
        final Set<String> invalid=new HashSet<>();
        final Map<String,JSONObject> byName=new LinkedHashMap<>();
        MeasurementScope scope;
        NetworkPath path=NetworkPath.UNKNOWN;
        boolean online,dispatched,networkChanged,conditionsChanged;
        long used;
        int skipped;
        boolean end;
        String outcome="正在测速";
        Report(String profile,Benchmark plan){this(profile,plan,System.currentTimeMillis(),"");}
        Report(String profile,Benchmark plan,long started,String previous){
            this.profile=profile;this.plan=plan;this.started=started;priorIdentity=previous;
        }
        void accept(JSONObject frame)throws Exception{
            JSONObject row=frame.optJSONObject("Item");
            long next=frame.getLong("Used");
            long reserved=frame.getLong("Reserved");
            boolean last=frame.getBoolean("End");
            int left=frame.getInt("Skipped");
            if(end||next<used||next>plan.budget||reserved<0||reserved>plan.budget-next||last!=(row==null)||
                frame.getInt("Finished")!=rows.size()+(row==null?0:1)||left<0||
                (last&&(next!=used||reserved!=0||rows.size()+left!=plan.names.size()))||
                (row!=null&&(!plan.names.contains(row.getString("Name"))||next-used!=row.getLong("Bytes")||
                    next-used>row.getLong("Limit")||row.getLong("Limit")>plan.cap||
                    rows.stream().anyMatch(old->old.optString("Name").equals(row.optString("Name"))))))
                throw new Problem("测速返回数据不完整");
            if(row!=null){rows.add(row);byName.put(row.getString("Name"),row);}
            used=next;skipped=left;end=last;
        }
        long unsettled(){
            return !dispatched||end?0:Math.min(plan.budget-used,Math.min(2,plan.names.size()-rows.size())*plan.cap);
        }
        boolean completed(String name){
            JSONObject row=byName.get(name);
            if(row==null||invalid.contains(name))return false;
            String status=row.optString("Status");
            return "ok".equals(status)||"short".equals(status);
        }
        boolean valid(){
            for(String name:plan.names)if(completed(name))return true;
            return false;
        }
        List<String> retry(){
            List<String> failed=new ArrayList<>();
            for(String name:plan.names)if(!completed(name))failed.add(name);
            return failed;
        }
        List<String> retryable(OneClash app){
            if(scope==null||this!=app.lastReport()&&this!=app.results)return Collections.emptyList();
            List<String> pending=retry();
            pending.removeIf(name->invalid.contains(name)||!scope.canRetry(app,name));
            return pending;
        }
        String status(String name){
            JSONObject row=byName.get(name);
            if(invalid.contains(name))return "来源变化 · 仅供回顾";
            if(row==null)return end?"预算不足，已跳过":"未完成";
            return rate(row);
        }
        boolean same(OneClash app,String name){
            return !networkChanged&&!conditionsChanged&&scope!=null&&scope.matches(app,name)&&!invalid.contains(name);
        }
        String context(){
            String title=since(started)+" · "+(online?"VPN 在线":"离线")+" · "+(plan.download?"下载":"综合");
            if(!priorIdentity.isEmpty())return title+"\n"+priorIdentity+" · "+path.describe()+
                "\n历史快照，仅供回顾 · 单项 "+binary(plan.cap)+" · 超时 "+plan.timeout+" ms";
            return title+
                "\n"+(scope==null?"尚未核验测速内核":scope.identity())+" · "+path.describe()+(networkChanged?" · 网络已变化":"")+
                "\n"+host(plan.address)+" · 单项 "+binary(plan.cap)+" · 超时 "+plan.timeout+" ms"+
                (plan.download?"":"\n响应 · "+host(plan.target))+(conditionsChanged?" · 条件已变化":"");
        }
        String summary(){
            long remaining=unsettled();
            return outcome+"  ·  "+rows.size()+" / "+plan.names.size()+" 项\n已计 "+binary(used)+"  /  预算 "+binary(plan.budget)+
                "\n预算跳过 "+skipped+" 项，未测试 "+Math.max(0,plan.names.size()-rows.size()-skipped)+" 项"+
                (remaining==0?"":"\n停止前在途未计最多 "+binary(remaining));
        }
    }
}
