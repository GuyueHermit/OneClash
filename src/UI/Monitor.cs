using Microsoft.Win32;
using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    string _logFilter="",_logLevel="所有级别";
    int _logPage;
    JournalEntry[]? _paused;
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
