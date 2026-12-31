using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OneClash.Engine;
using OneClash.UI;

namespace OneClash.Tests;

internal static partial class Program
{
    // Rendering fixture only. Deliberately unable to contact a controller, alter a
    // proxy or make a choice. Real forwarding tests live in Simulate and MobileChecks.
    class DisplaySession(Catalog catalog) : IEngineSession
    {
        public Catalog Catalog=>catalog;
        public int ProcessId=>0;
        public bool Alive=>true;
        public bool Probe=>false;
        public event Action<IEngineSession>? Exited {add{} remove{}}
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
        public Task Reload(Profile p,Preferences prefs,CancellationToken ct)=>throw new NotSupportedException();
        public Task ChangeMode(Routing mode,CancellationToken ct)=>throw new NotSupportedException();
        public Task Select(string group,string name,CancellationToken ct)=>throw new NotSupportedException();
        public Task Drop(string? id,CancellationToken ct)=>throw new NotSupportedException();
        public Task RefreshProvider(string name,bool rules,CancellationToken ct)=>throw new NotSupportedException();
        public Task Flush(bool fake,CancellationToken ct)=>throw new NotSupportedException();
        public Task UpdateGeo(CancellationToken ct)=>throw new NotSupportedException();
        public Task<string[]> Resolve(string host,CancellationToken ct,bool ipv6=false)
            =>host switch
            {
                "preview.invalid"=>Task.FromResult(new[]{ipv6?"2001:db8::1":"192.0.2.1"}),
                "v4.invalid"=>Task.FromResult<string[]>(ipv6?[]:["192.0.2.2"]),
                "v6.invalid"=>Task.FromResult<string[]>(ipv6?["2001:db8::2"]:[]),
                "none.invalid"=>Task.FromResult(Array.Empty<string>()),
                "timeout.invalid"=>throw new TimeoutException(),
                _=>throw new NotSupportedException()
            };
        public Task<Catalog> Nodes(CancellationToken ct)=>throw new NotSupportedException();
        public Task<Traffic> Stats(bool details,CancellationToken ct)=>throw new NotSupportedException();
        public Task<bool> Healthy(int port,CancellationToken ct)=>throw new NotSupportedException();
    }

