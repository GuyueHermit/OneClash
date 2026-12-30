using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using OneClash.Engine;
using OneClash.UI;

namespace OneClash.Tests;

internal static partial class Program
{
    // Exercise WPF's focus and routed input pipeline, with no SendInput, clipboard,
    // mouse clicks or injected Button.Click. All HTTP targets belong to this test.
    static async Task CheckKeyboard(Vault parent)
    {
        var vault=new Vault(Path.Combine(parent.Root,"keyboard"));
        using var server=new LocalServer();
        server.Body=$$"""
        proxies:
          - {name: Keyboard A, type: http, server: 127.0.0.1, port: {{server.Port}}}
          - {name: Keyboard B, type: http, server: 127.0.0.1, port: {{server.Port}}}
        proxy-groups:
          - {name: Test, type: select, proxies: [Keyboard A,Keyboard B]}
        rules:
          - MATCH,Test
        """;
        var fake=new FakeInternet();
        var snapshot=fake.Read();
        vault.Save(new ClientState{Settings=new Preferences{
            Port=WindowsIntegration.FreePort(),Transport=Transport.Local,TestUrl=server.Url+"/slow"
        }});
        int attempts=0;
        Task<TunSession> OfflineService(Journal _,Profile p,Preferences settings,CancellationToken ct)
        {
            attempts++;
            throw new UserError("测试服务未启动");
        }
        await using var client=new Client(vault,fake,OfflineService);
        await client.Initialize();
        var shell=new MainShell(client,true){ShowActivated=false,ShowInTaskbar=false,Opacity=0,
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-30000,Top=-30000};
        shell.ObserveClient();
        void Layout()
        {
            shell.UpdateLayout();
            shell.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
            shell.UpdateLayout();
        }
        FrameworkElement? Current()=>Keyboard.FocusedElement as FrameworkElement;
        string Id()=>Current() is {} f?AutomationProperties.GetAutomationId(f):"(none)";
        FrameworkElement? Find(string id)=>Children<FrameworkElement>(shell.Root).FirstOrDefault(v=>
            v.IsVisible&&AutomationProperties.GetAutomationId(v)==id);
        bool Press(Key key)
        {
            var input=InputManager.Current;
            var source=PresentationSource.FromVisual(shell)!;
            var target=key==Key.Space?Current() as ButtonBase:null;
            bool pressed=false,clicked=false;
            void Activated(object sender,RoutedEventArgs e)=>clicked=true;
            if(target!=null)target.Click+=Activated;
            foreach(var step in new[]{Keyboard.PreviewKeyDownEvent,Keyboard.PreviewKeyUpEvent})
            {
                input.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,key){RoutedEvent=step});
                pressed|=target?.IsPressed==true;
            }
            if(target!=null)
            {
                target.Click-=Activated;
                if(!clicked&&pressed&&target.IsMouseCaptured&&Mouse.LeftButton==MouseButtonState.Pressed)
                {
                    // A physical pointer press landed between our two events.
                    // Cancel only this off-screen button's pending capture.
                    target.ReleaseMouseCapture();
                    return false;
                }
                if(!clicked)throw new Exception($"Space did not activate {AutomationProperties.GetAutomationId(target)}, "+
                    $"pressed {pressed}, focus {Id()}, enabled {target.IsEnabled}, modifiers {Keyboard.Modifiers}, pointer {Mouse.LeftButton}, captured {target.IsMouseCaptured}");
            }
            Layout();
            return true;
        }
        async Task PressSpace()
        {
            // ButtonBase treats Space-up with a held primary button as a
            // pointer drag. Do not overlap this synthetic input with a drag.
            var origin=Current();
            for(int attempt=0;attempt<3;attempt++)
            {
                bool Free()=>Mouse.LeftButton==MouseButtonState.Released&&Keyboard.Modifiers==ModifierKeys.None;
                if(!Free()||attempt>0)await WaitFor(Free);
                if(origin!=Current())throw new Exception("Space target changed while a pointer gesture finished");
                if(Press(Key.Space))return;
            }
            throw new Exception("Pointer gesture prevented isolated Space input");
        }
        void TabTo(string id,bool modal=false)
        {
            var seen=new List<string>();
            for(int n=0;n<130;n++)
            {
                if(Id()==id)return;
                if(modal&&(Find("dialog.frame") is not {} frame||Current()==null||!frame.IsAncestorOf(Current()!)))
                    throw new Exception("Tab left the modal at "+Id());
                if(seen.Count<25)seen.Add(Id());
                Press(Key.Tab);
            }
            var target=Find(id);
            throw new Exception($"Cannot Tab to {id} (found {target!=null}, enabled {target?.IsEnabled}, " +
                $"modifiers {Keyboard.Modifiers}, tab stop {target!=null&&KeyboardNavigation.GetIsTabStop(target)}) from "+
                string.Join(" > ",seen));
        }
        async Task WaitFor(Func<bool> done)
        {
            for(int n=0;n<280;n++)
            {
                await Task.Delay(25);Layout();
                if(done())return;
            }
            throw new Exception("WPF keyboard action timed out. Focus "+Id()+" / "+
                string.Join(" | ",Children<TextBlock>(shell.Root).Where(t=>t.IsVisible).TakeLast(10).Select(t=>t.Text)));
        }
        void Audit(string page)
        {
            var selected=new List<string>();
            foreach(var v in Children<Control>(shell.Root).Where(e=>e.IsVisible&&e is Button or CheckBox or TextBox or PasswordBox))
            {
                var peer=UIElementAutomationPeer.CreatePeerForElement(v)!;
                string name=peer.GetName();
                if(string.IsNullOrWhiteSpace(name))
                    throw new Exception($"Unnamed {v.GetType().Name} on {page} "+AutomationProperties.GetAutomationId(v)+" "+
                        string.Join(" ",Children<TextBlock>(v).Select(t=>t.Text)));
                if(v is Button&&(peer.GetAutomationControlType()!=AutomationControlType.Button||v.ActualHeight<31.5||v.ActualWidth<31.5))
                    throw new Exception($"Invalid button {page} {name} {v.ActualWidth}×{v.ActualHeight}");
                if(v is ButtonBase&&!v.IsEnabled&&string.IsNullOrWhiteSpace(peer.GetHelpText()))
                    throw new Exception($"Missing reason {page} {name}");
                if(!string.IsNullOrEmpty(peer.GetItemStatus()))selected.Add(peer.GetItemStatus());
            }
            Expect(selected.Contains("已选中"),"A11 UIA names, roles, selection, disabled reasons and 32 DIP targets on "+page);
        }
        try
        {
            shell.Show();Layout();
            shell.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));Layout();
            Audit("home");
            TabTo("home.add");await PressSpace();
            Expect(Id()=="import.url","A11 keyboard opens import on its address field");
            Audit("import");
            var url=(TextBox)Current()!;
            url.Text="invalid";
            TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,url,"",TextCompositionAutoComplete.Off));
            Press(Key.Enter);
            Expect(!Children<TextBlock>(shell.Root).Any(v=>v.IsVisible&&v.Text.Contains("订阅地址格式错误")),
                "A08 composing Enter is not interpreted as submit");
            url.Focus();
            Press(Key.Tab);TabTo("import.url",true);
            Press(Key.Enter);
            Expect(Children<TextBlock>(shell.Root).Any(v=>v.IsVisible&&v.Text.Contains("订阅地址格式错误")),
                "A01 keyboard validation leaves the same editable form");
            url.Text=server.Url+"/subscription";
            Press(Key.Enter);
            await WaitFor(()=>client.Active!=null&&Find("dialog.cancel")!=null&&Find("import.url")==null);
            Expect(Id()=="dialog.cancel"&&AutomationProperties.GetName(Current()!)=="稍后","A11 first import focuses the non-connecting choice");
            Press(Key.Enter);
            TabTo("page.Nodes");Press(Key.Enter);
            TabTo("node.choose.1");Audit("nodes");
            await PressSpace();
            await WaitFor(()=>client.Active!.Selection.GetValueOrDefault("Test")=="Keyboard B"&&!client.Changing);
            Expect(!client.Connected,"A11 keyboard selects a member without connecting");
            TabTo("nodes.measure");Press(Key.Enter);TabTo("dialog.close",true);
            Press(Key.Tab);TabTo("dialog.close",true);
            Press(Key.Escape);
            Expect(Id()=="nodes.measure","A08 focus cycles inside a menu and Escape returns to its trigger");
            TabTo("nodes.delay");await PressSpace();
            await WaitFor(()=>client.Testing&&Find("nodes.stop")!=null);
            TabTo("nodes.stop");Press(Key.Enter);
            await WaitFor(()=>!client.Testing&&!client.Changing);
            Expect(client.Active!.Selection["Test"]=="Keyboard B"&&!client.Connected,"A11 keyboard starts and cancels offline measurements without switching");
            TabTo("page.Home");await PressSpace();TabTo("home.diagnostics");Press(Key.Enter);
            await WaitFor(()=>Find("dialog.close")!=null);Audit("diagnostics");Press(Key.Escape);
            Expect(Id()=="home.diagnostics"&&fake.Read()==snapshot,"A11 diagnostics returns keyboard focus and preserves the isolated adapter");
            foreach(var page in new[]{"Profiles","Flows","Rules","Logs","Settings"})
            {
                TabTo("page."+page);await PressSpace();Audit(page);
            }
            TabTo("settings.tab.Common");
            foreach(var tab in new[]{"Network","Measure","Appearance","Maintenance"})
            {
                Press(Key.Right);
                if(Id()!="settings.tab."+tab)throw new Exception("Arrow focus mismatch "+Id());
                Press(Key.Enter);
                // The settings content and its tab bar are reconstructed on
                // activation. Restoration runs after WPF's Loaded pass.
                await WaitFor(()=>Id()=="settings.tab."+tab&&AutomationProperties.GetItemStatus(Current()!)=="已选中");
                Expect(Id()=="settings.tab."+tab&&AutomationProperties.GetItemStatus(Current()!)=="已选中",
                    "A11 arrow, Enter and restored selection on "+tab);
                Audit("settings."+tab);
            }

            // Keep a real measurement in preparation until the UI explicitly
            // confirms its cancellation. This fake never opens the OS service.
            await client.Customize(client.Prefs with{Transport=Transport.Tun});
            shell.Go(Section.Home);Layout();
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));
            client.BeforeProbe=ct=>Task.Delay(Timeout.Infinite,ct);
            Task<BenchmarkReport> Begin()=>client.Benchmark(client.Active!.Id,
                new BenchmarkPlan(["Keyboard A"],server.Url+"/payload",server.Url+"/delay",131072,131072,2000),
                null,deadline.Token);
            var run=Begin();var first=client.TestHandle;
            await WaitFor(()=>Find("test.stop")!=null);
            TabTo("palette.open");Press(Key.Enter);
            await WaitFor(()=>Id()=="palette.search");
            ((TextBox)Current()!).Text="测试当前组延迟";Layout();
            var option=Find("palette.option.0");
            Expect(option is {IsEnabled:false}&&AutomationProperties.GetHelpText(option).Length>0,
                "M01 test action disabled with explanation");
            Press(Key.Enter);Press(Key.Escape);
            Expect(first!=null&&client.TestHandle==first&&!first.IsCancellationRequested,
                "M01 Enter on a disabled command does not cancel the download");
            async Task OpenConflict()
            {
                await WaitFor(()=>Find("home.power") is {IsEnabled:true});
                Find("home.power")!.Focus();Press(Key.Enter);
                await WaitFor(()=>Id()=="dialog.cancel");
                Expect(AutomationProperties.GetName(Current()!)=="继续测速"&&
                    AutomationProperties.GetName(Find("dialog.accept")!)=="停止测速并连接"&&
                    Children<TextBlock>(shell.Root).Any(t=>t.IsVisible&&t.Text.Contains("0/1")&&t.Text.Contains("在途上限")),
                    "C01 TUN shows current count, in-flight budget and a safe default");
            }
            await OpenConflict();Press(Key.Enter);
            Expect(client.TestHandle==first&&!run.IsCompleted&&attempts==0,"C01 continue preserves the active batch");
            await OpenConflict();client.CancelTests();
            try{await run;}catch(OperationCanceledException){}
            var replacement=Begin();var next=client.TestHandle;
            TabTo("dialog.accept",true);Press(Key.Enter);Layout();
            Expect(next!=null&&client.TestHandle==next&&!next.IsCancellationRequested&&attempts==0,
                "C01 stale confirmation cannot cancel the next batch");
            await OpenConflict();TabTo("dialog.accept",true);Press(Key.Enter);
            await WaitFor(()=>attempts==1&&!client.Testing&&!client.Changing);
            try{await replacement;}catch(OperationCanceledException){}
            Expect(replacement.IsCanceled&&client.LastAttempt is {Cancelled:true}&&client.TestBytes==0&&
                !client.Connected&&fake.Read()==snapshot,"C01 authorized stop settles before service denial without a retry");
            client.BeforeProbe=null;

            // The second transfer waits at a real loopback proxy. The first
            // policy-group sample can be verified while confirmation stays open.
            await client.Customize(client.Prefs with{Parallelism=1,UnifiedDelay=false,TestUrl=server.Url+"/delay"});
            var tail=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int requests=0;
            server.BeforeReply=_=>Interlocked.Increment(ref requests)==1?Task.CompletedTask:tail.Task.WaitAsync(deadline.Token);
            var progress=client.TestNodes(["Test","Keyboard B"],deadline.Token);
            try
            {
                await WaitFor(()=>Find("home.power") is {IsEnabled:true});
                Find("home.power")!.Focus();Press(Key.Enter);
                await WaitFor(()=>Find("dialog.cancel")!=null&&client.Probes is {Verified:1,Received:1});
                await Task.Delay(140);shell.ReadTick();Layout();
                Expect(Children<TextBlock>(shell.Root).Any(t=>t.IsVisible&&t.Text.Contains("已探测 1/2")&&
                    t.Text.Contains("已核验 1 项可保留"))&&Id()=="dialog.cancel","W05 the TUN confirmation tracks verified rows live");
                Press(Key.Enter);
                Expect(!progress.IsCompleted&&attempts==1,"W05 continue never starts a tunnel");
            }
            finally
            {
                client.CancelTests();tail.TrySetResult();server.BeforeReply=null;
                try{await progress;}catch(OperationCanceledException){}
            }
        }
        finally
        {
            client.CancelTests();
            shell.EmergencyClose();shell.Close();
        }
    }
}
