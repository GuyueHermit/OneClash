using System.Windows.Automation;
using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    string _flowFilter="",_flowSort="流量",_protocol="全部";
    int _flowPage;
    readonly ReadingPosition _flowPlace=new();
    FlowMatches? _flowMatches;
    // Keep unread identity separate from the current sort, page and row controls.
    // Ended requests retain only a count, never a reusable close command.
    sealed class FlowMatches(FlowTarget scope)
    {
        internal FlowTarget Scope=>scope;
        readonly HashSet<string> _pending=new(StringComparer.Ordinal);
        Dictionary<string,Flow>? _seen;
        string _filter="",_protocol="";
        internal int Ended {get;private set;}
        internal int Count=>_pending.Count;
        internal void Observe(List<Flow> matches,string filter,string protocol,bool watching)
        {
            if(_filter!=filter||_protocol!=protocol)
            {
                _pending.Clear();Ended=0;_seen=null;_filter=filter;_protocol=protocol;
            }
            var current=new Dictionary<string,Flow>(matches.Count,StringComparer.Ordinal);
            foreach(var item in matches)if(FlowTarget.Same(item,item))current.TryAdd(item.Id,item);
            if(_seen is {} previous)
            {
                Ended+=_pending.RemoveWhere(id=>!current.TryGetValue(id,out var item)||!FlowTarget.Same(previous[id],item));
                if(watching)foreach(var (id,item) in current)
                    if(!previous.TryGetValue(id,out var old)||!FlowTarget.Same(old,item))_pending.Add(id);
            }
            _seen=current;
        }
        internal int Reveal(List<Flow> sorted)
        {
            Ended=0;
            int index=sorted.FindIndex(item=>_pending.Contains(item.Id)&&_seen!.TryGetValue(item.Id,out var seen)&&
                FlowTarget.Same(seen,item));
            if(index>=0)_pending.Remove(sorted[index].Id);
            return index;
        }
    }
    static string Destination(Flow f)
    {
        var host=string.IsNullOrEmpty(f.Host)?f.Ip:f.Host;
        if(host.Length==0)return "目标未知";
        if(host.Contains(':'))host="["+host+"]";
        return f.Port.Length==0?host:host+":"+f.Port;
    }
    FrameworkElement FlowsView()
    {
        if(!C.Connected||C.Runtime is not {} session)
        {
            _flowMatches=null;
            var view=AccessView.Read(C);
            return Empty("connections","当前没有活动连接","",
                view.Action,BindPower(view));
        }
        var batch=new FlowTarget(session,C.Active?.Id,null);
        if(_flowMatches?.Scope.Current(C)!=true)
        {
            _flowMatches=new(batch);_flowPage=0;_flowPlace.Top();
        }
        var changes=_flowMatches;
        var search=Identify(EditBox(_flowFilter,false,37),"flows.search");
        var rows=VStack();
        var scroller=Identify(Scroll(rows),"flows.list");
        var anchors=new Dictionary<string,FrameworkElement>();
        var footer=T("",12.5,"Sub");
        footer.VerticalAlignment=Vertical.Center;
        var notice=T("",13,"Sub");
        var pages=new Border();
        var visible=new List<(Flow Original,Action<Flow?> Update)>();
        List<Flow>? fixedList=null;
        Traffic? prior=null;
        bool refreshing=false;
        var clear=Identify(Btn("清空筛选",()=>
        {
            _protocol="全部";_flowFilter="";_flowPage=0;_flowPlace.Top();Page(false);
        },style:"ghost",inset:8),"flows.clear");
        var kill=Identify(Btn("关闭全部",()=>Ask("关闭全部连接？",
            "将中断当前会话的全部请求，包括筛选以外的请求。应用仍可建立新连接。","确认关闭全部",
            ()=>DropFlow(batch),true),"close","danger",34,10),"flows.closeAll");
        Button additions=null!;
        var protocol=Choice(new[]{("全部协议","全部"),("TCP","TCP"),("UDP","UDP")},_protocol,t=>{_protocol=t;Reset();},110,true);
        var sort=Choice(new[]{("流量排序","流量"),("最新连接","最新"),("进程排序","进程")},_flowSort,t=>{_flowSort=t;Reset();},112,true);
        additions=Identify(Btn("查看新匹配",()=>Draw(true,reveal:true),style:"link",height:34,inset:8),"flows.new");
        additions.Visibility=Visibility.Collapsed;
        var refresh=Identify(IBtn("refresh","刷新连接列表",()=>{Draw(true);refreshing=true;_=C.Poll(true);}),"flows.refresh");
        var controls=Columns("* auto auto auto auto",InputWithHint(search,"搜索目标、进程、规则或节点",true),
            clear.M(left:4),protocol.M(left:4),sort.M(left:8),refresh.M(left:8));
        const string widths="2.2* 1.55* 1* .85* 36";
        var labels=Box(Columns(widths,T("目标 / 进程",12.5,"Sub"),T("代理链 / 规则",12.5,"Sub"),T("下载 / 上传",12.5,"Sub"),
            T("协议 / 时长",12.5,"Sub"),null),"Well",10,Pad(13,10));
        void Reset()
        {
            _flowPage=0;_flowPlace.Top();scroller.ScrollToTop();Draw(true);
        }
        void Draw(bool rebuild=false,bool reveal=false)
        {
            if(!batch.Current(C)||_dialog.Visibility==Visibility.Visible||!rebuild&&HoldingInput)return;
            if(reveal&&C.TrafficReadFailed){Notify("连接读取失败，请先刷新。",true);return;}
            var latest=C.FlowDetails;
            string filter=_flowFilter.Trim();
            bool filtering=filter.Length!=0||_protocol!="全部";
            bool freeze=filtering||scroller.IsKeyboardFocusWithin||scroller.IsMouseOver||_flowPage!=0;
            Available(clear,filtering||search.Text.Length!=0,"当前没有筛选条件");
            Available(kill,latest is {Count:>0}&&!C.TrafficReadFailed,C.TrafficReadFailed?"读取失败，请先刷新":"尚未取得可关闭的连接");
            string stamp=C.FlowTime?.ToLocalTime().ToString("HH:mm:ss")??"";
            notice.Text=C.TrafficReadFailed?(latest==null?"读取失败，请刷新或运行诊断":"读取失败 · 上次更新 "+stamp+" · 请重试"):
                latest==null?"正在获取连接明细…":(freeze?"已固定顺序   ·   ":"")+stamp;
            notice.Foreground=B(C.TrafficReadFailed?"Bad":"Sub");
            if(!rebuild&&latest==prior&&fixedList!=null)return;
            if(refreshing&&latest!=prior){refreshing=false;rebuild|=!scroller.IsMouseOver&&!scroller.IsKeyboardFocusWithin;}
            prior=latest;
            bool Fits(Flow f)=>(_protocol=="全部"||f.Network==_protocol)&&
                (filter.Length==0||string.Join(' ',f.Host,f.Ip,f.Application,f.Port,f.Chain,f.Rule).Contains(filter,StringComparison.OrdinalIgnoreCase));
            var matches=(latest?.Flows??[]).Where(Fits).ToList();
            const int size=25;
            if(latest!=null)changes.Observe(matches,filter,_protocol,freeze);
            void NewMatches()
            {
                var pending=changes.Count+changes.Ended;
                additions.Visibility=pending>0?Visibility.Visible:Visibility.Collapsed;
                Available(additions,!C.TrafficReadFailed,"读取失败，请刷新");
                AutomationProperties.SetName(additions,$"查看新匹配 · {changes.Count} 条活动，{changes.Ended} 条已结束");
                if(pending>0)footer.Text+=$" · 新增 {pending:N0}";
            }
            var data=matches;
            if(!rebuild&&freeze&&fixedList is {Count:>0}&&latest!=null)
            {
                // Keep the whole filtered order, including the pages the user hasn't
                // visited. A reused kernel ID is a new target, never the old button.
                var live=new Dictionary<string,Flow>();
                foreach(var f in matches)live.TryAdd(f.Id,f);
                var kept=new List<Flow>(matches.Count);
                foreach(var original in fixedList)
                {
                    if(!live.TryGetValue(original.Id,out var item)||!FlowTarget.Same(original,item))continue;
                    kept.Add(item);live.Remove(original.Id);
                }
                int ended=fixedList.Count-kept.Count;
                if(ended>0&&(scroller.IsKeyboardFocusWithin||scroller.IsMouseOver))
                {
                    foreach(var (original,update) in visible)
                        update(matches.FirstOrDefault(f=>FlowTarget.Same(original,f)));
                    footer.Text=$"匹配 {matches.Count:N0} · 已结束 {ended:N0}";
                    NewMatches();
                    return;
                }
                kept.AddRange(live.Values);
                data=kept;
            }
            else data=(_flowSort switch{
                "进程"=>matches.OrderBy(x=>x.Application),"最新"=>matches.OrderByDescending(x=>x.Start),_=>matches.OrderByDescending(x=>x.Up+x.Down)
            }).ToList();
            Flow? highlight=null;
            if(reveal)
            {
                int ended=changes.Ended;
                int index=changes.Reveal(data);
                if(index>=0)
                {
                    highlight=data[index];
                    _flowPage=index/size;_flowPlace.Top();scroller.ScrollToTop();
                }
                if(ended>0)Notify($"有 {ended} 条新匹配已结束");
            }
            fixedList=data;
            int count=Math.Max(1,(data.Count+size-1)/size);
            _flowPage=Math.Clamp(_flowPage,0,count-1);
            footer.Text=latest==null?"尚未取得明细":$"显示 {data.Count:N0} / {latest.Count:N0} 条连接"+
                (changes.Count+changes.Ended==0&&latest.Memory>0?"    ·    内核内存 "+BinaryBytes(latest.Memory):"");
            NewMatches();
            pages.Child=count==1?null:Pager(_flowPage,count,i=>{_flowPage=i;prior=null;Draw();scroller.ScrollToTop();});
            var slice=data.Skip(_flowPage*size).Take(size).ToArray();
            bool append=!rebuild&&visible.Count>0&&visible.Count<=slice.Length&&
                visible.Select(x=>x.Original).Zip(slice,FlowTarget.Same).All(b=>b);
            if(append)
            {
                for(int i=0;i<visible.Count;i++)visible[i].Update(slice[i]);
            }
            else {rows.Children.Clear();anchors.Clear();visible.Clear();}
            foreach(var f in slice.Skip(visible.Count))
            {
                string destination=Destination(f),process=f.Application.Length==0?"未知进程":f.Application;
                string description=destination+" · "+process+" · "+f.Network+" · 第 "+(visible.Count+1)+" 项";
                Flow current=f;
                var body=VStack(T(destination,13.5,"Ink",true),T(process,12.5,"Sub").M(top:3));
                var target=Identify(Click(body.At(Horizontal.Stretch),()=>FlowDialog(batch with{Item=current}),tip:destination+" · 查看详情"),
                    "flows.detail."+f.Id,"查看详情 · "+description);
                string chain=f.Chain.Length==0?"代理链未知":f.Chain,rule=f.Rule.Length==0?"规则未知":f.Rule;
                var route=VStack(T(chain,13.2).Tip(chain),T(rule,12.5,"Sub").M(top:3).Tip(rule));
                var down=T("",12.5,"Down");var up=T("",12.5,"Up");
                var duration=T("",12.5,"Sub");
                var protocolBox=VStack(T(f.Network.Length==0?"未知":f.Network,12.5,"Sub",true),duration.M(top:3));
                var action=Identify(IBtn("close","确认关闭这条连接",()=>FlowDialog(batch with{Item=current}),size:34,iconSize:16),
                    "flows.close."+f.Id,"关闭连接 · "+description);
                void Update(Flow? item)
                {
                    if(item!=null)current=item;
                    down.Text=BinaryBytes(current.Down);up.Text=BinaryBytes(current.Up);
                    duration.Text=item==null?"已结束":current.Start==default?"未知":Duration(DateTimeOffset.Now-current.Start);
                    Available(action,item!=null&&FlowTarget.Same(f,f)&&!C.TrafficReadFailed,"无法确认这条连接的身份");
                    AutomationProperties.SetHelpText(action,action.IsEnabled?"":"原连接已结束或缺少标识，请刷新。");
                }
                Update(f);visible.Add((f,Update));
                var row=Columns(widths,target.M(right:12),route.At(Horizontal.Stretch).M(right:11),
                    VStack(down,up.M(top:3)).At(Horizontal.Stretch),protocolBox.At(Horizontal.Stretch),action);
                rows.Children.Add(row.M(13,10,8,10));rows.Children.Add(Line().M(12,0,12));anchors[f.Id]=row;
                if(highlight!=null&&FlowTarget.Same(highlight,f))RevealFlow(row,target);
            }
            if(data.Count==0)
            {
                string next=latest==null?"可刷新重试，或打开运行诊断。":filtering?"没有匹配项，请清空筛选或刷新。":"等待应用发起新的网络请求。";
                rows.Children.Add(VStack(Tile("connections","Muted","Well",44,22),P(next,14,"Sub").At(Horizontal.Center).M(top:10),
                    latest==null&&C.TrafficReadFailed?Btn("运行诊断",Diagnostics,"diagnostics").At(Horizontal.Center).M(top:12):null).M(top:54));
            }
        }
        search.TextChanged+=(_,_)=>{_flowFilter=search.Text;Reset();};
        _tick=()=>Draw();
        if(!_preview)_=C.Poll(true);
        KeepPlace(_flowPlace,scroller,anchors,search);
        Draw(true);
        var bottom=Columns("* auto auto",footer,additions,pages);
        bottom.MinHeight=34;
        var list=Card(Rows("auto * auto",labels,scroller,bottom.M(6,7,0)),new Thickness(11,11,11,7));
        return Rows("auto auto *",controls,Columns("* auto",notice,kill).M(4,9,0,9),list);
    }
    void RevealFlow(Grid row,Button target)
    {
        row.Background=B("Selected");
        AutomationProperties.SetItemStatus(target,"新匹配");
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(async ()=>
        {
            if(row.IsVisible&&_dialog.Visibility!=Visibility.Visible){target.Focus();row.BringIntoView();}
            await Task.Delay(2200);
            row.ClearValue(Panel.BackgroundProperty);
            AutomationProperties.SetItemStatus(target,"");
        }));
    }
    void DropFlow(FlowTarget target)=>Run(ct=>C.CloseFlow(target,ct),"正在关闭连接",target.Item==null?"已关闭全部连接":"已关闭连接");
    void FlowDialog(FlowTarget target)
    {
        var f=target.Item!;
        Grid Property(string label,string value)=>Columns("80 *",T(label,13,"Sub"),P(value.Length>0?value:"未知",13,"Ink")).M(bottom:9);
        var items=VStack(Property("目标",Destination(f)),Property("地址",f.Ip),Property("进程",f.Application),Property("协议",f.Network),
            Property("命中规则",f.Rule),Property("代理链",f.Chain),Property("开始时间",f.Start==default?"":f.Start.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")),
            Property("已传输","↓ "+BinaryBytes(f.Down)+"    ↑ "+BinaryBytes(f.Up)));
        var tools=HStack(Btn("复制目标",()=>Copy(f.Host),"copy","soft"),Btn("创建规则",()=>{Dismiss();RuleDialog(initial:f.Host);},"rules","soft").M(left:8));
        Available(tools,f.Host.Length>0,"未获取到目标地址");
        Modal("连接详情",items,()=>{Dismiss();DropFlow(target);},"关闭连接",550,danger:true,leftFooter:tools);
    }
}
