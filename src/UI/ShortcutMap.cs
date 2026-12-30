using static System.Windows.Input.ModifierKeys;

namespace OneClash.UI;

internal enum ShortcutAction
{
    Palette, Toggle, Add, Import, Test, Refresh, Cancel, Quit,
    Home, Nodes, Profiles, Flows, Rules, Logs, Settings, AlternateSettings,
    Rule, Global, Direct, SystemProxy, Tun, Local, CopyAddress, Theme, EditKeys
}
internal sealed record ShortcutSpec(ShortcutAction Action,string Label,string Area,ShortcutKey Default=default,Section? OnlyIn=null);

internal static class ShortcutMap
{
    const string Common="常用操作",Nav="页面导航",More="代理与工具";
    internal static readonly ShortcutSpec[] Specs=[
        new(ShortcutAction.Toggle,"连接或断开",Common,new(Key.V,Alt,true)),
        new(ShortcutAction.Palette,"快捷操作",Common),
        new(ShortcutAction.Add,"添加订阅",Common),
        new(ShortcutAction.Import,"导入本地文件",Common),
        new(ShortcutAction.Test,"测延迟（当前筛选）",Common,OnlyIn:Section.Nodes),
        new(ShortcutAction.Refresh,"更新全部订阅",Common,OnlyIn:Section.Profiles),
        new(ShortcutAction.Cancel,"关闭弹窗或取消任务",Common),
        new(ShortcutAction.Quit,"完全退出",Common),
        new(ShortcutAction.Home,"概览",Nav),
        new(ShortcutAction.Nodes,"节点",Nav),
        new(ShortcutAction.Profiles,"订阅",Nav),
        new(ShortcutAction.Flows,"活动连接",Nav),
        new(ShortcutAction.Rules,"规则",Nav),
        new(ShortcutAction.Logs,"日志",Nav),
        new(ShortcutAction.Settings,"设置",Nav),
        new(ShortcutAction.AlternateSettings,"设置 · 备用快捷键",Nav),
        new(ShortcutAction.Rule,"规则模式",More),
        new(ShortcutAction.Global,"全局模式",More),
        new(ShortcutAction.Direct,"直连模式",More),
        new(ShortcutAction.SystemProxy,"切换到系统代理",More),
        new(ShortcutAction.Tun,"切换到虚拟网卡",More),
        new(ShortcutAction.Local,"切换到本地端口",More),
        new(ShortcutAction.CopyAddress,"复制 HTTP 代理地址",More),
        new(ShortcutAction.Theme,"切换明暗主题",More),
        new(ShortcutAction.EditKeys,"编辑快捷键",More)
    ];
    internal static readonly Dictionary<ShortcutAction,ShortcutSpec> Definitions=Specs.ToDictionary(s=>s.Action);
    internal static ShortcutAction ForPage(Section section)=>ShortcutAction.Home+(int)section;
    internal static ShortcutAction ForMode(Routing mode)=>mode switch
    {
        Routing.Rule=>ShortcutAction.Rule,Routing.Global=>ShortcutAction.Global,_=>ShortcutAction.Direct
    };
    internal static ShortcutAction ForTransport(Transport transport)=>transport switch
    {
        Transport.SystemProxy=>ShortcutAction.SystemProxy,Transport.Tun=>ShortcutAction.Tun,_=>ShortcutAction.Local
    };
    internal static ShortcutKey Lookup(IReadOnlyDictionary<string,ShortcutKey> table,ShortcutAction action)
    {
        if(table.TryGetValue(action.ToString(),out var value))return value;
        var fallback=Definitions[action].Default;
        // A pre-global profile may already use Alt+V for another command.
        if(fallback.Key!=Key.None&&table.Values.Any(other=>SameChord(other,fallback)))return default;
        return fallback;
    }
    internal static bool SameChord(ShortcutKey a,ShortcutKey b)=>a.Key==b.Key&&a.Modifiers==b.Modifiers;
    internal static bool IsModifier(Key key)=>key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl
        or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;
    internal static bool Valid(ShortcutKey input,ShortcutAction action)
    {
        var (k,m,global)=input;
        if(global&&k is Key.F12 or Key.Escape)return false;
        if((m&~(ModifierKeys.Control|Shift|Alt))!=0)return false;
        if(k==Key.Escape)return action==ShortcutAction.Cancel&&m==None;
        if(m==Alt&&k==Key.F4)return false;
        if(k is >=Key.F1 and <=Key.F24)return true;
        if((m&(ModifierKeys.Control|Alt))==0)return false;
        return k is >=Key.A and <=Key.Z or >=Key.D0 and <=Key.D9 or >=Key.NumPad0 and <=Key.Divide
            or >=Key.Oem1 and <=Key.Oem102 or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Up or Key.Down
            or Key.Left or Key.Right or Key.Space or Key.Insert or Key.Back;
    }
    internal static bool EditingKey(ShortcutKey key)
    {
        if(key.Key is Key.Home or Key.End or Key.Left or Key.Right or Key.Up or Key.Down or Key.Back or Key.Insert or Key.Space or Key.PageUp or Key.PageDown)return true;
        return key.Modifiers is ModifierKeys.Control or (ModifierKeys.Control|Shift) && key.Key is Key.C or Key.X or Key.V or Key.A or Key.Z or Key.Y;
    }
    internal static string Label(ShortcutKey binding)
    {
        var (key,mods,_)=binding;
        if(key==Key.None)return "";
        var parts=new List<string>(4);
        if(mods.HasFlag(ModifierKeys.Control))parts.Add("Ctrl");
        if(mods.HasFlag(Alt))parts.Add("Alt");
        if(mods.HasFlag(Shift))parts.Add("Shift");
        parts.Add(key switch{
            Key.Escape=>"Esc",Key.OemComma=>",",Key.OemPeriod=>".",Key.OemMinus=>"-",Key.OemPlus=>"=",
            Key.OemQuestion=>"/",Key.Oem1=>";",Key.Oem3=>"\u0060",Key.Oem4=>"[",Key.Oem5=>"\\",Key.Oem6=>"]",Key.Oem7=>"'",
            >=Key.D0 and <=Key.D9=>((int)key-(int)Key.D0).ToString(CultureInfo.InvariantCulture),
            _=>key.ToString()
        });
        return string.Join(" + ",parts);
    }
    internal static ShortcutSpec? Conflict(IReadOnlyDictionary<string,ShortcutKey> table,ShortcutAction command,ShortcutKey key)
    {
        if(key.Key==Key.None)return null;
        var page=Definitions[command].OnlyIn;
        foreach(var spec in Specs)
        {
            if(spec.Action==command)continue;
            var other=Lookup(table,spec.Action);
            if(SameChord(other,key)&&(other.Global||key.Global||spec.OnlyIn==null||page==null||spec.OnlyIn==page))return spec;
        }
        return null;
    }
    internal static ShortcutAction? Resolve(IReadOnlyDictionary<string,ShortcutKey> table,ShortcutKey key,Section page)
    {
        if(key.Key==Key.None||IsModifier(key.Key))return null;
        foreach(var item in Specs)
        {
            var binding=Lookup(table,item.Action);
            if((binding.Global||item.OnlyIn==null||item.OnlyIn==page)&&SameChord(binding,key)&&Valid(binding,item.Action))
                return item.Action;
        }
        return null;
    }
}
