using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    void UsageDialog(bool month=true,bool apps=false,int page=0)
    {
        var now=DateTimeOffset.Now;
        var today=C.Usage.Read(now,false);
        var current=C.Usage.Read(now,true);
        bool unreadable=C.Usage.Unreadable;
        FrameworkElement Totals(string title,UsageBytes bytes)=>Box(VStack(T(title,14,"Sub"),
            T(BinaryBytes(bytes.Sum),22,"Accent",true).M(top:4),
            P($"下载 {BinaryBytes(bytes.Down)}   上传 {BinaryBytes(bytes.Up)}",13,"Sub").M(top:4)),"Well",12,Pad(14,10));
        var header=Columns("* 12 *",Totals("今日",today.Total),null,Totals("本月",current.Total));
        var pickers=new Border();
        var breakdown=new Border();
        var amount=Identify(EditBox(C.Usage.LimitMiB.ToString()),"usage.threshold","本月流量提醒，单位 MiB");
        amount.Width=118;
        var problem=P("",13,"Bad").M(top:8);problem.Visibility=Visibility.Collapsed;
        var confirm=new Border{Visibility=Visibility.Collapsed};
        var form=T("每月流量提醒 · MiB（0 关闭）",14,"Ink",true);
        var body=VStack(header,
            unreadable?P("历史统计读取失败，原文件已保留。以下仅有临时观测值。清零会覆盖旧文件。",13,"Bad").M(top:10):null,
            pickers.M(top:16,bottom:10),breakdown,
            P("本机统计，计费以服务商账单为准。",13,"Sub").M(top:8),
            Line().M(top:14,bottom:12),Columns("* auto",form,amount),problem,confirm);
        void Display(int selected=-1)
        {
            // Both selectors update only the breakdown. Keep the live draft,
            // caret, validation and surrounding scroll viewer attached.
            var period=month?current:today;
            var rows=(apps?period.Apps:period.Nodes).OrderByDescending(x=>x.Value.Sum)
                .ThenBy(x=>x.Key,StringComparer.Ordinal).ToList();
            var periodPicker=Segment(new[]{("今日",false),("本月",true)},month,v=>{month=v;page=0;Display(0);},38);
            var dimension=Segment(new[]{("按节点",false),("按应用",true)},apps,v=>{apps=v;page=0;Display(1);},38);
            const string attribution="未识别的应用归入「未知」。";
            if(dimension.Children[1] is Grid group&&group.Children[1] is Button applications)
            {
                applications.ToolTip=attribution;
                System.Windows.Automation.AutomationProperties.SetHelpText(applications,attribution);
            }
            pickers.Child=Columns("* 12 *",periodPicker,null,dimension);
            var list=VStack();
            if(rows.Count==0)list.Children.Add(P(period.Total.Sum==0?"这段时间尚未观测到流量。":"暂未取得明细，以上为已观测总量。",13,"Sub").M(top:8));
            const int size=8;
            int pages=Math.Max(1,(rows.Count+size-1)/size);
            page=Math.Clamp(page,0,pages-1);
            foreach(var (key,bytes) in rows.Skip(page*size).Take(size))
            {
                var name=T(key,14,"Ink",true).Tip(apps&&key=="未知"?attribution:key);
                var bar=new ProgressBar{Height=4,Maximum=100,Value=100d*bytes.Sum/Math.Max(1,period.Total.Sum),
                    Foreground=B("Solid"),Background=B("Selected"),BorderThickness=new(0)};
                list.Children.Add(VStack(Columns("* auto",name,T(BinaryBytes(bytes.Sum),14,"Ink",true)),
                    bar.M(top:5),P($"下载 {BinaryBytes(bytes.Down)}   上传 {BinaryBytes(bytes.Up)}",13,"Sub").M(top:4)).M(top:8,bottom:6));
            }
            if(pages>1)
            {
                var prev=Btn("上一页",()=>{page--;Display();},style:"ghost",height:34);
                var next=Btn("下一页",()=>{page++;Display();},style:"ghost",height:34);
                Available(prev,page>0,"已在第一页");Available(next,page+1<pages,"已在最后一页");
                list.Children.Add(HStack(prev,T($"{page+1} / {pages}",13,"Sub"),next).At(Horizontal.Center));
            }
            breakdown.Child=list;
            if(selected<0)return;
            var picker=selected==0?periodPicker:dimension;
            int index=(selected==0?month:apps)?1:0;
            if(picker.Children[1] is Grid options&&options.Children[index] is Button target&&target.IsVisible)target.Focus();
        }
        void Save()
        {
            if(confirm.Visibility==Visibility.Visible){confirm.BringIntoView();return;}
            if(unreadable){FormError(problem,new UserError("旧文件无法读取。请先明确清零，或保留原文件并关闭此窗口。"));return;}
            if(!long.TryParse(amount.Text.Trim(),out var limit)||limit is <0 or >10485760)
            {FormError(problem,new UserError("请输入 0 至 10,485,760 之间的整数，0 表示关闭。"));amount.Focus();return;}
            Run(t=>C.ConfigureUsage(limit,false,t),"正在保存","流量提醒已保存",true,failed:e=>FormError(problem,e));
        }
        amount.TextChanged+=(_,_)=>problem.Visibility=Visibility.Collapsed;
        void Reset()
        {
            var back=Btn("取消清零",()=>{confirm.Visibility=Visibility.Collapsed;amount.Focus();},style:"ghost");
            var reset=Btn("确认清零",()=>Run(t=>C.ConfigureUsage(C.Usage.LimitMiB,true,t),"正在清零",
                completed:()=>UsageDialog(month,apps),failed:e=>FormError(problem,e)),style:"danger");
            confirm.Child=VStack(P("清零流量统计？"+(unreadable?"会覆盖无法读取的原文件。":"")+
                "将清除本机所有日期的统计和已提醒记录，保留已保存的阈值、订阅额度和当前连接。",13,"Warn"),
                HStack(back,reset.M(left:10)).At(Horizontal.Right).M(top:8)).M(top:14);
            confirm.Visibility=Visibility.Visible;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,()=>{if(back.IsVisible){back.Focus();confirm.BringIntoView();}});
        }
        Display();
        Modal("流量统计",body,Save,"保存提醒",568,subtitle:$"{now:yyyy-MM-dd HH:mm:ss zzz}",
            leftFooter:Btn("清零",Reset,style:"ghost").At());
    }
}
