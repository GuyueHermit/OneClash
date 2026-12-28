using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    void UsageDialog(bool month=true,bool apps=false,int page=0)
    {
        var now=DateTimeOffset.Now;
        var today=C.Usage.Read(now,false);
        var current=C.Usage.Read(now,true);
        var period=month?current:today;
        var rows=(apps?period.Apps:period.Nodes).OrderByDescending(x=>x.Value.Sum).ToList();
        FrameworkElement Totals(string title,UsageBytes bytes)=>Box(VStack(T(title,13,"Sub"),
            T(BinaryBytes(bytes.Sum),21,"Accent",true).M(top:4),
            P($"下载 {BinaryBytes(bytes.Down)}   上传 {BinaryBytes(bytes.Up)}",12,"Sub").M(top:4)),"Well",12,Pad(14,11));
        var header=Columns("* 10 *",Totals("今日",today.Total),null,Totals("本月",current.Total));
        var periodPicker=Segment(new[]{("今日",false),("本月",true)},month,v=>UsageDialog(v,apps),33);
        var dimension=Segment(new[]{("按节点",false),("按应用",true)},apps,v=>UsageDialog(month,v),33);
        var body=VStack(header,Columns("* 18 *",periodPicker,null,dimension).M(top:16,bottom:12));
        if(C.Usage.Unreadable)
            body.Children.Add(P("历史统计无法读取。已保留原文件，清零会覆盖它。",13,"Warn"));
        if(rows.Count==0)body.Children.Add(P("这段时间尚未观测到流量。",13,"Muted").M(top:10,bottom:6));
        const int size=8;
        int pages=Math.Max(1,(rows.Count+size-1)/size);
        page=Math.Clamp(page,0,pages-1);
        foreach(var (key,bytes) in rows.Skip(page*size).Take(size))
        {
            var name=T(key,13.5,"Ink",true);name.ToolTip=key;
            var bar=new ProgressBar{Height=4,Maximum=100,Value=100d*bytes.Sum/Math.Max(1,period.Total.Sum),
                Foreground=B("Solid"),Background=B("Selected"),BorderThickness=new(0)};
            body.Children.Add(VStack(Columns("* auto",name,T(BinaryBytes(bytes.Sum),13.5,"Ink",true)),
                bar.M(top:5),P($"下载 {BinaryBytes(bytes.Down)}   上传 {BinaryBytes(bytes.Up)}",12,"Muted").M(top:4)).M(top:7,bottom:6));
        }
        if(pages>1)
        {
            var prev=Btn("上一页",()=>UsageDialog(month,apps,page-1),style:"ghost",height:30);
            var next=Btn("下一页",()=>UsageDialog(month,apps,page+1),style:"ghost",height:30);
            prev.IsEnabled=page>0;next.IsEnabled=page+1<pages;
            body.Children.Add(HStack(prev,T($"{page+1} / {pages}",12,"Muted"),next).At(Horizontal.Center));
        }
        body.Children.Add(P(apps?"仅用内核识别的进程名。旧服务或未识别的连接归入「未知」。":
            "节点名后的短编号区分订阅。旧服务无法识别来源的流量归入「未知」。",12,"Muted").M(top:10));
        body.Children.Add(P("按本机日期汇总最近 64 个有流量的日期，每 30 秒保存。这里只统计客户端观测值，供应商额度与 VPS 账单请分别核对。",12,"Muted").M(top:6));
        body.Children.Add(Line().M(top:16,bottom:13));
        var amount=EditBox(C.Usage.LimitMiB.ToString());amount.Width=110;
        var form=VStack(T("本月流量提醒 · MiB",13.5,"Ink",true),P("0 表示关闭，每月最多提醒一次。",12,"Sub").M(top:3));
        body.Children.Add(Columns("* auto",form,amount));
        void Save()
        {
            if(!long.TryParse(amount.Text.Trim(),out var limit)){Notify("请输入整数，0 表示关闭。",true);return;}
            Run(t=>C.ConfigureUsage(limit,false,t),"正在保存","流量提醒已保存",true);
        }
        void Reset()=>Ask("清零流量统计？","会清除本机各日期的观测记录。当前连接、订阅额度和提醒设置都会保留。",
            "确认清零",()=>Run(async t=>{await C.ConfigureUsage(C.Usage.LimitMiB,true,t);UsageDialog(month,apps);},"正在清零"),true);
        Modal("流量统计",body,Save,"保存提醒",560,subtitle:$"本机观测   ·   {now:yyyy-MM-dd HH:mm:ss zzz}",
            leftFooter:Btn("清零",Reset,style:"ghost"));
    }
}
