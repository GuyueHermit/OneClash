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
        base.OnStartup(e);
        var args=e.Args;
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
            try { using var show=EventWaitHandle.OpenExisting(key+".show");show.Set(); }
            catch
            {
                if(!args.Contains("--startup")&&!args.Contains("--silent"))
                    MessageBox.Show("另一个 OneClash 正在运行。请从托盘退出原有版本，再打开此版本。","OneClash",
                        MessageBoxButton.OK,MessageBoxImage.Information);
            }
            Shutdown();return;
        }
        try
        {
            if(SynchronizationContext.Current==null)
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher));
            _client=new Client(new Vault(Vault.DefaultDirectory));
            var prefs=_client.Prefs;
            Ui.Palette(prefs.Theme);
            _shell=new MainShell(_client);
            MainWindow=_shell;
            _inbox=new LinkInbox(LinkInbox.Address,request=>Dispatcher.BeginInvoke(()=>_shell.WebImport(request)));
            try{ImportLink.Register(true,true);}
            catch{_client.Log.Add("未能注册网页导入，可在设置中重新启用。","warning");}
            _wake=new(false,EventResetMode.AutoReset,key+".show");
            _wait=ThreadPool.RegisterWaitForSingleObject(_wake,(_,_)=>Dispatcher.BeginInvoke(_shell.BringBack),null,Timeout.Infinite,false);
            DispatcherUnhandledException+=(_,error)=>
            {
                error.Handled=true;
                _shell.Report(error.Exception);
            };
            SessionEnding+=(_,_)=>_shell.EmergencyClose();
            bool? resume=args is ["--updated",var mode]?mode=="resume":null;
            bool silent=link==null&&resume==null&&(args.Contains("--silent")||prefs.Silent);
            if(!silent)_shell.Show();
            await _shell.Initialize(silent,resume);
            if(link!=null)_shell.WebImport(link);
            if(resume!=null)_shell.Notify("已更新到 OneClash "+ProductInfo.Version);
        }
        catch(Exception err)
        {
            MessageBox.Show(Journal.Friendly(err),"OneClash",MessageBoxButton.OK,MessageBoxImage.Warning);
            if(_client!=null)await _client.DisposeAsync();
            Shutdown(1);
        }
    }
    protected override void OnExit(ExitEventArgs e)
    {
        _inbox?.Dispose();
        _wait?.Unregister(null);
        _wake?.Dispose();
        if(_owns) _single?.ReleaseMutex();
        _single?.Dispose();
        base.OnExit(e);
    }
}
