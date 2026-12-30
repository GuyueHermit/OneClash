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
    static async Task CheckEditors(Vault parent)
    {
        var vault=new Vault(Path.Combine(parent.Root,"drafts"));
        using var feed=new LocalServer();
        var prefs=new Preferences{Transport=Transport.Local,Port=WindowsIntegration.FreePort()};
        var p=Single("proxies:\n"+string.Concat(Enumerable.Range(1,1000)
            .Select(i=>$"  - {{name: Static-{i:0000}, type: http, server: 127.0.0.1, port: {feed.Port}}}\n"))+
            "proxy-groups:\n  - {name: Pick, type: select, proxies: [Static-0001]}\nrules:\n  - MATCH,Pick")
            with {Url=feed.Url+"/subscription?token=CanaryDraft",UpdateMinutes=0};
        vault.Save(new ClientState{Settings=prefs}.Put(p,true));
        await using var c=new Client(vault,new FakeInternet());await c.Initialize();
        var shell=new MainShell(c,true){ShowActivated=false,ShowInTaskbar=false,Opacity=0,
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-30000,Top=-30000};
        var root=shell.Root;
        void Layout()
        {
            shell.UpdateLayout();shell.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));shell.UpdateLayout();
        }
        T? Find<T>(string id) where T:FrameworkElement=>Children<T>(root)
            .FirstOrDefault(x=>x.IsVisible&&AutomationProperties.GetAutomationId(x)==id);
        T Part<T>(string id) where T:FrameworkElement=>Find<T>(id)??throw new Exception("No control "+id);
        void Click(string id)
        {
            var b=Part<Button>(id);
            if(!b.IsEnabled)throw new Exception("Disabled "+id);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Layout();
        }
        bool KeyIn(TextBox box,Key key)
        {
            var e=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(shell),Environment.TickCount,key)
                {RoutedEvent=Keyboard.PreviewKeyDownEvent};
            box.RaiseEvent(e);Layout();
            return e.Handled;
        }
        void Press(string text)
        {
            var b=Children<Button>(root).Last(x=>x.IsVisible&&x.IsEnabled&&Children<TextBlock>(x).Any(t=>t.Text==text));
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Layout();
        }
        bool Text(string text)=>Children<TextBlock>(root).Any(t=>t.IsVisible&&t.Text.Contains(text));
        async Task Wait(Func<bool> check,string what)
        {
            for(int n=0;n<400;n++){await Task.Delay(30);Layout();if(!c.Changing&&check())return;}
            throw new Exception("Timed out waiting for "+what);
        }
        try
        {
            shell.Show();Layout();shell.Go(Section.Profiles);Layout();
            string a=Path.Combine(vault.Root,"first.yaml"),b=Path.Combine(vault.Root,"second.yml");
            await File.WriteAllTextAsync(a,"first file");await File.WriteAllTextAsync(b,"second file");
            Expect(shell.DroppedFile([a],out _)==a&&shell.DroppedFile([a,b],out string why)==null&&why.Contains("一个")&&
                shell.DroppedFile([vault.Root],out _)==null&&shell.DroppedFile([a+".exe"],out _)==null,"P08 one supported file only");
            shell.ProfileDialog(p);Layout();
            bool Concealed()=>Find<Button>("import.reveal")!=null&&Children<FrameworkElement>(root).All(el=>
                !(el is TextBox x&&x.Text.Contains("CanaryDraft")||el is TextBlock t&&t.Text.Contains("CanaryDraft")||
                  AutomationProperties.GetName(el).Contains("CanaryDraft")||el.ToolTip?.ToString()?.Contains("CanaryDraft")==true));
            Expect(Concealed(),"P10 saved tokens are absent from the default control and automation trees");
            Click("import.reveal");var link=Part<TextBox>("import.url");
            Expect(link.Text==p.Url&&!link.IsUndoEnabled&&!link.AllowDrop,"P10 reveal retains the exact URL and inhibits implicit transfer");
            typeof(Window).GetMethod("OnDeactivated",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(shell,[EventArgs.Empty]);
            Layout();Expect(Concealed()&&link.Text=="","P10 backgrounding clears the displayed value");
            Click("import.reveal");Expect(link.Text==p.Url,"P10 reveal after blur restores the address");
            Click("dialog.cancel");
            string chosen=b;
            shell.ProfileDialog(initial:1,file:a,selectFile:()=>chosen);Layout();
            await Wait(()=>Find<TextBox>("import.file")?.Text=="first file","first file");
            var file=Part<TextBox>("import.file");var name=Part<TextBox>("import.name.1");
            file.Text="unsaved YAML";file.Select(2,5);name.Text="My own name";Layout();
            Expect(shell.DroppedFile([a],out _)==null,"P08 an open editor rejects a drop");
            var tray=shell.TrayPanel(()=>{});
            tray.Measure(new Size(349,700));tray.Arrange(new Rect(new Point(),tray.DesiredSize));tray.UpdateLayout();
            Children<Button>(tray).Single(x=>AutomationProperties.GetAutomationId(x)=="tray.adjust")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Layout();
            Click("draft.keep");
            Expect(file.Text=="unsaved YAML"&&file.SelectedText=="saved"&&name.Text=="My own name",
                "P04 returning from the tray restores the actual draft controls and selection");
            shell.OnGlobalKey(ShortcutAction.Palette,new(Key.K,ModifierKeys.Control));Layout();
            Expect(Find<Button>("draft.keep")!=null&&shell.HandleKey(new(Key.Escape))&&file.Text=="unsaved YAML",
                "P04 global navigation asks first and Escape keeps the draft");
            Click("import.pick");await Wait(()=>Find<Button>("import.replace")!=null,"replacement confirmation");
            Press("保留原稿");
            Expect(file.Text=="unsaved YAML"&&name.Text=="My own name","P06 cancel leaves both edited fields intact");
            chosen=a+".missing";Click("import.pick");await Wait(()=>file.IsEnabled,"failed read");
            Expect(file.Text=="unsaved YAML"&&name.Text=="My own name","P06 a read failure cannot overwrite either field");
            chosen=b;Click("import.pick");await Wait(()=>Find<Button>("import.replace")!=null,"replacement");
            Click("import.replace");
            Expect(file.Text=="second file"&&name.Text=="My own name","P06 the file and the local name have independent consent");
            shell.Go(Section.Settings);Layout();Click("draft.discard");
            Expect(file.Text==""&&name.Text==""&&Find<Button>("dialog.close")==null,"P04 discard clears sensitive fields before navigating");

            void Escape()
            {
                if(!shell.HandleKey(new(Key.Escape)))throw new Exception("W07 Esc was ignored");
                Layout();
            }
            shell.EditContent(c.Active!,false);Layout();Escape();
            Expect(Find<Button>("draft.keep")==null&&Find<Button>("dialog.close")==null,"W07 clean close needs no prompt");
            var protectedDraft=true;
            foreach(var action in new[]{"escape","dialog.close","dialog.cancel"})
            {
                shell.EditContent(c.Active!,false);Layout();
                var field=Part<TextBox>("profile.body");
                string changed=field.Text+"\n# unsaved\n# second line";field.Text=changed;
                field.Focus();field.Select(changed.IndexOf("Static-0400",StringComparison.Ordinal),11);
                field.ScrollToLine(395);Layout();
                double offset=field.VerticalOffset;
                if(action=="escape")Escape();else {Part<Button>(action).Focus();Click(action);}
                bool ask=Find<Button>("draft.keep")!=null;
                Console.WriteLine($"W07 {action} prompt={ask} cleared={field.Text.Length==0}");
                if(!ask){protectedDraft=false;continue;}
                Expect(Text("继续编辑")&&Text("放弃修改"),"W07 explicit choices "+action);
                if(action=="escape")Escape();else Click("draft.keep");
                Expect(Part<TextBox>("profile.body")==field&&field.Text==changed&&field.SelectedText=="Static-0400"&&
                    offset>0&&Math.Abs(offset-field.VerticalOffset)<1,"W07 resume selection and scroll "+action);
                Click("dialog.close");Click("draft.discard");
                Expect(field.Text==""&&c.Active!.Body==p.Body,"W07 only explicit discard releases the draft "+action);
            }
            Expect(protectedDraft,"W07 Esc, X and Cancel must request confirmation");
            shell.EditContent(c.Active!,false);Layout();
            var renamed=Part<TextBox>("profile.name");
            renamed.Text="unsaved name";renamed.Focus();renamed.Select(2,5);Escape();Click("draft.keep");
            Expect(renamed.Text=="unsaved name"&&renamed.SelectedText=="saved","W07 title alone protects the draft");
            var body=Part<TextBox>("profile.body");
            body.Text="proxies: [";Click("dialog.accept");
            await Wait(()=>Part<Button>("dialog.close").IsEnabled&&Text("配置"),"validation");
            Escape();Escape();
            Expect(body.Text=="proxies: ["&&renamed.Text=="unsaved name","W07 invalid body survives validation and Esc twice");
            body.Text="";Click("profile.restore");
            Expect(body.Text==p.Body,"P10 restore is in-memory and exact");
            string draft=body.Text+"\n# my draft";body.Text=draft;
            string newer=p.Body+"\n# refreshed";
            await c.Edit(p.Id,x=>x with{Body=newer});Layout();Click("dialog.accept");
            await Wait(()=>Find<Button>("profile.saveCopy")!=null,"content conflict");
            Press("查看当前版本");
            Expect(Part<TextBox>("profile.latest").Text==newer&&Part<TextBox>("profile.latest").IsReadOnly,
                "P05 conflict offers a read-only current revision");
            var latest=Part<TextBox>("profile.latest");latest.Focus();latest.Select(1,4);Escape();Escape();
            Expect(Part<TextBox>("profile.latest")==latest&&latest.SelectionLength==4&&body.Text==draft,
                "W07 comparison can resume before returning to the draft");
            Press("返回草稿");Expect(body.Text==draft,"P05 comparing never replaces the user's draft");
            Click("profile.saveCopy");await Wait(()=>c.State.Profiles.Count==2,"save copy");
            Expect(c.Active!.Body==newer&&c.State.Profiles.Any(x=>!x.Remote&&x.Body==draft)&&body.Text=="",
                "P05 save as local keeps the refreshed source active and clears the editor");

            shell.OpenRules(p.Id);Layout();Click("rules.new");
            var pattern=Part<TextBox>("rule.match");pattern.Text="example.invalid";pattern.Focus();pattern.Select(2,3);
            Click("dialog.cancel");Escape();
            Expect(Part<TextBox>("rule.match")==pattern&&pattern.SelectedText=="amp","W07 rule cancellation restores the input");
            Click("rule.target");
            Expect(Children<Button>(root).Count(x=>AutomationProperties.GetAutomationId(x).StartsWith("rule.option."))<=8,
                "R01 large static target list creates at most eight item buttons");
            Part<TextBox>("rule.find").Text="Static-1000";Layout();Click("rule.option.0");Click("dialog.accept");
            await Wait(()=>c.Active!.Overrides.Count==1,"target rule");
            Expect(vault.Load().Profiles.Single(x=>x.Id==p.Id).Overrides[0].Target=="Static-1000",
                "R01 the last of 1000 nodes can be found and saved");
            shell.OpenRules(p.Id);Layout();Click("rules.0.edit");Click("rule.target");
            var find=Part<TextBox>("rule.find");
            Expect(find.Text==""&&Text("Static-1000")&&KeyIn(find,Key.Enter)&&Find<Button>("dialog.accept")!=null,
                "W01 Enter in an empty target search does not submit the editor");
            Click("dialog.accept");
            await Wait(()=>Find<Button>("dialog.accept")==null,"save unchanged last target");
            Expect(vault.Load().Profiles.Single(x=>x.Id==p.Id).Overrides.Single().Target=="Static-1000",
                "W01 empty search on the last page keeps the saved target instead of DIRECT");
            shell.OpenRules(p.Id);Layout();Click("rules.0.edit");Click("rule.target");
            find=Part<TextBox>("rule.find");
            find.Text="no-such-member";Layout();
            Expect(KeyIn(find,Key.Enter)&&find.IsVisible&&Text("无匹配目标"),"W01 no result cannot commit");
            find.Text="Static-0";Layout();
            Expect(KeyIn(find,Key.PageDown)&&KeyIn(find,Key.Down),"W01 highlight moves on the filtered page");
            string visible=AutomationProperties.GetName(Part<Button>("rule.option.1"));
            Expect(visible=="Static-0010"&&KeyIn(find,Key.Enter)&&!find.IsVisible&&
                AutomationProperties.GetName(Part<Button>("rule.target")).EndsWith(visible)&&!c.Changing,
                "W01 Enter selects only the visible highlight, without saving");
            Click("rule.target");find=Part<TextBox>("rule.find");
            find.Text="Static-0333";Layout();
            var composition=new TextComposition(InputManager.Current,find,"",TextCompositionAutoComplete.Off);
            TextCompositionManager.StartComposition(composition);
            KeyIn(find,Key.Enter);
            Expect(find.IsVisible&&AutomationProperties.GetName(Part<Button>("rule.target")).EndsWith(visible),
                "W01 confirming IME composition does not select an item");
            TextCompositionManager.CompleteComposition(composition);
            Expect(KeyIn(find,Key.Escape)&&Find<TextBox>("rule.find")==null&&Find<TextBox>("rule.match")!=null&&
                AutomationProperties.GetName(Part<Button>("rule.target")).EndsWith(visible),"W01 Esc only collapses the target list");
            Click("rule.target");find=Part<TextBox>("rule.find");find.Text="Static-1000";Layout();
            Expect(KeyIn(find,Key.Enter)&&AutomationProperties.GetName(Part<Button>("rule.target")).EndsWith("Static-1000"),
                "W01 exact search selects its first visible result");
            Click("dialog.cancel");
            foreach(int total in new[]{40,41})
            {
                var yaml="proxies:\n"+string.Concat(Enumerable.Range(1,total-3)
                    .Select(i=>$"  - {{name: Test{i:00}, type: http, server: 127.0.0.1, port: {feed.Port}}}\n"))+
                    "proxy-groups:\n  - {name: Pick, type: select, proxies: [Test01]}\nrules:\n  - MATCH,Pick";
                await c.Edit(p.Id,x=>x with{Body=yaml,Overrides=[new("DOMAIN","first.invalid","REJECT")]});
                shell.OpenRules(p.Id);Layout();Click("rules.0.edit");
                var button=Part<Button>("rule.target");
                Expect(c.RulesFor(p.Id).Targets.Count+2==total&&AutomationProperties.GetName(button).Contains("REJECT"),
                    "W01 first page non-default selection at "+total+" choices");
                if(total==41)
                {
                    Click("rule.target");find=Part<TextBox>("rule.find");find.Text="   ";Layout();
                    Expect(KeyIn(find,Key.Enter)&&!find.IsVisible&&AutomationProperties.GetName(button).EndsWith("REJECT"),
                        "W01 whitespace keeps first page selection");
                    Click("rule.target");find=Part<TextBox>("rule.find");find.Text="Test";Layout();
                    Children<Button>(Part<FrameworkElement>("dialog.frame")).Single(x=>AutomationProperties.GetName(x)=="下一页")
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Layout();
                    Expect(AutomationProperties.GetName(Part<Button>("rule.option.0"))=="Test09"&&KeyIn(find,Key.Enter)&&
                        AutomationProperties.GetName(button).EndsWith("Test09"),"W01 mouse paging and Enter share the visible page");
                    Click("rule.target");find=Part<TextBox>("rule.find");find.Text="REJECT";Layout();KeyIn(find,Key.Enter);
                }
                Click("dialog.accept");await Wait(()=>Find<Button>("dialog.accept")==null,"save at boundary");
                Expect(vault.Load().Profiles.Single(x=>x.Id==p.Id).Overrides.Single().Target=="REJECT",
                    "W01 keep non-default strategy at "+total+" choices");
            }
            var rules=new List<OverrideRule>{new("DOMAIN","a.invalid","DIRECT"),new("DOMAIN","b.invalid","DIRECT",false),
                new("DOMAIN","c.invalid","REJECT")};
            await c.Edit(p.Id,x=>x with{Overrides=rules});
            shell.OpenRules(p.Id);Layout();
            Part<TextBox>("rules.search").Text="c.invalid";Layout();Click("rules.2.up");
            Expect(Text("b.invalid")&&Text("第 3 条")&&c.Active!.Overrides.SequenceEqual(rules),"R02 filtered move previews the hidden adjacent disabled rule");
            Click("dialog.accept");await Wait(()=>c.Active!.Overrides[1].Match=="c.invalid","filtered move");
            shell.OpenRules(p.Id);Layout();Click("rules.undo");
            await Wait(()=>c.Active!.Overrides.SequenceEqual(rules),"undo");
            Expect(c.Active!.Overrides.SequenceEqual(rules),"R02 undo restores the complete priority order");
            shell.ObserveClient();shell.SettingsTab(SettingsGroup.Network);Layout();Click("settings.port.edit");
            var choose=Part<CheckBox>("settings.port.auto");
            Expect(choose.IsChecked==true&&Text("端口被占用时自动切换"),"port dialog defaults to automatic recovery");
            choose.IsChecked=false;Click("dialog.accept");
            await Wait(()=>c.Prefs.FixedPort&&Find<CheckBox>("settings.port.auto")==null,"save fixed port");
            Click("settings.port.edit");
            choose=Part<CheckBox>("settings.port.auto");
            Expect(choose.IsChecked==false,"fixed port policy survives reopening the dialog");
            choose.IsChecked=true;
            Part<TextBox>("settings.field.port").Text=feed.Port.ToString();
            Click("dialog.accept");
            await Wait(()=>!c.Prefs.FixedPort&&Find<CheckBox>("settings.port.auto")==null,"auto replacement");
            Expect(c.Prefs.Port!=feed.Port&&Text("已切换到 "+c.Prefs.Port)&&Text("127.0.0.1:"+c.Prefs.Port)&&
                shell.MixedAddress("HTTP").EndsWith(":"+c.Prefs.Port),"port dialog and clipboard formatter show the replacement");
            var menu=shell.PortOptions().ToArray();
            Expect(menu.Length==4&&menu[^1].Label.Contains($"上次自动切换 {feed.Port} → {c.Prefs.Port}")&&
                vault.Load().LastPortChange==new PortChange(feed.Port,c.Prefs.Port),"W04 latest automatic change in the home port menu");
            menu[^1].Click();Layout();
            Expect(Part<TextBox>("settings.field.port").Text==c.Prefs.Port.ToString()&&
                Part<CheckBox>("settings.port.auto").IsChecked==true,"W04 home menu opens the current port policy");
            Part<CheckBox>("settings.port.auto").IsChecked=false;Click("dialog.accept");
            await Wait(()=>c.Prefs.FixedPort&&Find<CheckBox>("settings.port.auto")==null,"home fixed port");
            var port=WindowsIntegration.FreePort();
            await c.Customize(prefs with{Port=port});
            Expect(shell.MixedAddress("HTTP")=="http://127.0.0.1:"+port&&shell.MixedAddress("SOCKS5")=="socks5://127.0.0.1:"+port&&
                shell.MixedAddress("主机和端口")=="127.0.0.1:"+port&&!c.Connected,"S10 formatters read the live port even when offline");
        }
        finally {shell.EmergencyClose();shell.Close();}
    }
}
