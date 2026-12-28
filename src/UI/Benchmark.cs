using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    static string BinaryBytes(long bytes)=>bytes switch
    {
        >=1L<<30=>$"{bytes/(double)(1L<<30):0.##} GiB",
        >=1L<<20=>$"{bytes/(double)(1L<<20):0.##} MiB",
        >=1024=>$"{bytes/1024d:0.##} KiB",
        _=>$"{bytes} B"
    };
    void BenchmarkDialog(IEnumerable<Node> source,bool single)
    {
        if(C.Active is not {} owner)return;
        if(C.Testing){Notify("已有测速任务正在进行。");return;}
        var names=source.Where(n=>!n.Group&&!n.BuiltIn).Select(n=>n.Name).Distinct().ToArray();
        if(names.Length==0){Notify("请先加载集合或选择包含独立节点的分组。");return;}
        if(names.Length>256){Notify("每批最多 256 项，请先按名称或收藏筛选。");return;}
        var address=EditBox(DownloadTest.DefaultAddress);
        var target=EditBox(C.Prefs.TestUrl);
        var summary=P("",13.5,"Accent");
        bool compare=!single;
        int cap=5,budget=single?5:20;
        void Estimate()
        {
            int parallel=Math.Min(2,names.Length);
            summary.Text=$"{names.Length} 个节点   ·   预计最多 {Math.Min(names.Length*cap,budget)} MiB 有效载荷"+
                $"\n停止时，未结算的在途正文最多 {Math.Min(parallel*cap,budget)} MiB，计入全批上限。";
        }
        Estimate();
        var caps=Choice(new[]{1,2,5,10,20}.Select(v=>($"{v} MiB",v)),cap,v=>{cap=v;Estimate();},selfUpdate:true);
        var total=Choice(new[]{2,5,10,20,50,100}.Select(v=>($"{v} MiB",v)),budget,v=>{budget=v;Estimate();},selfUpdate:true);
        var layout=VStack(summary,Columns("* 14 *",VStack(Label("单节点上限"),caps),null,
            VStack(Label("全批共享上限"),total)).M(top:16),Label("下载测试文件").M(top:16,bottom:6),address);
        var responses=VStack(Label("响应目标 · 空闲与负载使用同一地址").M(bottom:6),target,
            P("两阶段各最多 3 次 HEAD 请求。下载过快时，可能没有负载样本。",12.5,"Muted").M(top:7));
        if(single)
        {
            responses.Visibility=Visibility.Collapsed;
            layout.Children.Add(Setting("对比下载时的响应","额外记录下载前和下载中收到响应头的时间。",
                Switch(false,v=>{compare=v;responses.Visibility=v?Visibility.Visible:Visibility.Collapsed;},"对比下载时的响应")));
        }
        layout.Children.Add(responses.M(top:12));
        layout.Children.Add(P("会消耗订阅与移动数据。最多并行 2 项，按可用预算分配。HTTP 头、加密和网络在途字节不在正文上限内，实际线路用量可能更高。",12.5,"Warn").M(top:14));
        if(C.Connected&&C.Prefs.Transport==Transport.Tun)
            layout.Children.Add(P("虚拟网卡正在运行，系统路由可能影响结果。",12.5,"Warn").M(top:7));
        void Start()
        {
            if(C.Active?.Id!=owner.Id||C.Active.Body!=owner.Body||C.Active.Url!=owner.Url)
            {Notify("订阅已更新，请重新选择测速节点。",true);return;}
            var plan=new BenchmarkPlan(names,address.Text.Trim(),target.Text.Trim(),cap*BenchmarkPlan.MiB,
                budget*BenchmarkPlan.MiB,Math.Min(C.Prefs.Timeout,15000),!compare);
            Run(async token=>
            {
                long used=0;int finished=0;
                try
                {
                    var report=await C.Benchmark(owner.Id,plan,step=>
                    {
                        used=step.Used;finished=step.Finished;
                        _busyProgress?.Invoke(step.End?100:Math.Min(99,100d*step.Finished/names.Length));
                    },token);
                    foreach(var row in report.Rows)
                    {
                        _rates.Remove((owner.Id,row.Name));
                        if(row.Mbps.HasValue)_rates[(owner.Id,row.Name)]=new(row.Bytes,TimeSpan.FromMilliseconds(row.Elapsed));
                    }
                    BenchmarkResults(report,plan,single);
                    if(_current==Section.Nodes)Page(false);
                }
                catch(OperationCanceledException)
                {
                    Notify($"测速已停止 · 已结算 {BinaryBytes(used)}，中途停止的正文最多另有 {BinaryBytes(Math.Min(plan.Budget-used,Math.Min(2,names.Length-finished)*plan.Cap))}。");
                }
            },"正在测速 · 可随时取消");
        }
        Modal(single?"下载测速":"综合测速",layout,Start,"开始测试",555,
            subtitle:single?names[0]:"测试当前筛选结果，保留在线线路和手选设置");
    }

    static string Milliseconds(double? value)=>value is {} v?$"{v:0.#} ms":"数据不足";
    void BenchmarkResults(BenchmarkReport report,BenchmarkPlan plan,bool single,int page=0)
    {
        var list=VStack(T($"{BinaryBytes(report.Used)} / {BinaryBytes(plan.Budget)}",23,"Accent",true),
            P($"已测 {report.Rows.Count} 项，预算不足跳过 {report.Skipped} 项。有效载荷没有超额。",13,"Sub").M(top:6));
        if(!plan.DownloadOnly)
            list.Children.Add(P("响应取成功样本中位数。波动为连续成功样本的相邻绝对差中位数。两阶段各至少 2 次成功才计算差值。",12.5,"Muted").M(top:7));
        const int pageSize=8;
        int pages=(report.Rows.Count+pageSize-1)/pageSize;
        if(pages>1)
        {
            var prior=Btn("上一页",()=>BenchmarkResults(report,plan,single,page-1),style:"ghost",height:30);
            var next=Btn("下一页",()=>BenchmarkResults(report,plan,single,page+1),style:"ghost",height:30);
            prior.IsEnabled=page>0;next.IsEnabled=page+1<pages;
            list.Children.Add(HStack(prior,T($"{page+1} / {pages}",12,"Muted"),next).At(Horizontal.Center));
        }
        foreach(var row in report.Rows.Skip(page*pageSize).Take(pageSize))
        {
            string speed=row.Mbps is {} value?$"{value:0.00} Mbps   ·   {row.MiBs:0.00} MiB/s":row.Message;
            var item=VStack(P(row.Name,14,"Ink"),T(speed,18,row.Mbps.HasValue?"Accent":"Warn",true).M(top:5),
                P($"已接收 {BinaryBytes(row.Bytes)}   ·   正文耗时 {row.Elapsed/1000:0.000} 秒   ·   本次额度 {BinaryBytes(row.Limit)}",12.5,"Muted").M(top:4));
            if(!plan.DownloadOnly)
            {
                static FrameworkElement Phase(string title,ResponseSamples samples)=>VStack(
                    T(title,12.5,"Muted"),T(Milliseconds(samples.Median),16,"Ink",true).M(top:3),
                    P($"{samples.Valid} 次成功 / {samples.Attempts} 次尝试",12,"Sub").M(top:3),
                    P("波动 "+Milliseconds(samples.Jitter),12,"Sub").M(top:2));
                item.Children.Add(Columns("* *",Phase("下载前",row.Idle),Phase("下载中",row.Loaded)).M(top:14));
                string delta=row.Delta is {} d?$"{d:+0.0;-0.0;0} ms":"数据不足";
                string success=row.Attempts==0?"—":$"{row.Valid}/{row.Attempts} ({100d*row.Valid/row.Attempts:0.#}%)";
                item.Children.Add(P($"响应差 {delta}   ·   HTTP 成功 {success}   ·   超时 {row.Timeouts}   ·   失败 {row.Idle.Failed+row.Loaded.Failed}   ·   中断 {row.Idle.Interrupted+row.Loaded.Interrupted}",12.5,"Sub").M(top:10));
            }
            list.Children.Add(Card(item,new Thickness(15),12).M(top:12));
        }
        list.Children.Add(P("不足 128 KiB 或 250 毫秒不估算吞吐量。此处统计下载正文，实际线路另有协议开销与在途数据。",12,"Muted").M(top:12));
        Modal(single?"下载测速结果":"综合测速结果",list,width:550);
    }
}
