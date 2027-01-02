using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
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
        catalog.Nodes["Wrapper"]=new("Wrapper","Selector",["Group","Pool"],"Group");
        foreach(var sample in new[]{"recommended","full"})
        {
            var body=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"fixtures","onevpn",sample+".yaml"));
            var built=Configuration.Build(Single(body),new Preferences{Transport=Transport.Local},0,new string('k',40),probe:true).Catalog;
            Expect(built.UnreferencedNodes().Count==0,$"W04 standard OneVPN {sample} profile shows no empty ungrouped entry");
        }
        var fallback=Configuration.Build(Single("""
            proxies:
              - {name: A, type: http, server: 127.0.0.1, port: 1}
            rules: ['MATCH,DIRECT']
            """),new Preferences{Transport=Transport.Local},0,new string('k',40),probe:true).Catalog;
        Expect(fallback.Nodes.ContainsKey("节点选择")&&fallback.UnreferencedNodes().Count==0,
            "W04 the generated no-group fallback references every ordinary node");
        var looseNodes=Catalog.Empty with {Nodes=new Dictionary<string,Node>{
            ["A"]=new("A","http",[],""),["B"]=new("B","http",[],""),
            ["GLOBAL"]=new("GLOBAL","Selector",["A","B"],"A"),
            ["Visible"]=new("Visible","Selector",["A"],"A"),
            ["Hidden"]=new("Hidden","Selector",["B"],"B",Hidden:true),
            ["DIRECT"]=new("DIRECT","Direct",[],""),
            ["HiddenNode"]=new("HiddenNode","http",[],"",Hidden:true),
            ["Solo"]=new("Solo","http",[],"")
        }};
        Expect(looseNodes.UnreferencedNodes().Select(n=>n.Name).SequenceEqual(["Solo"]),
            "W04 only ordinary nodes unreferenced by any non-built-in group become ungrouped; built-in and hidden entries stay out");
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
        Button GroupButton(string name)=>Children<Button>(shell.Root).Single(b=>b.IsVisible&&
            AutomationProperties.GetAutomationId(b)?.StartsWith("nodes.group.")==true&&
            AutomationProperties.GetName(b)=="策略组 · "+name);
        string ExpandedName()=>Children<Button>(shell.Root).Where(b=>b.IsVisible&&
            AutomationProperties.GetAutomationId(b)?.StartsWith("nodes.group.")==true&&
            AutomationProperties.GetItemStatus(b)=="已展开").Select(b=>AutomationProperties.GetName(b)).SingleOrDefault()??"";
        UniformGrid Members()=>Children<UniformGrid>(shell.Root).Single(g=>g.IsVisible&&
            AutomationProperties.GetAutomationId(g)=="nodes.members");
        Grid RowGrid(Button choose)
        {
            for(DependencyObject? el=VisualTreeHelper.GetParent(choose);el!=null;el=VisualTreeHelper.GetParent(el))
                if(el is Grid{ColumnDefinitions.Count:4} row)return row;
            throw new InvalidOperationException("node row grid not found");
        }
        MenuItem? SortOption(string name)
        {
            foreach(var source in PresentationSource.CurrentSources.OfType<PresentationSource>())
                if(source.RootVisual is DependencyObject root)
                    foreach(var item in Children<MenuItem>(root))
                        if(AutomationProperties.GetName(item)==name)return item;
            return null;
        }
        void CloseMenus()
        {
            foreach(var source in PresentationSource.CurrentSources.OfType<PresentationSource>())
                if(source.RootVisual is DependencyObject root)
                    foreach(var menu in Children<ContextMenu>(root))menu.IsOpen=false;
        }
        using var test=new CancellationTokenSource();
        try
        {
            shell.Show();shell.Go(Section.Nodes);Layout();
            InspectTray(shell,c,selected,Layout);
            var visit=order[p.Id];
            var groupCard=GroupButton("Group");
            var poolCard=GroupButton("Pool");
            Expect(AutomationProperties.GetName(groupCard)=="策略组 · Group"&&AutomationProperties.GetItemStatus(groupCard)=="已展开"&&
                AutomationProperties.GetName(poolCard)=="策略组 · Pool"&&AutomationProperties.GetItemStatus(poolCard)=="已收起"&&
                !Children<Button>(shell.Root).Any(b=>b.IsVisible&&(AutomationProperties.GetName(b).Contains("GLOBAL")||AutomationProperties.GetName(b).Contains("全部节点")))&&
                Children<Button>(shell.Root).Any(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b)?.StartsWith("node.choose.")==true)&&
                List().ActualWidth>0&&groupCard.ActualWidth>List().ActualWidth*.75,
                "W04 subscription groups are full-width cards; only the groups supplied by the profile are shown");
            var members=Members();
            Expect(MainShell.MemberColumns(249)==1&&MainShell.MemberColumns(500)==2&&MainShell.MemberColumns(750)==3&&
                members.Columns==MainShell.MemberColumns(members.ActualWidth)&&members.Columns>=2,
                "W04 node subcards use adaptive columns inside the expanded group card");
            var wideColumns=members.Columns;
            var savedWidth=shell.Width;
            shell.Width=900;Layout();
            var narrowColumns=Members().Columns;
            shell.Width=savedWidth;Layout();
            Expect(narrowColumns>=1&&narrowColumns<wideColumns,"W04 node subcard columns shrink with the available width");
            Click(poolCard);
            Expect(visit.Group=="Pool"&&visit.Expanded&&ExpandedName()=="策略组 · Pool"&&
                AutomationProperties.GetItemStatus(GroupButton("Group"))=="已收起"&&
                AutomationProperties.GetItemStatus(GroupButton("Pool"))=="已展开",
                "W04 clicking a collapsed group card expands it inline and closes the previous one");
            Search().Text="线路 000";Layout();
            Expect(Label("nodes.delay")=="测延迟 · 9 项",
                "W04 the expanded group exposes only its own filtered latency targets");
            Click(GroupButton("Pool"));
            Expect(visit.Group=="Pool"&&!visit.Expanded&&ExpandedName()==""&&
                !Children<Button>(shell.Root).Any(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b)?.StartsWith("node.choose.")==true)&&
                Search().Text=="线路 000"&&Label("nodes.delay")=="测延迟 · 0 项"&&!Button("nodes.delay").IsEnabled&&
                Button("nodes.measure").IsEnabled,
                "W04 collapsing keeps the group name and filter but clears every measurement target");
            Click(Button("nodes.measure"));
            var blockedTests=Children<Button>(shell.Root).Where(b=>b.IsVisible&&Children<TextBlock>(b).Any(t=>t.Text is "综合测速" or "下载测速")).ToArray();
            Expect(blockedTests.Length==2&&blockedTests.All(b=>!b.IsEnabled)&&
                Children<Button>(shell.Root).Any(b=>b.IsVisible&&Children<TextBlock>(b).Any(t=>t.Text.StartsWith("上次结果"))),
                "W04 aggregate and download entries are disabled while the history menu stays reachable");
            Expect(shell.HandleKey(new(Key.Escape)),"W04 the measurement menu closes with Escape");Layout();
            Invoke("DispatchAction",ShortcutAction.Test);Layout();
            Expect(!c.Testing&&Label("nodes.delay")=="测延迟 · 0 项",
                "W04 the latency shortcut shares the collapsed empty-target condition");
            Click(GroupButton("Pool"));
            Expect(visit.Group=="Pool"&&visit.Expanded&&Search().Text=="线路 000"&&Label("nodes.delay")=="测延迟 · 9 项",
                "W04 re-expanding restores the previous filter and its targets");
            Click(GroupButton("Group"));
            Expect(visit.Group=="Group"&&visit.Expanded&&ExpandedName()=="策略组 · Group"&&Search().Text==""&&Label("nodes.delay")=="测延迟 · 1000 项",
                "W04 switching groups measures only the newly expanded group and its filter");
            Search().Text="线路 0";Layout();
            List().ScrollToVerticalOffset(570);Layout();
            var savedOffset=List().VerticalOffset;
            shell.Go(Section.Home);Layout();shell.Go(Section.Nodes);Layout();
            Expect(Search().Text=="线路 0"&&savedOffset>0&&Math.Abs(List().VerticalOffset-savedOffset)<2,
                "A08 navigation restores the actual child list and filter");
            shell.Go(Section.Home);Layout();
            Invoke("JumpToGroup","Group",selected);Layout();
            Expect(Search().Text==""&&Hit(Button("node.choose.36"))&&AutomationProperties.GetName(Button("node.choose.36")).Contains(selected),
                "A08 a jump from Home locates the selected 37th row outside the old filter");
            Expect(shell.HandleKey(new(Key.Escape)),"A08 explicit jump can return to its source");
            Layout();shell.Go(Section.Nodes);Layout();
            Expect(Search().Text=="线路 0"&&Math.Abs(List().VerticalOffset-savedOffset)<2,
                "A08 a temporary jump has not modified the normal visit");
            Expect(shell.HandleKey(new(Key.Escape),editing:true)&&Search().Text=="","A08 Escape clears a focused search");
            Invoke("OpenGroup","Wrapper",false);Layout();
            Click(Button("node.open.0"));
            var openedChild=visit.Group=="Group";
            var escapeHandled=shell.HandleKey(new(Key.Escape));Layout();
            Expect(openedChild&&escapeHandled&&visit.Group=="Wrapper"&&visit.Expanded&&ExpandedName()=="策略组 · Wrapper",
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
            await c.Display(cards:false);
            var listSaved=vault.Load();
            shell.Go(Section.Nodes);Layout();
            Expect(!listSaved.NodeCards&&listSaved.NodeCardsChosen&&
                !Children<UniformGrid>(shell.Root).Any(g=>g.IsVisible&&AutomationProperties.GetAutomationId(g)=="nodes.members")&&
                Button("node.choose.0").IsVisible,
                "A11 an explicit compact list choice persists instead of reopening with cards");
            shell.Width=900;Layout();
            Search().Text="线路 0990";Layout();
            var narrowRow=RowGrid(Button("node.choose.0"));
            Expect(List().ActualWidth<753&&narrowRow.Children[2].Visibility==Visibility.Collapsed&&
                narrowRow.ColumnDefinitions[2].Width.Value==0&&Button("node.choose.0").IsVisible,
                "A11 rebuilding a narrow list keeps the download column hidden");
            shell.Width=savedWidth;Layout();
            await c.Display(cards:true);
            shell.Go(Section.Nodes);Layout();
            Expect(vault.Load().NodeCards&&Members().Columns>=2,"A11 switching back to cards persists the multi-column layout");
            Search().Text="";Layout();
            Click(Button("nodes.stars"));
            Expect(AutomationProperties.GetName(Button("nodes.stars"))=="显示所有节点"&&
                AutomationProperties.GetItemStatus(Button("nodes.stars"))=="已选中"&&
                Children<Button>(shell.Root).Count(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b)?.StartsWith("node.choose.")==true)==1&&
                AutomationProperties.GetName(Button("node.choose.0")).Contains(names[1]),
                "W04 the favorites control updates and rebuilds the current group");
            Click(Button("nodes.stars"));Layout();
            Expect(AutomationProperties.GetName(Button("nodes.stars"))=="只看收藏"&&
                AutomationProperties.GetItemStatus(Button("nodes.stars"))=="未选中"&&
                Children<Button>(shell.Root).Count(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b)?.StartsWith("node.choose.")==true)>1,
                "W04 clearing favorites restores the group and its control text");
            Search().Text="不存在的节点";Layout();
            var showAll=Children<Button>(shell.Root).Single(b=>b.IsVisible&&Children<TextBlock>(b).Any(t=>t.Text=="显示全部"));
            Click(showAll);
            Expect(Search().Text==""&&AutomationProperties.GetName(Button("nodes.stars"))=="只看收藏"&&Button("node.choose.0").IsVisible,
                "W04 show-all clears both the search field and the favorites control");
            Click(Button("nodes.sort"));
            var nameSort=SortOption("名称排序");
            if(nameSort!=null){nameSort.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Layout();}
            CloseMenus();Layout();
            Expect(nameSort!=null&&AutomationProperties.GetName(Button("nodes.sort"))=="节点排序 · 名称排序"&&Button("node.choose.0").IsVisible,
                "W04 choosing a sort mode rebuilds the selector label");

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
            Expect(ExpandedName()=="策略组 · Video"&&
                AutomationProperties.GetItemStatus(Button("node.choose.0"))!="已选中"&&pins["Group"]=="REJECT"&&pins["Video"]=="unavailable",
                "A03 one click reaches only the affected group without highlighting the protective REJECT as a choice");
            shell.HandleKey(new(Key.Escape));Layout();
            Click(Button("home.route"));
            Expect(ExpandedName()=="策略组 · Group"&&
                AutomationProperties.GetItemStatus(Button("node.choose.0"))=="已选中",
                "A03 a deliberate REJECT stays checked when inspecting its own group");
            shell.HandleKey(new(Key.Escape));Layout();
            rules["Series"]=new("Series","fallback",["REJECT",names[1]],"REJECT");
            pins["Series"]="gone";shell.ReadTick();Layout();
            Click(Button("home.repair"));
            Click(Children<Button>(shell.Root).Single(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b)
                .StartsWith("repair.group.")&&AutomationProperties.GetName(b).Contains("Series")));
            Expect(ExpandedName()=="策略组 · Series"&&
                Children<Button>(shell.Root).Any(b=>b.IsVisible&&AutomationProperties.GetName(b)=="恢复自动")&&pins["Series"]=="gone",
                "A03 group picker reaches the affected automatic group without resetting a pin");
            shell.HandleKey(new(Key.Escape));Layout();
            rules["Video"]=rules["Video"] with {Now=names[0]};rules["Series"]=rules["Series"] with {Now=names[1]};
            shell.ReadTick();Layout();
            Expect(!Children<Button>(shell.Root).Any(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b)=="home.repair"),
                "A03 the latest recovered directory removes the warning");

            var stateProperty=typeof(Client).GetProperty(nameof(Client.State))!;
            var previousState=c.State;
            stateProperty.SetValue(c,c.State with {Settings=c.Prefs with {Mode=Routing.Global}});
            shell.Go(Section.Nodes);Layout();
            Expect(!Children<Button>(shell.Root).Any(b=>b.IsVisible&&AutomationProperties.GetName(b)=="策略组 · GLOBAL")&&
                Button("nodes.global").IsVisible,
                "W04 global mode keeps GLOBAL out of the subscription group cards and exposes a dedicated exit control");
            Click(Button("nodes.global"));
            var exit=Children<Button>(shell.Root).Single(b=>b.IsVisible&&
                AutomationProperties.GetAutomationId(b)=="nodes.global.Group");
            Click(exit);
            var waiting=Environment.TickCount64;
            while(c.Active?.Selection.GetValueOrDefault("GLOBAL")!="Group"&&Environment.TickCount64-waiting<5000)await Task.Delay(20);
            Layout();
            Expect(c.Active?.Selection.GetValueOrDefault("GLOBAL")=="Group"&&
                !Children<Button>(shell.Root).Any(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b)=="nodes.global.Group"),
                "W04 the dedicated global exit dialog saves the selected exit without adding a GLOBAL group card");
            var globalNode=c.Catalog.Nodes["GLOBAL"];
            c.Catalog.Nodes["GLOBAL"]=globalNode with{Now=names[0]};
            shell.Go(Section.Home);Layout();
            Invoke("JumpToGroup","GLOBAL",names[0]);Layout();
            Expect(Children<Button>(shell.Root).Any(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b)=="nodes.global.Group")&&
                !Children<Button>(shell.Root).Any(b=>b.IsVisible&&AutomationProperties.GetName(b)=="策略组 · GLOBAL"),
                "W04 a GLOBAL leaf exit opens the exit chooser instead of unrelated subscription cards");
            Expect(shell.HandleKey(new(Key.Escape)),"W04 the automatically opened exit chooser closes on Escape");Layout();
            Expect(!Children<Button>(shell.Root).Any(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b)=="nodes.global.Group"),
                "W04 dismissing the exit chooser returns to the node page");
            c.Catalog.Nodes["GLOBAL"]=globalNode;
            stateProperty.SetValue(c,previousState);
            shell.Go(Section.Nodes);Layout();

            shell.Go(Section.Home);Layout();shell.Go(Section.Nodes);Layout();
            Expect(!Children<Button>(shell.Root).Any(b=>b.IsVisible&&AutomationProperties.GetName(b)=="未分组节点"),
                "W04 no empty ungrouped entry appears when every node is referenced");
            var originalPool=c.Catalog.Nodes["Pool"];
            c.Catalog.Nodes["Solo"]=new("Solo","http",[],"");
            c.Catalog.Nodes["Linked"]=new("Linked","http",[],"");
            c.Catalog.Nodes["Pool"]=originalPool with{Members=[..originalPool.Members,"Linked"]};
            shell.Go(Section.Home);Layout();shell.Go(Section.Nodes);Layout();
            var loose=Children<Button>(shell.Root).Single(b=>b.IsVisible&&AutomationProperties.GetName(b)=="未分组节点");
            Expect(AutomationProperties.GetItemStatus(loose)=="已收起","W04 an omitted ordinary node exposes the collapsed ungrouped entry");
            Click(loose);
            var orphanChoices=Children<Button>(shell.Root).Where(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b)?.StartsWith("node.choose.")==true).ToArray();
            Expect(orphanChoices.Length==1&&AutomationProperties.GetName(orphanChoices[0]).Contains("Solo")&&
                !Children<Button>(shell.Root).Any(b=>b.IsVisible&&AutomationProperties.GetName(b).Contains("Linked"))&&
                AutomationProperties.GetName(Button("node.choose.0")).StartsWith("查看详情")&&
                Label("nodes.delay")=="测延迟 · 1 项"&&Button("node.delay.0").IsEnabled,
                "W04 the ungrouped entry lists only omitted nodes for browsing and latency testing");
            Expect(!c.Catalog.Nodes.ContainsKey("未分组节点")&&!c.Catalog.Nodes["GLOBAL"].Members.Contains("Solo")&&
                !c.Active!.Selection.ContainsKey("未分组节点"),
                "W04 the ungrouped entry is UI-only and adds no kernel policy group or selection");
            var soloKey=c.Catalog.StoreKey("Solo");
            Click(Button("node.star.0"));
            var waitStars=Environment.TickCount64;
            while(!c.Active!.Stars.Contains(soloKey)&&Environment.TickCount64-waitStars<5000)await Task.Delay(20);
            Layout();
            Expect(c.Active.Stars.Contains(soloKey),
                "W04 ungrouped nodes keep the existing favorites action");
            shell.Go(Section.Home);Layout();shell.Go(Section.Nodes);Layout();
            Expect(ExpandedName()=="未分组节点"&&AutomationProperties.GetItemStatus(Button("node.star.0"))=="已收藏",
                "W04 the ungrouped favorite survives a page rebuild");
            c.Catalog.Nodes.Remove("Solo");
            shell.Go(Section.Home);Layout();shell.Go(Section.Nodes);Layout();
            Expect(!Children<Button>(shell.Root).Any(b=>b.IsVisible&&AutomationProperties.GetName(b)=="未分组节点"),
                "W04 the ungrouped entry disappears once no ordinary node is omitted");
            c.Catalog.Nodes["Pool"]=originalPool;
            c.Catalog.Nodes.Remove("Linked");

            var activeGroup=c.Catalog.Nodes["Group"];
            c.Catalog.Nodes["Group"]=activeGroup with{Members=[..activeGroup.Members,names[0]]};
            Invoke("OpenGroup","Group",false);Layout();
            Search().Text=names[0];Layout();
            var whole=Button("node.choose.0");
            var blankPoint=whole.TranslatePoint(new Point(whole.ActualWidth/2,whole.ActualHeight-8),shell.Root);
            var blankHit=shell.Root.InputHitTest(blankPoint) as DependencyObject;
            Expect(blankHit!=null&&(whole==blankHit||whole.IsAncestorOf(blankHit)),
                "W04 a blank footer area of a node subcard hits the whole-card switch target");
            Click(whole);
            var waitChoice=Environment.TickCount64;
            while(c.Active?.Selection.GetValueOrDefault("Group")!=names[0]&&Environment.TickCount64-waitChoice<5000)await Task.Delay(20);
            Layout();
            Expect(c.Active?.Selection.GetValueOrDefault("Group")==names[0]&&c.Catalog.Nodes["Group"].Now==names[0],
                "W04 clicking the whole node subcard switches to that node");
            shell.Go(Section.Home);Layout();shell.Go(Section.Nodes);Layout();
            Expect(AutomationProperties.GetName(Button("node.choose.0")).StartsWith("已选中")&&Hit(Button("node.choose.0")),
                "W04 the whole-card switch is reflected as the selected node after a page rebuild");
        }
        finally
        {
            token.SetValue(c,null);
            if(shell.IsMouseCaptureWithin)Mouse.Capture(null);
            shell.EmergencyClose();shell.Close();
        }
    }
}
