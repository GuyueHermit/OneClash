using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using OneClash.Engine;
using OneClash.UI;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task CheckReportViews(Vault parent)
    {
        using var first=new LocalServer();
        using var retry=new LocalServer();
        var profile=Single($$"""
            proxies:
              - {name: First, type: http, server: 127.0.0.1, port: {{first.Port}}}
              - {name: Retry, type: http, server: 127.0.0.1, port: {{retry.Port}}}
              - {name: Tail, type: http, server: 127.0.0.1, port: {{retry.Port}}}
            """);
        var vault=new Vault(Path.Combine(parent.Root,"report-preview"));
        vault.Save(new ClientState().Put(profile,true));
        await using var c=new Client(vault,new FakeInternet());
        await c.Initialize();
        var shell=new MainShell(c,true){ShowActivated=false,ShowInTaskbar=false,Opacity=0,
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-30000,Top=-30000};
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        const long mb=BenchmarkPlan.MiB;
        var empty=new ResponseSamples(null,null,0,0,0,0,0);
        BenchmarkRow Row(string name,string status)=>new(name,empty,empty,null,status=="ok"?mb:0,mb,500,null,null,status);
        void Layout(){shell.UpdateLayout();shell.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));shell.UpdateLayout();}
        FrameworkElement Panel()=>Children<FrameworkElement>(shell.Root).Single(v=>v.IsVisible&&AutomationProperties.GetAutomationId(v)=="dialog.frame");
        IEnumerable<Button> Buttons()=>Children<Button>(Panel()).Where(b=>b.IsVisible);
        bool Text(string label)=>Children<TextBlock>(Panel()).Any(t=>t.IsVisible&&t.Text.Contains(label));
        void Click(Button b){b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Layout();}
        Button Id(string id)=>Buttons().Single(b=>AutomationProperties.GetAutomationId(b)==id);
        void Set(LastMeasurement batch)=>typeof(Client).GetProperty(nameof(Client.LastAttempt),flags)!.SetValue(c,batch);
        LastMeasurement Open(string outcome,bool historical=false)
        {
            var names=outcome=="mixed"?new[]{"First","Retry","Tail"}:new[]{"First","Retry"};
            var plan=new BenchmarkPlan(names,first.Url+"/paced-payload",first.Url+"/delay",mb,2*mb,1000,true);
            var rows=new List<BenchmarkRow>{Row("First","ok")};
            if(outcome is not ("skip" or "cancel"))rows.Add(Row("Retry",outcome=="mixed"?"timeout":outcome));
            var report=new BenchmarkReport(rows,mb,outcome is "skip" or "mixed"?1:0);
            bool stopped=outcome=="cancel";
            var run=new LastMeasurement(plan,report,stopped,DateTimeOffset.Now,"离线",stopped?"已取消":"",0,historical);
            Set(run);
            typeof(MainShell).GetMethod("BenchmarkResults",flags)!.Invoke(shell,[report,plan,true,0,false]);Layout();
            return run;
        }
        try
        {
            shell.Show();shell.Go(Section.Nodes);Layout();
            bool consistent=true;
            foreach(string status in new[]{"ok","short","timeout","HTTP 500","html","skip","cancel","mixed"})
            {
                var batch=Open(status);
                int done=status is "ok" or "short"?2:1,skipped=batch.Report.Skipped,notRun=status=="cancel"?1:0;
                int failed=batch.Plan.Names.Length-done-skipped-notRun;
                var expected=batch.Plan.Names.Skip(done).ToArray();
                var button=Buttons().SingleOrDefault(b=>AutomationProperties.GetName(b).Contains("重测"));
                bool counts=Text($"完成 {done} · 失败 {failed} · 预算跳过 {skipped} · 未执行 {notRun}");
                Console.WriteLine($"W03 {status} expected={expected.Length} retry={batch.RetryNames().Count()} visible={button!=null} counts={counts}");
                consistent&=counts&&batch.RetryNames().SequenceEqual(expected)&&
                    (expected.Length==0?button==null:button!=null&&AutomationProperties.GetName(button)=="重测失败和未测项 · "+expected.Length);
                Click(Id("dialog.close"));
            }
            Expect(consistent,"W03 report categories, retry list and reachable button agree");
            var history=Open("timeout",true);
            Expect(Text("历史报告")&&!history.RetryNames().Any()&&!Buttons().Any(b=>AutomationProperties.GetName(b).Contains("重测")),
                "W03 stale result cannot retry");
            Click(Id("dialog.close"));
            var mixed=Open("mixed");
            Click(Id("benchmark.retry"));
            Expect(Text("Retry")&&Text("Tail")&&Text("含预算跳过 1 项")&&Text("预计最多 2 MiB")&&
                first.PayloadRequests==0&&retry.PayloadRequests==0,"W03 preview names and budget before any download");
            Set(mixed with{Historical=true});Click(Id("dialog.accept"));
            Expect(!c.Testing&&c.LastAttempt!.Historical&&retry.PayloadRequests==0,"W03 expired preview rejects stale confirmation");
            Click(Id("dialog.cancel"));
            Open("mixed");Click(Id("benchmark.retry"));Click(Id("dialog.accept"));
            for(int i=0;i<400&&c.Testing;i++){await Task.Delay(35);Layout();}
            Expect(!c.Testing&&first.PayloadRequests==0&&retry.PayloadRequests==2&&
                c.LastAttempt!.Plan.Names.SequenceEqual(new[]{"Retry","Tail"})&&c.LastAttempt.Report.Rows.Count==2,
                "W03 confirmed retry uses exactly the two displayed targets");
            Set(mixed with{Plan=mixed.Plan with{Names=["First"]},
                Report=new BenchmarkReport([Row("First","timeout")],0,0)});
            var changed=Catalog.Empty;
            foreach(var (key,node) in c.Catalog.Nodes)changed.Nodes[key]=key=="First"?node with{Provider="Other"}:node;
            typeof(Client).GetProperty(nameof(Client.Catalog))!.SetValue(c,changed);
            Expect(c.LastAttempt is {Historical:true} previous&&!previous.RetryNames().Any()&&
                c.LastMeasurement is {Historical:false},"W03 a failed attempt has its own source even without a valid sample");
        }
        finally {shell.EmergencyClose();shell.Close();}
    }
}
