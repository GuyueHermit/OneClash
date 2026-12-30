using OneClash.Engine;
using OneClash.UI;

namespace OneClash.Tests;

internal static partial class Program
{
    static void CheckDisplayState()
    {
        var c=Catalog.Empty;
        var p=Single(Fixture());
        void Group(string name,string now,string pin,bool hidden=false,string type="Selector")
        {
            c.Nodes[name]=new(name,type,["REJECT","DIRECT","A","B","Alt","Video","Series","⟦One⟧ HK","⟦Two⟧ HK"],now,Hidden:hidden);
            p.Selection[name]=pin;
        }
        RouteView Read(Routing mode=Routing.Rule)=>RouteView.Map(c,p,mode);
        c.Nodes["A"]=new("A","http",[],"");
        c.Nodes["Alt"]=new("Alt","direct",[],"");
        Group("Main","REJECT","REJECT");Group("Video","REJECT","absent");
        var explicitReject=Read();
        Expect(explicitReject.Leaf=="REJECT"&&explicitReject.Choice.Contains("拒绝")&&
            explicitReject.Affected is [{Name:"Video",OnPath:false,Destination:"Video"}],
            "A03 explicit reject stays independent of a held secondary group");
        Expect(!explicitReject.Warning(false).Contains("受阻")&&explicitReject.Warning(true).Contains("Video"),
            "A03 only live held groups claim blocked traffic");
        Group("GLOBAL","A","A");
        Expect(Read(Routing.Direct).Warning(true)=="「Video」组需重选"&&
            Read(Routing.Global).Warning(true)=="「Video」组需重选",
            "A03 direct mode and unrelated GLOBAL selections retain only the repair reminder");
        Group("GLOBAL","Video","Video");
        Expect(Read(Routing.Global).Warning(true).Contains("GLOBAL 的新连接受阻"),
            "A03 GLOBAL points at a held group on the current chain");
        c.Nodes.Remove("GLOBAL");p.Selection.Remove("GLOBAL");
        Group("Main","Video","Video");Group("Series","REJECT","absent",type:"Fallback");
        Expect(Read().Affected is [{Name:"Video",OnPath:true},{Name:"Series",CanReset:true}]&&Read().Group=="Video",
            "A03 nested owner and additional automatic pin have distinct actions");
        Group("Video","REJECT","absent",true);
        Expect(Read().Affected[0].Destination=="Main","A03 hidden failure points to an accessible parent");
        Group("Main","DIRECT","DIRECT");
        Expect(Read().Choice.Contains("本组直连")&&Read(Routing.Direct) is {Leaf:null,Group:null,Choice:"流量不经代理"},
            "A04 a rule choice is different from direct mode");
        Group("GLOBAL","A","removed");
        Expect(Read(Routing.Global).Leaf=="A"&&Read(Routing.Global).Affected.All(x=>x.Name!="GLOBAL"),
            "A04 static GLOBAL fallback is not held");
        Group("Main","Alt",Catalog.AllowAlias("Alt"));
        Expect(Read().Choice.Contains("直连别名"),"A04 authorized alias remains labelled");
        c.Providers.AddRange(["One","Two"]);
        c.Nodes["⟦Two⟧ HK"]=new("⟦Two⟧ HK","http",[],"",Provider:"Two");
        Group("Main","REJECT","⟦One⟧ HK");
        c.Nodes["Main"]=c.Nodes["Main"] with {Members=["⟦Two⟧ HK"]};
        Expect(Read().Affected[0].Name=="Main","A03 a homonym in another provider cannot remove an alarm");
        c.Nodes["⟦One⟧ HK"]=new("⟦One⟧ HK","http",[],"",Provider:"One");
        Group("Main","⟦One⟧ HK","⟦One⟧ HK");
        Expect(Read().Affected.All(i=>i.Name!="Main")&&Read().Leaf=="⟦One⟧ HK","A03 original source restores only its own group");
        var versions=new Dictionary<string,string>{{"One","session-1/1"},{"Two","session-1/3"}};
        var initial=c with {ProviderRevisions=versions};
        var refreshed=c with {ProviderRevisions=new Dictionary<string,string>(versions) {["One"]="session-1/2"}};
        Expect(!SampleScope.SameMember(initial,refreshed,"⟦One⟧ HK")&&
            !SampleScope.SameMember(initial,refreshed,"Main")&&SampleScope.SameMember(initial,refreshed,"⟦Two⟧ HK")&&
            SampleScope.SameMember(initial,refreshed,"A")&&!SampleScope.SameMember(initial,c,"⟦Two⟧ HK"),
            "A06 provider revision invalidates that source and dependent group only, unknown version is never assumed equal");
        var plan=new BenchmarkPlan(Enumerable.Range(1,12).Select(i=>"N"+i).ToArray(),"https://one.invalid","https://two.invalid",
            5*BenchmarkPlan.MiB,20*BenchmarkPlan.MiB,3000);
        Expect(plan.Estimate==20*BenchmarkPlan.MiB&&(plan with {Names=["A","B"]}).Estimate==10*BenchmarkPlan.MiB,
            "A07 body estimate uses both shared and per-node limits");
        Group("Main","Video","Video");Group("Video","Series","Series");Group("Series","Video","Video");
        Expect(Read().Leaf==null&&Read().Affected.Count==0,"A04 cycle terminates without inventing an exit");
        Group("Main","B","B");
        Expect(Read().Leaf==null,"A04 missing member is not a confirmed exit");
        foreach(Transport t in Enum.GetValues<Transport>())
        {
            AccessView Map(bool online=false,bool starting=false,bool retry=false,bool stopping=false,bool testing=false)=>
                AccessView.Map(true,t,online,starting,retry,2,stopping,online||starting||retry,testing,"未连接");
            Expect(Map(true).Mark==LinkState.Online&&Map(true).Title.Contains(t switch{
                Transport.SystemProxy=>"系统代理",Transport.Tun=>"虚拟网卡",_=>"本地端口"}),
                "A05 only the actual access method appears as ready "+t);
            Expect(Map(testing:true).Mark==LinkState.Idle&&Map(starting:true).Power==PowerAction.Cancel&&
                Map(retry:true).Scope.Contains("第 2 次")&&Map(true,stopping:true).Power==PowerAction.Wait,
                "A05 offline tests, start, retry and late results "+t);
        }
    }
}
