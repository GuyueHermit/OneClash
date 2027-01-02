using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    const int NodePageSize=36;
    TextBox? _nodeSearch;
    Action? _nodeProgress;
    long _lastPaint;
    List<Node> _visibleNodes=[];
    static readonly (string,string)[] SortOptions=[("默认排序","默认排序"),("延迟优先","延迟优先"),("名称排序","名称排序")];
    Action? _testDetails;
    internal static string ProbeText(ProbeProgress probes,bool stopping=false)
    {
        var status=$"已探测 {probes.Received}/{probes.Total}";
        if(stopping)status+=$" · 已核验 {probes.Verified} 项可保留";
        if(probes.Pending>0)status+=$" · {probes.Pending} 项待核验";
        if(probes.Unavailable>0)status+=$" · {probes.Unavailable} 项不可比";
        return status;
    }
    string ProgressText()=>C.Probes is {} probes?ProbeText(probes):$"测速 {C.Tested} / {C.TestCount}";
    void FinishMeasurement()
    {
        if(_exiting)return;
        // A report can open and close before a background redraw gets its turn.
        // Restore commands now, leaving any sort to the input-safe redraw.
        _nodeProgress?.Invoke();
        if((_headerProgress!=null)!=C.Testing)Header();
        RequestRedraw();
    }
    void TestChanged()
    {
        if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(TestChanged);return;}
        if(_exiting||(!_preview&&(!IsVisible||WindowState==WindowState.Minimized)))return;
        long now=Environment.TickCount64;
        if(now-_lastPaint<100&&C.Tested!=C.TestCount)return;
        _lastPaint=now;
        _testDetails?.Invoke();
        if(_headerProgress!=null)_headerProgress.Text=ProgressText();
        _nodeProgress?.Invoke();
    }
    static string NodeType(Node n)=>n.Type.ToLowerInvariant() switch
    {
        "select" or "selector"=>"手动选择","urltest" or "url-test"=>"订阅自动策略","load-balance" or "loadbalance"=>"负载均衡",
        "fallback"=>"故障转移","shadowsocks" or "ss"=>"Shadowsocks","shadowsocksr" or "ssr"=>"ShadowsocksR",
        "vmess"=>"VMess","vless"=>"VLESS","trojan"=>"Trojan","socks5"=>"SOCKS5","http"=>"HTTP",
        "direct"=>"直连","reject"=>"拒绝","hysteria2"=>"Hysteria 2",_=>n.Type
    };

    internal static bool MatchesNode(Node n,string term)
    {
        string aliases=n.Type.ToLowerInvariant() switch
        {
            "ss" or "shadowsocks"=>"ss shadowsocks","ssr" or "shadowsocksr"=>"ssr shadowsocksr",
            "hy2" or "hysteria2" or "hysteria 2"=>"hy2 hysteria2 hysteria 2",
            "wireguard" or "wg"=>"wg wireguard","socks5"=>"socks socks5",_=>""
        };
        return n.Name.Contains(term,StringComparison.OrdinalIgnoreCase)||
            n.Provider?.Contains(term,StringComparison.OrdinalIgnoreCase)==true||
            n.Type.Contains(term,StringComparison.OrdinalIgnoreCase)||
            NodeType(n).Contains(term,StringComparison.OrdinalIgnoreCase)||
            aliases.Contains(term,StringComparison.OrdinalIgnoreCase);
    }
    bool CanBenchmark(Node n)=>n.Type!="Provider"&&C.Active is {} profile&&C.Catalog.ProbeTarget(n.Name,profile,C.Connected)!=null;
    bool CanMeasure(Node n)=>n.Group&&!n.Automatic?!n.BuiltIn&&n.Restriction==null&&n.Type!="Provider":CanBenchmark(n);
    string ProbeHint(Node n)=>n.Automatic&&C.Active is {} p&&C.Catalog.ProbeTarget(n.Name,p,C.Connected) is {} member
        ?(n.Now.Length>0?"测当前出口 · ":"离线测组内首个可测节点 · ")+member:"";
    static bool SameDirectory(Catalog before,Catalog after)
    {
        if(ReferenceEquals(before,after))return true;
        if(before.Nodes.Count!=after.Nodes.Count||!before.Providers.SequenceEqual(after.Providers))return false;
        foreach(var (key,node) in before.Nodes)
            if(!after.Nodes.TryGetValue(key,out var other)||node.Now!=other.Now||node.Type!=other.Type||
                node.Restriction!=other.Restriction||node.Provider!=other.Provider||before.Proof(key)!=after.Proof(key)||node.Hidden!=other.Hidden||!node.Members.SequenceEqual(other.Members))return false;
        return true;
    }
    static string GroupArt(Node? group,bool allNodes)
    {
        if(allNodes)return "node_plane.png";
        if(group==null)return "node_star.png";
        if(group.Name=="GLOBAL")return "node_badge.png";
        return group.Type.ToLowerInvariant() switch
        {
            "fallback"=>"node_shield.png",
            "urltest" or "url-test"=>"node_wand.png",
            "load-balance" or "loadbalance"=>"node_target.png",
            "relay"=>"node_cloud.png",
            "direct"=>"node_bolt.png",
            "select" or "selector"=>"node_globe.png",
            _=>"node_star.png"
        };
    }
    static Border ArtTile(string asset,double size=46,double artSize=34)
    {
        var tile=Box(Art(asset,artSize),"Selected",Math.Round(size*.32),border:"Edge");
        tile.Width=tile.Height=size;tile.VerticalAlignment=Vertical.Center;tile.HorizontalAlignment=Horizontal.Center;
        return tile;
    }

    sealed record NodeLine(Node Node,FrameworkElement Row,Dictionary<string,Button> Actions,Action Update);
    FrameworkElement NodesView()
    {
        _visibleNodes=[];
        if(C.Active is not {} p)return NoProfile();
        var catalog=C.Catalog;
        var mode=C.Prefs.Mode;
        var visit=Visit(p);
        visit.Resolve(catalog,mode);
        var spot=visit.Here;
        if(C.Testing)FreezeDelays();
        var group=catalog.Nodes.GetValueOrDefault(visit.Group);
        bool held=group!=null&&catalog.IsHeld(group,p);
        var groupChoices=new List<(string Key,Node? Group)>();
        foreach(var item in catalog.Nodes.Values.Where(n=>n.Group&&!n.Hidden).OrderBy(n=>n.Name=="GLOBAL"))
            groupChoices.Add((item.Name,item));
        groupChoices.Add((NodeVisit.All,null));
        int activeIndex=group==null?groupChoices.Count-1:groupChoices.FindIndex(e=>e.Group!=null&&e.Key==group.Name);
        if(activeIndex<0)activeIndex=groupChoices.Count-1;
        bool allNodes=group==null;
        bool requestedCards=C.State.NodeCards;
        bool cards=!allNodes||requestedCards;
        var back=visit.CanReturn?Identify(IBtn("back","返回上一级",()=>BackInNodes(),size:36),"nodes.back"):null;
        var search=_nodeSearch=Identify(EditBox(spot.Filter,false,37),"nodes.search","搜索节点名称、来源或协议");
        var find=InputWithHint(search,"名称、来源或协议",true);
        var sort=Identify(Choice(SortOptions,spot.Sort,s=>{RememberPage();spot.Sort=s;spot.Top();Page(false);},112),
            "nodes.sort","节点排序 · "+spot.Sort);
        var stars=Identify(IBtn("star",spot.Stars?"显示所有节点":"只看收藏",()=>
        {
            RememberPage();spot.Stars=!spot.Stars;spot.Top();Page(false);
        },spot.Stars?"Warn":"Sub",37,18,spot.Stars),"nodes.stars");
        stars.Background=B(spot.Stars?"Peach":"Card");stars.BorderBrush=B("Edge");stars.BorderThickness=new(1);
        var amount=T("",13,"OnSolid",true);
        var start=Identify(Btn("测延迟",TestGroup,"speed","primary",37,10,amount),"nodes.delay");
        var more=Identify(Btn("更多测速",MeasurementMenu,null,"outline",37,10),"nodes.measure");
        Button StopButton()=>Identify(Btn("停止测速",C.BindStopTest(),"stop","danger",37,12),"nodes.stop");
        var shownTest=C.TestHandle;
        var stop=StopButton();
        var test=new Grid();test.Children.Add(start);test.Children.Add(stop);
        var top=Columns("auto 1.24* auto auto auto auto",back?.M(right:6),find.M(left:8),sort.M(left:8),
            stars.M(left:8),test.M(left:8),more.M(left:8));
        var count=T("",13,"Sub");
        System.Windows.Automation.AutomationProperties.SetItemStatus(stars,spot.Stars?"已选中":"未选中");
        var tools=HStack();
        if(group is {Automatic:true}&&p.Selection.ContainsKey(group.Name))
            tools.Children.Add(Btn("恢复自动",()=>Run(t=>C.Choose(group.Name,"",t),"正在恢复自动选择","已恢复自动选择"),"refresh","link",34,8));
        if(catalog.Providers.Count>0&&!C.Connected&&!C.Probing)
            tools.Children.Add(Btn(C.ProviderLoading?"读取中…":"加载节点",LoadNodes,"down","link",34,8));
        if(catalog.Providers.Count>0)
            tools.Children.Add(Btn("代理集合",()=>ProviderDialog(false),"subscriptions","ghost",34,8));
        if(allNodes)
            tools.Children.Add(Identify(Btn(requestedCards?"列表视图":"卡片视图",()=>Run(_=>C.Display(cards:!requestedCards)),null,"link",34,8),"nodes.layout"));
        var status=Columns("* auto",count.M(right:8),tools).M(0,6,0,6);
        string MainTitle(Node? item,bool all)=>all?"全部节点":item!.Name;
        string Current(Node? item,bool all,bool heldNow)
        {
            if(all)return "浏览全部策略组";
            if(heldNow)return item!.Now.Length>0?item.Now:"当前选择不可用";
            return item!.Now.Length>0?item.Now:item.Automatic?"自动选择中":"尚未选择";
        }
        var mainTitle=MainTitle(group,allNodes);
        var mainSub=Current(group,allNodes,held);
        string mainBadge=allNodes?"跨组":held?"需重选":group!.Selectable?group.Automatic?(p.Selection.ContainsKey(group.Name)?"已指定":"自动选择"):NodeType(group):"仅查看";
        var mainHeader=Identify(Click(Columns("auto * auto auto",ArtTile(GroupArt(group,allNodes),46,34).M(right:12),
            VStack(LineName(mainTitle,17,"Ink",true),LineName(mainSub,12.5,"Sub").M(top:2)).At(Horizontal.Stretch),
            Badge(mainBadge,held?"Bad":"Sub","Well").M(right:8),Icon("chevron",16,"Muted")),
            ()=>OpenGroup(allNodes?NodeVisit.All:group!.Name,false),padding:new Thickness(0,0,0,2),radius:12,tip:"查看策略组 · "+mainTitle),
            "nodes.group","策略组 · "+mainTitle);
        var sideStack=VStack();
        if(groupChoices.Count>1)sideStack.Children.Add(T("其他策略组",12.5,"Sub",true).M(4,0,0,8));
        for(int gi=0;gi<groupChoices.Count;gi++)
        {
            if(gi==activeIndex)continue;
            var entry=groupChoices[gi];
            Node? cardGroup=entry.Group;
            bool sideAll=cardGroup==null;
            string key=entry.Key,groupTitle=MainTitle(cardGroup,sideAll),kind=sideAll?"跨组":NodeType(cardGroup!);
            bool sideHeld=cardGroup!=null&&catalog.IsHeld(cardGroup,p);
            string now=sideAll?"浏览全部策略组":sideHeld?"需重选":Current(cardGroup,false,false);
            var body=Columns("auto * auto auto",ArtTile(GroupArt(cardGroup,sideAll),42,31).M(right:12),
                VStack(LineName(groupTitle,15,"Ink",true),LineName(now,12.5,"Sub").M(top:3)).At(Horizontal.Stretch),
                T(kind,12,"Sub").M(right:8),Tile("chevron","Accent","Selected",30,14));
            var card=Identify(Click(body,()=>OpenGroup(key,false),bg:"Card",border:"Edge",padding:new Thickness(14,11,12,11),radius:16,
                tip:"打开策略组 · "+groupTitle),"nodes.group."+gi,"策略组 · "+groupTitle);
            sideStack.Children.Add(card.M(bottom:10));
        }
        if(groupChoices.Count<=1)sideStack.Children.Add(T("暂无其他策略组",13,"Muted").M(4,4,0,0));
        var groups=Identify(Scroll(sideStack),"nodes.groups","策略组卡片");
        groups.Margin=new Thickness(2,0,0,0);
        var holder=new Border();
        var footer=new Border();
        var grid=new UniformGrid {Columns=1,VerticalAlignment=Vertical.Top};
        var list=Identify(Scroll(grid),"nodes.list","节点比较");
        bool compact=false;
        var lines=new List<NodeLine>();
        var slots=new List<(Border Frame,Node Item,int Index)>();
        double step=cards?104:57;
        void Materialize(bool fromTop=false)
        {
            int cols=grid.Columns;
            double offset=fromTop?0:list.VerticalOffset;
            int first=Math.Max(0,(int)(offset/step)-1)*cols;
            int end=Math.Min(slots.Count,((int)Math.Ceiling((offset+(list.ViewportHeight>0?list.ViewportHeight:555))/step)+2)*cols);
            for(int i=first;i<end;i++)
            {
                var slot=slots[i];
                if(slot.Frame.Tag is NodeLine cached){cached.Update();continue;}
                var line=NodeItem(slot.Item,group,p,cards,slot.Index,held);
                if(!cards)ShowDownload((Grid)line.Row,!compact);
                slot.Frame.Tag=line;
                slot.Frame.Child=line.Row;
                lines.Add(line);
                line.Update();
            }
        }
        var title=cards?null:NodeHeading();
        var memberArea=Rows("auto * auto",title,holder,footer);
        var mainCard=Card(Rows("auto *",mainHeader.M(bottom:8),memberArea),new Thickness(18,16,10,10));
        var content=new Grid{Margin=new Thickness(0,8,0,0)};
        content.ColumnDefinitions.Add(new(){Width=new GridLength(1.45,GridUnitType.Star)});
        content.ColumnDefinitions.Add(new(){Width=new GridLength(14)});
        content.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        Grid.SetColumn(mainCard,0);Grid.SetColumn(groups,2);
        content.Children.Add(mainCard);content.Children.Add(groups);
        var root=Rows("auto auto *",top,status,content);
        void Resize()
        {
            int columns=cards?(list.ActualWidth>=330?2:1):1;
            if(columns!=grid.Columns)grid.Columns=columns;
            bool narrow=list.ActualWidth<753;
            if(!cards&&narrow!=compact)
            {
                compact=narrow;
                ShowDownload(title!,!compact);
                foreach(var line in lines)ShowDownload((Grid)line.Row,!compact);
            }
        }
        list.SizeChanged+=(_,_)=>{Resize();Materialize();};
        list.ScrollChanged+=(_,args)=>
        {
            if(args.OriginalSource!=list)return;
            if(title!=null)title.Margin=new(0,0,Math.Max(0,list.ActualWidth-list.ViewportWidth),0);
            Materialize();
        };
        var scope=C.Samples;
        bool pendingSort=C.Testing,sortedOnline=false;
        int sortedRevision=0;
        DateTimeOffset sortedAt=default,nextChange=DateTimeOffset.MaxValue;
        int DelayRank(string key)
        {
            if(_delayOrder!=null)return _delayOrder.GetValueOrDefault(key,int.MaxValue);
            if(!sortedOnline||C.PreviousDelay(key) is not {} sample)return int.MaxValue;
            var change=sample.NextChange(sortedAt);
            if(change<nextChange)nextChange=change;
            return sample.Rank(sortedOnline,sortedAt);
        }
        bool SortDue()=>spot.Sort=="延迟优先"&&!C.Testing&&(pendingSort||sortedRevision!=C.DelayRevision||sortedOnline!=C.Connected||
            DisplayNow<sortedAt||DisplayNow>=nextChange);
        bool loaded=C.Probing||C.Connected;
        void Progress()
        {
            bool testing=C.Testing;
            pendingSort|=testing;
            bool transfer=testing?start.IsKeyboardFocused:stop.IsKeyboardFocused;
            if(testing&&shownTest!=C.TestHandle)
            {
                shownTest=C.TestHandle;
                transfer|=stop.IsKeyboardFocused;
                test.Children.Remove(stop);stop=StopButton();test.Children.Add(stop);
            }
            start.Visibility=testing?Visibility.Collapsed:Visibility.Visible;
            stop.Visibility=testing?Visibility.Visible:Visibility.Collapsed;
            if(transfer)(testing?stop:start).Focus();
            foreach(var line in lines)
            {
                if(list.IsArrangeValid&&list.IsAncestorOf(line.Row))
                {
                    double edge=line.Row.TranslatePoint(new(),list).Y;
                    if(edge+step<0||edge>list.ViewportHeight)continue;
                }
                line.Update();
            }
        }
        void Remember()
        {
            if(search.IsKeyboardFocusWithin)
            {
                spot.TextStart=search.SelectionStart;spot.TextLength=search.SelectionLength;
                spot.Action="search";spot.Focus=null;
            }
            else
            {
                foreach(var line in lines)
                foreach(var pair in line.Actions)
                    if(pair.Value.IsKeyboardFocusWithin){spot.Focus=line.Node.Name;spot.Action=pair.Key;}
            }
            if(holder.Child!=list||!list.IsArrangeValid)return;
            foreach(var slot in slots)
            {
                double edge=slot.Frame.TranslatePoint(new(),list).Y;
                if(edge+step>1)
                {
                    spot.First=slot.Item.Name;spot.Inset=edge;
                    return;
                }
            }
        }
        void Restore()
        {
            if(spot.First==null&&spot.Focus==null&&spot.Action==null){list.ScrollToTop();return;}
            var anchor=slots.FirstOrDefault(row=>row.Item.Name==spot.First).Frame;
            string? action=spot.Action;
            double inset=spot.Inset;
            void Apply()
            {
                if(_body.Child!=root)return;
                if(anchor!=null&&list.IsAncestorOf(anchor))
                {
                    list.ScrollToVerticalOffset(Math.Max(0,anchor.TranslatePoint(new(),grid).Y-inset));
                    list.UpdateLayout();
                    Materialize();
                }
                var focus=lines.FirstOrDefault(row=>row.Node.Name==spot.Focus);
                if(_dialog.Visibility==Visibility.Visible)return;
                if(action=="search")
                {
                    search.Select(Math.Min(spot.TextStart,search.Text.Length),spot.TextLength);
                    if(search.IsVisible)search.Focus();
                }
                else if(action!=null&&focus!=null&&focus.Actions.TryGetValue(action,out var button)&&button.IsVisible)
                    button.Focus();
            }
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,Apply);
        }
        void Paint()
        {
            slots.Clear();lines.Clear();grid.Children.Clear();footer.Child=null;
            IEnumerable<Node> items=group==null?catalog.Nodes.Values.Where(n=>!n.BuiltIn&&!n.Group):
                group.Members.Distinct().Select(name=>catalog.Nodes.GetValueOrDefault(name)??new Node(name,"Provider",[],""));
            if(spot.Stars)items=items.Where(n=>p.Stars.Contains(catalog.StoreKey(n.Name)));
            string term=spot.Filter.Trim();
            if(term.Length>0)items=items.Where(n=>MatchesNode(n,term));
            sortedAt=DisplayNow;sortedOnline=C.Connected;sortedRevision=C.DelayRevision;nextChange=DateTimeOffset.MaxValue;
            _visibleNodes=spot.Sort switch
            {
                "名称排序"=>items.OrderBy(n=>n.Name,StringComparer.CurrentCultureIgnoreCase).ToList(),
                "延迟优先"=>items.OrderBy(n=>DelayRank(n.Name)).ToList(),
                _=>items.ToList()
            };
            AfterSearchFilter?.Invoke();
            int targets=LatencyTargets().Count;
            amount.Text=$" · {targets} 项";
            System.Windows.Automation.AutomationProperties.SetName(start,"测延迟"+amount.Text);
            var summary=new List<string>{_visibleNodes.Count==0?"暂无节点":$"{_visibleNodes.Count} 项"};
            if(targets!=_visibleNodes.Count)summary.Add($"{targets} 项可测");
            if(catalog.Usable!=catalog.Count)summary.Add($"可用 {catalog.Usable}/{catalog.Count}");
            if(mode==Routing.Direct)summary.Add("直连模式中");
            else if(mode==Routing.Global&&group?.Name!="GLOBAL")summary.Add("全局模式使用 GLOBAL 组");
            int nested=_visibleNodes.Count(n=>n.Group&&CanMeasure(n)&&!n.BuiltIn);
            if(nested>0)summary.Add($"含 {nested} 个策略组");
            count.Text=string.Join(" · ",summary);
            count.ToolTip=count.Text;
            Available(start,targets>0,"此范围没有可测节点");
            start.ToolTip=WithHint(targets==0?"此范围没有可测节点":$"测量全部匹配的 {targets} 项，不更改选择",ShortcutAction.Test);
            ToolTipService.SetShowOnDisabled(start,true);
            if(title!=null)title.Visibility=_visibleNodes.Count>0?Visibility.Visible:Visibility.Collapsed;
            if(_visibleNodes.Count==0)
            {
                bool materialize=catalog.Providers.Count>0&&!C.Connected&&!C.Probing&&!spot.Stars&&term.Length==0;
                holder.Child=materialize?Empty("nodes","需要加载代理集合","","加载节点",LoadNodes)
                    :Empty("search",spot.Stars&&term.Length==0?"本组还没有收藏":"没有匹配的节点",
                        "","显示全部",()=>
                        {RememberPage();spot.Filter="";spot.Stars=false;spot.Top();Page(false);});
                Progress();return;
            }
            holder.Child=list;
            int pages=(_visibleNodes.Count+NodePageSize-1)/NodePageSize;
            int page=spot.Locate(_visibleNodes,NodePageSize);
            foreach(var node in _visibleNodes.Skip(page*NodePageSize).Take(NodePageSize))
            {
                var frame=new Border{Height=step};
                slots.Add((frame,node,page*NodePageSize+slots.Count));
                grid.Children.Add(frame);
            }
            Materialize(fromTop:true);
            if(pages>1)
                footer.Child=Pager(page,pages,x=>{spot.Top(x);Paint();list.ScrollToTop();}).M(top:8);
            Progress();Restore();
        }
        search.TextChanged+=(_,_)=>{spot.Filter=search.Text;spot.Top();Paint();list.ScrollToTop();};
        Paint();
        _remember=Remember;
        _nodeProgress=Progress;
        _refreshNodes=()=>
        {
            if(C.Active!=p||C.Prefs.Mode!=mode||C.State.NodeCards!=requestedCards||!scope.Matches(C))return false;
            if(!C.Testing&&(loaded!=(C.Probing||C.Connected)||!SameDirectory(catalog,C.Catalog)))return false;
            if(SortDue())
            {
                pendingSort=false;
                Remember();Paint();
            }
            else Progress();
            return true;
        };
        _tick=()=>
        {
            if(C.Testing)return;
            if(SortDue()){RequestRedraw();return;}
            if(!C.Connected||SameDirectory(catalog,C.Catalog))
            {
                if(C.Connected)catalog=C.Catalog;
                Progress();return;
            }
            if(HoldingInput){_redrawAfterInput=true;return;}
            Page(false);
        };
        return root;
    }
    FrameworkElement Pager(int index,int pages,Action<int> change)
    {
        var prev=IBtn("back","上一页",()=>change(index-1));Available(prev,index>0,"已在第一页");
        var next=IBtn("arrow","下一页",()=>change(index+1));Available(next,index+1<pages,"已在最后一页");
        return HStack(prev,T($"{index+1} / {pages}",12.5,"Sub",true).M(10,0,10),next).At(Horizontal.Right);
    }

    const string NodeColumns="* 112 128 116";
    static void ShowDownload(Grid row,bool show)
    {
        row.ColumnDefinitions[2].Width=new(show?128:0);
        row.Children[2].Visibility=show?Visibility.Visible:Visibility.Collapsed;
    }
    static Grid NodeHeading()
    {
        var head=Columns(NodeColumns,T("节点名称  /  协议与来源",13,"Sub").M(left:14),
            T("延迟",13,"Sub").At(Horizontal.Right).M(right:10),T("最近下载",13,"Sub").At(Horizontal.Right).M(right:12),
            T("操作",13,"Sub").At(Horizontal.Center));
        head.Height=32;head.Margin=new(0,0,SystemParameters.VerticalScrollBarWidth,0);
        return head;
    }
    NodeLine NodeItem(Node n,Node? group,Profile profile,bool cards,int index,bool held)
    {
        bool chosen=!held&&group?.Now==n.Name&&group.Selectable;
        var shown=new NodeIntent(C,n,group);
        bool starred=profile.Stars.Contains(C.Catalog.StoreKey(n.Name));
        bool canSelect=group?.Selectable==true&&group.Restriction==null&&n.Type!="Provider"&&n.Restriction==null;
        string source=NodeType(n)+(n.Provider!=null?" · "+n.Provider:n.Group&&n.Now.Length>0?" · "+n.Now:"");
        if(n.Automatic&&n.Now.Length==0&&C.Catalog.ProbeTarget(n.Name,profile,C.Connected) is {} sample)
            source="离线取样 · "+sample;
        string detail=n.Name+"\n"+source;
        var actions=new Dictionary<string,Button>();
        Button ActionFor(string key,Button button,string description)
        {
            actions.Add(key,button);
            return Identify(button,$"node.{key}.{index}",description+" · "+n.Name);
        }
        double controlSize=cards?34:36,markSize=cards?22:19;
        var mark=chosen?Tile("check","OnSolid","Solid",markSize,cards?15:13):canSelect?new Border {
            Width=markSize,Height=markSize,CornerRadius=new(markSize/2+1),BorderBrush=B("Switch"),BorderThickness=new(1.5),VerticalAlignment=Vertical.Center
        }:(FrameworkElement)Icon(n.Group?"list":"nodes",cards?20:18,"Sub");
        var title=LineName(n.RawName,14,n.Restriction!=null?"Muted":chosen?"Accent":"Ink",true);
        string selected=group is {Automatic:true}?(profile.Selection.ContainsKey(group.Name)?"已固定":"自动命中"):"已选";
        var subtitle=LineName(source,13,"Sub").M(top:3);
        FrameworkElement identity;
        if(cards)
        {
            var top=Columns("* auto auto",title,n.Restriction!=null?T("不支持",12.5,"Muted").M(left:6):null,mark.M(left:10));
            identity=VStack(top,subtitle).At(Horizontal.Stretch);
        }
        else
        {
            var labels=Columns("* auto",title,n.Restriction!=null?T("不支持",13,"Muted").M(left:8):chosen?T(selected,13,"Accent",true).M(left:8):null);
            identity=Columns("28 *",mark.At(Horizontal.Left),VStack(labels,subtitle).At(Horizontal.Stretch));
        }
        void Choose()
        {
            if(C.Active?.Id!=profile.Id||C.Active.Body!=profile.Body||!shown.Current(C)){Notify("订阅已变化，请重新选择。",true);return;}
            if(n.Restriction!=null)NodeDetails(n,group);
            else if(canSelect)SelectNode(group!.Name,n.Name);
            else if(group==null)QuickSelect(n);
            else NodeDetails(n,group);
        }
        string select=n.Restriction!=null?"查看不支持原因":canSelect?n.Group?"选用这个组":"选用节点":group==null?"选择目标策略组":"查看详情";
        var body=ActionFor("choose",Click(identity,Choose,padding:cards?new Thickness(11,9,10,2):Pad(12,6),tip:select+" · "+detail),
            (chosen?"已选中 · ":"")+select+" · "+source);
        if(n.Restriction!=null){body.ToolTip=n.Restriction;identity.Opacity=.68;}
        System.Windows.Automation.AutomationProperties.SetItemStatus(body,n.Restriction??(chosen?"已选中":canSelect?"未选中":""));
        var fav=ActionFor("star",IBtn("star",starred?"取消收藏":"收藏节点",()=>
        {
            if(shown.Current(C)&&starred==C.Active?.Stars.Contains(C.Catalog.StoreKey(n.Name)))Run(_=>C.Star(n.Name));
        },starred?"Warn":"Sub",controlSize,cards?16:18,starred),starred?"已收藏，取消收藏":"收藏节点");
        System.Windows.Automation.AutomationProperties.SetItemStatus(fav,starred?"已收藏":"未收藏");
        var tools=HStack();
        if(n.Group&&!n.Hidden)tools.Children.Add(ActionFor("open",IBtn("chevron","查看组内成员",()=>UseShown(shown,()=>OpenGroup(n.Name,true)),size:controlSize,iconSize:cards?16:17),"查看组内成员"));
        else if(CanBenchmark(n))
        {
            const string cost="测下载 · 消耗流量";
            var download=ActionFor("download",IBtn("throughput",cost,()=>UseShown(shown,()=>DownloadDialog(n)),size:controlSize,iconSize:cards?16:17),cost);
            ToolTipService.SetShowsToolTipOnKeyboardFocus(download,true);
            tools.Children.Add(download);
        }
        tools.Children.Add(fav);
        tools.Children.Add(ActionFor("more",IBtn("more","节点详情和更多操作",()=>UseShown(shown,()=>NodeDetails(n,group)),size:controlSize,iconSize:cards?16:17),"节点详情和更多操作"));
        var time=T("",13,"Accent",true).At(Horizontal.Right);
        var latency=ActionFor("delay",Click(time,()=>UseShown(shown,()=>StartTest([n.Name])),padding:Pad(cards?8:10),height:cards?32:36,tip:"测试此节点的延迟"),"测延迟");
        ToolTipService.SetShowsToolTipOnKeyboardFocus(latency,true);
        latency.VerticalAlignment=Vertical.Center;
        void Hint()=>time.TextDecorations=latency.IsEnabled&&(latency.IsMouseOver||latency.IsKeyboardFocusWithin)
            ?TextDecorations.Underline:null;
        latency.MouseEnter+=(_,_)=>Hint();latency.MouseLeave+=(_,_)=>Hint();
        latency.IsKeyboardFocusWithinChanged+=(_,_)=>Hint();latency.IsEnabledChanged+=(_,_)=>Hint();
        if(!CanMeasure(n))
        {
            latency.Visibility=Visibility.Hidden;
            latency.IsHitTestVisible=false;
            latency.Focusable=false;
        }
        var rate=T("",13,"Sub").At(Horizontal.Right).M(right:12);
        void Update()
        {
            var sample=C.PreviousDelay(n.Name);
            bool old=sample?.Historical(C.Connected,DisplayNow)??false;
            int? delay=sample?.Value;
            string display=Ping(delay);
            string action=sample==null?"测延迟":"重测延迟";
            if(time.Text!=display)
            {
                time.Text=display;
                System.Windows.Automation.AutomationProperties.SetName(latency,$"{action} · {n.Name} · {display}");
            }
            string hint=sample is {At:{} stamp}?$"{action} · {stamp:MM-dd HH:mm:ss}":action;
            string status=sample?.Changed==true?"网络已变化":old?"历史测量":"";
            if(status.Length>0)hint+=" · "+status;
            System.Windows.Automation.AutomationProperties.SetItemStatus(latency,status);
            if(ProbeHint(n) is {Length:>0} route)hint+="\n"+route;
            if(!Equals(latency.ToolTip,hint))latency.ToolTip=hint;
            time.Foreground=B(PingColor(delay));
            var latest=C.Rate(n.Name);
            string value=latest==null?"—":Size(latest.BytesPerSecond,true);
            if(rate.Text!=value)rate.Text=value;
            Available(latency,CanMeasure(n)&&!C.Testing,n.Restriction??"请先停止正在进行的测速");
            if(actions.TryGetValue("download",out var download))Available(download,!C.Testing,"请先停止正在进行的测速");
        }
        if(cards)
        {
            tools.At(Horizontal.Left);
            var foot=Columns("* auto",tools,latency).M(6,0,6,3);
            var card=Box(Rows("* auto",body,foot),chosen?"Selected":"Hover",14,border:chosen?"Accent":"Edge");
            if(chosen)card.BorderThickness=new Thickness(1.5);
            return new(n,card.M(4,4,4,4),actions,Update);
        }
        tools.At(Horizontal.Right);
        var row=Columns(NodeColumns,body,latency,rate,tools);
        row.Height=56;row.Background=B(chosen?"Selected":"Card");row.Margin=new(0,0,0,1);
        return new(n,row,actions,Update);
    }
    internal readonly record struct NodeIntent(SampleScope Scope,int Stop,string Name,string? Group)
    {
        internal NodeIntent(Client client,Node member,Node? group):this(client.Samples,client.StopVersion,member.Name,group?.Name){}
        internal bool Current(Client c)=>Stop==c.StopVersion&&Scope.Matches(c,Name)&&c.Catalog.Nodes.ContainsKey(Name)&&
            (Group==null||c.Catalog.Nodes.TryGetValue(Group,out var g)&&g.Members.Contains(Name));
    }
    void UseShown(NodeIntent shown,Action action)
    {
        if(shown.Current(C))action();
        else Notify("订阅或节点已变化，请重新选择。",true);
    }
    void NodeDetails(Node n,Node? group)
    {
        var shown=new NodeIntent(C,n,group);
        Action Guard(Action action)=>()=>UseShown(shown,action);
        var name=P(n.Name,16,"Ink");
        if(n.Restriction is {} reason)
        {
            Modal("当前内核不支持",VStack(name,P(reason,14,"Sub").M(top:12),P("请选用可用节点或切回原内核。",13,"Sub").M(top:8)),width:420);
            return;
        }
        string rate=C.Rate(n.Name) is {} result?Size(result.BytesPerSecond,true):"未测";
        var prior=C.PreviousDelay(n.Name);
        var latency=prior is {} reading?"上次延迟 · "+Ping(reading.Value)+
            (reading.At is {} stamp?$" · {stamp:MM-dd HH:mm}":"")+
            (reading.Changed?" · 网络已变化":reading.At!=null?" · 网络未变":""):"延迟未测";
        var panel=VStack(name,P(NodeType(n)+" · "+(n.Provider??"订阅配置"),13,"Sub").M(top:8),
            P(latency,14,"Sub").M(top:14),P("最近下载 · "+rate,14,"Sub").M(top:6));
        if(ProbeHint(n) is {Length:>0} route)panel.Children.Add(P(route,13,"Sub").M(top:8));
        if(n.Group&&!n.Hidden)panel.Children.Add(Btn("查看组内成员",Guard(()=>{Dismiss();OpenGroup(n.Name,true);}),"chevron").M(top:16));
        if(group?.Selectable==true&&n.Group)
            panel.Children.Add(Btn("选用这个组",Guard(()=>{Dismiss();SelectNode(group.Name,n.Name);}),"check").M(top:10));
        if(!C.Testing&&CanMeasure(n))
            panel.Children.Add(Btn("测延迟",Guard(()=>{Dismiss();StartTest([n.Name]);}),"speed").M(top:10));
        if(!C.Testing&&CanBenchmark(n))
            panel.Children.Add(Btn(n.Automatic?"分组下载测速":"单节点下载测速",Guard(()=>DownloadDialog(n)),"throughput").M(top:10));
        Modal("节点详情",panel,width:455);
    }
    void SelectNode(string group,string name,bool dismiss=false)
    {
        var subject=C.Active;
        var scope=C.Samples;
        var version=C.StopVersion;
        void Apply(bool consent)
        {
            if(subject==null||!scope.Matches(C,name)||C.StopVersion!=version)
            {Notify("订阅或连接已变化，请重新选择节点。",true);return;}
            Run(t=>ApplySwitch(ct=>C.Choose(group,name,ct,consent),t),"正在切换节点",dismiss?"选择已保存":null,dismiss);
        }
        if(!C.Catalog.DirectAlias(name)){Apply(false);return;}
        BringBack();
        Ask("确认使用直连别名？",$"「{name}」会绕过代理直接连接。确认后将为此组保存直连选择。","允许直连",()=>Apply(true),true);
    }
    void QuickSelect(Node n)
    {
        var groups=C.Catalog.Nodes.Values.Where(g=>g.Selectable&&!g.Hidden&&g.Members.Contains(n.Name)).ToList();
        if(groups.Count==0) {Notify("此节点未被可选策略组引用。");return;}
        var list=VStack();
        foreach(var g in groups)
        {
            list.Children.Add(Click(Columns("* auto",T(g.Name,14),Icon(g.Now==n.Name?"check":"chevron",17,g.Now==n.Name?"Accent":"Muted")),
                ()=>SelectNode(g.Name,n.Name,true),height:44,padding:Pad(10),tip:"选用目标组 · "+g.Name));
        }
        Modal("选择目标策略组",list,width:420,subtitle:n.Name);
    }
    void DownloadDialog(Node node)=>BenchmarkDialog([node],true);
    async void LoadNodes()
    {
        if(C.ProviderLoading)return;
        try{await C.LoadLiveNodes();}
        catch(OperationCanceledException){}
        catch(Exception e){Report(e);}
    }
    List<string> LatencyTargets()=>_visibleNodes.Where(n=>CanMeasure(n)&&!n.BuiltIn)
        .Select(n=>n.Name).Distinct().ToList();
    void TestGroup()
    {
        if(C.Testing){Notify("已有测速任务正在进行。");return;}
        if(C.Active==null){ProfileDialog();return;}
        StartTest(LatencyTargets());
    }
    async void StartTest(List<string> names)
    {
        if(C.Testing){Notify("已有测速任务正在进行。");return;}
        if(names.Count==0){Notify("没有可测速的节点。");return;}
        var scope=C.Samples;
        FreezeDelays();
        try
        {
            var task=C.TestNodes(names);
            _nodeProgress?.Invoke();Header();
            var batch=await task;
            if(!scope.Matches(C))return;
            int count=batch.Responses;
            string missing=batch.Missing>0?$"，{batch.Missing} 项来源不可用":"";
            Notify($"延迟测试完成 · {count} / {names.Count} 项收到响应{missing}，未切换节点",count==0);
        }
        catch(OperationCanceledException)
        {
            string result=C.TestEndReason??"测速已停止";
            if(scope.Matches(C)&&C.LastLatency is {} stopped)
            {
                int kept=stopped.Items.Values.Count(v=>v is SampleStatus.Response or SampleStatus.Timeout or SampleStatus.Failed);
                int pending=stopped.Items.Values.Count(v=>v==SampleStatus.Unverified);
                result+=$" · 已保留 {kept} 项";
                if(pending>0)result+=$" · {pending} 项未核验";
                if(stopped.Missing>0)result+=$" · {stopped.Missing} 项不可比";
            }
            Notify(result);
        }
        catch(Exception ex){Report(ex);}
        finally{FinishMeasurement();}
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
