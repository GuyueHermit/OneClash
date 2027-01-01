namespace OneClash.Engine;

// Only fixed vocabulary and aggregate address families cross into the report.
internal static class TunSummary
{
    internal static string Label(this TunFamily mode)=>mode switch
        {TunFamily.Dual=>"强制双栈",TunFamily.V4=>"仅 IPv4",_=>"自动"};

    internal static async Task<(TunView? View,string Epoch)> Observe(IEngineSession? session,CancellationToken ct)
    {
        if(session is TunSession pipe)return await pipe.Observation(ct);
        if(session is CoreSession core)
        {
            var (tun,epoch)=await core.TunnelState(ct);
            return (await Task.Run(()=>TunView.Find(tun),ct),epoch);
        }
        return (null,"");
    }
    internal static async Task<string[]> Describe(Profile p,Preferences prefs,IEngineSession? session,CancellationToken ct)
    {
        var network=await Task.Run(AddressPolicy.Inspect,ct);
        var rules=await Task.Run(()=>AddressRules.Read(ShareLinks.Parse(p.Body)),ct);
        var plan=rules.Effective(prefs.TunRealDns).Plan(network,true,p.Family);
        string Intent(bool? v)=>v==null?"缺省":v==true?"开":"关";
        var result=new List<string>
        {
            "底层 · "+(string.IsNullOrEmpty(network.Links)?"未知":network.Links),
            "路由提示 · "+((network.V4,network.V6) switch
                {(true,true)=>"双栈",(true,false)=>"IPv4",(false,true)=>"IPv6",_=>"未知"}),
            $"订阅 · IPv6 {Intent(rules.GlobalIntent)} · DNS IPv6 {Intent(rules.DnsIntent)} · "+(rules.Fake?"Fake-IP":"真实解析"),
            $"本地 · {p.Family.Label()} · 严格路由{(prefs.StrictRoute?"开":"关")}"+(prefs.TunRealDns?" · 真实解析":""),
            "TUN 预期 · "+(plan.Outbound?"双栈":"IPv4")+" · IPv6 虚拟池"+(plan.Pool==null?"无":rules.Pool==null?"默认":"订阅")
        };
        if(p.Family==TunFamily.Auto&&!plan.Outbound&&network.Source6)
            result.Add((rules.Allow6?"联网提示受限":"订阅限制")+"，可手动试用强制双栈");
        if(p.Family==TunFamily.V4&&!prefs.StrictRoute)result.Add("严格路由已关，物理 IPv6 可能绕过代理");
        if(prefs.Transport!=Transport.Tun||session==null)result.Add("网卡和路由 · 未连接 TUN");
        else if(session is TunSession {SupportsFamily:false})result.Add("旧服务 · 仅支持自动，运行状态需更新服务后检查");
        else
        {
            TunView? view=null;
            try{(view,_)=await Observe(session,ct);}
            catch(Exception ex) when(ex is not OperationCanceledException and not OutOfMemoryException){}
            if(view==null)result.Add("网卡、DNS 和路由 · 未能确认");
            else
            {
                result.Add("网卡与目标路由 · "+(view.V6==null?"IPv4":"双栈")+"已就绪 · DNS "+
                    (view.Secondary!=null?"双栈":view.Primary.Server.Contains(':')?"IPv6":"IPv4")+
                    " · 严格路由"+(view.Strict?"开":"关"));
                if(view.V6==null&&plan.Outbound)result.Add("未见 IPv6 地址，检查底层网络与内核 IPv6 检查结果");
            }
            result.Add("AAAA 合成 · "+(plan.Pool==null?"不适用":
                view?.V6!=null&&p.Family==TunFamily.Dual?"应用时已核验":"未验证"));
        }
        if(prefs.Transport==Transport.Tun&&session!=null)
        {
            result.Add("真实 AAAA · "+(plan.Dns?"应答未验证":"配置关闭")+" · 节点与出口能力未知");
            if(p.Family==TunFamily.Dual)
                result.Add((plan.Prefer4?"部分域名节点优先 IPv4":"节点按配置拨号")+" · DIRECT 和上游受全局 IPv6 影响");
            result.Add("端到端、物理侧泄漏 · 未验证");
        }
        return result.ToArray();
    }
}
