using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Net;
using System.Net.Http;
using System.IO;
using System.Diagnostics;
using System.Windows.Automation;
using System.Windows.Input;
using OneClash.UI;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static IEnumerable<T> Children<T>(DependencyObject obj) where T:DependencyObject
    {
        if(obj is T self)yield return self;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(obj);i++)
            foreach(var c in Children<T>(VisualTreeHelper.GetChild(obj,i)))yield return c;
    }
    static void RunWpfChecks(Vault vault,string outputs,bool load,int stability=0,bool keyboard=false,bool editors=false,bool nodes=false,bool flows=false,Func<Task>? inspect=null)
    {
        Directory.CreateDirectory(outputs);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/OneClash;component/UI/Styles.xaml",UriKind.Absolute)});
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var frame=new DispatcherFrame();
        Exception? failure=null;
        var errors=new List<Exception>();
        app.DispatcherUnhandledException+=(_,e)=>{e.Handled=true;errors.Add(e.Exception);};
        app.Dispatcher.BeginInvoke(async ()=>
        {
            try
            {
                if(inspect!=null)await inspect();
                else if(flows){Ui.Palette(Appearance.Light);await CheckFlowViews(vault);}
                else if(nodes){Ui.Palette(Appearance.Light);await CheckNodeNavigation(vault);await CheckReportViews(vault);}
                else if(editors){Ui.Palette(Appearance.Light);await CheckEditors(vault);}
                else if(keyboard){Ui.Palette(Appearance.Light);await CheckKeyboard(vault);}
                else if(stability!=0)await UiStability(vault,stability);
                else await Simulate(vault,outputs,errors,load);
            }
            catch(Exception ex){failure=ex;}
            finally{frame.Continue=false;}
        });
        Dispatcher.PushFrame(frame);
        app.Shutdown();
        if(failure!=null)throw new Exception("WPF interaction suite failed",failure);
        Expect(errors.Count==0,"no unhandled UI events");
    }
    static async Task Simulate(Vault vault,string outputs,List<Exception> errors,bool load)
    {
        Ui.Palette(Appearance.Light);
        using var server=new LocalServer();
        int port=WindowsIntegration.FreePort();
        var fake=new FakeInternet();
        var original=fake.Read();
        var preferences=new Preferences{Port=port,Transport=Transport.Local,TestUrl=server.Url+"/delay"};
        vault.Save(new ClientState{Settings=preferences});
        await using var client=new Client(vault,fake);
        await client.Initialize();
        var s=new MainShell(client,true);
        CheckVisualContract();
        CheckDisplayState();
        await CheckNodeNavigation(vault);await CheckReportViews(vault);await CheckFlowViews(vault);
        await CheckKeyboard(vault);
        await CheckEditors(vault);
        CheckTaskbar(s);
        Expect(TunHealth.Summary(TunHealth.Missing.Replace("网络与恢复」","网络」"))==TunHealth.Missing&&
            TunHealth.Summary(TunHealth.Missing+" host.invalid")==null,"A12 legacy service advice points to the new tab and still rejects appended details");
        var testTray=s.SetupTray(); // no real shell notification while testing
        var sleeping=testTray.Icon;
        Expect(!testTray.Visible&&sleeping!=null&&testTray.Text.Contains("未连接"),"hidden notification icon starts disconnected");
        var idleSmall=NativeWindowPixels(s,0);
        var idleLarge=NativeWindowPixels(s,1);
        var headerArt=Children<System.Windows.Shapes.Rectangle>(s.Root)
            .Where(x=>x.Width==34).Select(x=>x.Fill).OfType<ImageBrush>().Single();
        bool LiveArt(LinkState state)=>headerArt.ImageSource is BitmapSource current&&MatchesMark(current,state);
        Expect(LiveArt(LinkState.Idle),"the sidebar starts with the violet E face");
        bool linking=false;
        client.Changed+=()=>linking|=s.Status==LinkState.Linking&&LiveArt(LinkState.Linking)&&s.Icon==StatusArt.WindowIcon(LinkState.Linking)
            &&s.TaskbarItemInfo.Overlay==StatusArt.Badge(LinkState.Linking);
        var visual=s.Root;
        visual.Width=1096;visual.Height=730;
        void Layout()
        {
            visual.Measure(new Size(visual.Width,visual.Height));
            visual.Arrange(new Rect(0,0,visual.Width,visual.Height));visual.UpdateLayout();
            if(errors.Count>0)throw errors[0];
        }
        bool Visible(DependencyObject child)
        {
            for(DependencyObject? el=child;el!=null;el=VisualTreeHelper.GetParent(el))
                if(el is UIElement {Visibility:not Visibility.Visible})return false;
            return true;
        }
        List<Button> Buttons()=>Children<Button>(visual).Where(b=>Visible(b)&&b.IsEnabled).ToList();
        List<TextBlock> Texts()=>Children<TextBlock>(visual).Where(Visible).ToList();
        bool Has(string text)=>Texts().Any(t=>t.Text==text);
        void Press(string name)
        {
            Layout();
            var btn=Buttons().LastOrDefault(b=> AutomationProperties.GetName(b)==name || Children<TextBlock>(b).Any(t=>t.Text==name) ||
                AutomationProperties.GetAutomationId(b)?.StartsWith("node.choose.")==true&&AutomationProperties.GetName(b).EndsWith(" · "+name));
            if(btn==null)throw new Exception("No button: "+name+". Visible: "+string.Join(" / ",Texts().Select(t=>t.Text)));
            btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Button ById(string id)
        {
            Layout();
            return Buttons().Single(b=>AutomationProperties.GetAutomationId(b)==id);
        }
        void Activate(string id)=>ById(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Until(Func<bool> ready)
        {
            var elapsed=Stopwatch.StartNew();
            do
            {
                await Task.Delay(30);Layout();
                // The gate can be released one dispatcher turn before the UI
                // restores its controls. Wait for the actual interactive shell.
                if(ready()&&!client.Changing&&visual.Children[0].IsEnabled)return;
            }while(elapsed.Elapsed.TotalSeconds<14);
            throw new TimeoutException("Visible: "+string.Join(" / ",Texts().TakeLast(35).Select(t=>t.Text))+"  Logs: "+string.Join(" | ",client.Log.Read().TakeLast(8).Select(t=>t.Message)));
        }
        void Capture(string name)
        {
            Layout();Layout();
            var bitmap=new RenderTargetBitmap((int)visual.Width,(int)visual.Height,96,96,PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output=File.Create(Path.Combine(outputs,name+".png"));encoder.Save(output);
        }
        Layout();
        Expect(!client.Connected&&client.IdleState=="未连接"&&Has("添加第一份订阅")&&Has("添加订阅"),
            "WPF clean start has no live connection and a clear first action");
        Expect(Children<Button>(visual).Count(b=>Visible(b)&&AutomationProperties.GetName(b)=="添加订阅")==1,
            "A01 one primary action for a first subscription");
        s.WebImport(ImportLink.Parse("oneclash://install-config?url=https%3A%2F%2Fportal.invalid%2Fprivate%2Fclash.yaml&name=OneVPN"));
        Layout();
        Expect(Has("确认导入")&&Texts().Any(t=>t.Text.Contains("portal.invalid"))&&Texts().All(t=>!t.Text.Contains("private")),
            "web import previews the origin without revealing the subscription path");
        Press("取消");Layout();
        Expect(client.State.Profiles.Count==0,"rejecting a web import leaves the vault untouched");
        Press("流量统计");Layout();
        Expect(Has("今日")&&Has("本月")&&Has("按节点")&&Has("按应用")&&Has("清零"),"local usage and controls remain accessible before connecting");
        TextBox Threshold()=>Children<TextBox>(visual).Single(t=>AutomationProperties.GetAutomationId(t)=="usage.threshold");
        var threshold=Threshold();
        threshold.Text="123";threshold.Select(1,1);
        Press("今日");Layout();Press("按应用");Layout();Capture("41-usage");
        Expect(ReferenceEquals(threshold,Threshold())&&threshold.SelectedText=="2"&&threshold.Text=="123",
            "usage date and dimension changes retain the actual input, draft and selection");
        Press("清零");Layout();Press("取消清零");Layout();
        Expect(ReferenceEquals(threshold,Threshold())&&threshold.Text=="123"&&client.Usage.LimitMiB==0,
            "cancel reset without dismissing the usage panel or applying the draft");
        var appsButton=Buttons().Single(b=>AutomationProperties.GetName(b).StartsWith("按应用"));
        Expect(AutomationProperties.GetHelpText(appsButton).Contains("未知")&&appsButton.ToolTip is string tip&&tip.Contains("未知")&&
            !Texts().Any(t=>t.Text.Contains("未识别的应用"))&&Has("保存提醒")&&Texts().Any(t=>t.Text.Contains("0 关闭")),
            "application attribution via hover and screen reader, opt-in reminder with zero to disable");
        Press("清零");Layout();Press("取消");Layout();
        Expect(client.Usage.LimitMiB==0,"cancelling reset keeps reminders disabled");
        Expect(Has("今日")&&Has("本月")&&Has("流量统计")&&!Has("实时流量")&&!Has("本次总流量")&&
            !Children<TrafficPlot>(visual).Any(Visible),"A10 disconnected home shows history without a placeholder session");
        Expect(Has("接入方式")&&Has("本地端口")&&!Has("开机启动")&&!Has("开机自启"),"home keeps access and startup controls separate");
        async Task SetTransport(string label,Transport value)
        {
            Press(label);
            await Until(()=>client.Prefs.Transport==value);
            s.Go(Section.Home);Layout();
            string[] options=["系统代理","虚拟网卡","本地端口"];
            var picked=Buttons().Select(AutomationProperties.GetName).Where(n=>options.Any(o=>n==o+"，已选中")).ToArray();
            Expect(picked.SequenceEqual([label+"，已选中"])&&fake.Read()==original&&!client.Connected,"exclusive transport selected offline: "+value);
        }
        Expect(client.State.ShowIllustration,"P1 older state defaults to showing the illustration");
        await client.Display(illustration:false);
        s.Go(Section.Home);Layout();
        Expect(!vault.Load().ShowIllustration&&Children<Breeze>(visual).Any(t=>Visible(t)&&!t.Illustration)&&
            LiveArt(LinkState.Idle)&&fake.Read()==original,"P1 disabling hero keeps the brand and does not touch networking");
        await client.Display(illustration:true);
        s.Go(Section.Home);Layout();
        await SetTransport("系统代理",Transport.SystemProxy);
        await SetTransport("虚拟网卡",Transport.Tun);
        await SetTransport("本地端口",Transport.Local);
        var screen=new System.Drawing.Rectangle(-2560,-360,2560,1400);
        foreach(var point in new[]{new System.Drawing.Point(-2557,-355),new System.Drawing.Point(-4,1080)})
        {
            var at=MainShell.TrayAnchor(screen,point,698,940,30);
            Expect(screen.Contains(new System.Drawing.Rectangle(at.X,at.Y,698,940)),"tray stays on the current monitor at 200% scaling");
        }
        Press("订阅");Press("添加订阅");Layout();
        var url=Children<TextBox>(visual).First(Visible);
        url.Text="invalid";Press("导入");Layout();
        Expect(client.Active==null&&url.Text=="invalid"&&Texts().Any(t=>t.Text.Contains("订阅地址格式错误")),
            "A01 invalid link stays editable and reports an inline validation error");
        url.Text=server.Url+"/subscription";url.Select(4,5);
        Press("粘贴配置");Layout();
        Expect(Children<TextBox>(visual).Any(x=>Visible(x)&&x.AcceptsReturn),"WPF switch to pasted configuration");
        var pendingBody=Children<TextBox>(visual).Single(x=>Visible(x)&&x.AcceptsReturn);
        pendingBody.Text="first draft";pendingBody.Select(2,3);
        Press("订阅链接");Layout();
        Expect(Children<TextBox>(visual).First(Visible).Text==server.Url+"/subscription","dialog retains unsaved address");
        Expect(url.SelectionStart==4&&url.SelectionLength==5&&pendingBody.SelectedText=="rst",
            "A01 switching import types preserves separate selections");
        server.Body=$$"""
        proxies:
          - {name: 回环测试 A, type: http, server: 127.0.0.1, port: {{server.Port}}}
          - {name: 回环测试 B, type: http, server: 127.0.0.1, port: {{server.Port}}}
        proxy-groups:
          - {name: 手动选择, type: select, proxies: [回环测试 A,回环测试 B]}
        rules:
          - MATCH,手动选择
        """;
        Children<TextBox>(visual).Where(Visible).ElementAt(1).Text="本机回环测试";
        Press("导入");await Until(()=>client.Active!=null && !Has("订阅地址"));
        Expect(client.Active!.Title=="本机回环测试" && client.Catalog.Count==2,"WPF remote import drives Mihomo validation");
        Expect(Has("立即连接")&&Has("稍后")&&!client.Connected&&url.Text==""&&pendingBody.Text=="",
            "A01 first import clears drafts and asks before starting");
        Press("稍后");
        s.ProfileDialog();Layout();
        Expect(Has("仅添加")&&Has("保留当前订阅")&&!Has("切换可能短暂断开连接"),
            "A02 an additional subscription is add-only by default while offline");
        Press("取消");Layout();
        var spare=Single(server.Body.Replace("手动选择","备用组")) with{Title="临时备份"};
        await client.Import(spare,false);
        s.Go(Section.Profiles);Layout();
        typeof(MainShell).GetMethod("DeleteProfile",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!
            .Invoke(s,new object[]{client.Active!});Layout();
        Expect(Texts().Any(t=>t.Text.Contains("删除后会自动使用「临时备份」")),
            "A02 deleting the active subscription names its automatic replacement");
        Press("取消");Layout();
        await client.Delete(client.State.Profiles.Single(p=>p.Title=="临时备份").Id);
        s.Go(Section.Home);
        var install=MainShell.ServicePrompt(false,false,true);
        var repair=MainShell.ServicePrompt(true,false,true);
        Expect(install.Accept=="安装并连接"&&install.Title.StartsWith("安装")&&repair.Accept=="修复并连接"&&
            repair.Title.StartsWith("修复")&&repair.Text.Contains("退出清理"),"service prompts distinguish initial installation and repair");
        Expect(MainShell.ServicePrompt(true,false,false).Accept=="修复"&&MainShell.ServicePrompt(true,true,false).Accept=="卸载",
            "service maintenance actions do not promise to start a connection");
        string serviceAction=TunService.Installed?repair.Accept:install.Accept;
        if(!TunService.Conflict)
        {
            await SetTransport("虚拟网卡",Transport.Tun);
            Press("开始连接");
            Layout();Expect(Has(serviceAction),"first TUN connection previews the service installation");
            Capture("35-service");
            Press("取消");Layout();
            Expect(!Has(serviceAction)&&!client.Connected&&fake.Read()==original,"cancelling setup leaves the network untouched");
            await SetTransport("本地端口",Transport.Local);
        }
        // A failed TUN launch should remain actionable after the toast fades.
        // This instance cannot call the installed service or change Windows.
        var troubleshooting=new Vault(Path.Combine(vault.Root,"tun-help"));
        troubleshooting.Save(client.State with{Settings=client.Prefs with{Transport=Transport.Tun}});
        await using(var offline=new Client(troubleshooting,new FakeInternet(),(_,_,_,_)=>throw new UserError(TunHealth.Missing)))
        {
            await offline.Initialize();
            await Reject(()=>offline.Connect(),"simulate a missing Windows adapter");
            var help=new MainShell(offline,true);
            var panel=help.Root;
            panel.Width=860;panel.Height=586;
            void MeasureHelp()
            {
                panel.Measure(new Size(panel.Width,panel.Height));
                panel.Arrange(new Rect(0,0,panel.Width,panel.Height));panel.UpdateLayout();
            }
            MeasureHelp();
            var explain=Children<Button>(panel).Single(b=>AutomationProperties.GetName(b)=="网卡未就绪 · 诊断");
            Expect(explain.IsEnabled&&offline.LastTunnelIssue==TunHealth.Missing,
                "failed TUN connection leaves a visible diagnostic shortcut on the compact home page");
            explain.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(()=>{MeasureHelp();return Children<TextBlock>(panel).Any(t=>t.Text=="上次网卡启动");});
            Expect(Children<TextBlock>(panel).Any(t=>t.Text==TunHealth.Missing)&&!offline.Connected,
                "one click shows the sanitized cause without reconnecting or changing system settings");
            help.HandleKey(new(Key.Escape));
        }
        var unclassified=new Vault(Path.Combine(vault.Root,"tun-unknown"));
        unclassified.Save(client.State with{Settings=client.Prefs with{Transport=Transport.Tun}});
        await using(var unknown=new Client(unclassified,new FakeInternet(),(_,_,_,_)=>
            throw new UserError("此内核不能安全应用「虚拟网卡状态」，已保留原配置。")))
        {
            await unknown.Initialize();
            await Reject(()=>unknown.Connect(),"simulate an unclassified TUN failure");
            var help=new MainShell(unknown,true);
            var panel=help.Root;
            panel.Width=860;panel.Height=586;
            void MeasureUnknown()
            {
                panel.Measure(new Size(panel.Width,panel.Height));
                panel.Arrange(new Rect(0,0,panel.Width,panel.Height));panel.UpdateLayout();
            }
            MeasureUnknown();
            var explain=Children<Button>(panel).Single(b=>AutomationProperties.GetName(b)=="网卡未就绪 · 诊断");
            Expect(explain.IsEnabled&&unknown.LastTunnelIssue==TunHealth.Unknown,
                "unclassified TUN failures still leave a sanitized diagnostic shortcut");
            help.HandleKey(new(Key.Escape));
        }
        bool trayClosed=false;
        var tray=s.TrayPanel(()=>trayClosed=true);
        void LayoutTray()
        {
            tray.Measure(new Size(349,600));tray.Arrange(new Rect(new Point(),tray.DesiredSize));tray.UpdateLayout();
        }
        bool TrayHas(string name)=>Children<TextBlock>(tray).Any(t=>Visible(t)&&t.Text==name);
        void TrayPress(string name)
        {
            LayoutTray();
            var button=Children<Button>(tray).First(b=>Visible(b)&&b.IsEnabled&&(AutomationProperties.GetName(b)==name||
                Children<TextBlock>(b).Any(t=>t.Text==name)));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            LayoutTray();
        }
        TrayPress("接入方式");
        Expect(TrayHas("虚拟网卡")&&TrayHas("系统代理")&&TrayHas("仅本地端口"),"tray contains one transport submenu");
        TrayPress("返回");TrayPress("当前订阅");
        Expect(TrayHas("本机回环测试")&&TrayHas("订阅管理"),"tray lists imported subscriptions");
        TrayPress("返回");TrayPress("代理节点");
        Expect(TrayHas("回环测试 B")&&!TrayHas("选最快"),"tray exposes manual node selection");
        TrayPress("回环测试 A");await Until(()=>client.Active.Selection.GetValueOrDefault("手动选择")=="回环测试 A");
        Expect(trayClosed&&client.Catalog.CurrentNode(Routing.Rule)=="回环测试 A","tray commits only an explicit manual selection and closes");
        Press("节点");Press("回环测试 B");await Until(()=>client.Active.Selection.GetValueOrDefault("手动选择")=="回环测试 B");
        Expect(client.Catalog.CurrentNode(Routing.Rule)=="回环测试 B","node card saves selection");
        Layout();
        Expect(!Has("选最快")&&!Has("恢复自动"),"node view exposes measurements and manual selection only");
        Activate("node.download.0");Layout();
        var compare=Children<CheckBox>(visual).Single(x=>Visible(x)&&AutomationProperties.GetName(x)=="对比下载时的响应");
        Expect(compare.IsChecked==false,"loaded responsiveness measurement is opt-in");
        compare.IsChecked=true;compare.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        var fileBox=Children<TextBox>(visual).Single(x=>Visible(x)&&x.Text==DownloadTest.DefaultAddress);
        fileBox.Text="http://measurement.invalid/paced-payload";
        Layout();
        var firstCharacter=fileBox.GetRectFromCharacterIndex(0);
        Expect(!firstCharacter.IsEmpty&&firstCharacter.Left is >4 and <21&&firstCharacter.Top>=3&&
            firstCharacter.Bottom<=fileBox.ActualHeight-3,"single-line inputs have room for the entire text line");
        Capture("37-compare");
        Press("开始测试");await Until(()=>Has("下载测速结果"));
        Expect(Has("下载前")&&Has("下载中")&&Texts().Any(t=>t.Text.Contains("3 次成功"))&&
            client.Catalog.CurrentNode(Routing.Rule)=="回环测试 B","loaded test shows samples without changing selected node");
        Capture("38-compared");
        s.HandleKey(new(Key.Escape));Layout();
        Activate("nodes.measure");Press("综合测速");Layout();
        Expect(Has("单节点上限")&&Has("全批共享上限")&&Texts().Any(t=>t.Text.Contains("2 个节点")&&t.Text.Contains("10 MiB")),
            "the benchmark requires explicit confirmation after showing quantity and both payload limits");
        Children<TextBox>(visual).Single(x=>Visible(x)&&x.Text==DownloadTest.DefaultAddress).Text="http://measurement.invalid/paced-payload";
        Capture("39-benchmark");
        Press("开始测试");await Until(()=>Has("综合测速结果"));
        Expect(Texts().Count(t=>t.Text.Contains("Mbps")&&t.Text.Contains("MiB/s"))==2&&Texts().Any(t=>t.Text.Contains("HTTP 成功 6/6"))&&
            client.Catalog.CurrentNode(Routing.Rule)=="回环测试 B","batch benchmark reports both rates and sample counts without switching");
        Capture("40-results");s.HandleKey(new(Key.Escape));Layout();
        Activate("nodes.measure");Press("上次结果");Layout();
        Expect(Has("综合测速结果"),"A07 last report remains accessible after dismissing");
        s.HandleKey(new(Key.Escape));Layout();
        Activate("nodes.delay");await Until(()=>!client.Testing&&client.Tested==2);
        Expect(client.Latencies.Count==2&&client.Latencies.Values.All(v=>v>0),"batch test action contacts both local upstreams");
        Expect(client.Runtime==null&&!linking&&s.Status==LinkState.Idle&&NativeWindowPixels(s,0).SequenceEqual(idleSmall),
            "offline latency tests keep the idle Windows icon");
        Expect(client.Catalog.CurrentNode(Routing.Rule)=="回环测试 B"&&client.Active.Selection["手动选择"]=="回环测试 B","batch test never selects its own result");
        var offlineTarget=client.NewTarget();
        Expect(!client.UseNew(offlineTarget,true,false),"A02 additional subscriptions default to add-only while offline");
        Press("概览");Press("开始连接");await Until(()=>client.Connected);
        Expect(client.Connected&&fake.Read()==original,"connect button starts local-only mode");
        // Preview shells do not subscribe to client redraws. UiStability
        // exercises the automatic transition with live listeners and timers.
        s.Go(Section.Home);Layout();
        Expect(Has("等待首次采样")&&!Children<TrafficPlot>(visual).Any(Visible),
            "A10 connection alone does not imply a sample or a zero");
        Expect(!Has(AccessView.Read(client).Scope)&&Texts().Any(t=>AutomationProperties.GetAutomationId(t)=="home.status"&&
            AutomationProperties.GetHelpText(t)==AccessView.Read(client).Scope),"access scope stays accessible without extra home copy");
        Expect(linking&&LiveArt(LinkState.Online),"the sidebar and taskbar change in sync from yellow chevrons to the mint smile");
        Expect(linking&&s.Status==LinkState.Online&&s.Icon==StatusArt.WindowIcon(LinkState.Online)&&
            s.TaskbarItemInfo.Overlay==null&&!NativeWindowPixels(s,0).SequenceEqual(idleSmall)&&!NativeWindowPixels(s,1).SequenceEqual(idleLarge),
            "the connection updates small and large native window icons and clears the pinned badge");
        s.Go(Section.Profiles);Layout();
        Expect(Texts().Any(t=>t.Text.Contains("当前已连接"))&&Texts().Any(t=>t.Text.Contains("立即重载连接")),
            "C12 the subscription page warns that connected edits reload the connection");
        s.ProfileDialog(client.Active);Layout();
        Expect(Has("保存后会立即重新加载当前连接。"),"C12 editing the live subscription warns before saving");
        Press("取消");Layout();
        s.Go(Section.Home);Layout();
        var online=testTray.Icon;
        Expect(online!=null&&online!=sleeping&&testTray.Text.Contains("仅本地端口"),"live proxy updates tray artwork and tooltip");
        linking=false;
        var activeSession=client.Runtime;
        var activeId=client.Active.Id;
        bool KeptSession()=>client.Connected&&client.Runtime==activeSession&&client.Active?.Id==activeId;
        var delayedDefault=offlineTarget with{DefaultUse=true};
        Expect(!client.UseNew(delayedDefault,true,false),"A02 delayed default does not take over a new connection");
        async Task Added(string path)
        {
            await Until(()=>client.State.Profiles.Count==2&&!Has("订阅地址"));
            var other=client.State.Profiles.Single(p=>p.Id!=activeId);
            Expect(KeptSession()&&other.Body.Length>0,"A02 "+path+" retains the running profile and session");
            await client.Delete(other.Id);
        }
        s.ProfileDialog();Layout();
        var extraLink=Children<TextBox>(visual).First(Visible);
        extraLink.Text=server.Url+"/subscription/manual";
        Expect(Has("仅添加")&&!Has("切换可能短暂断开连接"),"A02 online manual import is add-only by default");
        Press("导入");await Added("manual link");
        s.ProfileDialog(initial:2);Layout();Children<TextBox>(visual).Single(x=>Visible(x)&&x.AcceptsReturn).Text=server.Body;
        Press("导入");await Added("paste");
        var file=Path.Combine(vault.Root,"example.yaml");await File.WriteAllTextAsync(file,server.Body);
        s.ProfileDialog(initial:1,file:file);
        await Until(()=>Children<TextBox>(visual).Any(x=>Visible(x)&&x.AcceptsReturn&&x.Text.Contains("回环测试 A")));
        Press("导入");await Added("local file");
        // Exercise the post-parse consent dialog with a loopback test source.
        // ImportLink.Parse's HTTPS-only policy is separately tested in Desktop.
        s.WebImport(new ImportLink(server.Url+"/subscription/portal","test"));Layout();
        Press("确认导入");await Added("web");
        s.ProfileDialog();Layout();Children<TextBox>(visual).First(Visible).Text=client.Active!.Url;Press("导入");Layout();
        Expect(Has("确认更新")&&KeptSession()&&client.State.Profiles.Count==1,"A02 duplicate link only offers an update");
        Press("取消");Layout();Press("放弃修改");s.Go(Section.Home);Layout();
        await client.TestNodes(["回环测试 A","回环测试 B"]);
        Expect(s.Status==LinkState.Online&&!linking&&testTray.Icon==online&&client.Runtime==activeSession&&
            client.Catalog.CurrentNode(Routing.Rule)=="回环测试 B","online probes reuse the current session, node and notification icon");
        Expect(client.Catalog.Count==2,"built-in PASS-RULE is not counted as a proxy");
        s.ProfileDialog(initial:2);Layout();
        var staged=Children<TextBox>(visual).Single(t=>Visible(t)&&t.AcceptsReturn);
        staged.Text=server.Body;
        var swap=Children<CheckBox>(visual).Single(x=>AutomationProperties.GetAutomationId(x)=="import.switch");
        swap.IsChecked=true;swap.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));Layout();
        Expect(Has("添加并切换"),"A02 explicit switch needs an affirmative selection");
        var previousRestores=client.RestoredChanges;
        using(File.Open(vault.Data,FileMode.Open,FileAccess.Read,FileShare.None))
        {
            Press("导入");
            await Until(()=>Texts().Any(t=>t.Text.Contains("切换失败")));
        }
        Expect(KeptSession()&&client.RestoredChanges==previousRestores+1&&
            client.Catalog.CurrentNode(Routing.Rule)=="回环测试 B"&&vault.Load().Profiles.Count==1&&
            Texts().Any(t=>t.Text.Contains("切换失败，已恢复原设置"))&&staged.Text.Contains("回环测试 A"),
            "A02 failed save after switching restores the original live choice and keeps the editor actionable");
        Press("取消");Layout();
        Expect(Has("继续编辑")&&staged.Text.Contains("回环测试 A"),"W07 failed import requires an explicit discard");
        Press("放弃修改");Layout();
        s.Go(Section.Home);Layout();
        if(!TunService.Conflict)
        {
            Press("系统代理");Layout();if(Has("继续切换"))Press("继续切换");
            await Until(()=>client.Prefs.Transport==Transport.SystemProxy&&client.Proxy.Active);
            s.Go(Section.Home);Layout();
            var pid=client.Runtime!.ProcessId;
            Press("虚拟网卡");Layout();Expect(Has(serviceAction),"switching from a running proxy asks before installing a service");
            Press("取消");Layout();
            Expect(client.Connected&&client.Runtime.ProcessId==pid&&client.Proxy.OwnsCurrent()&&client.Prefs.Transport==Transport.SystemProxy,
                "cancelling installation while connected preserves the running system proxy");
            Press("本地端口");await Until(()=>client.Prefs.Transport==Transport.Local);
            s.Go(Section.Home);Layout();
            Expect(!client.Proxy.Active&&fake.Read()==original,"local-only UI switch releases the previous proxy");
        }
        Press("全局");await Until(()=>client.Prefs.Mode==Routing.Global);
        Press("规则");await Until(()=>client.Prefs.Mode==Routing.Rule);
        Expect(client.Prefs.Mode==Routing.Rule,"segmented control switches live mode");
        Press("规则");s.Go(Section.Rules);Layout();
        Expect(Has("保存会重载当前连接"),"C12 active rules page warns that saving reloads the connection");
        Press("添加规则");Layout();
        var match=Children<TextBox>(visual).Last(Visible);match.Text="test.example";
        Press("保存规则");await Until(()=>client.Active.Overrides.Count==1);
        Expect(client.Active.Overrides.Single().Match=="test.example"&&client.Active.Overrides.Single().Target=="手动选择",
            "editor applies a user rule while connected and prefers the first proxy group");
        var originalPid=client.Runtime!.ProcessId;
        var other=Single(server.Body.Replace("rules:", """
        rule-providers:
          routeB: {type: inline, behavior: domain, payload: [b.invalid]}
        rules:
          - RULE-SET,routeB,REJECT
        """)) with{Title="其他订阅",Url=server.Url+"/subscription/second"};
        await client.Import(other,false);
        s.Go(Section.Profiles);Press("管理规则 · 其他订阅");Layout();
        Expect(!Has("保存会重载当前连接")&&Has("未启用")&&client.RulesFor(other.Id).Sets.Count==1&&client.RulesFor(client.Active.Id).Sets.Count==0,
            "the inactive subscription has its own provider index");
        Press("添加规则");Layout();Children<TextBox>(visual).Last(Visible).Text="other.example";
        Press("保存规则");
        await Until(()=>client.State.Profiles.Single(p=>p.Id==other.Id).Overrides.Count==1);
        Expect(client.Runtime.ProcessId==originalPid&&client.Active.Overrides.Single().Match=="test.example"&&
            vault.Load().Profiles.Single(p=>p.Id==other.Id).Overrides.Single().Match=="other.example",
            "editing inactive rules persists only to the chosen subscription and leaves active connections intact");
        var currentRules=client.Active.Overrides.ToArray();
        TextBox RuleSearch()=>Children<TextBox>(visual).Single(t=>Visible(t)&&AutomationProperties.GetAutomationId(t)=="rules.search");
        RuleSearch().Text="other.example";Layout();
        s.OpenRules(client.Active.Id);Layout();
        Expect(RuleSearch().Text==""&&Has("正在编辑"),"A09 rule filters are separate for each editing target");
        s.OpenRules(other.Id);Layout();
        Expect(RuleSearch().Text=="other.example"&&Has("other.example")&&Texts().Any(t=>t.Text.StartsWith("当前使用")&&t.Text.Contains(client.Active.Title)),
            "A09 search and owner return while A stays active");
        var updated=await client.Refresh(other.Id,true);
        s.Go(Section.Rules);Layout();
        Expect(updated==RefreshOutcome.Updated&&client.Runtime.ProcessId==originalPid&&client.Active.Overrides.SequenceEqual(currentRules)&&
            RuleSearch().Text=="other.example"&&client.State.Profiles.Single(p=>p.Id==other.Id).Overrides.Single().Match=="other.example",
            "A09 refreshing B keeps B's rule, owner and filter, leaving A's rules and session unchanged");
        Press("添加规则");Layout();Children<TextBox>(visual).Last(Visible).Text="other.example";Layout();
        Expect(Texts().Any(t=>t.Text.Contains("匹配条件相同")),"A09 only an identical personal predicate is flagged");
        s.HandleKey(new(Key.Escape));Layout();
        Expect(Has("继续编辑")&&Has("放弃修改"),"W07 duplicate rule is still an unsaved edit");
        Press("放弃修改");Layout();s.Go(Section.Home);
        s.Go(Section.Profiles);Layout();
        var profileCard=ById("profile."+other.Id+".card");
        Expect(!Buttons().Any(b=>Children<TextBlock>(b).Any(t=>t.Text=="使用"))&&
            AutomationProperties.GetName(profileCard)=="切换到订阅 · "+other.Title&&profileCard.ToolTip is string switchTip&&
            switchTip.StartsWith("切换到订阅 · "),"C11 inactive subscriptions offer a clickable card, not a use button");
        var profileKey="profile."+other.Id+".";
        var profileFrame=Children<Border>(visual).Single(b=>Visible(b)&&AutomationProperties.GetAutomationId(b)==profileKey+"frame");
        var profileHover=Children<Border>(visual).Single(b=>Visible(b)&&AutomationProperties.GetAutomationId(b)==profileKey+"hover");
        void Hover(Border frame,bool enter)
        {
            frame.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount)
                {RoutedEvent=enter?Mouse.MouseEnterEvent:Mouse.MouseLeaveEvent,Source=frame});
            Layout();
        }
        Hover(profileFrame,true);bool lit=profileHover.Opacity==1;
        Hover(profileFrame,false);bool dark=profileHover.Opacity==0;
        Expect(profileCard.ActualWidth>=profileFrame.ActualWidth-3&&
            profileHover.ActualWidth>=profileFrame.ActualWidth-3&&profileHover.ActualHeight>=profileFrame.ActualHeight-3&&
            !profileHover.IsHitTestVisible&&lit&&dark,
            "C11 hovering an inactive subscription lights the whole card frame, while the switch target spans the full card");
        Activate("profile."+other.Id+".rules");Layout();
        Expect(client.Active?.Id==activeId,"C11 a nested card action does not switch the subscription");
        s.Go(Section.Profiles);Layout();
        Activate("profile."+other.Id+".card");
        await Until(()=>client.Active?.Id==other.Id);
        Expect(client.Active?.Id==other.Id&&Has("使用中"),"C11 clicking an inactive subscription card switches to it");
        s.Go(Section.Profiles);Layout();
        Activate("profile."+activeId+".card");
        await Until(()=>client.Active?.Id==activeId);
        Expect(client.Active?.Id==activeId,"C11 clicking the original card switches back");
        s.Go(Section.Home);Layout();
        using var http=new HttpClient(new HttpClientHandler{Proxy=new WebProxy("http://127.0.0.1:"+port,false),UseProxy=true});
        var pending=http.GetAsync("http://test-flow.invalid/hold");
        await Task.Delay(100);
        await client.Poll(true);
        s.Go(Section.Flows);Layout();
        Expect(Has("test-flow.invalid:80"),"flow table displays an actual local test connection");
        Expect(client.Traffic.Memory>0,"live process working set in flow table");
        Capture("31-live-flow");
        var originalFlow=client.Traffic.Flows.First(f=>f.Host=="test-flow.invalid");
        var frozen=new FlowTarget(client.Runtime!,client.Active?.Id,originalFlow);
        TextBox FlowSearch()=>Children<TextBox>(visual).Single(t=>AutomationProperties.GetAutomationId(t)=="flows.search");
        FlowSearch().Text="test-flow";Layout();
        var identity=ById("flows.detail."+originalFlow.Id);
        await client.Poll(true);s.ReadTick();Layout();
        Expect(ReferenceEquals(identity,ById("flows.detail."+originalFlow.Id))&&ById("flows.clear").IsEnabled,
            "filtered flow rows keep the same target and button through refresh");
        FlowSearch().Text="later-flow";Layout();
        Expect(!Has("later-flow.invalid:80"),"F01 search begins before a matching flow exists");
        var laterRequest=http.GetAsync("http://later-flow.invalid/hold");
        for(int n=0;n<50&&!Has("later-flow.invalid:80");n++){await Task.Delay(30);await client.Poll(true);s.ReadTick();Layout();}
        Expect(Has("later-flow.invalid:80"),"F01 a new match reaches an empty filtered view without manual refresh");
        var added=client.FlowDetails!.Flows.Single(f=>f.Host=="later-flow.invalid");
        Activate("flows.close."+added.Id);Layout();
        Expect(Has("连接详情"),"F02 the row close action opens the exact connection details");
        Press("取消");await client.Poll(true);
        Expect(!laterRequest.IsCompleted&&!pending.IsCompleted&&client.FlowDetails!.Flows.Count(x=>x.Host.EndsWith("-flow.invalid"))==2,
            "F02 cancelling preserves two live requests");
        Activate("flows.close."+added.Id);Layout();Press("关闭连接");
        await Until(()=>!client.Changing&&client.FlowDetails!.Flows.All(x=>x.Id!=added.Id));
        Expect(!pending.IsCompleted&&client.FlowDetails!.Flows.Any(x=>FlowTarget.Same(originalFlow,x)),
            "F02 confirmation closes only the chosen connection");
        try{using var rsp=await laterRequest;}catch(HttpRequestException){}
        FlowSearch().Text="test-flow";Layout();
        Activate("flows.closeAll");Layout();
        Expect(Has("确认关闭全部")&&Texts().Any(t=>t.Text.Contains("筛选以外")),"closing all includes unfiltered requests and requires its own confirmation");
        Press("取消");Activate("flows.clear");Layout();
        Expect(FlowSearch().Text==""&&Has("test-flow.invalid:80"),"clearing the filter and cancelling close-all do not interrupt a live request");
        foreach(var stale in new[]{frozen with{Owner="former"},frozen with{Item=originalFlow with{Id=""}},
            frozen with{Item=originalFlow with{Start=originalFlow.Start.AddSeconds(-1)}}})
        {
            bool rejected=false;
            try{await client.CloseFlow(stale);}catch(UserError){rejected=true;}
            Expect(rejected,"close guards stale owner, empty ID and altered start time");
        }
        await client.Poll(true);Layout();
        Expect(client.Traffic.Flows.Any(f=>FlowTarget.Same(originalFlow,f)),"stale attempts cannot close the original request");
        Press("test-flow.invalid:80");Layout();Expect(Has("连接详情"),"clicking a flow opens its details");
        Press("关闭连接");await Until(()=>!client.Changing&&client.FlowDetails!=null&&client.FlowDetails.Flows.All(f=>!FlowTarget.Same(originalFlow,f)));
        Expect(client.Connected,"single request closes without interrupting the proxy");
        server.Hold.TrySetResult(true);
        try{using var rsp=await pending;}catch(HttpRequestException){}
        for(int i=0;i<80;i++)client.Log.Add($"timeline-{i:0000}");
        s.Go(Section.Logs);Layout();Expect(Has("暂停"),"log panel exposes pause and filter");
        var logs=Children<ScrollViewer>(visual).Single(v=>AutomationProperties.GetAutomationId(v)=="logs.list");
        logs.ScrollToVerticalOffset(160);Layout();Layout();s.ReadTick();Layout();
        var held=logs.VerticalOffset;
        Expect(held>0&&Has("继续"),"moving away from the newest log pauses follow");
        client.Log.Add("arrived later");client.Log.Add("another message");s.ReadTick();Layout();
        Expect(!Has("arrived later")&&Texts().Any(t=>t.Text.Contains("2 条新日志"))&&logs.VerticalOffset==held,
            "new entries update only a count while reading a fixed log snapshot");
        Activate("logs.export");Layout();
        Expect(Has("选择位置")&&Texts().Any(t=>t.Text.Contains("域名")),"log export explains residual sensitive fields before choosing a file");
        Press("取消");Activate("logs.clear");Layout();Press("取消");Layout();
        Expect(Has("继续")&&client.Log.Read().Length>=82,"cancelling clear keeps paused data intact");
        Activate("logs.pause");Layout();Layout();s.ReadTick();Layout();
        Expect(Has("arrived later")&&Has("暂停")&&logs.VerticalOffset==0,"resume jumps to latest and removes the new count");
        Press("暂停");Layout();Expect(Has("继续"),"pause holds journal snapshot");Press("继续");
        var logSearch=Children<TextBox>(visual).Single(x=>AutomationProperties.GetAutomationId(x)=="logs.search");
        logSearch.Text="timeline-";Layout();
        logSearch.Text="__nothing_matches__";Layout();
        Expect(Has("没有匹配的日志")&&!Buttons().Any(b=>AutomationProperties.GetAutomationId(b).StartsWith("logs.item.")),
            "F09 empty search hides the previous journal page");
        logSearch.Text="Arrived LATER";logSearch.Select(2,3);Layout();
        var rebound=Buttons().Single(b=>AutomationProperties.GetAutomationId(b).StartsWith("logs.item."));
        Expect(logSearch.SelectionStart==2&&logSearch.SelectionLength==3&&
            AutomationProperties.GetName(rebound).Contains("arrived later"),"F09 restored journal row and selection");
        rebound.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Layout();
        Expect(Has("日志详情")&&Texts().Any(t=>t.Text.Contains("[info] arrived later")),"F09 log details follow the rebound record");
        Press("取消");Layout();logSearch.Clear();Activate("logs.pause");
        s.Go(Section.Home);
        for(int i=0;i<9;i++)
        {
            if(i%3!=0)await http.GetByteArrayAsync("http://test-flow.invalid/payload");
            await Task.Delay(260);
            await client.Poll(false);
        }
        s.Go(Section.Home);
        Capture("32-live-session");
        Expect(Has("本次总流量")&&Has("实时流量")&&Children<TrafficPlot>(visual).Any(Visible),
            "session consumption lives with the live traffic chart");
        Expect(client.Traffic.Down>5*1024*1024 && client.History.Any(x=>x.Down>0),"real transfer counters feed the graph");
        var failedRead=typeof(Client).GetProperty(nameof(Client.TrafficReadFailed),System.Reflection.BindingFlags.Instance|
            System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Public)!;
        var previousSample=client.History.Last();
        failedRead.SetValue(client,true);s.ReadTick();Layout();
        Expect(Texts().Any(t=>t.Text.Contains($"上次采样 {previousSample.When:HH:mm:ss}"))&&client.History.Last()==previousSample,
            "A12 transient read failure dates the previous sample without discarding it");
        failedRead.SetValue(client,false);s.ReadTick();Layout();
        Expect(!Texts().Any(t=>t.Text.Contains("上次采样")),"A12 latest sample clears the stale indicator");
        if(load)
        {
            var duration=Stopwatch.StartNew();
            var rng=new Random(42);
            var enginePid=client.Runtime!.ProcessId;
            for(int i=1;i<=63;i++)
            {
                int down=(int)((.1+.48*Math.Pow(Math.Sin(i*.18),2)+.27*rng.NextDouble())*1024*1024);
                int up=(int)((.04+.17*Math.Pow(Math.Cos(i*.29),2)+.1*rng.NextDouble())*1024*1024);
                using var payload=new ByteArrayContent(new byte[up]);
                using var received=await http.PostAsync("http://test-flow.invalid/chunk/"+down,payload);
                if((await received.Content.ReadAsByteArrayAsync()).Length!=down)throw new InvalidDataException("flow interrupted");
                var waitMs=(int)(1000*i-duration.ElapsedMilliseconds);
                if(waitMs>0)await Task.Delay(waitMs);
                await client.Poll(false);
                if(i%15==0)Console.WriteLine($"load {i}s / {client.Traffic.Down} down / {client.Traffic.Up} up");
            }
            s.Go(Section.Home);
            Capture("36-load");
            Expect(client.Runtime?.ProcessId==enginePid && client.History.Count>=60 && client.Traffic.Up>5*1024*1024,"one minute of continuous mixed-port traffic, no restart");
        }
        Press("断开连接");await Until(()=>!client.Connected);
        Expect(LiveArt(LinkState.Idle),"the sidebar returns to E after disconnection");
        Expect(s.Status==LinkState.Idle&&s.TaskbarItemInfo.Description.Contains("已断开")&&
            NativeWindowPixels(s,0).SequenceEqual(idleSmall)&&NativeWindowPixels(s,1).SequenceEqual(idleLarge),
            "disconnect restores both native window icons and removes old connection details");
        Expect(testTray.Icon!=null&&testTray.Icon!=online&&testTray.Text=="OneClash · 已断开",
            "disconnect switches tray art and clears the node and speed from the tooltip");
        Expect(fake.Read()==original&&WindowsIntegration.PortAvailable(port),"disconnect button releases listener");
        await s.BeginUpdateCheck(_=>Task.FromException<ClientRelease>(new UserError("网络未就绪 https://demo.invalid/?token=CANARY")));
        s.Notify("已复制");s.Go(Section.Home);Layout();
        Expect(Has("重试检查")&&Texts().Any(t=>t.Text.Contains("网络未就绪")&&!t.Text.Contains("CANARY")),
            "A12 update problem survives a copy and a page change, without its URL");
        var hold=new TaskCompletionSource<ClientRelease>(TaskCreationOptions.RunContinuationsAsynchronously);
        var checking=s.BeginUpdateCheck(token=>hold.Task.WaitAsync(token));
        Layout();
        Expect(Has("检查中")&&!checking.IsCompleted,"checking for updates does not take the foreground task lock");
        Expect(s.BeginUpdateCheck(_=>throw new Exception("duplicate request"))==checking,"duplicate update clicks reuse a running check");
        await CheckGlobalShortcuts(s,client,Until);
        var oldCheck=ById("update.cancel");
        Activate("update.progress");
        Expect(!checking.IsCompleted,"S08 clicking progress leaves the request active");
        Activate("update.cancel");await checking.WaitAsync(TimeSpan.FromSeconds(2));Layout();
        Expect(!Has("检查中")&&Has("已取消检查更新"),"cancel a stalled check after global connect and disconnect");
        var later=new TaskCompletionSource<ClientRelease>(TaskCreationOptions.RunContinuationsAsynchronously);
        var deferred=s.BeginUpdateCheck(token=>later.Task.WaitAsync(token));
        oldCheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Expect(!deferred.IsCompleted&&ById("update.cancel").IsEnabled,"A12 delayed cancel for an old update never cancels its successor");
        s.WebImport(ImportLink.Parse("oneclash://install-config?url=https%3A%2F%2Fportal.invalid%2Fclash.yaml"));
        later.SetResult(new ClientRelease(NextClientVersion,"test",new UpdateFile("unused",1000,""),[]));
        await deferred;Layout();
        Expect(!Has("重试检查"),"A12 only a successful check clears the update problem");
        Expect(Has("确认导入")&&Has("发现新版")&&!Has("下载更新"),"a finished check keeps the active dialog intact");
        Press("取消");Press("发现新版");Layout();
        Expect(Has("发现 OneClash "+NextClientVersion)&&Has("下载更新"),"deferred release remains available in the title bar");
        Press("取消");Layout();
        Expect(fake.Read()==original&&WindowsIntegration.PortAvailable(port),"background shortcut restores isolated test connection");
        s.Go(Section.Settings);Layout();
        Expect(Has("开机自启")&&Has("静默启动"),"startup controls live in general settings");
        Press("网络与恢复");Layout();
        Expect(Has("普通恢复")&&Has("自动重连")&&Texts().Any(t=>t.Text.Contains("可能直连"))&&Has("严格路由"),
            "the network page distinguishes strict routing from protection after disconnect");
        Press("保护范围");Layout();
        Expect(Has("断线保护范围"),"transport-dependent protection guidance is reachable");
        Capture("42-protection");Press("关闭");Layout();
        Press("普通恢复");await Until(()=>!client.Prefs.Reconnect&&!client.Changing);
        Expect(!vault.Load().Settings.Reconnect,"ordinary recovery persists without reconnecting");
        Press("自动重连");await Until(()=>client.Prefs.Reconnect&&!client.Changing);
        Expect(vault.Load().Settings.Reconnect&&!client.Connected,"automatic recovery does not start a stopped client");
        Press("外观与快捷操作");Layout();
        Press("快捷键");Layout();
        Expect(!Texts().Any(t=>t.Text.Contains("点击按键栏")||t.Text.Contains("按 Esc 取消录入")),
            "A11 no recording instructions before a shortcut is being assigned");
        Press("录入 · 快捷操作");Layout();
        Expect(Has("按 Esc 取消录入"),"A11 Escape is discoverable while recording a shortcut");
        s.HandleKey(new(Key.V,ModifierKeys.Alt));Layout();
        Expect(Texts().Any(t=>t.Text.Contains("已用于")),"reject conflicts in shortcut recorder");
        var palette=new ShortcutKey(Key.P,ModifierKeys.Control|ModifierKeys.Shift);
        s.HandleKey(palette);Press("作用范围 · 快捷操作");Press("清除 · 连接或断开");Press("保存");
        await Until(()=>!Has("全部恢复默认"));
        var keys=vault.Load().Shortcuts;
        Expect(ShortcutMap.Lookup(keys,ShortcutAction.Palette)==palette&&!ShortcutMap.Lookup(keys,ShortcutAction.Palette).Global&&ShortcutMap.Lookup(keys,ShortcutAction.Toggle).Key==Key.None,
            "shortcut edits and unbinding persist");
        Expect(!s.HandleKey(new(Key.K,ModifierKeys.Control))&&s.HandleKey(palette),"reassigned command only fires on its new chord");
        Layout();Expect(Has("前往设置"),"shortcut launches command palette");
        s.HandleKey(new(Key.Escape));Press("快捷键");Press("全部恢复默认");Press("取消");Layout();
        Expect(ShortcutMap.Lookup(client.State.Shortcuts,ShortcutAction.Palette)==palette,"cancel discards shortcut changes");
        Press("快捷键");Press("全部恢复默认");Press("保存");
        await Until(()=>client.State.Shortcuts.Count==0&&!Has("全部恢复默认"));
        keys=vault.Load().Shortcuts;
        Expect(keys.Count==0&&ShortcutMap.Specs.Count(spec=>ShortcutMap.Lookup(keys,spec.Action).Key!=Key.None)==1&&
            ShortcutMap.Lookup(keys,ShortcutAction.Toggle)==new ShortcutKey(Key.V,ModifierKeys.Alt,true)&&
            ShortcutMap.Resolve(keys,new(Key.F5),Section.Nodes)==null&&!s.HandleKey(new(Key.T,ModifierKeys.Control)),
            "restore defaults leaves only global Alt+V, no old Ctrl or F5 shortcuts");
        Press("快捷键");Press("录入 · 更新全部订阅");s.HandleKey(new(Key.F8));Press("保存");
        await Until(()=>!Has("全部恢复默认"));
        Expect(ShortcutMap.Lookup(vault.Load().Shortcuts,ShortcutAction.Refresh)==new ShortcutKey(Key.F8,ModifierKeys.None,true),
            "new bindings default to global and persist scope");
        Press("快捷键");Press("全部恢复默认");Press("保存");
        await Until(()=>client.State.Shortcuts.Count==0&&!Has("全部恢复默认"));
        Press("系统");await Until(()=>client.State.SystemHeadings);
        foreach(var t in Texts().Where(t=>t.FontFamily.Source.Contains("KN Maiyuan")||t.FontFamily.Source.Contains("#OneClash ")))
            Console.WriteLine("Unexpected font after reset on "+t.Text);
        Expect(vault.Load().SystemHeadings&&Texts().Any(t=>t.Text=="设置"&&t.FontSize==22&&
            t.FontFamily==Ui.Font&&t.FontWeight==FontWeights.Bold)&&
            Texts().All(t=>!t.FontFamily.Source.Contains("#OneClash ")&&!t.FontFamily.Source.Contains("KN Maiyuan")),
            "V03 system setting resets all short labels, navigation, buttons and title typeface");
        Press("手写");await Until(()=>!client.State.SystemHeadings);
        Expect(!vault.Load().SystemHeadings&&Texts().Any(t=>t.Text=="设置"&&t.FontSize==22&&
            t.FontFamily==Ui.Font&&t.FontWeight==FontWeights.Normal)&&Texts().Any(t=>t.Text=="概览"&&t.FontFamily==Ui.Font)&&
            Ui.Font.Source.Contains("KN Maiyuan")&&Ui.Mono==Ui.Font&&
            new Typeface(Ui.Font,FontStyles.Normal,FontWeights.Normal,FontStretches.Normal).FontFamily==Ui.Font&&
            Ui.ControlText("0/O 1/l/I",14).FontFamily==Ui.Font&&Ui.ControlText("日本語🍃",14).FontFamily==Ui.Font,
            "V03 handwritten heading, body, technical text and fallback");
        void CheckHandwriting()
        {
            var labels=Texts().Where(t=>t.FontFamily==Ui.Font).ToList();
            Expect(labels.Count>0&&labels.All(t=>t.FontWeight==FontWeights.Normal&&
                TextOptions.GetTextRenderingMode(t)==TextRenderingMode.Auto),
                "V03 handwriting keeps its real weight and automatic smoothing after a redraw");
        }
        CheckHandwriting();
        Press("深色");await Until(()=>Ui.Dark);
        CheckHandwriting();
        Expect(client.Prefs.Theme==Appearance.Dark,"theme button persists selection");
        Press("浅色");await Until(()=>!Ui.Dark);
        Press("网络与恢复");Layout();Expect(Has("虚拟网卡服务"),"network settings provide tunnel service management");
        Expect(Buttons().Count(b=>AutomationProperties.GetName(b)=="本地端口，已选中")==1&&Has("虚拟网卡")&&Has("系统代理"),
            "network settings share the active home transport");
        Expect(Has("TUN DNS 优化")&&!client.State.AutoTunDns,"DNS experiment is off by default");
        Expect(Has("TUN IPv6 接管"),"per-profile TUN control is in network settings");
        Press("接管选项");Layout();
        Expect(Has("强制双栈")&&Has("仅 IPv4")&&Has("当前状态"),"show overrides and read-only state on demand");
        Press("强制双栈");Layout();
        Expect(Texts().Any(t=>t.Text.Contains("覆盖此订阅")),"explain local override before saving");
        Press("取消");Layout();
        Expect(client.Active?.Family==TunFamily.Auto,"cancel retains automatic behavior");
        CheckBox StrictRouteSwitch()=>Children<CheckBox>(visual).Single(x=>Visible(x)&&AutomationProperties.GetName(x)=="严格路由");
        var strict=StrictRouteSwitch();
        Expect(strict.IsChecked==true&&AutomationProperties.GetHelpText(strict).Contains("DNS"),"strict routing defaults on with DNS help");
        var previousSettings=client.Prefs;
        strict.IsChecked=false;strict.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        await Until(()=>!client.Prefs.StrictRoute);
        Expect(!vault.Load().Settings.StrictRoute&&StrictRouteSwitch().IsChecked==false&&!client.State.AutoTunDns&&
            client.Prefs==(previousSettings with{StrictRoute=false}),"disable only strict routing without opening the adapter dialog");
        Press("网卡选项");Layout();
        Expect(Has("MTU")&&Has("协议栈")&&Children<CheckBox>(visual).Count(x=>AutomationProperties.GetName(x)=="严格路由")==1,
            "adapter options do not expose a second route switch");
        var fakeSwitch=Children<CheckBox>(visual).Single(x=>Visible(x)&&AutomationProperties.GetAutomationId(x)=="settings.tun.fake-ip");
        Expect(fakeSwitch.IsChecked==false&&fakeSwitch.IsEnabled==(client.FakeIpCandidate!=null)&&client.Prefs.TunRealDns,
            "TUN defaults to real DNS with the Fake-IP switch gated by the service image");
        Press("取消");Layout();
        strict=StrictRouteSwitch();
        strict.IsChecked=true;strict.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        await Until(()=>client.Prefs.StrictRoute);
        Expect(vault.Load().Settings.StrictRoute&&StrictRouteSwitch().IsChecked==true&&client.Prefs==previousSettings,
            "strict routing can be enabled again and saved directly on the network page");
        Press("只读诊断");Layout();
        Expect(Has("TUN DNS 诊断")&&Texts().Any(t=>t.Text.Contains("example.com")),"explain the test domain before a manual DNS probe");
        Press("开始检查");Layout();
        Expect(Children<TextBox>(visual).Any(t=>t.IsReadOnly&&t.Text=="请先连接虚拟网卡。")&&
            !client.State.AutoTunDns&&fake.Read()==original,"manual diagnostic refuses non-TUN sessions without a network or policy change");
        Press("取消");Layout();
        Press("网卡选项");Layout();
        Expect(Has("虚拟网卡选项"),"TUN options open without modifying the network");
        Capture("33-tun-dialog");
        Press("取消");
        s.Go(Section.Settings);Press("维护与关于");Layout();
        Expect(ById("settings.software.open").IsEnabled&&ById("settings.core.open").IsEnabled&&!Has("检查内核更新")&&
            Buttons().Count(b=>AutomationProperties.GetName(b)=="内核更新")==1,"one entry per product, no second kernel check");
        Press("内核更新");Layout();
        Expect(Has("Mihomo")&&ById("core.check").IsEnabled&&Has("全局默认")&&Has("版本管理")&&!Has("导入官方 ZIP")&&
            (Has("服务副本")||Has("管理员直启")),"the kernel panel separates the desktop and protected roles without a download");
        Capture("34-engines");
        var stateBeforeReview=client.State;
        var connectionBeforeReview=client.Runtime;
        Activate("core.versions");Layout();
        Expect(Has("指定版本")&&Has("导入官方 ZIP")&&Has(ProductInfo.CoreVersion)&&Has("仅此订阅"),
            "version tools and the profile scope are accessible from a single menu");
        Activate("core.pick");Layout();Activate("dialog.back");Layout();
        Activate("core.factory.repair");Layout();
        Expect(Has("修复桌面出厂文件")&&Has("核对并修复")&&Texts().Any(t=>t.Text.Contains("离线核对桌面文件")),
            "factory repair identifies the offline source and requires confirmation");
        Press("取消");Layout();
        Expect(ReferenceEquals(stateBeforeReview,client.State)&&ReferenceEquals(connectionBeforeReview,client.Runtime),
            "cancelled factory repair keeps both loaded state and connection");
        Press("内核更新");Layout();
        Activate("core.versions");Layout();
        Press("查看影响");
        await Until(()=>Has("仅读取本地存档，不刷新订阅。预检通过后仍需在连接时验证。"));Layout();
        Expect(Has("仅读取本地存档，不刷新订阅。预检通过后仍需在连接时验证。")&&
            !Has("保存选择")&&ReferenceEquals(stateBeforeReview,client.State)&&ReferenceEquals(connectionBeforeReview,client.Runtime),
            "read-only engine impact dialog cannot change the live or queued role");
        Capture("35-engine-impact");
        Activate("dialog.back");Layout();
        Expect(Has("版本管理")&&Has("查看影响"),"the impact view returns to its version list");
        Activate("dialog.close");Layout();
        client.Log.Add("diagnostic-canary.example process-secret.exe");
        Press("运行检查");await Until(()=>Has("复制诊断摘要"));Layout();
        var disclosure=ById("diagnostics.expand");
        Activate("diagnostics.expand");Layout();
        Expect(ById("diagnostics.expand")==disclosure&&AutomationProperties.GetItemStatus(disclosure)=="已展开",
            "A11 diagnostic disclosure retains the original focus target and reports expansion");
        Activate("diagnostics.expand");Layout();
        Expect(ById("diagnostics.expand")==disclosure&&AutomationProperties.GetItemStatus(disclosure)=="已收起",
            "A11 repeated toggle keeps its action and immediate collapsed state");
        Activate("diagnostics.expand");Layout();
        Expect(Has("全局快捷键")&&Has("Mihomo")&&Has("混合端口"),"diagnostics show state and a shareable local summary");
        Capture("36-diagnostics");Press("复制诊断摘要");Layout();
        string preview=Texts().Last(t=>t.Text.Contains("Mihomo")&&t.Text.Contains("混合端口")).Text;
        Expect(Has("确认复制")&&!preview.Contains(client.Active!.Title)&&!preview.Contains("diagnostic-canary")&&
            !preview.Contains("process-secret.exe")&&!preview.Contains("127.0.0.1")&&!preview.Contains("test-flow.invalid"),
            "A11 only the allow-listed report is previewed for copy, without profile, host, process or log text");
        Press("返回诊断");Layout();Expect(Has("收起详情"),"copy preview returns to expanded diagnostics");
        Press("取消");Layout();
        Press("开源许可");Layout();
        Expect(Children<TextBox>(visual).Any(x=>x.Text.Contains("GNU GENERAL PUBLIC LICENSE")),"embedded GPL text is accessible in settings");
        Press("gVisor 许可");Layout();
        Expect(Children<TextBox>(visual).Any(x=>x.Text.Contains("Apache License")&&x.Text.Contains("Google Inc.")),"gVisor license and notices are readable offline");
        Press("GEO 数据");Layout();
        Expect(Children<TextBox>(visual).Any(x=>x.Text.Contains("MetaCubeX")&&x.Text.Contains("ASN.mmdb")),"offline GEO sources and licenses are readable");
        Press("YAML / Zstd · MIT");Layout();
        Expect(CorePackage.License("DataLibraries").Contains("ZstdSharp.Port"),"Zstd license available offline");
        Expect(Children<TextBox>(visual).Any(x=>x.Text.Contains("Permission is hereby granted")),"embedded MIT text is accessible in settings");
        Press(".NET · MIT");Layout();
        Expect(Children<TextBox>(visual).Any(x=>x.Text.Contains(".NET Foundation")&&x.Text.Length>80000),"runtime licenses and third-party notices are readable offline");
        Press("字体 · OFL");Layout();
        Expect(Children<TextBox>(visual).Any(x=>x.Text.Contains("KN Maiyuan")&&x.Text.Contains("Fredoka")&&
            x.Text.Contains("SIL OPEN FONT LICENSE")),"both desktop font notices are embedded and readable offline");
        foreach(var (term,id) in new[]{("TUN","tun"),("虚拟网卡","tun"),("更新服务","service"),("流量提醒","usage"),("DNS 服务器","dns"),("只读诊断","nrpt")})
        {
            s.Go(Section.Home);Press("快捷操作");Layout();
            var search=Children<TextBox>(visual).Single(t=>AutomationProperties.GetAutomationId(t)=="palette.search");
            search.Text=term;Layout();Activate("palette.option.0");Layout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);Layout();Layout();
            var item=Children<FrameworkElement>(visual).Single(t=>AutomationProperties.GetAutomationId(t)=="settings."+id);
            var bounds=item.TransformToAncestor(visual).TransformBounds(new Rect(item.RenderSize));
            Expect(Visible(item)&&bounds.Top>=90&&bounds.Bottom<=visual.ActualHeight+1&&!client.Connected&&fake.Read()==original,
                "palette locates the visible "+id+" row without running the setting or requesting authorization");
        }
        s.Go(Section.Logs);Layout();
        client.Log.Add(@"canary.example launch-canary.exe C:\Users\canary\example");s.ReadTick();Layout();
        s.ProfileDialog(initial:2);Layout();
        var sensitive=Children<TextBox>(visual).Single(t=>Visible(t)&&t.AcceptsReturn);
        sensitive.Text="https://canary.example/import?token=CONFIDENTIAL";sensitive.Select(8,6);
        var expected=sensitive.Text;
        string[] secrets=[client.Active!.Title,client.Active.Url,"canary","CONFIDENTIAL","test-flow.invalid","127.0.0.1","回环测试 A","回环测试 B"];
        bool Redacted(DependencyObject root)=>Children<FrameworkElement>(root).All(t=>
        {
            string[] labels=[t is TextBlock txt?txt.Text:"",t is TextBox field?field.Text:"",t.ToolTip?.ToString()??"",
                AutomationProperties.GetName(t),AutomationProperties.GetAutomationId(t),AutomationProperties.GetHelpText(t),
                AutomationProperties.GetItemStatus(t)];
            return !secrets.Any(v=>v.Length>0&&labels.Any(l=>l.Contains(v,StringComparison.OrdinalIgnoreCase)));
        });
        Activate("privacy.dialog");Layout();s.ReadTick();Layout();
        var coveredTray=s.TrayPanel(()=>{},2);coveredTray.Measure(new Size(380,720));
        coveredTray.Arrange(new Rect(coveredTray.DesiredSize));coveredTray.UpdateLayout();
        Expect(!visual.IsAncestorOf(sensitive)&&Redacted(visual)&&Redacted(coveredTray)&&Has("临时遮罩已开启"),
            "A11 covered editor, page, tray, tips and automation names contain no canaries");
        Expect(!Texts().Any(t=>t.Text.Contains(AccessView.Read(client).Scope)||t.Text.Contains("连接后显示实时流量"))&&
            Texts().Any(t=>t.Text.Contains("不能阻止系统截屏")),"A11 mask keeps the privacy boundary without idle instructions");
        s.Notify("canary.example · confidential",true);
        Activate("privacy.diagnostics");await Until(()=>Has("复制诊断摘要"));
        Activate("privacy.copy");Layout();
        Expect(Has("确认复制")&&Redacted(visual)&&!Has("导出筛选结果"),"A11 masked diagnostics ask separately and never expose raw logs");
        Capture("43-covered");
        Activate("privacy.leave");Layout();
        Expect(visual.IsAncestorOf(sensitive)&&sensitive.Text==expected&&sensitive.SelectedText=="canary",
            "A11 removing the mask returns to the original draft and selection");
        Activate("issue.dialog.dismiss");Layout();
        Expect(!Texts().Any(t=>t.Text.Contains("canary.example · confidential"))&&sensitive.Text==expected,
            "A11 dismissing a problem leaves the editor and pending action intact");
        Press("取消");Layout();Press("放弃修改");Layout();
        Expect(sensitive.Text.Length==0,"W07 sensitive import fields are cleared after discard");
        s.Go(Section.Home);Press("快捷操作");Layout();
        Expect(Has("前往设置"),"command palette lists navigation");
        Capture("34-commands");
        var input=Children<TextBox>(visual).First(Visible);
        input.Text="回环测试 A";Layout();
        Expect(Has("切换节点"),"palette searches nodes");
        Press("回环测试 A");await Until(()=>client.Active.Selection.GetValueOrDefault("手动选择")=="回环测试 A");
        Expect(client.Catalog.CurrentNode(Routing.Rule)=="回环测试 A","command palette switches selected proxy");
        s.DisposeTray();
    }
}
