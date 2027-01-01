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
    // Deliver only routed events to an off-desktop HWND. No global input or
    // activation. This exercises WPF handling, not a physical touch screen.
    sealed class LabTouch(Point point):TouchDevice(151)
    {
        internal TouchAction Action;
        public override TouchPoint GetTouchPoint(IInputElement? relativeTo)=>new(this,point,new Rect(point,new Size(2,2)),Action);
        public override TouchPointCollection GetIntermediateTouchPoints(IInputElement? relativeTo)=>new(){GetTouchPoint(relativeTo)};
    }

    sealed partial class RouteLab
    {
        async Task CheckSelectionView(Dictionary<string,bool> flags,Preferences local)
        {
            OfficialSeed(vault,local,Mixed,kits[1]);
            await using var client=new Client(vault,new FakeInternet());
            await client.Initialize();await client.Connect(ct);
            var plan=new BenchmarkPlan(["West"],Target.Url+"/paced-payload",local.TestUrl,524288,524288,5000);
            var report=await client.Benchmark(Mixed.Id,plan,null,ct);
            await client.UseEngine(kits[0],true,ct);
            flags["history"]=client.LastMeasurement is {Historical:true} old&&old.Report==report&&old.RetryNames().Count()==0;
            var initial=client.Runtime;
            var shell=new MainShell(client,true){ShowActivated=false,ShowInTaskbar=false,Opacity=0,
                WindowStartupLocation=WindowStartupLocation.Manual,Left=-30000,Top=-30000};
            const BindingFlags instance=BindingFlags.Instance|BindingFlags.NonPublic;
            void Layout()
            {
                shell.UpdateLayout();
                shell.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                shell.UpdateLayout();
            }
            void MainGroup()
            {
                typeof(MainShell).GetMethod("JumpToGroup",instance)!.Invoke(shell,["Main","TLS-1"]);
                Layout();
            }
            void CloseReason()
            {
                typeof(MainShell).GetMethod("Dismiss",instance,null,Type.EmptyTypes,null)!.Invoke(shell,null);
                Layout();
            }
            bool Reason()=>Children<TextBlock>(shell.Root).Any(b=>b.IsVisible&&b.Text.Contains("无法解析此协议"));
            IEnumerable<Button> Actions(string key)=>Children<Button>(shell.Root).Where(b=>b.IsVisible&&
                AutomationProperties.GetAutomationId(b).StartsWith("node."+key+".",StringComparison.Ordinal));
            TextBox Search()=>Children<TextBox>(shell.Root).Single(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b)=="nodes.search");
            Button Row()=>Actions("choose").Single(b=>AutomationProperties.GetName(b).EndsWith("TLS-1",StringComparison.Ordinal));
            bool Guarded()=>initial==client.Runtime&&initial!.Alive&&client.Active!.Selection["Main"]=="West"&&!client.Testing;
            try
            {
                shell.Show();shell.Go(Section.Nodes);Layout();MainGroup();
                flags["disabled"]=Actions("choose").Count()==5&&Actions("delay").Count()==2&&Actions("download").Count()==2&&
                    Children<TextBlock>(shell.Root).Any(t=>t.IsVisible&&t.Text.Contains("可用 2/5"))&&
                    AutomationProperties.GetItemStatus(Row()).Contains(kits[0].Release.Tag);
                Search().Text="naive";Layout();
                flags["filter"]=Actions("choose").Count()==3&&!Actions("delay").Any()&&!Actions("download").Any()&&
                    ((List<string>)typeof(MainShell).GetMethod("LatencyTargets",instance)!.Invoke(shell,null)!).Count==0;
                var source=PresentationSource.FromVisual(shell);
                int before=Left.Requests+Right.Requests+Target.Requests+Peer.Receivers.Values.Sum(p=>p.Requests);
                var button=Row();
                foreach(var action in new[]{Keyboard.KeyDownEvent,Keyboard.KeyUpEvent})
                    button.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.Space){RoutedEvent=action});
                Layout();
                flags["keyboard"]=Guarded()&&Reason();
                if(Reason())CloseReason();
                button=Row();
                var center=new Point(button.ActualWidth/2,button.ActualHeight/2);
                var hit=shell.Root.InputHitTest(button.TranslatePoint(center,shell.Root)) as DependencyObject;
                var device=new LabTouch(center);
                foreach(var action in new[]{TouchAction.Down,TouchAction.Up})
                {
                    device.Action=action;
                    button.RaiseEvent(new TouchEventArgs(device,Environment.TickCount){
                        RoutedEvent=action==TouchAction.Down?UIElement.TouchDownEvent:UIElement.TouchUpEvent});
                }
                Layout();
                flags["touch"]=Guarded()&&hit!=null&&(hit==button||button.IsAncestorOf(hit));
                if(!Reason())button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Layout();
                flags["detail"]=Reason()&&Guarded();
                CloseReason();
                var unavailable=plan with{Names=["TLS-1"]};
                flags["retry"]=await Refuses(()=>client.Benchmark(Mixed.Id,unavailable,null,ct))&&
                    await Refuses(()=>client.TestNodes(["QUIC"],ct));
                flags["no-probe"]=Guarded()&&before==Left.Requests+Right.Requests+Target.Requests+Peer.Receivers.Values.Sum(p=>p.Requests);
                var results=await client.TestNodes(names,ct);
                flags["batch"]=results.Responses==2&&results.Items.Count==2&&names.Take(2).All(n=>results.Items.ContainsKey(n))&&
                    !client.Latencies.Keys.Intersect(names.Skip(2)).Any();
                Search().Text="";Layout();
                await client.UseEngine(kits[1],true,ct);
                shell.ReadTick();Layout();MainGroup();
                flags["restored"]=DirectoryMatches(client,5)&&Actions("delay").Count()==5&&Actions("download").Count()==5&&
                    !AutomationProperties.GetItemStatus(Row()).Contains("无法解析");
            }
            finally
            {
                if(shell.IsMouseCaptureWithin)Mouse.Capture(null);
                shell.EmergencyClose();shell.Close();
            }
            await client.Disconnect();
        }
    }
}
