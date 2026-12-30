using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    string _ruleSearch="";
    string? _ruleOwner;
    string? _ruleActiveAtOpen;
    internal void OpenRules(string id)
    {
        _ruleOwner=id;
        _ruleActiveAtOpen=C.Active?.Id;
        _customOnly=false;_ruleSearch="";_rulePage=0;
        Go(Section.Rules);
    }
    bool _customOnly;
    int _rulePage;
    static readonly (string Label,string Key)[] RuleKinds=[("域名后缀","DOMAIN-SUFFIX"),("完整域名","DOMAIN"),("域名关键词","DOMAIN-KEYWORD"),
        ("进程名","PROCESS-NAME"),("进程路径","PROCESS-PATH"),("目标 IPv4 网段","IP-CIDR"),("目标 IPv6 网段","IP-CIDR6"),("来源 IP 网段","SRC-IP-CIDR"),("目标端口","DST-PORT")];
    FrameworkElement RulesView()
    {
        if(C.Active is not {} active)return NoProfile();
        if(_ruleActiveAtOpen!=active.Id)
        {
            _ruleOwner=null;_ruleActiveAtOpen=active.Id;_rulePage=0;_ruleSearch="";_customOnly=false;
        }
        var p=C.State.Profiles.FirstOrDefault(x=>x.Id==_ruleOwner)??active;
        var book=C.RulesFor(p.Id);
        bool current=p.Id==active.Id;
        var choices=C.State.Profiles.Select(x=>(x.Title,x.Id)).ToArray();
        var owner=Choice(choices,p.Id,OpenRules);
        owner.ToolTip="查看和编辑此订阅的规则，不切换当前连接";
        var status=Badge(current?"使用中":"未启用",current?"Good":"Muted",current?"Mint":"Well");
        var counts=T($"{book.Sets.Count} 个规则集  ·  {p.Overrides.Count} 条自定义",12.6,"Muted");
        var use=Btn(p.Remote?"使用此订阅":"使用此配置",()=>Run(t=>ApplySwitch(ct=>C.Use(p.Id,ct),t),"正在校验并切换配置","已切换配置"),style:"soft",height:34,inset:12);
        var scope=Card(Columns("auto 12 * auto auto auto",HStack(Icon("link",17,"Accent").M(right:8),T("规则归属",14,"Ink",true)),null,
            owner,status.M(left:12),counts.M(left:16),current?null:use.M(left:15)),new Thickness(15,11,15,11),14).M(bottom:14);
        var field=EditBox(_ruleSearch,false,37);
        var search=InputWithHint(field,"搜索规则类型、匹配内容或策略",true);
        var tabs=Segment(new[]{("全部",false),("自定义",true)},_customOnly,only=>{_customOnly=only;_rulePage=0;Page(false);},37);
        tabs.Width=156;
        var actions=HStack(tabs.M(left:10),book.Sets.Count>0?Btn("规则集合",()=>ProviderDialog(true,p),"rules").M(left:10):null,
            Btn("添加规则",()=>RuleDialog(owner:p),"add","primary").M(left:10));
        var top=Columns("* auto",search,actions);
        var info=P(!current?"仅编辑所选配置，当前连接仍使用「"+active.Title+"」。":C.Prefs.Mode==Routing.Rule ?
            "按顺序匹配。自定义规则优先于订阅规则，更新订阅时保留。":
            "当前使用"+RouteName(C.Prefs.Mode)+"模式。切换到规则模式后，分流规则才会生效。",12.4,!current||C.Prefs.Mode==Routing.Rule?"Muted":"Warn");
        const string widths="1.04* 2* 1.25* 159";
        var names=Columns(widths,T("类型",12.5,"Muted"),T("匹配内容",12.5,"Muted"),T("策略",12.5,"Muted"),T("来源 / 管理",12.5,"Muted").At(Horizontal.Right));
        var heading=Box(names,"Well",10,Pad(15,11));
        var rows=new StackPanel();
        var scroll=Scroll(rows);
        var caption=T("",12.4,"Muted");
        var paging=new Border();
        var list=Card(Rows("auto * auto",heading,scroll,Columns("* auto",caption,paging).M(6,8,1)),new Thickness(11,11,11,8));
        void Paint()
        {
            rows.Children.Clear();
            var terms=_ruleSearch.Trim();
            bool Fits(Policy r)=>string.IsNullOrEmpty(terms) || r.Kind.Contains(terms,StringComparison.OrdinalIgnoreCase)
                ||r.Match.Contains(terms,StringComparison.OrdinalIgnoreCase)||r.Target.Contains(terms,StringComparison.OrdinalIgnoreCase);
            var local=p.Overrides.Select((r,i)=>new Policy(r.Type,r.Match,r.Target,i));
            var candidates=local.Where(Fits).Select(r=>(Policy:r,Local:true));
            if(!_customOnly)candidates=candidates.Concat(book.Rules.Where(Fits).Select(r=>(Policy:r,Local:false)));
            var data=candidates.ToList();
            const int perPage=45;
            int pages=Math.Max(1,(data.Count+perPage-1)/perPage);
            _rulePage=Math.Clamp(_rulePage,0,pages-1);
            caption.Text=$"共 {data.Count:N0} 条  ·  自定义 {p.Overrides.Count} 条";
            paging.Child=Pager(_rulePage,pages,index=>{_rulePage=index;Paint();scroll.ScrollToTop();});
            foreach(var (r,editable) in data.Skip(_rulePage*perPage).Take(perPage))
            {
                var match=r.Match==""?"所有其他流量":r.Match;
                FrameworkElement tools=Badge(p.Remote?"订阅":"配置","Muted","Well").At(Horizontal.Right);
                var target=T(r.Target,13,"Sub",true).Tip(r.Target);
                var selector=T(r.Kind,12.5,editable?"Accent":"Sub",true).Tip(r.Kind).M(right:6);
                var test=Click(T(match,13.4).M(right:12),()=>Copy(r.Match.Length==0?r.Target:r.Match),height:40,tip:match+" · 点击复制");
                if(editable)
                {
                    int idx=r.Index;
                    var custom=p.Overrides[idx];
                    var up=IBtn("up","提高优先级",()=>ChangeRules(p.Id,l=>(l[idx-1],l[idx])=(l[idx],l[idx-1])),size:26,iconSize:14);
                    var down=IBtn("down","降低优先级",()=>ChangeRules(p.Id,l=>(l[idx+1],l[idx])=(l[idx],l[idx+1])),size:26,iconSize:14);
                    up.IsEnabled=idx>0;down.IsEnabled=idx<p.Overrides.Count-1;
                    var toggle=Switch(custom.Enabled,v=>ChangeRules(p.Id,l=>l[idx]=custom with{Enabled=v}),"启用规则");
                    toggle.LayoutTransform=new ScaleTransform(.82,.82);
                    tools=HStack(toggle.M(right:4),up,down,IBtn("edit","编辑",()=>RuleDialog(idx,owner:p),size:28,iconSize:15),
                        IBtn("trash","删除",()=>Ask("删除规则？",custom.Text,"删除",()=>ChangeRules(p.Id,l=>l.RemoveAt(idx)),true),"Bad",28,15)).At(Horizontal.Right);
                    if(!custom.Enabled)selector.Opacity=test.Opacity=target.Opacity=.52;
                }
                var item=Columns(widths,selector,test,target.M(right:5),tools).M(15,0,15);
                item.Height=46;
                rows.Children.Add(item);rows.Children.Add(Line().M(12,0,12));
            }
            if(data.Count==0)rows.Children.Add(T("暂无匹配规则",13.5,"Muted").At(Horizontal.Center).M(top:42));
        }
        field.TextChanged+=(_,_)=>{_ruleSearch=field.Text;_rulePage=0;Paint();scroll.ScrollToTop();};
        Paint();
        return Rows("auto auto auto *",scope,top,info.M(2,11,0,12),list);
    }

    void ChangeRules(string id,Action<List<OverrideRule>> act,bool close=false)
    {
        Run(t=>C.Edit(id,src=>
        {
            var rules=src.Overrides.ToList();act(rules);
            return src with {Overrides=rules};
        },t),"正在校验并应用规则","规则已保存",close);
    }
    void RuleDialog(int? index=null,string? initial=null,Profile? owner=null)
    {
        if((owner??C.Active) is not {} p){ProfileDialog();return;}
        var current=index.HasValue?p.Overrides[index.Value]:null;
        var kind=current?.Type??"DOMAIN-SUFFIX";
        if(initial!=null&&IPAddress.TryParse(initial,out var address))
        {
            bool v6=address.AddressFamily==System.Net.Sockets.AddressFamily.InterNetworkV6;
            kind=v6?"IP-CIDR6":"IP-CIDR";
            initial+=v6?"/128":"/32";
        }
        var strategy=current?.Target??"DIRECT";
        var input=EditBox(current?.Match??initial??"");
        var placeholder=P("",12.2,"Muted").M(top:6);
        void Hint()=>placeholder.Text=kind switch
        {
            "PROCESS-NAME"=>"例如 chrome.exe","PROCESS-PATH"=>@"例如 C:\Apps\Example.exe",
            "IP-CIDR" or "SRC-IP-CIDR"=>"例如 192.168.1.0/24","IP-CIDR6"=>"例如 2001:db8::/32",
            "DST-PORT"=>"例如 443 或 8000-8100","DOMAIN-KEYWORD"=>"例如 example",_=>"例如 example.com，省略协议和路径"
        };
        Hint();
        var type=Choice(RuleKinds,kind,k=>{kind=k;Hint();},selfUpdate:true);
        var strategies=new List<(string,string)>{("DIRECT · 直连","DIRECT"),("REJECT · 拒绝","REJECT")};
        strategies.AddRange(C.RulesFor(p.Id).Targets.Select(name=>(name,name)));
        if(!strategies.Any(x=>x.Item2==strategy)) strategies.Add((strategy,strategy));
        var dest=Choice(strategies,strategy,t=>strategy=t,selfUpdate:true);
        var contents=VStack(Label("规则类型"),type,Label("匹配内容").M(top:16,bottom:7),input,placeholder,Label("目标策略").M(top:16,bottom:7),dest);
        void Submit()
        {
            var rule=new OverrideRule(kind,input.Text.Trim(),strategy,current?.Enabled??true);
            ChangeRules(p.Id,items=>{if(index is {} i)items[i]=rule;else items.Insert(0,rule);},true);
        }
        Modal(index==null?"添加分流规则":"编辑分流规则",contents,Submit,"保存规则",480,subtitle:"仅保存到「"+p.Title+"」。新规则默认插入最前面。",focus:input);
    }
}
