using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OneClash.Engine;
using OneClash.UI;

namespace OneClash.Tests;

internal static partial class Program
{
    static Dictionary<string,DateTimeOffset> DelayTimes(Client client)=>
        (Dictionary<string,DateTimeOffset>)typeof(Client).GetField("_delayTimes",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(client)!;

    // An off-desktop test HWND gives WPF a real input tree. No synthesized
    // system keystrokes, cursor movement or network commands are sent.
    static async Task CheckNodeNavigation(Vault parent)
    {
        var vault=new Vault(Path.Combine(parent.Root,"navigation"));
        var catalog=Catalog.Empty;
        var names=Enumerable.Range(1,1000).Select(i=>$"线路 {i:0000}").ToArray();
        foreach(var key in names)catalog.Nodes[key]=new(key,"http",[],"");
        var selected=names[36];
        catalog.Nodes["Group"]=new("Group","Selector",names,selected);
        catalog.Nodes["Pool"]=new("Pool","LoadBalance",names,"");
        catalog.Nodes["GLOBAL"]=new("GLOBAL","Selector",["Group","Pool"],"Group");
        var p=Single(Fixture()) with {Selection=new(){{"Group",selected}}};
        var state=new ClientState();
        for(int i=0;i<31;i++)state=state.Put(p with{Id=Guid.NewGuid().ToString("N"),Title="测试订阅 "+(i+1)});
        vault.Save(state.Put(p,true));
        await using var c=new Client(vault,new FakeInternet());
        typeof(Client).GetProperty(nameof(Client.Catalog))!.SetValue(c,catalog);
        for(int i=0;i<names.Length;i++)c.Latencies[names[i]]=i+1;
        var shell=new MainShell(c,true){ShowActivated=false,ShowInTaskbar=false,Opacity=0,
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-30000,Top=-30000};
        const BindingFlags instance=BindingFlags.Instance|BindingFlags.NonPublic;
        void Invoke(string method,params object[] values)=>typeof(MainShell).GetMethod(method,instance)!.Invoke(shell,values);
        var order=(Dictionary<string,NodeVisit>)typeof(MainShell).GetField("_visits",instance)!.GetValue(shell)!;
        var token=typeof(Client).GetField("_test",instance)!;
        void Layout()
        {
            shell.UpdateLayout();
            shell.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
            shell.UpdateLayout();
        }
        T Part<T>(string id) where T:FrameworkElement=>Children<T>(shell.Root)
            .Single(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b)==id);
        Button Button(string id)=>Part<Button>(id);
        TextBox Search()=>Part<TextBox>("nodes.search");
        ScrollViewer List()=>Part<ScrollViewer>("nodes.list");
        void Click(Button b){b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));Layout();}
        bool Hit(Button b)
        {
            Point center=b.TranslatePoint(new Point(b.ActualWidth/2,b.ActualHeight/2),shell.Root);
            var hit=shell.Root.InputHitTest(center) as DependencyObject;
            return hit!=null&&(b==hit||b.IsAncestorOf(hit));
        }
        using var test=new CancellationTokenSource();
        try
        {
            shell.Show();shell.Go(Section.Nodes);Layout();
            InspectTray(shell,c,selected,Layout);
            var visit=order[p.Id];
            Expect(AutomationProperties.GetName(Button("nodes.group")).StartsWith("策略组 · Group")&&
                Children<Button>(shell.Root).Any(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b)=="nodes.group.3"&&
                    AutomationProperties.GetName(b).StartsWith("策略组 · 全部节点"))&&
                Children<Button>(shell.Root).Any(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b)=="node.choose.0")&&
                !Children<Button>(shell.Root).Any(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b).StartsWith("nodes.pick."))&&
                Part<ScrollViewer>("nodes.groups")!=null,
                "W04 the active group card holds member subcards beside compact group cards");
            Click(Button("nodes.group.3"));
            Expect(visit.Group==NodeVisit.All&&AutomationProperties.GetName(Button("nodes.group")).StartsWith("策略组 · 全部节点"),
                "W04 the all-nodes card opens the cross-group view");
            Click(Button("nodes.group.0"));
            Expect(visit.Group=="Group"&&AutomationProperties.GetName(Button("nodes.group")).StartsWith("策略组 · Group"),
                "W04 clicking a group card opens that group");
            Search().Text="线路 0";Layout();
            List().ScrollToVerticalOffset(570);Layout();
            shell.Go(Section.Home);Layout();shell.Go(Section.Nodes);Layout();
            Expect(Search().Text=="线路 0"&&Math.Abs(List().VerticalOffset-570)<2,"A08 navigation restores the actual child list and filter");
            shell.Go(Section.Home);Layout();
            Invoke("JumpToGroup","Group",selected);Layout();
            Expect(Search().Text==""&&Hit(Button("node.choose.36"))&&AutomationProperties.GetName(Button("node.choose.36")).Contains(selected),
                "A08 a jump from Home locates the selected 37th row outside the old filter");
            Expect(shell.HandleKey(new(Key.Escape)),"A08 explicit jump can return to its source");
            Layout();shell.Go(Section.Nodes);Layout();
            Expect(Search().Text=="线路 0"&&Math.Abs(List().VerticalOffset-570)<2,
                "A08 a temporary jump has not modified the normal visit");
            Expect(shell.HandleKey(new(Key.Escape),editing:true)&&Search().Text=="","A08 Escape clears a focused search");
            Invoke("OpenGroup","GLOBAL",false);Layout();
            Click(Button("node.open.0"));
            Expect(visit.Group=="Group"&&shell.HandleKey(new(Key.Escape))&&visit.Group=="GLOBAL",
                "A08 viewing subgroup members and backing out do not choose that group");
            Layout();Click(Button("node.open.1"));
            Expect(AutomationProperties.GetName(Button("node.choose.0")).StartsWith("查看详情")&&c.Active!.Selection.Count==1,
                "A04 a load balancer has no manual selection action");
            Invoke("OpenGroup","Group",false);visit.Here.Sort="延迟优先";visit.Here.Top();
            var runtime=typeof(Client).GetProperty(nameof(Client.Runtime))!;
            runtime.SetValue(c,new DisplaySession(catalog));
            bool blocked=false;
            try{_=c.EngineFor(c.Active);}catch(UserError){blocked=true;}
            Expect(c.EngineVersion=="版本未核实"&&c.KnownEngineFor(c.Active)==null&&blocked,
                "T03 unidentified live session remains visible without granting access to the default engine");
            var stamp=DateTimeOffset.Now;
            var dates=DelayTimes(c);
            var clock=typeof(MainShell).GetField("_snapshotAt",instance)!;
            void Advance(TimeSpan age){clock.SetValue(shell,stamp+age);shell.ReadTick();Layout();}
            string Label(string id)=>AutomationProperties.GetName(Button(id));
            bool History(string id)=>!Label(id).Contains("上次")&&
                AutomationProperties.GetItemStatus(Button(id)) is "历史测量" or "网络已变化";
            bool First(string key)=>Label("node.choose.0").EndsWith(key);
            var group=catalog.Nodes["Group"];
            catalog.Nodes["Group"]=group with{Members=[names[1],names[0]],Now=names[0]};
            c.Latencies.Clear();c.Latencies[names[0]]=20;c.Latencies[names[1]]=80;
            dates[names[0]]=stamp;dates[names[1]]=stamp.AddMinutes(14);
            int path=1;c.SimulatedNetwork=()=>path;await c.CheckMeasurementPath(force:true);
            clock.SetValue(shell,stamp.AddSeconds(899));shell.Go(Section.Nodes);Layout();
            Expect(First(names[0])&&Label("node.delay.0").Contains("20 ms")&&!Label("node.delay.0").Contains("上次"),
                "W02 14:59 the faster sample is still current");
            Advance(TimeSpan.FromMinutes(15));
            Console.WriteLine("W02 15:00 "+Label("node.choose.0")+" / "+Label("node.delay.0"));
            bool atLimit=First(names[1])&&Label("node.delay.1").Contains("20 ms")&&History("node.delay.1");
            Advance(TimeSpan.FromMinutes(16));shell.Go(Section.Nodes);Layout();
            Console.WriteLine("W02 16:00 "+Label("node.choose.0")+" / "+Label("node.delay.0"));
            Expect(atLimit&&First(names[1]),"W02 expired records leave live sorting at 15:00 and stay behind a new response");
            dates[names[1]]=stamp.AddMinutes(-1);Advance(TimeSpan.FromSeconds(-1));
            Expect(First(names[1])&&History("node.delay.1"),"W02 future timestamp is history after clock rollback");
            Advance(TimeSpan.FromSeconds(1));
            Expect(First(names[0]),"W02 eligibility recovers once the clock catches up");
            path++;await c.CheckMeasurementPath(force:true);shell.ReadTick();Layout();
            Expect(First(names[1])&&History("node.delay.0")&&History("node.delay.1"),
                "W02 a new network expires the full ranking without leaving the page");
            runtime.SetValue(c,null);shell.Go(Section.Nodes);Layout();
            Expect(First(names[1])&&History("node.delay.0")&&
                Children<TextBlock>(Button("node.delay.0")).Any(t=>t.Text=="80 ms"&&t.Foreground==Ui.B("DelayFast"))&&
                Ui.PingColor(200)=="DelayMedium"&&Ui.PingColor(450)=="DelaySlow"&&Ui.PingColor(null)=="Muted",
                "W02 offline history keeps latency colors without changing stable source order");
            runtime.SetValue(c,new DisplaySession(catalog));path++;await c.CheckMeasurementPath(force:true);
            c.Latencies[names[1]]=80;dates[names[1]]=stamp;
            shell.Go(Section.Nodes);Layout();Invoke("FreezeDelays");token.SetValue(c,test);
            c.Latencies[names[0]]=1;dates[names[0]]=stamp;
            shell.Go(Section.Nodes);Layout();
            Expect(First(names[1]),"W02 a frozen batch keeps the only remeasured node ahead after reconnect");
            token.SetValue(c,null);Invoke("RequestRedraw");Layout();
            Expect(First(names[0]),"W02 completion applies the fresh order once");
            Expect(Label("nodes.delay")=="测延迟 · 2 项"&&
                Button("node.delay.0").ToolTip?.ToString()?.StartsWith("重测延迟")==true&&
                Button("node.download.0").ToolTip?.ToString()=="测下载 · 消耗流量"&&
                ToolTipService.GetShowsToolTipOnKeyboardFocus(Button("node.download.0"))==true,
                "W02 actions identify the count, delay retry and download cost on focus");
            catalog.Nodes["Group"]=group;
            for(int i=0;i<names.Length;i++){c.Latencies[names[i]]=i+1;dates[names[i]]=stamp;}
            visit.Here.Top();shell.Go(Section.Nodes);Layout();
            Invoke("FreezeDelays");token.SetValue(c,test);
            typeof(Client).GetProperty(nameof(Client.TestCount))!.SetValue(c,1000);
            var star=Button("node.star.1");
            var choose=Button("node.choose.1");
            Expect(Hit(star)&&Hit(choose)&&Hit(Button("node.delay.1"))&&Hit(Button("node.download.1"))&&
                star.ActualWidth>=32&&star.ActualHeight>=32,"A11 real hit tests reach four non-overlapping actions on the same row");
            Expect(star.CaptureMouse(),"A06 WPF captures the pressed favorite");
            for(int i=0;i<6;i++)
            {
                c.Latencies[names[1]]=40+i;
                typeof(Client).GetProperty(nameof(Client.Tested))!.SetValue(c,i+1);
                Invoke("TestChanged");Layout();
            }
            Expect(Button("node.star.1")==star&&Button("node.choose.1")==choose&&Hit(star),
                "A06 repeated updates preserve the original controls under a captured pointer");
            token.SetValue(c,null);Invoke("RequestRedraw");Layout();
            Expect(Button("node.star.1")==star&&AutomationProperties.GetName(star).EndsWith(names[1]),
                "A06 completion cannot sort while the favorite owns capture");
            var saved=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnSaved(){if(!c.Changing)saved.TrySetResult();}
            c.Changed+=OnSaved;
            try
            {
                star.ReleaseMouseCapture();
                star.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                await saved.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally{c.Changed-=OnSaved;}
            Layout();
            var persisted=vault.Load().Active!;
            Expect(c.Active!.Stars.SequenceEqual([names[1]])&&c.Active.Selection["Group"]==selected&&
                persisted.Stars.SequenceEqual([names[1]])&&persisted.Selection["Group"]==selected,
                "A06 releasing toggles the original favorite and preserves the selected node");
            Expect(AutomationProperties.GetName(Button("node.choose.1")).Contains(names[2]),
                "A06 one stable delay sort follows release");
            Search().Text="线路 099";Layout();
            Expect(Label("nodes.delay")=="测延迟 · 10 项","W02 filtered batch count includes every matching target");
            var result=Button("node.choose.0");
            Expect(AutomationProperties.GetName(result).Contains("线路 0990")&&Hit(result),"A06 search matches beyond the first page");
            Click(Button("nodes.measure"));
            Expect(shell.HandleKey(new(Key.Escape))&&Search().Text=="线路 099","A08 Escape closes the modal before clearing the filter");
            await c.Display(cards:true);
            shell.Go(Section.Nodes);Layout();
            Expect(vault.Load().NodeCards&&Hit(Button("node.choose.0"))&&Hit(Button("node.star.0")),
                "A11 card view persists independently of engine preferences and has distinct targets");

            runtime.SetValue(c,null);
            var rules=c.Catalog.Nodes;
            var pins=c.Active!.Selection;
            rules["REJECT"]=new("REJECT","Reject",[],"");
            rules["Group"]=new("Group","Selector",["REJECT","Video"],"REJECT");
            rules["Video"]=new("Video","Selector",["REJECT",names[0]],"REJECT");
            pins["Group"]="REJECT";pins["Video"]="unavailable";
            Invoke("OnChoiceChanged",true);Layout();
            Expect(AutomationProperties.GetName(Button("issue.action"))=="重选节点"&&Hit(Button("issue.action")),
                "A03 an off-home alert offers the real repair action");
            Invoke("OnChoiceChanged",false);Layout();
            Expect(!Children<Button>(shell.Root).Any(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b)=="issue.action"),
                "A03 a recovered choice removes only its pending reminder");
            Invoke("OnChoiceChanged",true);
            shell.Go(Section.Home);Layout();
            Expect(!Children<Button>(shell.Root).Any(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b)=="issue.action"),
                "A03 home uses a single group-specific repair control");
            Click(Button("home.repair"));
            Expect(!Children<Button>(shell.Root).Any(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b)=="issue.action"),
                "A03 reaching the group acknowledges the reminder without removing its pin");
            Expect(AutomationProperties.GetName(Button("nodes.group")).EndsWith("Video")&&
                AutomationProperties.GetItemStatus(Button("node.choose.0"))!="已选中"&&pins["Group"]=="REJECT"&&pins["Video"]=="unavailable",
                "A03 one click reaches only the affected group without highlighting the protective REJECT as a choice");
            shell.HandleKey(new(Key.Escape));Layout();
            Click(Button("home.route"));
            Expect(AutomationProperties.GetName(Button("nodes.group")).EndsWith("Group")&&
                AutomationProperties.GetItemStatus(Button("node.choose.0"))=="已选中",
                "A03 a deliberate REJECT stays checked when inspecting its own group");
            shell.HandleKey(new(Key.Escape));Layout();
            rules["Series"]=new("Series","fallback",["REJECT",names[1]],"REJECT");
            pins["Series"]="gone";shell.ReadTick();Layout();
            Click(Button("home.repair"));
            Click(Children<Button>(shell.Root).Single(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b)
                .StartsWith("repair.group.")&&AutomationProperties.GetName(b).Contains("Series")));
            Expect(AutomationProperties.GetName(Button("nodes.group")).EndsWith("Series")&&
                Children<Button>(shell.Root).Any(b=>b.IsVisible&&AutomationProperties.GetName(b)=="恢复自动")&&pins["Series"]=="gone",
                "A03 group picker reaches the affected automatic group without resetting a pin");
            shell.HandleKey(new(Key.Escape));Layout();
            rules["Video"]=rules["Video"] with {Now=names[0]};rules["Series"]=rules["Series"] with {Now=names[1]};
            shell.ReadTick();Layout();
            Expect(!Children<Button>(shell.Root).Any(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b)=="home.repair"),
                "A03 the latest recovered directory removes the warning");
        }
        finally
        {
            token.SetValue(c,null);
            if(shell.IsMouseCaptureWithin)Mouse.Capture(null);
            shell.EmergencyClose();shell.Close();
        }
    }
}
