package app.oneclash;

import java.util.*;

// One entry per de-duplicated request. History in the node list never
// increments this batch's completion or response counters.
final class LatencyBatch {
    enum Status {
        WAIT("未测"), OK("有响应"), TIMEOUT("超时"), FAILED("失败"), MISSING("来源缺失"), RESTRICTED("协议不兼容"), STALE("来源变化");
        final String label;
        Status(String label){this.label=label;}
    }
    final MeasurementScope scope;
    final Map<String,Status> rows=new LinkedHashMap<>();
    final Map<String,Integer> values=new HashMap<>();
    final String target,owner,priorIdentity;
    final long started;
    final boolean online;
    String reason="";
    LatencyBatch(MeasurementScope request,List<String> names,String url,boolean connected){
        scope=request;target=Benchmark.host(url);online=connected;
        owner=request.owner;started=request.started;priorIdentity="";
        for(String key:names)rows.put(key,Status.WAIT);
    }
    LatencyBatch(String id,long timestamp,String identity,boolean connected){
        scope=null;owner=id;started=timestamp;priorIdentity=identity;target="";online=connected;
    }
    void finish(String key,Status status,Integer value){
        if(rows.get(key)!=Status.WAIT)return;
        rows.put(key,status);
        if(value!=null)values.put(key,value);
    }
    int count(Status status){int n=0;for(Status s:rows.values())if(s==status)n++;return n;}
    int completed(){return rows.size()-count(Status.WAIT);}
    String summary(){
        StringBuilder line=new StringBuilder();
        if(!reason.isEmpty())line.append(reason).append(" · ");
        line.append(count(Status.OK)).append(" / ").append(rows.size()).append(" 有响应");
        for(Status status:Status.values())if(status!=Status.OK&&count(status)>0)
            line.append(" · ").append(count(status)).append(" ").append(status.label);
        return line.toString();
    }
}
