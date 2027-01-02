using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    sealed class RuleVisit
    {
        public string Search="";
        public int Page;
        public bool CustomOnly;
        public (List<OverrideRule> After,int From,int To)? Undo;
        public readonly ReadingPosition Reading=new();
        public void FirstPage(){Page=0;Reading.Top();}
    }
    readonly Dictionary<string,RuleVisit> _ruleVisits=[];
    string? _ruleOwner;
    string? _ruleActiveAtOpen;
    internal void OpenRules(string id)
    {
        if(AskToLeave(()=>OpenRules(id)))return;
        _ruleOwner=id;
        _ruleActiveAtOpen=C.Active?.Id;
        Go(Section.Rules);
    }
    static readonly (string Label,string Key)[] RuleKinds=[("域名后缀","DOMAIN-SUFFIX"),("完整域名","DOMAIN"),("域名关键词","DOMAIN-KEYWORD"),
        ("进程名","PROCESS-NAME"),("进程路径","PROCESS-PATH"),("目标 IPv4 网段","IP-CIDR"),("目标 IPv6 网段","IP-CIDR6"),("来源 IP 网段","SRC-IP-CIDR"),("目标端口","DST-PORT")];
    FrameworkElement RulesView()
    {
        if(C.Active is not {} active)return NoProfile();
        if(_ruleActiveAtOpen!=active.Id)
        {
            _ruleOwner=null;_ruleActiveAtOpen=active.Id;
        }
        var p=C.State.Profiles.FirstOrDefault(x=>x.Id==_ruleOwner)??active;
        foreach(var key in _ruleVisits.Keys.Where(id=>C.State.Profiles.All(item=>item.Id!=id)).ToArray())
            _ruleVisits.Remove(key);
        if(!_ruleVisits.TryGetValue(p.Id,out var visit))_ruleVisits[p.Id]=visit=new();
        var book=C.RulesFor(p.Id);
        bool current=p.Id==active.Id;
        var choices=C.State.Profiles.Select(x=>(x.Title,x.Id)).ToArray();
        var owner=Identify(Choice(choices,p.Id,OpenRules),"rules.owner","正在编辑 · "+p.Title);
        owner.ToolTip="查看和编辑此订阅的规则，不切换当前连接";
        var status=Badge(current?"当前使用":"未启用",current?"Good":"Muted",current?"Mint":"Well");
        var counts=book.Sets.Count>0?T($"{book.Sets.Count} 个规则集",13,"Muted"):null;
        var use=Btn(p.Remote?"使用此订阅":"使用此配置",()=>UseProfile(p),style:"soft",height:36,inset:12);
        var scope=Card(Columns("auto 12 * auto auto auto",HStack(Icon("link",17,"Accent").M(right:8),T("正在编辑",14,"Ink",true)),null,
            owner,status.M(left:12),counts?.M(left:16),current?null:use.M(left:15)),new Thickness(15,11,15,11),14).M(bottom:14);
        var field=Identify(EditBox(visit.Search,false,38),"rules.search","搜索当前编辑的个人和订阅规则");
        var search=InputWithHint(field,"搜索规则类型、匹配内容或策略",true);
        var tabs=Segment(new[]{("全部",false),("自定义",true)},visit.CustomOnly,only=>{RememberPage();visit.CustomOnly=only;visit.FirstPage();Page(false);},38);
        tabs.Width=156;
        var actions=HStack(tabs.M(left:10),book.Sets.Count>0?Btn("规则集合",()=>ProviderDialog(true,p),"rules").M(left:10):null,
            Identify(Btn("添加规则",()=>RuleDialog(owner:p),"add","primary"),"rules.new").M(left:10));
        var top=Columns("* auto",search,actions);
        var note=C.Prefs.Mode==Routing.Rule?null:T(RouteName(C.Prefs.Mode)+"模式 · 切回规则模式后生效",13,"Warn");
        var activeLabel=current?null:T("当前使用  "+active.Title,14,"Ink",true).Tip(active.Title);
        var liveNote=current&&C.Connected?T("保存会重载当前连接",13,"Warn"):null;
        if(visit.Undo?.After!=p.Overrides)visit.Undo=null;
        var undo=visit.Undo is {} previous?
            Identify(Btn($"撤销排序 · 第 {previous.To+1} 条回到第 {previous.From+1} 条",()=>
                ChangeRules(p,l=>(l[previous.From],l[previous.To])=(l[previous.To],l[previous.From]),completed:()=>visit.Undo=null),
                style:"link",height:32,inset:6),"rules.undo"):null;
        var info=Columns("* auto auto auto",activeLabel?.M(right:14),undo,liveNote?.M(left:10),note);
        const string widths="1.1* 2* 1.2* 190";
        var names=Columns(widths,T("类型",12.5,"Muted"),T("匹配内容",12.5,"Muted"),T("策略",12.5,"Muted"),T("来源 / 管理",12.5,"Muted").At(Horizontal.Right));
        var heading=Box(names,"Well",10,Pad(15,11));
        var rows=new StackPanel();
        var body=VStack();
        var remote=new SearchRows<Policy>(12,body);
        (FrameworkElement,Action<Policy>) MakeRemote()
        {
            var kind=T("",12.5,"Sub",true).M(right:6);
            var match=T("",13.4).M(right:12);
            var target=T("",13,"Sub",true).M(right:5);
            string value="";
            var copy=Click(match,()=>Copy(value),height:40);
            var source=T(p.Remote?"订阅":"配置",13,"Sub").At(Horizontal.Right);
            var item=Columns(widths,kind,copy,target,source).M(15,0,15);
            item.Height=46;
            return (item,r=>
            {
                value=r.Match.Length==0?r.Target:r.Match;
                if(kind.Text!=r.Kind){kind.Text=r.Kind;kind.Tip(r.Kind);}
                if(target.Text!=r.Target){target.Text=r.Target;target.Tip(r.Target);}
                match.Text=r.Match.Length==0?"所有其他流量":r.Match;
                copy.Tip(match.Text+" · 点击复制");
            });
        }
        var scroll=Identify(Scroll(VStack(rows,body)),"rules.list","规则顺序");
        var anchors=new Dictionary<string,FrameworkElement>();
        var caption=T("",12.4,"Muted");
        var paging=new Border();
        var list=Card(Rows("auto * auto",heading,scroll,Columns("* auto",caption,paging).M(6,8,1)),new Thickness(11,11,11,8));
        void Paint()
        {
            var terms=visit.Search.Trim();
            bool Fits(Policy r)=>string.IsNullOrEmpty(terms) || r.Kind.Contains(terms,StringComparison.OrdinalIgnoreCase)
                ||r.Match.Contains(terms,StringComparison.OrdinalIgnoreCase)||r.Target.Contains(terms,StringComparison.OrdinalIgnoreCase);
            var local=p.Overrides.Select((r,i)=>new Policy(r.Type,r.Match,r.Target,i));
            var candidates=local.Where(Fits).Select(r=>(Policy:r,Local:true));
            if(!visit.CustomOnly)candidates=candidates.Concat(book.Rules.Where(Fits).Select(r=>(Policy:r,Local:false)));
            var data=candidates.ToList();
            AfterSearchFilter?.Invoke();
            rows.Children.Clear();anchors.Clear();remote.Begin();
            const int perPage=45;
            int pages=Math.Max(1,(data.Count+perPage-1)/perPage);
            static string Key(Policy r,bool custom)=>$"{custom}\u001F{r.Index}\u001F{r.Kind}\u001F{r.Match}\u001F{r.Target}";
            if(visit.Reading.Key is {} first)
            {
                int index=data.FindIndex(row=>Key(row.Policy,row.Local)==first);
                if(index<0)visit.FirstPage();else visit.Page=index/perPage;
            }
            visit.Page=Math.Clamp(visit.Page,0,pages-1);
            int own=data.Count(r=>r.Local);
            caption.Text=own>0&&own<data.Count?$"共 {data.Count:N0} 条  ·  自定义 {own} 条":$"共 {data.Count:N0} 条";
            paging.Child=pages>1?Pager(visit.Page,pages,index=>{visit.Reading.Top();visit.Page=index;Paint();scroll.ScrollToTop();}):null;
            foreach(var (r,editable) in data.Skip(visit.Page*perPage).Take(perPage))
            {
                if(!editable)
                {
                    anchors.TryAdd(Key(r,false),remote.Add(r,MakeRemote));
                    continue;
                }
                var match=r.Match==""?"所有其他流量":r.Match;
                var target=T(r.Target,13,"Sub",true).Tip(r.Target);
                var selector=T(r.Kind,12.5,"Accent",true).Tip(r.Kind).M(right:6);
                var test=Click(T(match,13.4).M(right:12),()=>Copy(r.Match.Length==0?r.Target:r.Match),height:40,tip:match+" · 点击复制");
                int idx=r.Index;
                var custom=p.Overrides[idx];
                string id="rules."+idx+".",refName=" · 第 "+(idx+1)+" 条个人规则 · "+match;
                void Move(int other)
                {
                    if(other<0||other>=p.Overrides.Count)return;
                    void Commit()
                    {
                        ChangeRules(p,l=>(l[other],l[idx])=(l[idx],l[other]),completed:()=>
                        {
                            var after=C.State.Profiles.FirstOrDefault(x=>x.Id==p.Id);
                            if(after!=null)visit.Undo=(after.Overrides,idx,other);
                        });
                    }
                    if(terms.Length==0&&idx/perPage==other/perPage){Commit();return;}
                    var adjacent=p.Overrides[other];
                    string Detail(OverrideRule row)=>row.Match+" → "+row.Target+(row.Enabled?"":"（已停用）");
                    Ask("交换个人规则顺序？",$"第 {idx+1} 条  {Detail(custom)}"+Environment.NewLine+
                        $"第 {other+1} 条  {Detail(adjacent)}","确认交换",Commit);
                }
                var up=Identify(IBtn("up","提高优先级"+refName,()=>Move(idx-1)),id+"up");
                var down=Identify(IBtn("down","降低优先级"+refName,()=>Move(idx+1)),id+"down");
                Available(up,idx>0,"已经是第一条");Available(down,idx<p.Overrides.Count-1,"已经是最后一条");
                var toggle=Identify(Switch(custom.Enabled,v=>ChangeRules(p,l=>l[idx]=custom with{Enabled=v}),"启用规则"+refName),id+"switch");
                var tools=HStack(toggle.M(right:4),up,down,Identify(IBtn("edit","编辑"+refName,()=>RuleDialog(idx,owner:p)),id+"edit"),
                    Identify(IBtn("trash","删除"+refName,()=>Ask("删除规则？",custom.Text,"删除",()=>ChangeRules(p,l=>l.RemoveAt(idx)),true),"Bad"),id+"remove")).At(Horizontal.Right);
                selector.Text=$"{idx+1}  "+(custom.Enabled?r.Kind:"已停用 · "+r.Kind);
                selector.ToolTip=selector.Text;
                var item=Columns(widths,selector,test,target.M(right:5),tools).M(15,0,15);
                item.Height=46;
                rows.Children.Add(item);rows.Children.Add(Line().M(12,0,12));
                anchors.TryAdd(Key(r,editable),item);
            }
            remote.Finish();
            if(data.Count==0)
                rows.Children.Add(VStack(T(terms.Length>0?"暂无匹配规则":visit.CustomOnly?"尚未添加个人规则":"这份配置没有可显示的规则",14,"Sub"),
                    terms.Length>0?Btn("清除搜索",()=>field.Clear(),style:"link"):Btn("新建个人规则",()=>RuleDialog(owner:p),style:"link"))
                    .At(Horizontal.Center).M(top:36));
        }
        field.TextChanged+=(_,_)=>{visit.Search=field.Text;visit.FirstPage();Paint();scroll.ScrollToTop();};
        Paint();KeepPlace(visit.Reading,scroll,anchors,field);
        return Rows("auto auto auto *",scope,top,info.M(2,activeLabel==null&&note==null&&liveNote==null?0:11,0,12),list);
    }

    void ChangeRules(Profile expected,Action<List<OverrideRule>> act,bool close=false,Action? completed=null)
    {
        Task Save(CancellationToken token)=>C.Edit(expected.Id,src=>
        {
            if(expected.Url!=src.Url||!expected.Overrides.SequenceEqual(src.Overrides))
                throw new UserError("这份订阅的来源或个人规则已变化，请重新打开编辑器。");
            var rules=src.Overrides.ToList();act(rules);
            return src with {Overrides=rules};
        },token);
        Run(t=>C.Active?.Id==expected.Id?ApplySwitch(Save,t):Save(t),"正在校验并保存规则","规则已保存",close,completed:completed);
    }
    Action? _collapseRuleTarget;
    FrameworkElement RuleTarget(List<(string Label,string Key)> options,string selected,Action<string> change)
    {
        if(options.Count<=40)return Identify(Choice(options,selected,change,selfUpdate:true),"rule.target");
        var label=LineName(options.First(x=>x.Key==selected).Label,13.5,"Ink");
        var menu=new Border();
        Button open=null!;
        void Collapse()
        {
            menu.Child=null;_collapseRuleTarget=null;open.Focus();
        }
        void Present()
        {
            if(menu.Child!=null){Collapse();return;}
            var search=Identify(EditBox(),"rule.find","搜索策略组或静态节点");
            var results=new Border();var paging=new Border();
            const int size=8;
            var found=options;
            int page=0,highlight=-1;
            bool filtering=false;
            void Select((string Label,string Key) item)
            {
                if(menu.Child==null)return;
                if(item.Key!=selected)
                {
                    change(item.Key);selected=item.Key;SetLineName(label,item.Label);
                    System.Windows.Automation.AutomationProperties.SetName(open,"目标策略 · "+selected);
                }
                Collapse();
            }
            int Chosen()=>found.FindIndex(x=>x.Key==selected);
            Button? Paint(int next,int cursor)
            {
                page=next;
                Button? current=null;
                int first=page*size,last=Math.Min(first+size,found.Count);
                highlight=cursor>=first&&cursor<last?cursor:-1;
                var rows=VStack();
                if(found.Count==0)rows.Children.Add(T("无匹配目标",13,"Sub").M(8,7));
                for(int i=first;i<last;i++)
                {
                    var item=found[i];
                    bool active=i==highlight;
                    var option=Identify(Click(LineName(item.Label,13.5,active?"Accent":"Ink",active),()=>Select(item),
                        active?"Selected":"Clear",height:33,padding:Pad(9,1),tip:item.Label),"rule.option."+(i-first));
                    System.Windows.Automation.AutomationProperties.SetItemStatus(option,active?"当前高亮":"");
                    if(active)current=option;
                    rows.Children.Add(option);
                }
                results.Child=rows;
                paging.Child=found.Count<=size?null:Pager(page,(found.Count+size-1)/size,i=>
                {
                    Paint(i,filtering?i*size:Chosen());search.Focus();
                });
                return current;
            }
            void Reset()
            {
                string term=search.Text.Trim();
                filtering=term.Length>0;
                found=filtering?options.Where(x=>x.Label.Contains(term,StringComparison.OrdinalIgnoreCase)).ToList():options;
                int index=filtering?0:Math.Max(0,Chosen());
                Paint(index/size,index);
            }
            search.TextChanged+=(_,_)=>Reset();
            search.PreviewKeyDown+=(_,e)=>
            {
                if(_composing||e.Key is Key.ImeProcessed or Key.DeadCharProcessed||Keyboard.Modifiers!=ModifierKeys.None)return;
                if(e.Key==Key.Enter)
                {
                    e.Handled=true;
                    if(e.IsRepeat)return;
                    if(highlight>=0)Select(found[highlight]);
                    else if(!filtering)Collapse();
                    return;
                }
                if(found.Count==0||e.Key is not (Key.Up or Key.Down or Key.PageUp or Key.PageDown))return;
                e.Handled=true;
                int index=e.Key switch{
                    Key.PageDown=>Math.Min((found.Count-1)/size,page+1)*size,
                    Key.PageUp=>Math.Max(0,page-1)*size,
                    _ when highlight<0=>page*size,
                    _=>Math.Clamp(highlight+(e.Key==Key.Down?1:-1),0,found.Count-1)
                };
                Paint(index/size,index)?.BringIntoView();
            };
            Reset();_collapseRuleTarget=Collapse;
            menu.Child=VStack(InputWithHint(search,"搜索策略组或静态节点",true),results.M(top:6),paging.M(top:4)).M(top:8);
            search.Focus();search.BringIntoView();
        }
        open=Identify(Click(Columns("* auto",label,Icon("unfold",15,"Sub").M(left:10)),Present,"Input","Border",9,37,Pad(12)),
            "rule.target","目标策略 · "+selected);
        return VStack(open,menu);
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
        var availableTargets=C.RulesFor(p.Id).Targets;
        var strategy=current?.Target??(availableTargets.Count>0?availableTargets[0]:"DIRECT");
        var input=Identify(EditBox(current?.Match??initial??""),"rule.match","匹配内容");
        var opened=(kind,input.Text,strategy);
        var conflict=P("",13,"Warn");
        void CheckDuplicate()
        {
            int i=p.Overrides.FindIndex(r=>r.Enabled&&r.Type==kind&&r.Match==input.Text.Trim()&&!ReferenceEquals(r,current));
            conflict.Text=i<0?"":$"与第 {i+1} 条已启用的个人规则匹配条件相同。按顺序采用第一条命中规则。";
            conflict.Visibility=i<0?Visibility.Collapsed:Visibility.Visible;
        }
        input.TextChanged+=(_,_)=>CheckDuplicate();CheckDuplicate();
        var placeholder=P("",12.2,"Muted").M(top:6);
        void Hint()=>placeholder.Text=kind switch
        {
            "PROCESS-NAME"=>"例如 chrome.exe","PROCESS-PATH"=>@"例如 C:\Apps\Example.exe",
            "IP-CIDR" or "SRC-IP-CIDR"=>"例如 192.168.1.0/24","IP-CIDR6"=>"例如 2001:db8::/32",
            "DST-PORT"=>"例如 443 或 8000-8100","DOMAIN-KEYWORD"=>"例如 example",_=>"例如 example.com，省略协议和路径"
        };
        Hint();
        var type=Choice(RuleKinds,kind,k=>{kind=k;Hint();CheckDuplicate();},selfUpdate:true);
        var strategies=new List<(string,string)>{("DIRECT · 直连","DIRECT"),("REJECT · 拒绝","REJECT")};
        strategies.AddRange(availableTargets.Select(name=>(name,name)));
        if(!strategies.Any(x=>x.Item2==strategy)) strategies.Add((strategy,strategy));
        var dest=RuleTarget(strategies,strategy,t=>strategy=t);
        var contents=VStack(Label("规则类型"),type,Label("匹配内容").M(top:16,bottom:7),input,placeholder,conflict.M(top:8),Label("目标策略").M(top:16,bottom:7),dest);
        void Submit()
        {
            var rule=new OverrideRule(kind,input.Text.Trim(),strategy,current?.Enabled??true);
            ChangeRules(p,items=>{if(index is {} i)items[i]=rule;else items.Insert(0,rule);},true);
        }
        Modal(index==null?"添加分流规则":"编辑分流规则",contents,Submit,"保存规则",480,subtitle:"仅保存到「"+p.Title+"」。新规则默认插入最前面。",focus:input,closing:input.Clear,dirty:()=>opened!=(kind,input.Text,strategy));
    }
}
