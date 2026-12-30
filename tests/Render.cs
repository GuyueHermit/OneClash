using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.IO;
using OneClash.Engine;
using OneClash.UI;

namespace OneClash.Tests;

internal static partial class Program
{
    static string Fixture()
    {
        var list=new[]{"东京 · 01","东京 · 02","香港 · 01","香港 · 02","香港 · 03","新加坡 · 01","新加坡 · 02","洛杉矶 · 01","法兰克福","悉尼","伦敦","多伦多"};
        var nodes=string.Join("\n",list.Select((n,i)=>$"  - {{name: '{n}', type: {(i%2==0?"http":"socks5")}, server: 127.0.0.1, port: {41000+i}}}"));
        return $$"""
        proxies:
        {{nodes}}
        proxy-groups:
          - name: 节点选择
            type: select
            proxies: [{{string.Join(", ",list)}}, DIRECT]
        rules:
          - DOMAIN-SUFFIX,example.com,DIRECT
          - PROCESS-NAME,example.exe,DIRECT
          - DOMAIN-SUFFIX,example.org,节点选择
          - IP-CIDR,10.0.0.0/8,DIRECT,no-resolve
          - IP-CIDR,192.168.0.0/16,DIRECT,no-resolve
          - MATCH,节点选择
        """;
    }
    static void RenderUi(Vault vault,string path)
    {
        Directory.CreateDirectory(path);
        var app=new Application{ ShutdownMode=ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary {
            Source=new Uri("pack://application:,,,/OneClash;component/UI/Styles.xaml",UriKind.Absolute)
        });
        Ui.Palette(Appearance.Light);
        var prefs=new Preferences{Theme=Appearance.Light};
        var state=new ClientState{Settings=prefs};
        MainShell Shell(ClientState model)
        {
            vault.Save(model);
            var client=new Client(vault,new FakeInternet());
            Task.Run(client.Initialize).GetAwaiter().GetResult();
            return new MainShell(client,true);
        }
        void Snapshot(MainShell shell,string name,int width=1140,int height=744,double dpi=1)
        {
            var visual=shell.Root;
            shell.AdjustSidebar(width);
            visual.Width=width;visual.Height=height;
            for(int i=0;i<3;i++)
            {
                visual.Measure(new Size(width,height));visual.Arrange(new Rect(0,0,width,height));visual.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
            }
            var bitmap=new RenderTargetBitmap((int)(width*dpi),(int)(height*dpi),dpi*96,dpi*96,PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output=File.Create(Path.Combine(path,name+".png"));encoder.Save(output);
            Console.WriteLine($"{name} {output.Length:N0} bytes");
        }
        void Tray(MainShell shell,string name,int page=0)
        {
            var panel=shell.TrayPanel(()=>{},page);
            panel.Measure(new Size(349,640));var measured=panel.DesiredSize;
            panel.Arrange(new Rect(new Point(),measured));panel.UpdateLayout();
            var bitmap=new RenderTargetBitmap(698,(int)Math.Ceiling(measured.Height*2),192,192,PixelFormats.Pbgra32);
            bitmap.Render(panel);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output=File.Create(Path.Combine(path,name+".png"));encoder.Save(output);
        }
        DrawIcons(path);
        var clean=Shell(state);
        Tray(clean,"12-tray-new");
        Snapshot(clean,"01-home");
        Snapshot(clean,"02-compact",890,605);
        Snapshot(clean,"03-large",1440,910);
        clean.Go(Section.Profiles);Snapshot(clean,"04-new");
        clean.ProfileDialog();Snapshot(clean,"05-import");
        clean.Go(Section.Nodes);Snapshot(clean,"06-empty");
        var p=Single(Fixture()) with {
            Title="本地测试配置",Selection=new(){{"节点选择","东京 · 01"}},Stars=["新加坡 · 01","东京 · 01"],
            Overrides=[new("DOMAIN","intranet.example","DIRECT"), new("PROCESS-NAME","sample.exe","REJECT",false)]
        };
        var demo=state.Put(p).Put(p with{Id=Guid.NewGuid().ToString("N"),Title="订阅测试",Url="https://example.org/test",Quota=new(31457280,367001600,1073741824,DateTimeOffset.Now.AddMonths(2).ToUnixTimeSeconds())});
        var shell=Shell(demo);
        Tray(shell,"13-tray");Tray(shell,"14-tray-nodes",2);Tray(shell,"15-tray-transport",1);
        Snapshot(shell,"07-profile");
        foreach(int w in new[]{981,982,983})Snapshot(shell,"07-at-"+w,w,690);
        foreach(double dpi in new[]{1.25,1.5,2.0})Snapshot(shell,"07-offscreen-"+(int)(100*dpi),1140,744,dpi);
        foreach(var mode in new[]{TextFormattingMode.Ideal,TextFormattingMode.Display})
        {
            TextOptions.SetTextFormattingMode(shell.Root,mode);
            shell.Go(Section.Nodes);Snapshot(shell,"07-type-"+mode,890,605);
        }
        shell.Root.ClearValue(TextOptions.TextFormattingModeProperty);
        foreach(var area in Enum.GetValues<Section>().Skip(1))
        {
            shell.Go(area);Snapshot(shell,"10-"+area);
        }
        foreach(var tab in Enum.GetValues<SettingsGroup>())
        {
            shell.SettingsTab(tab);Snapshot(shell,"11-"+tab);
        }
        shell.SettingsTab(SettingsGroup.Appearance);shell.Shortcuts();Snapshot(shell,"16-shortcuts");
        shell.OpenRules(demo.Profiles[1].Id);Snapshot(shell,"17-profile-rules");
        Ui.Palette(Appearance.Dark);
        var dark=Shell(demo with{Settings=prefs with{Theme=Appearance.Dark}});
        Tray(dark,"23-tray-night");
        Snapshot(dark,"20-night");
        dark.Go(Section.Nodes);Snapshot(dark,"21-night-nodes",896,625);
        dark.Go(Section.Settings);Snapshot(dark,"22-night-settings");
        app.Shutdown();
    }
}
