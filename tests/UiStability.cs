using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OneClash.Engine;
using OneClash.UI;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task UiStability(Vault vault,int seconds)
    {
        Ui.Palette(Appearance.Light);
        using var server=new LocalServer();
        var settings=new Preferences{Port=WindowsIntegration.FreePort(),Transport=Transport.Local,AutoGeo=false};
        var profile=Single($$"""
            proxies:
              - {name: Loop, type: http, server: 127.0.0.1, port: {{server.Port}}}
            proxy-groups:
              - {name: Test, type: select, proxies: [Loop]}
            rules:
              - MATCH,Test
            """);
        var fake=new FakeInternet();
        var original=fake.Read();
        vault.Save(new ClientState{Settings=settings}.Put(profile,true));
        await using var client=new Client(vault,fake);
        await client.Initialize();
        using var http=new HttpClient(new HttpClientHandler{UseProxy=true,Proxy=new WebProxy("http://127.0.0.1:"+settings.Port,false)})
            {Timeout=TimeSpan.FromSeconds(8)};
        var shell=new MainShell(client,true){ShowActivated=false,ShowInTaskbar=false,Opacity=0,
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-30000,Top=-30000};
        shell.ObserveClient();
        int ticks=0;
        void Sample()=>ticks++;
        client.Tick+=Sample;
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Public;
        var eventFields=new[]{"Changed","Alert","ChoiceChanged","TestProgress","Tick"}.Select(k=>typeof(Client).GetField(k,flags)!).ToArray();
        int Listeners()=>eventFields.Sum(f=>(f.GetValue(client) as Delegate)?.GetInvocationList().Length??0);
        var timers=typeof(MainShell).GetFields(flags).Where(f=>f.FieldType==typeof(DispatcherTimer))
            .Select(f=>(DispatcherTimer)f.GetValue(shell)!).ToArray();
        int Running()=>timers.Count(t=>t.IsEnabled);
        void Layout()
        {
            shell.UpdateLayout();
            shell.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
            shell.UpdateLayout();
        }
        var drafts=new List<WeakReference>();
        var pages=new List<WeakReference>();
        void Cycle(int i)
        {
            shell.Go(new[]{Section.Nodes,Section.Rules,Section.Profiles,Section.Flows,Section.Logs}[i%5]);
            Layout();
            var view=Children<ScrollViewer>(shell.Root).Last(v=>v.IsVisible);
            pages.Add(new(view));
            shell.ProfileDialog();Layout();
            var input=Children<TextBox>(shell.Root).Last(v=>v.IsVisible);
            drafts.Add(new(input));input.Text="sample-"+i;
            if(!shell.HandleKey(new(Key.Escape)))throw new Exception("draft guard did not handle Esc");
            Layout();
            var discard=Children<Button>(shell.Root).Single(x=>x.IsVisible&&
                System.Windows.Automation.AutomationProperties.GetAutomationId(x)=="draft.discard");
            discard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(input.Text.Length!=0)throw new Exception("discard did not clear the draft");
            shell.Go(Section.Home);Layout();
        }
        var watch=new Stopwatch();
        try
        {
            shell.Show();shell.StartWatching();Layout();
            if(Children<TrafficPlot>(shell.Root).Any())throw new Exception("offline chart mounted");
            await client.Connect();
            var session=client.Runtime;
            Layout();
            if(!Children<TrafficPlot>(shell.Root).Any())throw new Exception("live chart missing after automatic redraw");
            int listeners=Listeners(),running=Running(),first=0,worst=0;
            if(running!=2||listeners<5)throw new Exception("missing timer or listener");
            watch.Start();
            int cycles=0;
            for(int i=0;i<seconds;i++)
            {
                byte[] result=await http.GetByteArrayAsync("http://stability.invalid/chunk/4096");
                if(result.Length!=4096||client.Runtime!=session||!client.Connected)throw new Exception("lost loopback session");
                client.Log.Add("isolated tick "+i);
                if(cycles<50&&i*50>=cycles*seconds)Cycle(cycles++);
                long wait=(i+1L)*1000-watch.ElapsedMilliseconds;
                if(wait>0)await Task.Delay((int)wait);
                if((i+1)%60!=0&&i+1!=seconds)continue;
                Layout();GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
                int pending=drafts.Count(w=>w.IsAlive),old=pages.Count(w=>w.IsAlive);
                int views=Children<UIElement>(shell.Root).Count(v=>v.IsVisible);
                if(first==0)first=views;
                worst=Math.Max(worst,views);
                Console.WriteLine($"UI-LIFE seconds={i+1} cycles={cycles} polls={ticks} listeners={Listeners()} timers={Running()} views={views} editors={pending} oldViews={old} managed={GC.GetTotalMemory(false)}");
                if(Listeners()!=listeners||Running()!=running||pending>2||old>2||worst>first+4)
                    throw new Exception("retained views, subscriptions or timers");
            }
            Expect(cycles==50&&watch.Elapsed.TotalSeconds>=seconds-.1&&ticks>=seconds*.85&&client.History.Count>0&&
                server.ProxyRequests>=seconds&&fake.Read()==original,"same local engine, continuous samples and 50 page/editor cycles");
            Expect(worst<=first+4&&Listeners()==listeners&&Running()==running,"bounded view count, timer and listener ownership");
        }
        finally
        {
            client.Tick-=Sample;
            shell.EmergencyClose();shell.Close();
        }
        Expect(Listeners()==0&&Running()==0,"closing detaches the shell and stops its timers");
    }
}
