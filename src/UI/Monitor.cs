using Microsoft.Win32;
using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    string _logFilter="",_logLevel="所有级别";
    int _logPage,_heldVersion;
    JournalEntry[]? _paused;
    readonly ReadingPosition _logPlace=new();
    FrameworkElement LogsView()
    {
        var search=Identify(EditBox(_logFilter,false,37),"logs.search");
        var rows=VStack();
        var anchors=new Dictionary<string,FrameworkElement>();
        var info=T("",13,"Sub").Tip("最新在前，保留最近 800 条");
        var pager=new Border();
        var transport=new Border();
        const int pageSize=70;
        int version=-1;
        JournalEntry[] displayed=[],filtered=[];
        string Level(string v)=>v switch {"error"=>"错误","warning"=>"警告","debug"=>"调试",_=>"信息"};
        string Tone(string v)=>v switch {"error"=>"Bad","warning"=>"Warn","debug"=>"Purple",_=>"Accent"};
        string FormatLine(JournalEntry line)=>$"{line.Time:yyyy-MM-dd HH:mm:ss} [{line.Level}] {line.Message}";
        void Status()
        {
            int pending=unchecked(C.Log.Version-_heldVersion);
            string count=filtered.Length==displayed.Length?$"{displayed.Length} 条":$"{filtered.Length} / {displayed.Length} 条";
            string paused=_paused==null?"":pending>0?$"已暂停 · {pending} 条新日志 · ":"已暂停 · ";
            info.Text=paused+count;
            info.Visibility=displayed.Length>0||_paused!=null?Visibility.Visible:Visibility.Hidden;
        }
        var results=VStack();
        var list=Identify(Scroll(VStack(results,rows)),"logs.list");
        var entries=new SearchRows<(JournalEntry Record,string Id)>(9,results);
        int retainedAt=C.Log.Version;
        (FrameworkElement,Action<(JournalEntry Record,string Id)>) MakeRow()
        {
            var time=T("",12.5,"Sub");time.FontFamily=Mono;
            var level=T("",12.5,"Sub",true);
            var message=T("",13,"Sub");
            JournalEntry displayedRow=null!;
            var button=Click(Columns("78 60 *",time,level,message),()=>
            {
                // Pin the entry, including the copy action, before opening.
                var record=displayedRow;
                Hold();
                Modal("日志详情",P(FormatLine(record),13.5,"Ink"),
                    ()=>{Copy(FormatLine(record));Dismiss();},"复制此条",620,
                    subtitle:"内容可能包含域名、进程或地址。需要分享故障信息时，请优先使用诊断摘要。");
            },height:37,padding:Pad(10));
            return (button,value=>
            {
                var record=value.Record;
                if(!ReferenceEquals(record,displayedRow))
                {
                    time.Text=record.Time.ToString("HH:mm:ss");
                    level.Text=Level(record.Level);level.Foreground=B(Tone(record.Level));
                    message.Text=record.Message;button.ToolTip=Limit(record.Message,180);
                    displayedRow=record;
                }
                Identify(button,value.Id,time.Text+" "+level.Text+" "+Limit(record.Message,100));
            });
        }
        void Switch()
        {
            bool on=_paused==null;
            bool focus=transport.IsKeyboardFocusWithin;
            var action=Identify(Btn(on?"暂停":"继续",on?Hold:Resume,on?"pause":"play"),"logs.pause");
            transport.Child=action;
            if(focus&&action.IsVisible)action.Focus();
        }
        void Hold()
        {
            if(_paused!=null)return;
            _paused=displayed;_heldVersion=version;Switch();Status();
        }
        void Resume()
        {
            _paused=null;_logPage=0;_logPlace.Top();list.ScrollToTop();
            Switch();Draw();
        }
        void Draw()
        {
            if(_paused!=null){displayed=_paused;version=_heldVersion;}
            else displayed=C.Log.Read(out version);
            string query=_logFilter.Trim();
            filtered=displayed.Where(x=>(_logLevel=="所有级别"||_logLevel==x.Level)&&
                x.Message.Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
            AfterSearchFilter?.Invoke();
            int pageCount=Math.Max(1,(filtered.Length+pageSize-1)/pageSize);
            _logPage=Math.Clamp(_logPage,0,pageCount-1);
            Status();
            pager.Child=pageCount>1?Pager(_logPage,pageCount,next=>
            {
                Hold();_logPage=next;_logPlace.Top();Draw();list.ScrollToTop();
            }):null;
            // Don't pin stale content indefinitely under an unmatched filter.
            if(_paused==null&&unchecked(version-retainedAt)>=800){
                entries.Clear();retainedAt=version;
            }
            rows.Children.Clear();anchors.Clear();entries.Begin();
            int n=filtered.Length-_logPage*pageSize;
            for(int i=n;i>Math.Max(0,n-pageSize);i--)
            {
                string id="logs.item."+version+"."+i;
                anchors[id]=entries.Add((filtered[i-1],id),MakeRow);
            }
            entries.Finish();
            if(filtered.Length==0)
            {
                bool empty=displayed.Length==0;
                var caption=empty?(_paused==null?"暂无日志":"暂停时暂无日志"):"没有匹配的日志";
                rows.Children.Add(VStack(P(caption,13.5,"Sub").At(Horizontal.Center),
                    empty?null:Btn("清空筛选",()=>{_logLevel="所有级别";_logFilter="";_logPage=0;_logPlace.Top();Page(false);},
                        style:"link").At(Horizontal.Center).M(top:8)).M(top:48));
            }
        }
        void Filter(){_logPage=0;_logPlace.Top();list.ScrollToTop();Draw();}
        var options=new[]{("所有级别","所有级别"),("错误","error"),("警告","warning"),("信息","info"),("调试","debug")};
        var picker=Choice(options,_logLevel,n=>{_logLevel=n;Filter();},114,true);
        var clear=Identify(IBtn("trash","清空日志",()=>Ask("清空日志？","将清除本次运行保留的全部日志，包括筛选以外的记录。","确认清空",
            ()=>{C.Log.Clear();entries.Clear();Resume();},true)),"logs.clear");
        var export=Identify(IBtn("download","导出筛选结果",()=>
        {
            if(filtered.Length==0){Notify("没有可导出的日志");return;}
            var snapshot=filtered;
            Ask("导出日志",$"将导出 {snapshot.Length} 条记录。已遮盖常见凭据，仍可能包含域名、IP 和应用信息，分享前请检查。","选择位置",()=>
            {
                var file=new SaveFileDialog{Filter="日志文本|*.log",FileName="OneClash-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".log"};
                if(file.ShowDialog(this)==true)Run(ct=>File.WriteAllLinesAsync(file.FileName,snapshot.Select(FormatLine),ct),"正在导出","日志已导出");
            });
        }),"logs.export");
        var top=Columns("* auto auto auto auto auto",InputWithHint(search,"搜索日志",true),picker.M(left:10),transport.M(left:10),
            Identify(IBtn("diagnostics","运行诊断",Diagnostics),"logs.diagnostics").M(left:8),export.M(left:4),clear.M(left:4));
        search.TextChanged+=(_,_)=>{_logFilter=search.Text;Filter();};
        list.ScrollChanged+=(_,args)=>{if(args.OriginalSource==list&&args.VerticalOffset>1&&args.VerticalChange!=0)Hold();};
        _tick=()=>
        {
            if(_paused!=null){Status();return;}
            if(list.VerticalOffset>1||results.IsKeyboardFocusWithin||rows.IsKeyboardFocusWithin||_logPage!=0){Hold();return;}
            if(version!=C.Log.Version&&!HoldingInput&&_dialog.Visibility!=Visibility.Visible)Draw();
        };
        KeepPlace(_logPlace,list,anchors,search);Switch();Draw();
        return Rows("auto auto *",top,Columns("* auto",info.M(2,14,0,14),pager),Card(list,new Thickness(12,11,10,11)));
    }
}
