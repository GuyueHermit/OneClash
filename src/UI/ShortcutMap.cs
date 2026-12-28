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
        new(ShortcutAction.Palette,"快捷操作",Common,new(Key.K,ModifierKeys.Control)),
        new(ShortcutAction.Toggle,"连接或断开",Common,new(Key.T,ModifierKeys.Control)),
        new(ShortcutAction.Add,"添加订阅",Common,new(Key.N,ModifierKeys.Control)),
        new(ShortcutAction.Import,"导入本地文件",Common,new(Key.O,ModifierKeys.Control)),
        new(ShortcutAction.Test,"批量测速",Common,new(Key.F5),Section.Nodes),
        new(ShortcutAction.Refresh,"更新全部订阅",Common,new(Key.F5),Section.Profiles),
        new(ShortcutAction.Cancel,"关闭弹窗或取消任务",Common,new(Key.Escape)),
        new(ShortcutAction.Quit,"完全退出",Common,new(Key.Q,ModifierKeys.Control)),
        new(ShortcutAction.Home,"概览",Nav,new(Key.D1,ModifierKeys.Control)),
        new(ShortcutAction.Nodes,"代理节点",Nav,new(Key.D2,ModifierKeys.Control)),
        new(ShortcutAction.Profiles,"订阅管理",Nav,new(Key.D3,ModifierKeys.Control)),
        new(ShortcutAction.Flows,"连接",Nav,new(Key.D4,ModifierKeys.Control)),
        new(ShortcutAction.Rules,"规则",Nav,new(Key.D5,ModifierKeys.Control)),
        new(ShortcutAction.Logs,"日志",Nav,new(Key.D6,ModifierKeys.Control)),
        new(ShortcutAction.Settings,"设置",Nav,new(Key.D7,ModifierKeys.Control)),
        new(ShortcutAction.AlternateSettings,"设置 · 备用快捷键",Nav,new(Key.OemComma,ModifierKeys.Control)),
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
    internal static ShortcutKey Lookup(IReadOnlyDictionary<string,ShortcutKey> table,ShortcutAction action)=>
        table.TryGetValue(action.ToString(),out var value)?value:Definitions[action].Default;
    internal static bool IsModifier(Key key)=>key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl
        or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;
    internal static bool Valid(ShortcutKey input,ShortcutAction action)
    {
        var (k,m)=input;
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
        var (key,mods)=binding;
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
        return Specs.FirstOrDefault(s=>s.Action!=command&&(s.OnlyIn==null||page==null||s.OnlyIn==page)&&Lookup(table,s.Action)==key);
    }
    internal static ShortcutAction? Resolve(IReadOnlyDictionary<string,ShortcutKey> table,ShortcutKey key,Section page)
    {
        if(key.Key==Key.None||IsModifier(key.Key))return null;
        foreach(var item in Specs)
            if((item.OnlyIn==null||item.OnlyIn==page)&&Lookup(table,item.Action)==key&&Valid(key,item.Action))return item.Action;
        return null;
    }
}
