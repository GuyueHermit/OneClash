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
    void MeasurementMenu()
    {
        var nodes=_visibleNodes.ToArray();
        int count=nodes.Count(CanBenchmark);
        string range=nodes.Length==count?"":$"筛选 {nodes.Length} 项 · ";
        string pages=nodes.Length>NodePageSize?" · 含全部分页":"";
        var list=VStack(P(range+$"{count} 个节点可测"+pages,14));
        void Add(string label,Action action,bool enabled,string reason)
        {
            var button=Btn(label,action,"speed",height:42);
            Available(button,enabled,reason);
            if(!enabled)button.ToolTip=reason;
            list.Children.Add(button.M(top:12));
        }
        bool can=!C.Testing&&count is >0 and <=256;
        string reason=C.Testing?"请先停止正在进行的测速":count>256?"每批最多 256 项，请先筛选":"请先选择可测的节点或自动组";
        Add("综合测速",()=>BenchmarkDialog(nodes,false),can,reason);
        Add("下载测速",()=>BenchmarkDialog(nodes,true),can,reason);
        Add(C.LastMeasurement==null?"上次结果 · 暂无":"上次结果",()=>
        {
            if(C.LastMeasurement is {} last)
                BenchmarkResults(last.Report,last.Plan,last.Plan.DownloadOnly||last.Plan.CompareDownload);
            else Notify("配置或来源已变化，请重新测速。",true);
        },C.LastMeasurement!=null,"此订阅还没有可用报告");
        if(C.LastAttempt is {} attempt&&attempt.Report!=C.LastMeasurement?.Report)
            Add("最近尝试 · "+(attempt.Reason.Length==0?"无有效结果":attempt.Reason),
                ()=>BenchmarkResults(attempt.Report,attempt.Plan,attempt.Plan.DownloadOnly||attempt.Plan.CompareDownload),true,"");
        if(C.RecentDelays is {} saved)
            Add($"上次延迟 · {saved.Responses} / {saved.Items.Length}",()=>SavedDelayResults(saved),true,"");
        if(C.HistoryWarning.Length>0)list.Children.Add(P(C.HistoryWarning,13,"Warn").M(top:10));
        if(C.Active is {} owner&&(C.RecentDelays!=null||C.LastMeasurement!=null||C.LastAttempt!=null))
        {
            list.Children.Add(P("最近的有效报告在本机加密保存，重启后仅供回顾。",12.5,"Muted").M(top:12));
            Add("清除本订阅的测速记录",()=>Ask("清除测速记录","将清除本订阅的测速结果和历史报告。订阅与流量统计会保留。","清除",
                ()=>Run(t=>C.ClearMeasurements(owner),"正在清除测速记录","已清除本订阅的测速记录")),!C.Testing,"请先停止测速");
        }
        if(!can)list.Children.Add(P(reason,13,"Warn").M(top:10));
        Modal("更多测速",list,width:448);
    }
    void SavedDelayResults(DelayReport history,int page=0)
    {
        if(C.RecentDelays!=history){Dismiss();Notify("订阅或历史记录已变化，请重新查看。");return;}
        const int size=18;
        int pages=(history.Items.Length+size-1)/size;
        var list=VStack(Heading($"有响应 {history.Responses} / {history.Items.Length}",17),
            P($"{history.Started.LocalDateTime:yyyy-MM-dd HH:mm} · {history.Path} · 超时 {history.Timeout} 毫秒",13,"Muted").M(top:8),
            P("上次测量的历史快照，仅供回顾。",13,"Muted").M(top:6));
        if(pages>1)
        {
            var prior=Btn("上一页",()=>SavedDelayResults(history,page-1),style:"ghost",height:30);
            var next=Btn("下一页",()=>SavedDelayResults(history,page+1),style:"ghost",height:30);
            Available(prior,page>0,"已在第一页");Available(next,page+1<pages,"已在最后一页");
            list.Children.Add(HStack(prior,T($"{page+1} / {pages}",12,"Muted"),next).At(Horizontal.Center));
        }
        foreach(var row in history.Items.Skip(page*size).Take(size))
        {
            string result=row.Status switch{
                SampleStatus.Response=>row.Milliseconds+" ms",SampleStatus.Timeout=>"超时",SampleStatus.Failed=>"失败",
                SampleStatus.Missing=>"来源缺失",SampleStatus.Changed=>"来源变化",SampleStatus.Cancelled=>"已停止",
                SampleStatus.Unverified=>"待核验",_=>"未测"};
            list.Children.Add(P(row.Name+" · "+result,14).M(top:8));
        }
        Modal("上次延迟",list,width:510);
    }
    void BenchmarkDialog(IEnumerable<Node> source,bool download,LastMeasurement? retry=null)
    {
        if(C.Active is not {} owner)return;
        var repeat=retry?.Plan;
        if(C.Testing){Notify("已有测速任务正在进行。");return;}
        var scope=C.Samples;
        var rows=source.ToList();
        var names=rows.Where(CanBenchmark).Select(n=>n.Name).Distinct().ToArray();
        bool single=download&&names.Length==1;
        if(names.Length==0){Notify("请先加载集合或选择可测的节点或自动组。");return;}
        if(names.Length>256){Notify("每批最多 256 项，请先按名称或收藏筛选。");return;}
        var address=Identify(EditBox(repeat?.Address??DownloadTest.DefaultAddress),"benchmark.address","下载测试文件地址");
        var target=Identify(EditBox(repeat?.Target??C.Prefs.TestUrl),"benchmark.response","响应测试地址");
        var summary=P("",13.5,"Accent");
        bool compare=!download||repeat?.CompareDownload==true;
        int cap=repeat==null?5:(int)(repeat.Cap/BenchmarkPlan.MiB);
        int budget=repeat==null?(single?5:20):(int)(repeat.Budget/BenchmarkPlan.MiB);
        void Estimate()
        {
            int parallel=Math.Min(2,names.Length);
            string range=rows.Count==names.Length?"":$"跳过不可测项 {rows.Count-names.Length} 个 · ";
            summary.Text=range+$"{names.Length} 个节点可测 · 预计最多 {Math.Min(names.Length*cap,budget)} MiB 正文"+
                (names.Length*cap>budget?"，超出预算将跳过":"")+
                $"\n停止时最多有 {Math.Min(parallel*cap,budget)} MiB 正文尚未结算，计入全批上限。";
        }
        Estimate();
        var caps=Choice(new[]{1,2,5,10,20}.Select(v=>($"{v} MiB",v)),cap,v=>{cap=v;Estimate();},selfUpdate:true);
        var total=Choice(new[]{2,5,10,20,50,100}.Select(v=>($"{v} MiB",v)),budget,v=>{budget=v;Estimate();},selfUpdate:true);
        var layout=VStack(summary,Columns("* 14 *",VStack(Label("单节点上限"),caps),null,
            VStack(Label("全批共享上限"),total)).M(top:16),Label("下载测试文件").M(top:16,bottom:6),address);
        if(rows.Any(n=>n.Automatic&&CanBenchmark(n)))
            layout.Children.Add(P(single?ProbeHint(rows.First(n=>n.Name==names[0])):
                "自动组单独计入预算，测当前出口。离线且没有指定出口时，测该组首个可测节点。",13,"Sub").M(top:8));
        if(retry!=null)
        {
            var preview=P(string.Join("、",names),13,"Ink").M(top:7);
            if(names.Length>4||preview.Text.Length>100)
                AddDisclosure(layout,preview,"benchmark.targets","重测名单",false,_=>{});
            else if(!single)layout.Children.Add(preview);
            if(retry.Report.Skipped>0)
                layout.Children.Add(P($"含预算跳过 {retry.Report.Skipped} 项，本次重新计算预算。",13,"Sub").M(top:5));
        }
        var responses=VStack(Label("响应目标 · 空闲与负载共用").M(bottom:6),target,
            P($"响应超时 {Math.Min(C.Prefs.Timeout,15000)} 毫秒 · 每阶段最多 3 次 HEAD 请求",12.5,"Muted").M(top:7));
        if(!compare)responses.Visibility=Visibility.Collapsed;
        if(single)
        {
            layout.Children.Add(Setting("对比下载时的响应","",
                Switch(compare,v=>{compare=v;responses.Visibility=v?Visibility.Visible:Visibility.Collapsed;},"对比下载时的响应")));
        }
        layout.Children.Add(responses.M(top:12));
        layout.Children.Add(P("消耗订阅和移动数据。协议、加密和在途开销另计。",12.5,"Warn").M(top:14));
        if(C.Connected&&C.Prefs.Transport==Transport.Tun)
            layout.Children.Add(P("虚拟网卡正在运行，系统路由可能影响结果。",12.5,"Warn").M(top:7));
        async void Start()
        {
            if(C.Testing||retry!=null&&!retry.Current(C)||names.Any(n=>!scope.Matches(C,n)))
            {Notify("订阅、节点或测速状态已变化，请重新选择。",true);return;}
            var plan=new BenchmarkPlan(names,address.Text.Trim(),target.Text.Trim(),cap*BenchmarkPlan.MiB,
                budget*BenchmarkPlan.MiB,Math.Min(C.Prefs.Timeout,15000),!compare,download&&compare);
            long used=0;int finished=0;
            try
            {
                plan.Validate();
                Dismiss();
                FreezeDelays();
                var task=C.Benchmark(owner.Id,plan,step=>{used=step.Used;finished=step.Finished;});
                Header();_nodeProgress?.Invoke();
                var report=await task;
                if(!scope.Matches(C)||_exiting)return;
                if(_current==Section.Nodes&&_dialog.Visibility!=Visibility.Visible)
                    BenchmarkResults(report,plan,download);
                else Notify("测速完成，可在节点页的「更多测速」查看上次结果。");
            }
            catch(OperationCanceledException)
            {
                Notify($"测速已取消 · 已结算 {BinaryBytes(used)}，未结算正文最多 {BinaryBytes(Math.Min(plan.Budget-used,Math.Min(2,names.Length-finished)*plan.Cap))}。");
            }
            catch(Exception ex){Report(ex);}
            finally{FinishMeasurement();}
        }
        Modal(download?"下载测速":"综合测速",layout,Start,"开始测试",555,
            subtitle:single?names[0]:names.Length>1?"最多并行 2 项 · 不切换当前节点":"不切换当前节点");
    }

    static string Milliseconds(double? value)=>value is {} v?$"{v:0.#} ms":"数据不足";
    void BenchmarkResults(BenchmarkReport report,BenchmarkPlan plan,bool single,int page=0,bool expanded=false)
    {
        var last=C.LastAttempt?.Report==report?C.LastAttempt:C.LastMeasurement;
        if(last==null||last.Report!=report){Dismiss();Notify("报告已过期，请重新测速。",true);return;}
        // The scheduler starts in plan order. Only its final frame reports a
        // skipped suffix. An interrupted attempt may have other absent rows.
        var skipped=plan.Names.TakeLast(report.Skipped).ToHashSet(StringComparer.Ordinal);
        var list=VStack(T($"{BinaryBytes(report.Used)} / {BinaryBytes(plan.Budget)}",23,"Accent",true),
            P((last.Reason.Length>0?last.Reason+" · ":"")+$"完成 {last.Completed} · 失败 {last.Failed} · 预算跳过 {report.Skipped} · 未执行 {last.NotRun}",13,"Sub").M(top:6),
            P($"{last.Started.LocalDateTime:MM-dd HH:mm} · {last.Path} · 超时 {plan.Timeout} 毫秒",12.5,"Muted").M(top:5));
        if(last.Historical)list.Children.Add(P("历史报告 · 来源或测试条件已变化",13,"Warn").M(top:6));
        if(last.Unsettled>0)list.Children.Add(P($"未结算正文最多 {BinaryBytes(last.Unsettled)}，包含在全批上限内。",13,"Warn").M(top:6));
        var method=VStack(plan.DownloadOnly?null:P("响应取成功样本的中位数，波动取相邻成功样本绝对差的中位数。两阶段各成功至少 2 次才计算差值。").M(top:6),
            P("Mbps 按十进制换算。不足 128 KiB 或 250 毫秒不估算速率。用量只含下载正文，协议和在途开销另计。").M(top:6));
        AddDisclosure(list,method,"benchmark.method","统计口径",expanded,v=>expanded=v);
        const int pageSize=8;
        var byName=report.Rows.ToDictionary(row=>row.Name);
        int pages=(plan.Names.Length+pageSize-1)/pageSize;
        if(pages>1)
        {
            var prior=Btn("上一页",()=>BenchmarkResults(report,plan,single,page-1,expanded),style:"ghost",height:30);
            var next=Btn("下一页",()=>BenchmarkResults(report,plan,single,page+1,expanded),style:"ghost",height:30);
            Available(prior,page>0,"已在第一页");Available(next,page+1<pages,"已在最后一页");
            list.Children.Add(HStack(prior,T($"{page+1} / {pages}",12,"Muted"),next).At(Horizontal.Center));
        }
        foreach(var name in plan.Names.Skip(page*pageSize).Take(pageSize))
        {
            if(!byName.TryGetValue(name,out var row))
            {
                list.Children.Add(P(name+(skipped.Contains(name)?" · 预算跳过":" · 未执行"),13,"Sub").M(top:9));
                continue;
            }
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
        var retry=last.Current(C)?last.RetryNames().Where(name=>C.Catalog.Nodes.GetValueOrDefault(name) is {} n&&CanBenchmark(n)).ToArray():[];
        var scope=C.Samples;
        var again=retry.Length==0?null:Identify(Btn($"重测失败和未测项 · {retry.Length}",()=>
        {
            if(C.Testing||!last.Current(C)||retry.Any(n=>!scope.Matches(C,n)||
                !C.Catalog.Nodes.TryGetValue(n,out var node)||!CanBenchmark(node)))
            {Notify("来源已变化，请重新选择。",true);return;}
            BenchmarkDialog(retry.Select(n=>C.Catalog.Nodes[n]),single,last);
        },"refresh","soft"),"benchmark.retry");
        Modal((plan.DownloadOnly||plan.CompareDownload?"下载测速":"综合测速")+"结果",list,width:550,
            subtitle:plan.CompareDownload?"含响应对比":null,leftFooter:again);
    }
}
