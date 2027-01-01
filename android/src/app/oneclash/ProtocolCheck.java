package app.oneclash;

import java.util.*;
import org.json.*;
import static app.oneclash.Util.*;

// Ephemeral, specific to this preflight. Never rewrite source YAML, profiles,
// rules or provider snapshots. Timeouts and parse errors are not capabilities.
final class ProtocolCheck {
    private final Set<String> rejected=new LinkedHashSet<>();
    private String version="";
    void confirm(OneClash app,NativeGraph graph,CoreProcess.Unsupported error,
                 Engine.Probe job,Request request)throws Exception{
        JSONArray rows=graph.plan.optJSONArray("proxies");
        JSONObject row=rows==null?null:rows.optJSONObject(error.index);
        String type=error.protocol;
        if(row==null||!type.equals(row.opt("type"))||!type.matches("[a-zA-Z][a-zA-Z0-9_-]{0,47}")||
            rejected.contains(type)||rejected.size()>=12||!graph.index.providers.isEmpty())
            throw new Problem("无法确认不兼容的节点或集合，原配置已保留");
        if(job!=null)job.check();
        if(request!=null)request.check();
        String pin=graph.profile.runtime;
        version=pin.isEmpty()?CORE:CoreLink.version(app,pin);
        JSONObject sample=object("mode","rule","allow-lan",false,"mixed-port",0,"geo-auto-update",false,
            "proxies",new JSONArray().put(object("name","Check","type",type,"server","127.0.0.1","port",1)),
            "proxy-groups",new JSONArray(),"rules",new JSONArray().put("MATCH,REJECT"));
        try(Engine verifier=Engine.open(app,graph,sample,null,job,request,true)){
            throw new Problem("内核未重复报告协议不兼容，请检查完整节点参数");
        }catch(CoreProcess.Unsupported result){
            if(result.index!=0||!type.equals(result.protocol))throw new Problem("内核预检结果不一致，请重新检查");
            rejected.add(type);
        }
    }
    void apply(NativeGraph graph)throws Exception{
        if(rejected.isEmpty())return;
        JSONObject plan=graph.plan;
        Config.Index index=graph.index;
        JSONArray rows=plan.getJSONArray("proxies"),kept=new JSONArray();
        Set<String> unavailable=new HashSet<>();
        for(int i=0;i<rows.length();i++){
            JSONObject item=rows.getJSONObject(i);
            if(!rejected.contains(item.getString("type"))){kept.put(item);continue;}
            String name=item.getString("name");
            unavailable.add(name);
            index.nodes.get(name).restriction="Mihomo "+version+" 不支持此协议，原节点和收藏已保留";
        }
        if(unavailable.isEmpty())throw new Problem("预检时节点目录已变化，请重试");
        index.restricted=unavailable.size();
        if(kept.length()==0)throw new Problem("此版本没有可用节点，请切换 Mihomo 版本");
        for(String saved:graph.profile.selected.values()){
            String name=saved.startsWith(Config.Index.GRANT)?saved.substring(Config.Index.GRANT.length()):saved;
            if(name.startsWith(Config.Index.STATIC))name=name.substring(Config.Index.STATIC.length());
            if(unavailable.contains(name))throw new Problem("手选节点在此版本不可用，请先重新选择");
        }
        for(int i=0;i<kept.length();i++)if(unavailable.contains(kept.getJSONObject(i).optString("dialer-proxy")))
            throw new Problem("前置代理在此版本不可用，原配置已保留");
        plan.put("proxies",kept);
        JSONArray groups=plan.getJSONArray("proxy-groups");
        for(int i=0;i<groups.length();i++){
            JSONObject raw=groups.getJSONObject(i);
            Config.Node group=index.nodes.get(raw.getString("name"));
            if(Collections.disjoint(group.members,unavailable))continue;
            if("relay".equalsIgnoreCase(group.type))throw new Problem("链式代理缺少可用成员，原配置已保留");
            group.originalMembers=new ArrayList<>(group.members);
            group.members.removeAll(unavailable);
            if(group.members.isEmpty()||group.members.stream().allMatch(key->Config.BUILT_INS.contains(key)||index.directAlias(key)))
                throw new Problem("策略组已无可用代理，不能自动改用直连");
            raw.put("proxies",new JSONArray(group.members));
            if(unavailable.contains(group.now))group.now="";
        }
    }
}
