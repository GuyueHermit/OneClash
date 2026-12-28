using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;
using OneClash.Engine;
using OneClash.UI;

namespace OneClash.Tests;

internal static partial class Program
{
    [DllImport("user32.dll",SetLastError=true)]
    static extern bool PostMessage(IntPtr handle,int message,IntPtr id,IntPtr data);

    static async Task CheckGlobalShortcuts(MainShell shell,Client client,Func<Func<bool>,Task> until)
    {
        var table=new Dictionary<string,ShortcutKey>();
        var key=ShortcutMap.Lookup(table,ShortcutAction.Toggle);
        Expect(key==new ShortcutKey(Key.V,ModifierKeys.Alt,true)&&ShortcutMap.Specs.Length==25&&
            ShortcutMap.Specs.Count(s=>ShortcutMap.Lookup(table,s.Action).Key!=Key.None)==1,
            "only global Alt+V is allocated with fresh preferences");
        Expect(ShortcutMap.Resolve(table,new(Key.V,ModifierKeys.Alt),Section.Settings)==ShortcutAction.Toggle&&
            ShortcutMap.Conflict(table,ShortcutAction.Theme,new(Key.V,ModifierKeys.Alt))?.Action==ShortcutAction.Toggle,
            "global and local registrations cannot silently mask one another");
        table["Palette"]=key with{Global=false};
        Expect(ShortcutMap.Lookup(table,ShortcutAction.Toggle).Key==Key.None&&
            ShortcutMap.Resolve(table,key,Section.Rules)==ShortcutAction.Palette,
            "legacy Alt+V mapping takes precedence over the new default");
        table.Clear();
        table["Test"]=new(Key.F5);
        table["Refresh"]=new(Key.F5);
        Expect(ShortcutMap.Resolve(table,new(Key.F5),Section.Nodes)==ShortcutAction.Test&&
            ShortcutMap.Resolve(table,new(Key.F5),Section.Profiles)==ShortcutAction.Refresh&&
            ShortcutMap.Conflict(table,ShortcutAction.Refresh,new(Key.F5))==null&&
            ShortcutMap.Conflict(table,ShortcutAction.Refresh,new(Key.F5,ModifierKeys.None,true))!=null,
            "page bindings can share local keys only");
        Expect(!ShortcutMap.Valid(new(Key.F12,ModifierKeys.Control,true),ShortcutAction.Toggle)&&
            !ShortcutMap.Valid(new(Key.V,ModifierKeys.None,true),ShortcutAction.Toggle),
            "reject reserved keys and unmodified text keys");
        const ModifierKeys mods=ModifierKeys.Control|ModifierKeys.Shift|ModifierKeys.Alt;
        var toggle=new ShortcutKey(Key.F22,mods,true);
        var taken=new ShortcutKey(Key.F23,mods,true);
        var staged=new ShortcutKey(Key.F24,mods,true);
        Dictionary<string,ShortcutKey> Toggle(ShortcutKey k)=>new(){{"Toggle",k}};
        int events=0;
        using var main=new GlobalShortcuts((action,chord)=>{events++;shell.OnGlobalKey(action,chord);});
        using var peer=new GlobalShortcuts((_,_)=>{});
        using var probe=new GlobalShortcuts((_,_)=>{});
        Expect((await main.Apply(Toggle(toggle))).Length==0&&
            (await peer.Apply(Toggle(taken))).Length==0,"Windows acquires independent global chords without showing a window");
        var trial=Toggle(staged);trial["Palette"]=taken;
        bool saved=false;
        await Reject(()=>main.Apply(trial,()=>{saved=true;return Task.CompletedTask;}),"OS conflict rejects shortcut changes");
        Expect(!saved&&main.IdOf(toggle)!=null&&main.IdOf(staged)==null&&
            (await probe.Apply(Toggle(staged))).Length==0,"registration rollback releases staged keys without changing old binding");
        await probe.Apply(Toggle(default));
        await Reject(()=>main.Apply(Toggle(staged),()=>throw new UserError("测试写入失败")),"failed vault save aborts staged changes");
        Expect((await probe.Apply(trial)).Length==1&&probe.IdOf(staged)!=null&&probe.IdOf(taken)==null,
            "startup reports conflicts and keeps all available global shortcuts");
        probe.Dispose();
        void Post(ShortcutKey binding,int id)
        {
            int parameter=(KeyInterop.VirtualKeyFromKey(binding.Key)<<16)|(int)binding.Modifiers;
            if(!PostMessage(main.Handle,0x0312,id,parameter))throw new Exception("WM_HOTKEY could not be posted");
        }
        int first=main.IdOf(toggle)!.Value;
        Post(toggle,first+1);
        Post(staged,first);
        await Dispatcher.Yield(DispatcherPriority.Background);
        Expect(events==0,"ignore stale and mismatched WM_HOTKEY messages");
        Post(toggle,first);
        await until(()=>client.Connected);
        Expect(events==1&&!shell.IsVisible&&client.Prefs.Transport==Transport.Local,
            "WM_HOTKEY connects the isolated local engine while the shell stays hidden");
        Post(toggle,first);
        await until(()=>!client.Connected);
        Expect(events==2&&!shell.IsVisible,"second WM_HOTKEY disconnects without opening the shell");
        Post(toggle,first);
        await main.Apply(Toggle(staged),()=>Task.CompletedTask);
        await Dispatcher.Yield(DispatcherPriority.Background);
        Expect(events==2&&main.IdOf(toggle)==null&&main.IdOf(staged)!=null&&
            (await peer.Apply(Toggle(toggle))).Length==0,"rebinding releases the prior key and discards queued old messages");
        main.Dispose();
        Expect((await peer.Apply(Toggle(staged))).Length==0,"shutdown releases the final OS registration");
    }
}
