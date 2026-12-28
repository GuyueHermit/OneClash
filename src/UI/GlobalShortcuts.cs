using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace OneClash.UI;

// Message-only HWND on the shell dispatcher. A silent start has no main window
// handle yet, and hiding or recreating the main window must not lose our keys.
internal sealed class GlobalShortcuts : IDisposable
{
    const int HotKey=0x0312,NoRepeat=0x4000,AlreadyRegistered=1409;
    [DllImport("user32.dll",SetLastError=true)]
    static extern bool RegisterHotKey(IntPtr window,int id,int modifiers,int key);
    [DllImport("user32.dll",SetLastError=true)]
    static extern bool UnregisterHotKey(IntPtr window,int id);

    readonly HwndSource _source;
    readonly Action<ShortcutAction,ShortcutKey> _dispatch;
    sealed record Binding(int Id,ShortcutAction Action,ShortcutKey Key);
    Dictionary<ShortcutKey,Binding> _active=[];
    bool _disposed,_saving;
    int _lastId;
    internal IntPtr Handle=>_source.Handle;
    internal int? IdOf(ShortcutKey key)=>_active.GetValueOrDefault(key with{Global=true})?.Id;
    internal GlobalShortcuts(Action<ShortcutAction,ShortcutKey> dispatch)
    {
        _dispatch=dispatch;
        _source=new HwndSource(new HwndSourceParameters("OneClash.Shortcuts"){
            ParentWindow=new IntPtr(-3),WindowStyle=0,Width=0,Height=0
        });
        _source.AddHook(Receive);
    }

    IntPtr Receive(IntPtr window,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if(message!=HotKey||_disposed)return IntPtr.Zero;
        handled=true;
        var bits=unchecked((uint)lParam.ToInt64());
        var key=new ShortcutKey(KeyInterop.KeyFromVirtualKey((int)(bits>>16)),(ModifierKeys)(bits&0x0f),true);
        if(!_saving&&_active.TryGetValue(key,out var binding)&&binding.Id==wParam.ToInt64())
        {
            // A save or shutdown can occur before the dispatcher runs this callback.
            _source.Dispatcher.BeginInvoke(DispatcherPriority.Input,()=>
            {
                if(!_disposed&&!_saving&&ReferenceEquals(_active.GetValueOrDefault(key),binding))
                    _dispatch(binding.Action,binding.Key);
            });
        }
        return IntPtr.Zero;
    }

    // On startup retain the working subset. On edit acquire all new chords
    // before saving; on failure the old registrations remain in force.
    internal async Task<string[]> Apply(IReadOnlyDictionary<string,ShortcutKey> table,Func<Task>? save=null)
    {
        _source.Dispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed,this);
        if(_saving)throw new UserError("正在保存快捷键，请稍后重试。");
        _saving=true;
        var proposed=new Dictionary<ShortcutKey,Binding>();
        var warnings=new List<string>();
        try
        {
            foreach(var spec in ShortcutMap.Specs)
            {
                var key=ShortcutMap.Lookup(table,spec.Action);
                if(key.Key==Key.None||!key.Global)continue;
                var label="「"+ShortcutMap.Label(key)+"」";
                if(!ShortcutMap.Valid(key,spec.Action)||ShortcutMap.Conflict(table,spec.Action,key)!=null)
                {
                    if(save!=null)throw new UserError(label+" 不可用或重复，请换一组按键。");
                    warnings.Add(label+" 不可用或重复");
                    continue;
                }
                int id;
                if(_active.TryGetValue(key,out var current))id=current.Id;
                else
                {
                    _lastId=_lastId%0xbfff+1;
                    while(_active.Values.Any(b=>b.Id==_lastId))_lastId=_lastId%0xbfff+1;
                    id=_lastId;
                    if(!RegisterHotKey(Handle,id,NoRepeat|(int)key.Modifiers,KeyInterop.VirtualKeyFromKey(key.Key)))
                    {
                        var code=Marshal.GetLastWin32Error();
                        var problem=label+(code==AlreadyRegistered?" 已被其他程序占用":$" 注册失败（Windows {code}）");
                        if(save!=null)throw new UserError(problem+"。请换一组按键或改用「应用内」。");
                        warnings.Add(problem);
                        continue;
                    }
                }
                proposed.Add(key,new Binding(id,spec.Action,key));
            }
            if(save!=null)await save();
            if(!_disposed)(_active,proposed)=(proposed,_active);
            return warnings.ToArray();
        }
        finally
        {
            if(!_disposed)
                foreach(var (key,binding) in proposed)
                    if(!_active.ContainsKey(key))UnregisterHotKey(Handle,binding.Id);
            _saving=false;
        }
    }
    public void Dispose()
    {
        if(_disposed)return;
        _disposed=true;
        foreach(var binding in _active.Values)UnregisterHotKey(Handle,binding.Id);
        _active.Clear();
        _source.RemoveHook(Receive);
        _source.Dispose();
    }
}
