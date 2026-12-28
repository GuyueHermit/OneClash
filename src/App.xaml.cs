using OneClash.UI;
using System.Security.Principal;

namespace OneClash;

public partial class App : Application
{
    Mutex? _single;
    EventWaitHandle? _wake;
    RegisteredWaitHandle? _wait;
    MainShell? _shell;
    Client? _client;
    LinkInbox? _inbox;
    bool _owns;

    protected override async void OnStartup(StartupEventArgs e)
    {
        try
        {
            base.OnStartup(e);
            if(SynchronizationContext.Current==null)
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher));
            if(DesktopStartup.Probe)
            {
                await ProbeWindow();
                Shutdown(0);
                return;
            }
            await Launch(e.Args);
        }
        catch(Exception error)
        {
            int code=DesktopStartup.Failed(error);
            try{_shell?.EmergencyClose();}catch{}
            try{if(_client!=null)await _client.DisposeAsync();}catch{}
            Shutdown(code);
        }
    }

    async Task Launch(string[] args)
    {
        DesktopStartup.At(LaunchStep.Instance);
        ImportLink? link=null;
        if(args.FirstOrDefault()=="--uri")
        {
            try{link=ImportLink.Parse(args.Length==2?args[1]:"");}
            catch{MessageBox.Show("导入链接无效，请从订阅页重新复制。","OneClash",MessageBoxButton.OK,MessageBoxImage.Warning);Shutdown(2);return;}
        }
        string key=@"Local\OneClash."+WindowsIdentity.GetCurrent().User?.Value;
        try
        {
            _single=new Mutex(false,key);
            _owns=_single.WaitOne(0);
        }
        catch(AbandonedMutexException){ _owns=true; }
        catch(UnauthorizedAccessException){_owns=false;}
        if(!_owns)
        {
            if(link!=null)
            {
                if(!await LinkInbox.Send(LinkInbox.Address,args[1]))
                    MessageBox.Show("当前版本未能接收订阅，请复制链接后在「订阅管理」中添加。","OneClash",MessageBoxButton.OK,MessageBoxImage.Information);
                Shutdown();return;
            }
            if(!args.Contains("--silent")&&!args.Contains("--startup"))
            {
                if(!await WakeExisting(key))
                    MessageBox.Show("已检测到另一个 OneClash，暂时无法唤起窗口。请检查任务栏托盘中的 OneClash。","OneClash",
                        MessageBoxButton.OK,MessageBoxImage.Information);
            }
            Shutdown();return;
        }

        DesktopStartup.At(LaunchStep.Profile,true);
        _client=new Client(new Vault(Vault.DefaultDirectory));
        var prefs=_client.Prefs;
        DesktopStartup.At(LaunchStep.Window);
        Ui.Palette(prefs.Theme);
        _shell=new MainShell(_client);
        MainWindow=_shell;
        DesktopStartup.At(LaunchStep.Activation);
        try
        {
            _wake=new(false,EventResetMode.AutoReset,key+".show");
            _wait=ThreadPool.RegisterWaitForSingleObject(_wake,(_,_)=>Dispatcher.BeginInvoke(_shell.BringBack),null,Timeout.Infinite,false);
        }
        catch(Exception error) when(error is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            _client.Log.Add("未能注册窗口唤醒事件，本次将显示主窗口。","warning");
        }
        DispatcherUnhandledException+=(_,error)=>
        {
            error.Handled=true;
            _shell.Report(error.Exception);
        };
        SessionEnding+=(_,_)=>_shell.EmergencyClose();
        bool? resume=args is ["--updated",var mode]?mode=="resume":null;
        bool silent=DesktopStartup.StartHidden(args,prefs.Silent,_shell.TrayReady&&_wait!=null);
        DesktopStartup.At(LaunchStep.Show);
        if(!silent)_shell.Show();

        // Protocol registration must never delay the first visible frame.
        _inbox=new LinkInbox(LinkInbox.Address,request=>Dispatcher.BeginInvoke(()=>_shell.WebImport(request)));
        await Dispatcher.Yield(DispatcherPriority.Loaded);
        try{ImportLink.Register(true,true);}
        catch{_client.Log.Add("未能注册网页导入，可在设置中重新启用。","warning");}
        await _shell.Initialize(silent,resume);
        DesktopStartup.At(silent?LaunchStep.Background:LaunchStep.Ready,true);
        if(link!=null)_shell.WebImport(link);
        if(resume!=null)_shell.Notify("已更新到 OneClash "+ProductInfo.Version);
    }

    // A second double click can arrive before the first launch has created
    // its show event. Allow a short first-launch window without blocking WPF.
    static async Task<bool> WakeExisting(string key)
    {
        for(int attempt=0;attempt<20;attempt++)
        {
            try
            {
                if(EventWaitHandle.TryOpenExisting(key+".show",out var show))
                {
                    using(show)return show.Set();
                }
            }
            catch(UnauthorizedAccessException){return false;}
            catch(IOException){return false;}
            await Task.Delay(125);
        }
        return false;
    }

    sealed class NoProxy : IProxyBackend
    {
        public ProxyValues Read()=>throw new InvalidOperationException();
        public void Set(ProxyValues value)=>throw new InvalidOperationException();
    }

    // This is the real published WinExe and WPF resource path. Do not contact
    // another instance, load existing profiles, register links or touch WinINet.
    async Task ProbeWindow()
    {
        string root=Bootstrap.CheckDirectory();
        try
        {
            await using var client=new Client(new Vault(root),new NoProxy());
            Ui.Palette(client.Prefs.Theme);
            var shell=new MainShell(client)
            {
                ShowInTaskbar=false,ShowActivated=false,Opacity=0,
                WindowStartupLocation=WindowStartupLocation.Manual,Left=-32000,Top=-32000
            };
            try
            {
                shell.Show();
                await shell.Initialize(false,false);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                shell.UpdateLayout();
                if(!shell.IsLoaded||!shell.IsVisible||shell.ActualWidth<=0||shell.ActualHeight<=0||
                    new System.Windows.Interop.WindowInteropHelper(shell).Handle==IntPtr.Zero||
                    shell.SetupTray().Icon==null||shell.Icon==null)
                    throw new InvalidDataException();
                const int width=256,height=160;
                var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(width,height,
                    96*width/shell.Root.ActualWidth,96*height/shell.Root.ActualHeight,PixelFormats.Pbgra32);
                bitmap.Render(shell.Root);
                var pixels=new int[width*height];
                bitmap.CopyPixels(pixels,width*4,0);
                if(pixels.Distinct().Take(48).Count()<48)throw new InvalidDataException();
            }
            finally{shell.EmergencyClose();shell.Close();}
        }
        finally{Bootstrap.CleanupTemp(root);}
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _inbox?.Dispose();
        _wait?.Unregister(null);
        _wake?.Dispose();
        if(_owns)_single?.ReleaseMutex();
        _single?.Dispose();
        base.OnExit(e);
    }
}
