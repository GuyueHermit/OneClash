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
    sealed class FlowScene(Catalog directory):DisplaySession(directory),IEngineSession
    {
        internal Traffic Snapshot=Traffic.Zero;
        internal readonly List<string?> Dropped=[];
        Task<Traffic> IEngineSession.Stats(bool details,CancellationToken ct)=>Task.FromResult(Snapshot);
        Task<bool> IEngineSession.Healthy(int port,CancellationToken ct)=>Task.FromResult(true);
        Task<Catalog> IEngineSession.Nodes(CancellationToken ct)=>Task.FromResult(Catalog);
        Task IEngineSession.Drop(string? id,CancellationToken ct){Dropped.Add(id);return Task.CompletedTask;}
    }

    static async Task CheckFlowViews(Vault parent)
    {
        var vault=new Vault(Path.Combine(parent.Root,"flow-views"));
        vault.Save(new ClientState{Settings=new Preferences{Transport=Transport.Local}}.Put(Single(Fixture()),true));
        await using var client=new Client(vault,new FakeInternet());
        var session=new FlowScene(client.Catalog);
        var runtime=typeof(Client).GetProperty(nameof(Client.Runtime))!;
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        var details=typeof(Client).GetProperty(nameof(Client.FlowDetails),hidden)!;
        runtime.SetValue(client,session);
        var shell=new MainShell(client,true){ShowActivated=false,ShowInTaskbar=false,Opacity=0,
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-30000,Top=-30000};
        void Layout(){shell.UpdateLayout();shell.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));shell.UpdateLayout();}
        T? Find<T>(string id) where T:FrameworkElement=>Children<T>(shell.Root)
            .FirstOrDefault(b=>b.IsVisible&&AutomationProperties.GetAutomationId(b)==id);
        Button Button(string id)=>Find<Button>(id)??throw new Exception("Missing flow control "+id);
        void Click(string id){Button(id).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));Layout();}
        bool New()=>Find<Button>("flows.new")!=null;
        var now=DateTimeOffset.Now;
        Flow Item(int n)=>new("id"+n,"test"+n+".invalid","192.0.2.1","443","worker"+n.ToString("D3"),"TCP",
            "MATCH","Test",10000-100*n,n,now.AddMinutes(-n));
        var full=Enumerable.Range(1,25).Select(Item).ToArray();
        var late=Item(26);
        void Show(params Flow[] additions)
        {
            var items=full.Concat(additions).ToArray();
            session.Snapshot=new(0,0,100,items.Length,items);details.SetValue(client,session.Snapshot);
            shell.ReadTick();Layout();
        }
        void Start(string order)
        {
            shell.Go(Section.Home);
            typeof(MainShell).GetField("_protocol",hidden)!.SetValue(shell,"TCP");
            typeof(MainShell).GetField("_flowSort",hidden)!.SetValue(shell,order);
            typeof(MainShell).GetField("_flowPage",hidden)!.SetValue(shell,0);
            Show();shell.Go(Section.Flows);Layout();
        }
        bool Located(Flow target)
        {
            if(Find<Button>("flows.detail."+target.Id) is not {} row)return false;
            var view=Find<ScrollViewer>("flows.list")!;
            double y=row.TranslatePoint(new(),view).Y;
            return y>=-1&&y+row.ActualHeight<=view.ViewportHeight+1&&
                AutomationProperties.GetName(row).Contains(target.Host)&&AutomationProperties.GetItemStatus(row)=="新匹配";
        }
        try
        {
            shell.Show();
            foreach(string order in new[]{"流量","进程","最新"})
            {
                Start(order);
                var before=Button("flows.close.id1");
                Show(late);
                Expect(New()&&before==Button("flows.close.id1"),"W06 25+1 preserves the visible action "+order);
                Show(late with{Down=11});Show(late with{Down=13});
                bool persisted=New();
                if(order=="进程"){shell.Go(Section.Flows);Layout();persisted&=New();}
                if(!persisted){Show();Show(late);}
                Click("flows.new");
                Console.WriteLine($"W06 {order} persisted={persisted} located={Located(late)}");
                Expect(persisted&&Located(late)&&!New(),"W06 after two refreshes jump to and mark the low-ranked match "+order);
                if(order=="最新")
                {
                    await Task.Delay(2350);Layout();
                    Expect(AutomationProperties.GetItemStatus(Button("flows.detail.id26"))=="","W06 temporary highlight expires");
                }
                Click("flows.close.id26");Click("dialog.accept");
                for(int tries=0;tries<100&&client.Changing;tries++)await Task.Delay(10);
                Expect(session.Dropped.Count>0&&session.Dropped[^1]==late.Id,"W06 close uses the revealed identity "+order);
                session.Dropped.Clear();
            }
            Start("流量");Show(late);Show();
            Expect(New(),"W06 a short-lived match leaves an acknowledgement");
            Click("flows.new");
            Expect(!New()&&Find<Button>("flows.close.id26")==null&&
                Children<TextBlock>(shell.Root).Any(t=>t.IsVisible&&t.Text.Contains("已结束")),
                "W06 an ended match has no live close action");
            Show(late,Item(27));Show(late,Item(27));
            Click("flows.new");
            Expect(Located(late)&&New(),"W06 reviewing one arrival preserves the next");
            Click("flows.new");Expect(Located(Item(27))&&!New(),"W06 second arrival reachable");

            Start("流量");Show(late);Click("flows.new");
            var held=Button("flows.close.id26");held.Focus();
            Expect(held.CaptureMouse(),"W06 capture original close button");
            var reused=late with{Start=now,Host="replacement.invalid"};
            Show(reused);
            Expect(held==Button("flows.close.id26"),"W06 no movement during pointer capture");
            held.ReleaseMouseCapture();Show(reused);
            Expect(New()&&!held.IsEnabled,"W06 reused ID disables the old close action");
            Click("flows.new");Expect(Located(reused),"W06 reused ID resolves to the new connection");
            Click("flows.close.id26");Show(late);Click("dialog.accept");
            for(int tries=0;tries<100&&client.Changing;tries++)await Task.Delay(10);
            Expect(session.Dropped.Count==0,"W06 replacement during confirmation cannot close a successor");
            Show(late,Item(27));
            var field=Find<TextBox>("flows.search")!;field.Text="test1.";Layout();
            Expect(!New()&&Find<Button>("flows.detail.id1")!=null,"W06 changing the filter resets its pending matches");
            field.Clear();Layout();Show(late,Item(27),Item(28));
            Expect(New(),"W06 new match on restored filter");
            session=new FlowScene(client.Catalog);runtime.SetValue(client,session);shell.Go(Section.Flows);Layout();
            Expect(!New(),"W06 pending identities never cross a session");
        }
        finally
        {
            if(shell.IsMouseCaptureWithin)Mouse.Capture(null);
            shell.EmergencyClose();shell.Close();runtime.SetValue(client,null);
        }
    }
}
