using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    string? _group;
    string _filter="";
    string _sort="默认排序";
    bool _onlyStars;
    int _nodesPage;
    Action? _nodeProgress;
    DateTime _lastPaint;
    List<Node> _visibleNodes=[];
    readonly Dictionary<(string Profile,string Node),Transfer> _rates=[];
    const string AllNodes="\u0001";
    static readonly (string,string)[] SortOptions=[("默认排序","默认排序"),("延迟优先","延迟优先"),("名称排序","名称排序")];
    void TestChanged()
    {
        if(_current==Section.Nodes && (DateTime.UtcNow-_lastPaint).TotalMilliseconds>155)
        {
            _lastPaint=DateTime.UtcNow;_nodeProgress?.Invoke();
        }
    }
    static string NodeType(Node n)=>n.Type.ToLowerInvariant() switch
    {
        "select" or "selector"=>"手动选择","urltest" or "url-test"=>"订阅自动策略","load-balance" or "loadbalance"=>"负载均衡",
        "fallback"=>"故障转移","shadowsocks" or "ss"=>"Shadowsocks","shadowsocksr" or "ssr"=>"ShadowsocksR",
        "vmess"=>"VMess","vless"=>"VLESS","trojan"=>"Trojan","socks5"=>"SOCKS5","http"=>"HTTP",
        "direct"=>"直连","reject"=>"拒绝","hysteria2"=>"Hysteria 2",_=>n.Type
    };
    FrameworkElement NodesView()
    {
        if(C.Active is not {} p)return NoProfile();
        var catalog=C.Catalog;
        var groups=catalog.Nodes.Values.Where(n=>n.Group&&!n.Hidden).OrderBy(n=>n.Name=="GLOBAL"?1:0).ToList();
        if(_group!=AllNodes && !groups.Any(g=>g.Name==_group)) _group=catalog.PreferredGroup(C.Prefs.Mode);
        var group=_group!=null?groups.FirstOrDefault(g=>g.Name==_group):null;
        var opts=groups.Select(n=>(n.Name,n.Name)).Append(("全部节点",AllNodes)).ToList();
        var picker=Choice(opts,_group??AllNodes,id=>{_group=id;_nodesPage=0;_filter="";Page(false);});
        var search=EditBox(_filter,false,37);
        var find=InputWithHint(search,"搜索名称或协议",true);
        var sort=Choice(SortOptions,_sort,s=>{_sort=s;_nodesPage=0;Page(false);},118);
        var stars=IBtn("star",_onlyStars?"显示所有节点":"只看收藏",()=>{_onlyStars=!_onlyStars;_nodesPage=0;Page(false);},
            _onlyStars?"Warn":"Muted",37,18,_onlyStars);
        stars.Background=B(_onlyStars?"Peach":"Card");stars.BorderBrush=B("Edge");stars.BorderThickness=new(1);
        var button=C.Testing?Btn("停止测速",C.CancelTests,"stop","danger"):Btn("批量测速",TestGroup,"speed","primary");
        button.ToolTip=WithHint(C.Testing?"停止测速":"只更新延迟，不更改所选节点",ShortcutAction.Test);
        var top=Columns("1.03* 10 1.13* auto auto auto",picker,null,find,sort.M(left:10),stars.M(left:10),button.M(left:10));
        var count=T("",12.6,"Muted");var progress=T("",12.5,"Accent");
        var description=HStack(count,progress.M(left:12));
        var tools=HStack();
        if(group is {Automatic:true}&&p.Selection.ContainsKey(group.Name))
            tools.Children.Add(Btn("恢复自动",()=>Run(t=>C.Choose(group.Name,"",t),"正在恢复自动选择","已恢复自动选择"),"refresh","link",32,9));
        if(catalog.Providers.Count>0&&!C.Connected&&!C.Probing)
            tools.Children.Add(Btn("加载节点",LoadNodes,"down","link",32,9));
        if(catalog.Providers.Count>0)
            tools.Children.Add(Btn("代理集合",()=>ProviderDialog(false),"subscriptions","ghost",32,9));
        var status=Columns("* auto",description,tools).M(1,10,0,11);
        var holder=new Border();
        var footer=new Grid();
        var root=Rows("auto auto * auto",top,status,holder,footer);
        var grid=new UniformGrid();
        var list=Scroll(grid);
        const int pageSize=36;
        void Paint()
        {
            grid.Children.Clear();footer.Children.Clear();
            IEnumerable<Node> items;
            if(group==null) items=catalog.Nodes.Values.Where(n=>!n.BuiltIn&&!n.Group);
            else items=group.Members.Distinct().Select(name=>catalog.Nodes.GetValueOrDefault(name)??new Node(name,"Provider",[],""));
            if(_onlyStars)items=items.Where(n=>p.Stars.Contains(catalog.StoreKey(n.Name)));
            if(_filter.Trim().Length>0)items=items.Where(n=>n.Name.Contains(_filter.Trim(),StringComparison.OrdinalIgnoreCase)||
                NodeType(n).Contains(_filter.Trim(),StringComparison.OrdinalIgnoreCase));
            items=_sort switch
            {
                "名称排序"=>items.OrderBy(n=>n.Name,StringComparer.CurrentCultureIgnoreCase),
                "延迟优先"=>items.OrderBy(n=>C.Delay(n.Name) is int d && d>0?d:int.MaxValue),
                _=>items
            };
            _visibleNodes=items.ToList();
            string mode=group==null?"全部节点":NodeType(group);
            if(group is {Automatic:true}&&p.Selection.TryGetValue(group.Name,out var saved))
                mode+=catalog.RestoreKey(saved,group)!=null&&!catalog.IsHeld(group,p)?"  ·  已手选":"  ·  手选节点不可用";
            count.Text=$"{mode}  ·  {_visibleNodes.Count} 项";
            if(C.Prefs.Mode==Routing.Direct) count.Text+="  ·  直连模式中";
            else if(C.Prefs.Mode==Routing.Global&&group?.Name!="GLOBAL") count.Text+="  ·  全局模式使用 GLOBAL 组";
            progress.Text=C.Testing?$"测速中  {C.Tested} / {C.TestCount}":"";
            if(_visibleNodes.Count==0)
            {
                bool materialize=catalog.Providers.Count>0&&!C.Connected&&!C.Probing&&!_onlyStars&&_filter.Length==0;
                holder.Child=materialize
                    ?Empty("nodes","需要加载代理集合","启动临时测速内核以读取节点，不会接管系统流量。","加载节点",LoadNodes)
                    :Empty("search",_onlyStars?"没有匹配的收藏":"没有匹配的节点","调整搜索内容，或切换到其他策略组。");
                return;
            }
            holder.Child=list;
            grid.VerticalAlignment=Vertical.Top;
            int pages=(_visibleNodes.Count+pageSize-1)/pageSize;
            _nodesPage=Math.Clamp(_nodesPage,0,pages-1);
            foreach(var node in _visibleNodes.Skip(_nodesPage*pageSize).Take(pageSize))
                grid.Children.Add(NodeCard(node,group,p).M(5,5,5,5));
            if(pages>1)
            {
                footer.Children.Add(Pager(_nodesPage,pages,x=>{_nodesPage=x;Paint();list.ScrollToTop();}).M(top:9));
            }
        }
        list.Margin=new Thickness(-5,-5,-5,0);
        grid.Columns=3;
        list.SizeChanged+=(_,_)=>{grid.Columns=Math.Clamp((int)(list.ActualWidth/249),2,6);};
        search.TextChanged+=(_,_)=>{_filter=search.Text;_nodesPage=0;Paint();list.ScrollToTop();};
        Paint();
        _nodeProgress=Paint;
        _tick=()=>
        {
            if(C.Connected&&!C.Testing&&!ReferenceEquals(catalog,C.Catalog) && !search.IsKeyboardFocusWithin && !IsMouseCaptureWithin)
                Page(false);
        };
        return root;
    }

    FrameworkElement Pager(int index,int pages,Action<int> change)
    {
        var prev=IBtn("back","上一页",()=>change(index-1));prev.IsEnabled=index>0;
        var next=IBtn("arrow","下一页",()=>change(index+1));next.IsEnabled=index+1<pages;
        return HStack(prev,T($"{index+1} / {pages}",12.5,"Sub",true).M(10,0,10),next).At(Horizontal.Right);
    }
    FrameworkElement NodeCard(Node n,Node? group,Profile profile)
    {
        bool chosen=group?.Now==n.Name;
        bool star=profile.Stars.Contains(C.Catalog.StoreKey(n.Name));
        bool canSelect=group?.Selectable==true;
        int? ping=C.Delay(n.Name);
        var mark=chosen?Tile("check","White","Solid",19,13):(FrameworkElement)new Border {
            Width=17,Height=17,CornerRadius=new(10),BorderBrush=B("Switch"),BorderThickness=new(1.4),VerticalAlignment=Vertical.Center };
        if(!canSelect)mark=Icon(n.Group?"rules":"nodes",18,"Muted");
        var title=T(n.Name,14.2,chosen?"Accent":"Ink",true);
        var subtext=NodeType(n)+(n.Group && n.Now.Length>0?"  ·  "+n.Now:"");
        if(_rates.TryGetValue((profile.Id,n.Name),out var rate))subtext+="  ·  "+Size(rate.BytesPerSecond,true);
        var kind=T(subtext,12,"Muted").M(top:8).Tip(subtext);
        var label=VStack(title,kind).At(Horizontal.Stretch);
        void ChooseNode()
        {
            if(canSelect)SelectNode(group!.Name,n.Name);
            else if(n.Group){_group=n.Name;_filter="";_nodesPage=0;Page(false);}
            else if(n.BuiltIn){Notify("内置策略需要在可选策略组中使用。");}
            else QuickSelect(n);
        }
        var controls=VStack();
        var fav=IBtn("star",star?"取消收藏":"收藏节点",()=>Run(_=>C.Star(n.Name)),star?"Warn":"Hint",27,17,star);
        var row=HStack();
        if(!n.BuiltIn&&!n.Group)row.Children.Add(IBtn("down","单节点下载测速",()=>DownloadDialog(n),size:27,iconSize:15));
        if(n.Group)row.Children.Add(IBtn("chevron","进入策略组",()=>{_group=n.Name;_filter="";_nodesPage=0;Page(false);},size:27,iconSize:14));
        row.Children.Add(fav);row.At(Horizontal.Right);
        controls.Children.Add(row);
        if(n.Name is not ("REJECT" or "REJECT-DROP" or "PASS" or "PASS-RULE" or "COMPATIBLE"))
        {
            var latency=Click(HStack(ping==null?Icon("speed",13.5,"Muted").M(right:4):null,
                T(ping==null?"测速":Ping(ping),12.1,PingColor(ping),true)),()=>StartTest([n.Name]),height:25,padding:Pad(6),tip:"测试此节点的延迟");
            controls.Children.Add(latency.At(Horizontal.Right).M(top:3));
        }
        var card=new Grid {Height=88};
        var layout=Columns("auto *",mark.At(Horizontal.Center,Vertical.Center).M(right:10),label);
        var body=Click(layout,ChooseNode,chosen?"Selected":"Card",chosen?"Accent":"Edge",14,
            padding:new Thickness(15,0,n.Group?69:64,0),tip:n.Name+"\n"+NodeType(n)+(n.Provider!=null?" · "+n.Provider:""));
        card.Children.Add(body);card.Children.Add(controls.At(Horizontal.Right).M(right:10));
        return card;
    }
    void SelectNode(string group,string name,bool dismiss=false)
    {
        void Apply(bool consent)=>Run(t=>C.Choose(group,name,t,consent),"正在切换节点",dismiss?"选择已保存":null,dismiss);
        if(!C.Catalog.DirectAlias(name)){Apply(false);return;}
        BringBack();
        Ask("确认使用直连别名？",$"「{name}」会绕过代理直接连接。确认后将为此组保存直连选择。","允许直连",()=>Apply(true),true);
    }
    void QuickSelect(Node n)
    {
        var groups=C.Catalog.Nodes.Values.Where(g=>g.Selectable&&g.Members.Contains(n.Name)).ToList();
        if(groups.Count==0) {Notify("此节点未被可选策略组引用。");return;}
        var list=VStack();
        foreach(var g in groups)
        {
            list.Children.Add(Click(Columns("* auto",T(g.Name,14),Icon(g.Now==n.Name?"check":"chevron",17,g.Now==n.Name?"Accent":"Muted")),
                ()=>SelectNode(g.Name,n.Name,true),height:44,padding:Pad(10)));
        }
        Modal("选择目标策略组",list,width:420,subtitle:n.Name);
    }
    void DownloadDialog(Node node)
    {
        if(C.Active is not {} p)return;
        var endpoint=EditBox(DownloadTest.DefaultAddress);
        bool compare=false;
        var layout=VStack(Label("下载测试文件"),endpoint,
            P("通过此节点下载最多 5 MiB，会使用订阅流量。不会切换当前节点。",12.7,"Sub").M(top:12),
            Setting("对比下载时的响应","向设置里的测速地址额外请求最多 5 次，比较下载前和下载中的网页响应时间。",
                Switch(false,v=>compare=v,"对比下载时的响应")));
        if(C.Connected&&C.Prefs.Transport==Transport.Tun)
            layout.Children.Add(P("TUN 正在运行，系统路由可能影响本次测速结果。",12.5,"Warn").M(top:8));
        void Start()
        {
            Run(async token=>
            {
                var result=await DownloadTest.Run(C.Package,C.Prefs,p,node,endpoint.Text.Trim(),token,compare);
                _rates[(p.Id,node.Name)]=result;
                var readout=VStack(T(Size(result.BytesPerSecond,true),27,"Accent",true),
                    P($"已接收 {Size(result.Bytes)}，正文传输耗时 {result.Elapsed.TotalSeconds:0.000} 秒。",13,"Sub").M(top:12),
                    P("结果是本次单连接样本的平均下载速度，未计入握手时间。",12.5,"Muted").M(top:6));
                if(result.Responses is {} times)
                {
                    static string TimeLabel(int? ms)=>ms is int value?value+" ms":"—";
                    FrameworkElement Timing(string label,int? value)=>VStack(
                        T(label,12.5,"Muted"),T(TimeLabel(value),18,"Ink",true).M(top:4));
                    readout.Children.Add(Columns("* *",Timing("下载前",times.Before),Timing("下载中",times.During)).M(top:20));
                    var hint=times.Before==null?"测速地址未能正常响应，已保留下载结果。":
                        times.Attempts==0?"本次下载很快结束，未取得下载中的响应时间。":
                        times.Samples==0?"下载时请求超时或未成功，请重试。":
                        $"从发出请求到收到响应头。下载中取 {times.Samples} 次成功请求的中位数。";
                    readout.Children.Add(P(hint,12.5,"Muted").M(top:9));
                }
                Modal("下载测速结果",readout,width:440,subtitle:node.Name);
                if(_current==Section.Nodes)Page(false);
            },"正在测试下载速度");
        }
        Modal("下载测速",layout,Start,"开始测试",520,subtitle:node.Name);
    }
    void LoadNodes()=>Run(C.LoadLiveNodes,"正在读取代理集合");
    void TestGroup()
    {
        if(C.Testing){C.CancelTests();return;}
        if(C.Active==null){ProfileDialog();return;}
        if(_visibleNodes.Count==0&&C.Catalog.Providers.Count>0&&!C.Probing&&!C.Connected){LoadNodes();return;}
        var nodes=_visibleNodes.Where(n=>!n.BuiltIn&&!n.Group).Select(n=>n.Name).ToList();
        if(nodes.Count==0)nodes=_visibleNodes.Where(n=>!n.BuiltIn).Select(n=>n.Name).ToList();
        StartTest(nodes);
    }
    async void StartTest(List<string> names)
    {
        if(C.Testing){Notify("已有测速任务正在进行。");return;}
        if(names.Count==0){ Notify("没有可测速的节点。");return;}
        try
        {
            var task=C.TestNodes(names);
            if(_current==Section.Nodes)Page(false);
            await task;
            int count=names.Count(n=>C.Delay(n)>0);
            Notify($"测速完成 · {count} / {names.Count} 可用，未切换节点",count==0);
        }
        catch(OperationCanceledException){Notify("测速已停止");}
        catch(Exception ex){Report(ex);}
    }
    void ProviderDialog(bool rules,Profile? owner=null)
    {
        if((owner??C.Active) is not {} profile)return;
        bool active=C.Active?.Id==profile.Id;
        var names=rules?C.RulesFor(profile.Id).Sets:C.Catalog.Providers;
        var items=VStack();
        foreach(var name in names)
            items.Children.Add(Columns("* auto",T(name,14).Tip(name),active?Btn("更新",()=>Run(t=>C.RefreshProvider(name,rules,t,profile.Id),"正在更新集合","集合已更新"),"refresh","soft",31,10):Badge("未启用","Muted","Well")).M(bottom:12));
        Modal(rules?"规则集合":"代理集合",items,width:455,subtitle:"「"+profile.Title+"」"+(active?" · 仅更新所选集合。":" · 启用这份配置后可更新集合。"));
    }
}
