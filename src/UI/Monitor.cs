using Microsoft.Win32;
using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    string _flowFilter="",_logFilter="",_flowSort="流量",_logLevel="所有级别",_protocol="全部";
    int _flowPage;
    int _logPage;
    JournalEntry[]? _paused;
    FrameworkElement FlowsView()
    {
        if(!C.Connected)
            return Empty("connections","当前没有连接","启动代理后，可以在这里查看每个请求的进程、分流规则和节点链路。",C.Active==null?"添加订阅":"开始连接",ToggleConnection);
        var search=EditBox(_flowFilter,false,37);
        var protocol=Choice(new[]{("全部协议","全部"),("TCP","TCP"),("UDP","UDP")},_protocol,t=>{_protocol=t;_flowPage=0;Page(false);},113);
        var sort=Choice(new[]{("流量排序","流量"),("最新连接","最新"),("进程排序","进程")},_flowSort,t=>{_flowSort=t;_flowPage=0;Page(false);},115);
        var kill=Btn("关闭全部",()=>Ask("关闭全部连接？","当前网络请求将被中断。应用仍可建立新连接。","关闭全部",
            ()=>Run(async ct=>{if(C.Runtime is {} s)await s.Drop(null,ct);await C.Poll(true);},"正在关闭连接","已关闭全部连接"),true),"close","danger");
        var controls=Columns("* auto auto auto",InputWithHint(search,"搜索域名、IP、进程、规则或节点",true),protocol.M(left:10),sort.M(left:10),kill.M(left:10));
        var rows=VStack();
        var scroller=Scroll(rows);
        var footer=T("",12.5,"Muted");
        var pages=new Border();
        const string widths="2.3* 1.5* 1* .9* 36";
        var labels=Box(Columns(widths,T("目标 / 进程",12.5,"Muted"),T("节点 / 规则",12.5,"Muted"),T("下载 / 上传",12.5,"Muted"),
            T("协议 / 时长",12.5,"Muted"),null),"Well",10,Pad(13,11));
        void Draw()
        {
            if(_dialog.IsVisible)return;
            var filter=_flowFilter.Trim();
            var choices=C.Traffic.Flows.Where(f=>(_protocol=="全部"||f.Network==_protocol)
                &&(filter.Length==0||string.Join(' ',f.Host,f.Ip,f.Application,f.Port,f.Chain,f.Rule).Contains(filter,StringComparison.OrdinalIgnoreCase)));
            var data=(_flowSort switch{
                "进程"=>choices.OrderBy(x=>x.Application),"最新"=>choices.OrderByDescending(x=>x.Start),_=>choices.OrderByDescending(x=>x.Up+x.Down)
            }).ToList();
            int count=Math.Max(1,(data.Count+24)/25);
            _flowPage=Math.Clamp(_flowPage,0,count-1);
            footer.Text=$"显示 {data.Count:N0} / {C.Traffic.Count:N0} 条连接"+(C.Traffic.Memory>0?"     ·     内核内存 "+Size(C.Traffic.Memory):"");
            pages.Child=Pager(_flowPage,count,i=>{_flowPage=i;Draw();scroller.ScrollToTop();});
            rows.Children.Clear();
            foreach(var f in data.Skip(_flowPage*25).Take(25))
            {
                string destination=f.Host+":"+f.Port;
                var body=VStack(T(destination,13.3,"Ink",true),T(string.IsNullOrEmpty(f.Application)?f.Ip:f.Application,12,"Muted").M(top:3));
                var target=Click(body.At(Horizontal.Stretch),()=>FlowDialog(f),tip:destination+" · 查看详情");
                var route=VStack(T(f.Chain,13.2).Tip(f.Chain),T(f.Rule,12,"Muted").M(top:3).Tip(f.Rule));
                var speed=VStack(T(Size(f.Down),12.5,"Down"),T(Size(f.Up),12.5,"Good").M(top:3));
                var protocolBox=VStack(T(f.Network,12.5,"Sub",true),T(Duration(DateTimeOffset.Now-f.Start),12.2,"Muted").M(top:3));
                var action=IBtn("close","关闭连接",()=>DropFlow(f),size:31,iconSize:15);
                var row=Columns(widths,target.M(right:12),route.At(Horizontal.Stretch).M(right:11),
                    speed.At(Horizontal.Stretch),protocolBox.At(Horizontal.Stretch),action);
                rows.Children.Add(row.M(13,10,8,10));rows.Children.Add(Line().M(12,0,12));
            }
            if(data.Count==0)
                rows.Children.Add(VStack(Tile("connections","Muted","Well",44,22),T(filter.Length>0?"没有匹配的连接":"等待新的网络请求",14,"Muted").At(Horizontal.Center).M(top:10)).M(top:70));
        }
        search.TextChanged+=(_,_)=>{_flowFilter=search.Text;_flowPage=0;Draw();};
        _tick=Draw;
        if(!_preview)_=C.Poll(true);
        var list=Card(Rows("auto * auto",labels,scroller,Columns("* auto",footer,pages).M(6,7,0)),new Thickness(11,11,11,7));
        return Rows("auto 17 *",controls,null,list);
    }
    void DropFlow(Flow f)=>Run(async token=>{if(C.Runtime is {} s)await s.Drop(f.Id,token);await C.Poll(true);},"正在关闭连接","已关闭连接");
    void FlowDialog(Flow f)
    {
        Grid Property(string label,string value)=>Columns("80 *",T(label,13,"Muted"),P(value.Length>0?value:"—",13,"Ink")).M(bottom:9);
        var items=VStack(Property("目标",f.Host+":"+f.Port),Property("地址",f.Ip),Property("进程",f.Application),Property("协议",f.Network),
            Property("规则",f.Rule),Property("节点链路",f.Chain),Property("开始时间",f.Start.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")),
            Property("已传输","↓ "+Size(f.Down)+"    ↑ "+Size(f.Up)));
        var tools=HStack(Btn("复制目标",()=>Copy(f.Host),"copy","soft"),Btn("创建规则",()=>{Dismiss();RuleDialog(initial:f.Host);},"rules","soft").M(left:8));
        Modal("连接详情",items,()=>{Dismiss();DropFlow(f);},"关闭连接",520,danger:true,leftFooter:tools);
    }

    FrameworkElement LogsView()
    {
        var search=EditBox(_logFilter,false,37);
        var rows=VStack();
        var list=Scroll(rows);
        var info=T("",12.4,"Muted");
        var pager=new Border();
        const int pageSize=70;
        int version=-1;
        JournalEntry[] filtered=[];
        string Level(string v)=>v switch {"error"=>"错误","warning"=>"警告","debug"=>"调试",_=>"信息"};
        string Tone(string v)=>v switch {"error"=>"Bad","warning"=>"Warn","debug"=>"Purple",_=>"Accent"};
        string FormatLine(JournalEntry line)=>$"{line.Time:yyyy-MM-dd HH:mm:ss} [{line.Level}] {line.Message}";
        void Draw()
        {
            if(version==C.Log.Version)return;
            version=C.Log.Version;
            filtered=(_paused??C.Log.Read()).Where(x=>(_logLevel=="所有级别"||_logLevel==x.Level)&&
                x.Message.Contains(_logFilter.Trim(),StringComparison.OrdinalIgnoreCase)).ToArray();
            int pageCount=Math.Max(1,(filtered.Length+pageSize-1)/pageSize);
            _logPage=Math.Clamp(_logPage,0,pageCount-1);
            info.Text=$"{(_paused!=null?"已暂停显示  ·  ":"")}共 {filtered.Length} 条日志  ·  保留最近 800 条，点击行可查看详情";
            pager.Child=pageCount>1?Pager(_logPage,pageCount,next=>
            {
                _logPage=next;
                version=-1;Draw();list.ScrollToTop();
            }):null;
            rows.Children.Clear();
            foreach(var record in filtered.Reverse().Skip(_logPage*pageSize).Take(pageSize))
            {
                var time=T(record.Time.ToString("HH:mm:ss"),12.5,"Muted");time.FontFamily=Mono;
                var row=Columns("78 60 *",time,T(Level(record.Level),12.4,Tone(record.Level),true),
                    T(record.Message,13,"Sub"));
                var btn=Click(row,()=>Modal("日志详情",P(FormatLine(record),13.5,"Ink"),
                    ()=>{Copy(FormatLine(record));Dismiss();},"复制",620),height:37,padding:Pad(10),tip:Limit(record.Message,180));
                rows.Children.Add(btn);rows.Children.Add(Line().M(9,0,9));
            }
            if(filtered.Length==0)rows.Children.Add(T("没有匹配的日志",13.5,"Muted").At(Horizontal.Center).M(top:48));
        }
        var options=new[]{("所有级别","所有级别"),("错误","error"),("警告","warning"),("信息","info"),("调试","debug")};
        var picker=Choice(options,_logLevel,n=>{_logLevel=n;_logPage=0;version=-1;Draw();},114,true);
        var pause=Btn(_paused==null?"暂停":"继续",()=>{_paused=_paused==null?C.Log.Read():null;Page(false);},_paused==null?"pause":"play");
        var clear=IBtn("trash","清空日志",()=>{C.Log.Clear();_paused=null;Page(false);});
        var export=IBtn("download","导出筛选结果",()=>
        {
            if(filtered.Length==0){Notify("没有可导出的日志");return;}
            Ask("导出日志","已遮盖常见凭据。日志仍可能包含域名、IP 和应用信息，分享前请检查。","选择位置",()=>
            {
                var file=new SaveFileDialog{Filter="日志文本|*.log",FileName="OneClash-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".log"};
                if(file.ShowDialog(this)==true) Run(ct=>File.WriteAllLinesAsync(file.FileName,filtered.Select(FormatLine),ct),"正在导出","日志已导出");
            });
        });
        var top=Columns("* auto auto auto auto",InputWithHint(search,"搜索日志",true),picker.M(left:10),pause.M(left:10),export.M(left:6),clear.M(left:2));
        search.TextChanged+=(_,_)=>{_logFilter=search.Text;_logPage=0;version=-1;Draw();};
        _tick=()=>{if(_paused==null)Draw();};Draw();
        return Rows("auto auto *",top,Columns("* auto",info.M(2,14,0,14),pager),Card(list,new Thickness(12,11,10,11)));
    }
}
