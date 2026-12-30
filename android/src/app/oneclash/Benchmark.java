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
        this.names=Collections.unmodifiableList(new ArrayList<>(new LinkedHashSet<>(names)));
        if(this.names.isEmpty()||this.names.size()>256)throw new Problem("请选择 1 至 256 个节点，可先搜索缩小范围");
        if(cap<131072||cap>32*MIB||budget<131072||budget>128*MIB||timeout<200||timeout>15000)
            throw new Problem("测速预算或超时超出范围");
        checkUrl(address);if(!download)checkUrl(target);
        this.address=address;this.target=target;this.cap=cap;this.budget=budget;this.timeout=timeout;this.download=download;
    }
    private static void checkUrl(String url)throws Problem{
        try{if(secure(url).getRef()==null&&bytes(url).length<=4096)return;}
        catch(Exception ignored){}
        throw new Problem("请填写有效的 HTTPS 测速地址，无需账号、密码或片段");
    }
    JSONObject request(long epoch){
        return object("Epoch",epoch,"Names",new JSONArray(names),"Address",address,"Target",target,
            "Cap",cap,"Budget",budget,"Timeout",timeout,"DownloadOnly",download);
    }
    static long estimate(int count,long cap,long budget){return Math.min(count*cap,budget);}
    static String binary(long count){
        return size(count).replace("KB","KiB").replace("MB","MiB").replace("GB","GiB").replace("TB","TiB");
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
        long used;
        int skipped;
        boolean end;
        String outcome="正在测速";
        Report(String profile,Benchmark plan){this.profile=profile;this.plan=plan;}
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
            if(row!=null)rows.add(row);
            used=next;skipped=left;end=last;
        }
        String summary(){
            long remaining=Math.min(plan.budget-used,Math.min(2,plan.names.size()-rows.size())*plan.cap);
            return outcome+"  ·  "+rows.size()+" / "+plan.names.size()+" 项\n已计 "+binary(used)+"  /  预算 "+binary(plan.budget)+
                "\n预算跳过 "+skipped+" 项，未测试 "+Math.max(0,plan.names.size()-rows.size()-skipped)+" 项"+
                (end?"":"\n停止前在途未计最多 "+binary(remaining));
        }
    }
}