    static void UiSamples(Vault vault,string output,bool perf,bool matrix,bool system=false,
        string? trialArt=null,string? trialFace=null)
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/OneClash;component/UI/Styles.xaml")});
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        Directory.CreateDirectory(output);
        using var doc=JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"UiScenario.json")));
        var sample=doc.RootElement;
        string Text(string key)=>sample.GetProperty(key).GetString()!;
        int Number(string key)=>sample.GetProperty(key).GetInt32();
        // Review only: exercise the real layout with a local alternative
        // cutout or font without bundling candidate media in the application.
        if(trialArt!=null)
        {
            var art=new BitmapImage(new Uri(Path.GetFullPath(trialArt)));
            var images=(Dictionary<string,BitmapImage>)typeof(Ui).GetField("Images",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
            images["morning.png"]=images["night.png"]=art;
        }
        FontFamily? alternative=null;
        if(trialFace!=null)
        {
            var fontUri=new Uri(Path.GetFullPath(trialFace));
            var face=new GlyphTypeface(fontUri);
            alternative=new FontFamily(fontUri,"./"+Path.GetFileName(trialFace)+"#"+face.FamilyNames.Values.First());
        }
        var members=sample.GetProperty("nodes").EnumerateArray().ToArray();
        string main=Text("group"),side=Text("other");
        var now=new DateTimeOffset(new DateTime(2026,12,30,12,0,0,DateTimeKind.Local));
        MainShell Scene(bool held=false,int count=8,bool online=true,bool reject=false,bool art=true,int samples=60)
        {
            var prefs=new Preferences {Theme=Ui.Dark?Appearance.Dark:Appearance.Light,Mode=Routing.Rule,Transport=Transport.SystemProxy};
            var catalog=Catalog.Empty;
            var model=new ClientState{Settings=prefs,ShowIllustration=art,SystemHeadings=system};
            if(count>0)
            {
                var selected=reject?"REJECT":Text("selected");
                var profile=Single(Fixture()) with{Title=Text("title"),Url="https://source.invalid",
                    Selection=new(){{main,selected},{side,held?Text("missing"):Text("selected")}},
                    Stars=members.Where(x=>x[3].GetBoolean()).Select(x=>x[0].GetString()!).ToList(),
                    Updated=new DateTimeOffset(2026,10,18,12,0,0,TimeSpan.Zero)};
                model=model.Put(profile);
                var nodes=catalog.Nodes;
                foreach(var row in members)
                {
                    var name=row[0].GetString()!;
                    nodes.Add(name,new(name,row[1].GetString()!,[],"",row[2].GetInt32()));
                }
                for(int i=9;i<=count;i++)
                {
                    var name=$"线路 {i:0000}";
                    nodes.Add(name,new(name,"http",[],"",i%320+1));
                }
                var names=nodes.Keys.ToArray();
                nodes.Add("REJECT",new("REJECT","Reject",[],""));
                nodes.Add("DIRECT",new("DIRECT","Direct",[],""));
                nodes.Add(main,new(main,"Selector",reject?[..names,"REJECT"]:names,selected));
                nodes.Add(side,new(side,"Selector",[..names,"DIRECT"],held?"REJECT":Text("selected")));
                nodes.Add("GLOBAL",new("GLOBAL","Selector",[main,side,"DIRECT"],main));
                for(int i=0;i<(count>=1000?10000:6);i++)
                    catalog.Rules.Add(new("DOMAIN-SUFFIX",$"demo{i:0000}.example",i%3==0?side:main,i));
            }
            vault.Save(model);
            var c=new Client(vault,new FakeInternet());
            void Set(string key,object value)=>typeof(Client).GetProperty(key)!.SetValue(c,value);
            Set(nameof(Client.Catalog),catalog);
            if(c.Active!=null)c.Counts[c.Active.Id]=count;
            var dates=DelayTimes(c);
            foreach(var n in catalog.Nodes.Values)if(n.Delay is {} delay){c.Latencies[n.Name]=delay;dates[n.Name]=now;}
            if(online)
            {
                Set(nameof(Client.Runtime),new DisplaySession(catalog));
                Set(nameof(Client.StartedAt),now.AddSeconds(-Number("seconds")));
                if(samples>1)
                {
                    Set(nameof(Client.Traffic),new Traffic(Number("down"),Number("up"),36700160,Number("active"),[]));
                    c.Usage.Observe(c,c.Active?.Id,c.Traffic,now);
                }
                if(samples==1)c.History.Add(new(0,0,now));
                for(int i=0;i<samples&&samples>1;i++)
                {
                    double wave=1.25+.65*Math.Cos(i*.42)+.18*Math.Sin(i*1.8)+1.5*Math.Exp(-Math.Pow(i-36,2)/30);
                    c.History.Add(new(wave*1048576,(.32+.24*Math.Cos(i*.54))*1048576,now.AddSeconds(i-59)));
                }
            }
            return new MainShell(c,true,now);
        }
        static bool Visible(DependencyObject child)
        {
            for(DependencyObject? o=child;o!=null;o=VisualTreeHelper.GetParent(o))
                if(o is UIElement {Visibility:not Visibility.Visible})return false;
            return true;
        }
        static void Layout(MainShell shell,int w=1140,int h=744)
        {
            var root=shell.Root;
            shell.AdjustSidebar(w);
            root.Width=w;root.Height=h;
            root.Measure(new Size(w,h));root.Arrange(new Rect(0,0,w,h));root.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
            root.UpdateLayout();
        }
        static RenderTargetBitmap Bitmap(FrameworkElement el,double scale)
        {
            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(el.ActualWidth*scale),(int)Math.Ceiling(el.ActualHeight*scale),
                96*scale,96*scale,PixelFormats.Pbgra32);
            bitmap.Render(el);
            return bitmap;
        }
        void Save(FrameworkElement el,string name,double scale=1)
        {
            var bitmap=Bitmap(el,scale);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream=File.Create(Path.Combine(output,name+".png"));encoder.Save(stream);
            Console.WriteLine($"IMAGE {name} {bitmap.PixelWidth}x{bitmap.PixelHeight} scale={scale}");
        }
        void Capture(MainShell shell,string name,int w=1140,int h=744,double scale=1)
        {
            Layout(shell,w,h);
            if(alternative!=null)
            {
                foreach(var label in Children<TextBlock>(shell.Root).Where(t=>t.Text!="OneClash"&&t.FontFamily==Ui.Font))
                    label.FontFamily=alternative;
            }
            Layout(shell,w,h);Save(shell.Root,name,scale);
            if(name is "home" or "dark")
            {
                foreach(string key in new[]{"OneClash","系统代理已开启","概览","实时流量","混合端口",Text("selected")})
                {
                    var label=Children<TextBlock>(shell.Root).First(t=>Visible(t)&&t.Text==key);
                    static IEnumerable<GlyphTypeface> Faces(Drawing d)
                    {
                        if(d is GlyphRunDrawing g)yield return g.GlyphRun.GlyphTypeface;
                        if(d is DrawingGroup group)
                            foreach(var child in group.Children)
                                foreach(var face in Faces(child))yield return face;
                    }
                    var faces=Faces(VisualTreeHelper.GetDrawing(label)).ToArray();
                    Console.WriteLine($"FONT {key} {faces.FirstOrDefault()?.FontUri} width={label.ActualWidth} size={label.FontSize}");
                    string expected=key=="OneClash"?"latin.ttf":"body.ttf";
                    if(!system&&(faces.Length==0||faces.Any(g=>alternative!=null&&key!="OneClash"?
                        !g.FontUri.IsFile:!g.FontUri.ToString().EndsWith(expected))))
                        throw new InvalidOperationException("Embedded font did not render: "+key);
                    if(!system&&alternative==null&&(TextOptions.GetTextRenderingMode(label)!=TextRenderingMode.Auto||
                        faces.Any(g=>g.StyleSimulations.HasFlag(StyleSimulations.BoldSimulation))))
                        throw new InvalidOperationException("Unexpected smoothing override or simulated bold: "+key);
                }
            }
        }
        void Panel(MainShell shell,string name,int page=0)
        {
            var panel=shell.TrayPanel(()=>{},page);
            panel.Measure(new Size(349,670));panel.Arrange(new Rect(new Point(),panel.DesiredSize));panel.UpdateLayout();
            var elapsed=Ui.Duration(TimeSpan.FromSeconds(Number("seconds")));
            if(!Children<TextBlock>(panel).Any(t=>t.Text==elapsed))
                throw new InvalidOperationException("Tray duration differs from the frozen scene");
            if(name=="tray-held")
            {
                var repair=Children<Button>(panel).Single(b=>AutomationProperties.GetAutomationId(b)=="tray.info");
                var detail=Children<TextBlock>(repair).Single(t=>t.Text.Contains(Text("other")));
                if(!detail.Text.Contains("仅此组的新连接受阻")||detail.ActualHeight>detail.FontSize*2||
                    !AutomationProperties.GetHelpText(repair).Contains("组需重选"))
                    throw new InvalidOperationException("Tray repair must fit the short group and keep its full explanation");
            }
            Save(panel,name,2);
        }
        static Button Find(MainShell s,string label)=>Children<Button>(s.Root).Last(x=>Visible(x)&&
            (AutomationProperties.GetName(x)==label||Children<TextBlock>(x).Any(y=>y.Text==label)));
        Ui.Palette(Appearance.Light);
        var regular=Scene();
        Capture(regular,"home");
        Capture(regular,"home-compact",890,605);
        Capture(regular,"home-wide",1440,910);
        foreach(var (width,scale) in new[]{(981,1.25),(982,1.5),(983,2d)})Capture(regular,"home-"+width,width,690,scale);
        Capture(Scene(art:false),"home-plain");
        Capture(Scene(art:false),"home-plain-small",890,605);
        var zero=Scene(samples:1);
        Capture(zero,"home-zero");
        var waiting=Scene(samples:0);
        Capture(waiting,"home-wait");
        if(!Children<TextBlock>(zero.Root).Any(t=>Visible(t)&&t.Text=="B/s")||
            !Children<TextBlock>(waiting.Root).Any(t=>Visible(t)&&t.Text=="等待首次采样")||
            Children<TextBlock>(waiting.Root).Any(t=>Visible(t)&&t.Text=="B/s"))
            throw new InvalidOperationException("A10 unsampled and zero traffic were confused");
        Console.WriteLine("PASS A10 waiting and actual zero use different UI");
        Panel(regular,"tray");
        Panel(regular,"tray-nodes",2);
        regular.Go(Section.Nodes);Capture(regular,"nodes");
        Capture(regular,"nodes-compact",890,605);
        var old=Children<Button>(regular.Root).FirstOrDefault(b=>Children<TextBlock>(b).Any(x=>x.Text==Text("selected")));
        (typeof(MainShell).GetField("_nodeProgress",BindingFlags.Instance|BindingFlags.NonPublic)?.GetValue(regular) as Action)?.Invoke();
        Layout(regular);
        Console.WriteLine("OBS progress retained selected control "+(old!=null&&Children<Button>(regular.Root).Contains(old)));
        regular.Go(Section.Profiles);Capture(regular,"profiles");
        regular.Go(Section.Rules);Capture(regular,"rules");
        regular.Go(Section.Settings);Capture(regular,"settings");
        var empty=Scene(count:0,online:false);
        Capture(empty,"empty");
        empty.ProfileDialog();Layout(empty);
        var link=Children<TextBox>(empty.Root).First(Visible);
        link.Text="invalid";
        Find(empty,"导入").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Capture(empty,"import-error");
        var partial=Scene(true);
        Capture(partial,"held");Panel(partial,"tray-held");
        var refused=Scene(true,reject:true);
        Capture(refused,"reject");
        Console.WriteLine("OBS explicit REJECT with unrelated held group "+string.Join(" / ",
            Children<TextBlock>(refused.Root).Where(Visible).Select(t=>t.Text).Where(v=>v.Contains("失效")||v.Contains("重选")||v.Contains("拒绝"))));
        Capture(Scene(online:false),"offline");
        Ui.Palette(Appearance.Dark);
        var night=Scene();
        Capture(night,"dark");Panel(night,"tray-dark");
        night.Go(Section.Nodes);Capture(night,"nodes-dark");
        Ui.Palette(Appearance.Light);
        var large=Scene(count:1000);
        if(perf)
        {
            var seen=new List<WeakReference>();
            void Measure(string label,TextBox input,string prefix)
            {
                // Measure on the same UI thread. Filter includes handling the
                // input event. Layout includes the dispatcher drain and draw
                // is the synchronous 96 DPI bitmap, not a compositor fence.
                var stages=new[]{"total","filter","views","layout","draw","bytes"};
                var samples=stages.Select(_=>new List<double>()).ToArray();
                long split=0;
                large.AfterSearchFilter=()=>split=Stopwatch.GetTimestamp();
                for(int i=0;i<34;i++)
                {
                    large.C.Log.Add($"event-{i:0000}.example");
                    string query=prefix+(i%10).ToString("00");
                    split=0;
                    long mem=GC.GetAllocatedBytesForCurrentThread();
                    long start=Stopwatch.GetTimestamp();
                    input.Text=query;
                    long created=Stopwatch.GetTimestamp();
                    Layout(large);
                    long drawn=Stopwatch.GetTimestamp();
                    _=Bitmap(large.Root,1);
                    long end=Stopwatch.GetTimestamp();
                    long bytes=GC.GetAllocatedBytesForCurrentThread()-mem;
                    if(split<start||split>created||input.Text!=query||!large.Root.IsAncestorOf(input))
                        throw new InvalidOperationException("Missing search boundary or replaced input "+label);
                    if(i<4)continue;
                    long[] ticks=[end-start,split-start,created-split,drawn-created,end-drawn];
                    for(int j=0;j<ticks.Length;j++)samples[j].Add(ticks[j]*1000d/Stopwatch.Frequency);
                    samples[^1].Add(bytes);
                }
                large.AfterSearchFilter=null;
                for(int j=0;j<samples.Length;j++)
                {
                    var times=samples[j];
                    times.Sort();
                    string tag=j==0?"PERF "+label:"PHASE "+label+" "+stages[j];
                    Console.WriteLine(FormattableString.Invariant($"{tag} n={times.Count} median={times[14]:F2} p95={times[28]:F2} {(j==5?"bytes":"ms")}"));
                }
            }
            foreach(var area in new[]{Section.Nodes,Section.Rules,Section.Logs})
            {
                if(area==Section.Logs)for(int i=0;i<800;i++)large.C.Log.Add($"event-{i:0000}.example");
                large.Go(area);Layout(large);
                var input=Children<TextBox>(large.Root).First(Visible);
                string prefix=area==Section.Nodes?"线路 ":area==Section.Rules?"demo":"event-";
                Measure(area.ToString(),input,prefix);
                if(area==Section.Rules)
                {
                    Button Match(string name)=>Children<Button>(large.Root).Single(x=>Visible(x)&&
                        AutomationProperties.GetName(x).Contains(name));
                    input.Text="demo00";Layout(large);var first=Match("demo0000.example");
                    input.Text="no-such-rule";Layout(large);
                    if(Visible(first))throw new InvalidOperationException("F09 filtered-out rule remained visible");
                    input.Text="DEMO01";input.Select(1,3);Layout(large);
                    if(!ReferenceEquals(first,Match("demo0100.example"))||input.SelectionStart!=1||
                        input.SelectionLength!=3||!((string)first.ToolTip).Contains("demo0100.example"))
                        throw new InvalidOperationException("F09 rebound rule retained stale tooltip, target or input");
                    Console.WriteLine("PASS F09 rules search restores the correct label and selection");
                }
            }
            for(int i=0;i<50;i++)
            {
                large.Go(i%2==0?Section.Nodes:Section.Home);Layout(large);
                large.ProfileDialog();Layout(large);
                seen.Add(new(Children<TextBox>(large.Root).Last(Visible)));
                Find(large,"取消").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Layout(large);
                if(i%10==9)
                {
                    GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
                    Console.WriteLine($"LIFE {i+1} liveEditors={seen.Count(x=>x.IsAlive)} visualCount={Children<UIElement>(large.Root).Count()} managed={GC.GetTotalMemory(false)}");
                }
            }
        }
        if(matrix)
        {
            var icons=new StackPanel{Width=816};
            foreach(var theme in new[]{Appearance.Light,Appearance.Dark})
            {
                Ui.Palette(theme);
                var rows=new StackPanel{Background=Ui.B("Canvas")};
                var keys=Ui.Actions.Value.Keys.Append("starred").ToArray();
                foreach(var batch in keys.Chunk(12))
                {
                    var line=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(24,5,0,5)};
                    foreach(var key in batch)
                    {
                        var group=new StackPanel{Width=64};
                        var pair=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};
                        foreach(int size in new[]{24,16})
                        {
                            var glyph=key=="starred"?Ui.Icon("star",size,fill:true):Ui.Icon(key,size);
                            glyph.Margin=new Thickness(3);pair.Children.Add(glyph);
                        }
                        group.Children.Add(pair);
                        line.Children.Add(group);
                    }
                    rows.Children.Add(line);
                }
                var bar=new StackPanel{Orientation=Orientation.Horizontal,Background=Ui.B("Solid"),Margin=new Thickness(24,0,24,0)};
                foreach(var key in new[]{"power","check","star","throughput","speed","info","stop","privacy","up","down","close","back"})
                {
                    var glyph=Ui.Icon(key,20,"OnSolid");glyph.Margin=new Thickness(22,10,22,10);bar.Children.Add(glyph);
                }
                rows.Children.Add(bar);icons.Children.Add(rows);
            }
            icons.Measure(new Size(816,double.PositiveInfinity));icons.Arrange(new Rect(icons.DesiredSize));icons.UpdateLayout();
            Save(icons,"icons");Ui.Palette(Appearance.Light);
            var target=Scene();
            int cases=0;
            foreach(var (w,h) in new[]{(890,605),(981,690),(982,690),(983,690),(1140,744),(1440,910)})
            {
                Layout(target,w,h);Layout(target,w,h);
                foreach(string id in new[]{"home.power","home.route","home.profile","home.diagnostics"})
                {
                    var item=Children<Button>(target.Root).Single(v=>Visible(v)&&AutomationProperties.GetAutomationId(v)==id);
                    var bounds=item.TransformToAncestor(target.Root).TransformBounds(new Rect(item.RenderSize));
                    if(id is "home.route" or "home.profile")
                    {
                        if(Children<TextBlock>(item).Any(t=>Visible(t)&&(t.Text.StartsWith("主策略组")||t.Text is "当前订阅" or "当前配置"))||
                            !AutomationProperties.GetName(item).Contains(id=="home.route"?"主策略组":"当前订阅"))
                            throw new InvalidOperationException("Full route and source belong in accessible labels, not extra captions");
                    }
                    if(bounds.Width<32||bounds.Height<32||bounds.X<0||bounds.Y<0||bounds.Right>w+1||bounds.Bottom>h+1)
                        throw new Exception($"Unreachable {id} at {w}×{h}: {bounds}");
                }
                foreach(double scale in new[]{1d,1.25d,1.5d,2d})
                {
                    var frame=Bitmap(target.Root,scale);
                    if(frame.PixelWidth!=(int)Math.Ceiling(w*scale)||frame.PixelHeight!=(int)Math.Ceiling(h*scale))
                        throw new Exception("render dimensions");
                    cases++;
                }
            }
            Console.WriteLine($"PASS {cases} desktop offline combinations of logical size and bitmap DPI");
            // Changing only the output bitmap DPI does not remeasure the glyphs.
            var narrow=Scene();
            narrow.Go(Section.Nodes);
            Layout(narrow,870,586);
            foreach(double scale in new[]{1d,1.25d,1.5d,2d})
            {
                VisualTreeHelper.SetRootDpi(narrow.Root,new DpiScale(scale,scale));
                Layout(narrow,870,586);
                var search=Children<TextBox>(narrow.Root).Single(t=>AutomationProperties.GetAutomationId(t)=="nodes.search");
                var hint=Children<TextBlock>(VisualTreeHelper.GetParent(search)).Single(t=>Visible(t)&&t.Text.Length>0);
                var width=new FormattedText(hint.Text,System.Globalization.CultureInfo.CurrentCulture,hint.FlowDirection,
                    new Typeface(hint.FontFamily,hint.FontStyle,hint.FontWeight,hint.FontStretch),hint.FontSize,
                    hint.Foreground,null,TextOptions.GetTextFormattingMode(hint),scale).Width;
                if(VisualTreeHelper.GetDpi(hint).DpiScaleX!=scale||width>hint.ActualWidth+1)
                    throw new InvalidOperationException($"Truncated node search hint at {scale:P0}");
            }
            Console.WriteLine("PASS node search hint fits at minimum width and four layout DPIs");
            target.Cover();Capture(target,"covered");
            target.Uncover();target.Notify("更新失败，已保留上次配置。请检查网络后重试。",true);
            Capture(target,"problem",890,605);
            foreach(string id in new[]{"home.power","home.route","home.profile","home.diagnostics","home.port"})
            {
                var button=Children<Button>(target.Root).Single(b=>Visible(b)&&AutomationProperties.GetAutomationId(b)==id);
                var rect=button.TransformToAncestor(target.Root).TransformBounds(new Rect(button.RenderSize));
                if(rect.Y<0||rect.Bottom>605||rect.Height<32)
                    throw new InvalidOperationException("Compact alert hides "+id);
            }
            if(Children<TextBlock>(target.Root).Any(t=>Visible(t)&&(t.Text==AccessView.Read(target.C).Scope||
                t.Text.StartsWith("已连接 ")||t.Text.Contains("使用此入口")||t.Text.Contains("按规则选择代理"))))
                throw new InvalidOperationException("Duplicate connection or mode copy on compact home");
            if(!Children<TextBlock>(target.Root).Any(t=>AutomationProperties.GetAutomationId(t)=="issue.text"&&
                t.Text.StartsWith(now.ToString("HH:mm"),StringComparison.Ordinal)))
                throw new InvalidOperationException("Issue timestamp differs from the frozen scene");
            var actions=Scene(online:false);
            actions.Go(Section.Nodes);Layout(actions);
            Find(actions,"更多测速").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Capture(actions,"measurements");
            string[] Labels(MainShell s)=>Children<TextBlock>(s.Root).Where(Visible).Select(t=>t.Text).ToArray();
            if(Labels(actions).Count(text=>text=="8 个节点可测")!=1||
                Labels(actions).Any(text=>text.Contains("含全部分页")||text.Contains("此订阅还没有可用报告")))
                throw new InvalidOperationException("Duplicate quantity or explanation in single-page measurements");
            Find(actions,"综合测速").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Capture(actions,"budget");
            if(!Labels(actions).Any(text=>text.Contains("8 个节点可测")&&text.Contains("20 MiB")&&
                text.Contains("跳过")&&!text.Contains("8 项")))
                throw new InvalidOperationException("Budget should count eligible nodes once and explain skipped targets");

            var dns=Scene();
            dns.SettingsTab(SettingsGroup.Network);Layout(dns);
            if(Labels(dns).Any(t=>t.Contains("保存后热重载")||t.Contains("下次连接生效")||t.Contains("共享需认证"))||
                !Labels(dns).Any(t=>t.Contains("可能直连"))||
                !Children<CheckBox>(dns.Root).Any(c=>AutomationProperties.GetHelpText(c).Contains("多个 IP")))
                throw new InvalidOperationException("Network page should retain an actionable risk and expose optional help on demand");
            Capture(dns,"network");
            Find(dns,"查询").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Layout(dns);
            var fieldName=Children<TextBox>(dns.Root).Single(t=>AutomationProperties.GetAutomationId(t)=="dns.query");
            var result=Children<TextBlock>(dns.Root).Single(t=>AutomationProperties.GetAutomationId(t)=="dns.result");
            if(Visible(result))throw new InvalidOperationException("Idle DNS form should have no result");
            fieldName.Text="preview.invalid";
            Find(dns,"查询").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Layout(dns);
            if(!Visible(result)||!result.Text.Contains("preview.invalid")||!result.Text.Contains("A   192.0.2.1"))throw new InvalidOperationException("Missing mock result");
            fieldName.Text="changed.invalid";Layout(dns);
            if(Visible(result))throw new InvalidOperationException("DNS answer belongs to the previous input");
            Find(dns,"两者").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            foreach(var (host,a,aaaa) in new[]{("preview","192.0.2.1","2001:db8::1"),("v4","192.0.2.2","无此类记录"),
                ("v6","无此类记录","2001:db8::2"),("none","无此类记录","无此类记录"),("timeout","查询超时","查询超时")})
            {
                fieldName.Text=host+".invalid";
                Find(dns,"查询").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Layout(dns);
                var lines=result.Text.Split(Environment.NewLine);
                if(!Visible(result)||lines.Length!=3||lines[0]!=fieldName.Text||lines[1]!="A   "+a||lines[2]!="AAAA   "+aaaa)
                    throw new InvalidOperationException("Mixed-up DNS answers for "+host);
            }
            Console.WriteLine("PASS compact measurements and isolated DNS results");
            var delayed=Scene(online:false);
            var catalog=delayed.C.Catalog;
            string extra="🇯🇵 東京 🧑🏽‍💻 相同地区长前缀 · 横浜 / Region 002 — 高速入口 — 0097";
            catalog.Nodes[extra]=new(extra,"trojan",[],"");
            catalog.Nodes[main]=catalog.Nodes[main] with{Members=[extra,..catalog.Nodes[main].Members],Now=extra};
            delayed.C.Active!.Selection[main]=extra;
            delayed.Go(Section.Nodes);
            Capture(delayed,"names",890,605);
            using var stop=new CancellationTokenSource();
            var field=typeof(Client).GetField("_test",BindingFlags.NonPublic|BindingFlags.Instance)!;
            field.SetValue(delayed.C,stop);
            typeof(Client).GetProperty(nameof(Client.TestCount))!.SetValue(delayed.C,9);
            typeof(Client).GetProperty(nameof(Client.Tested))!.SetValue(delayed.C,3);
            delayed.Go(Section.Nodes);Capture(delayed,"testing",890,605);
            field.SetValue(delayed.C,null);
            Save(ControlSamples(),"controls",1.5);
            Ui.Palette(Appearance.Dark);
            Save(ControlSamples(),"controls-dark",1.5);
            Ui.Palette(Appearance.Light);
            var cards=Scene();
            typeof(Client).GetProperty(nameof(Client.State))!.SetValue(cards.C,cards.C.State with{NodeCards=true});
            cards.Go(Section.Nodes);Capture(cards,"cards");
        }
        app.Shutdown();
    }
}
