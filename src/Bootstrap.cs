namespace OneClash;

internal static class Bootstrap
{
    [STAThread]
    public static int Main(string[] args)
    {
        if(args is ["--apply-update",var old,var nonce,var mode] && int.TryParse(old,out var pid))
            return ClientUpdate.Apply(pid,nonce,mode).GetAwaiter().GetResult();
        if(args is [var command,var sid] && command is "--tun-service" or "--tun-install" or "--tun-uninstall")
            return TunService.Handle(command,sid);
        // The crash-recovery worker never initializes WPF or the tray.
        if(args is ["--proxy-guard",var owner,var token] && int.TryParse(owner,out var parent))
        {
            try {ProxyLease.Guard(parent,token);return 0;}
            catch {return 21;}
        }
        if(args is ["--check-engine"])
        {
            try {VerifyDistribution().GetAwaiter().GetResult();return 0;}
            catch {return 22;}
        }
        DesktopStartup.Probe=args is ["--check-startup"];
        try
        {
            DesktopStartup.At(LaunchStep.Runtime);
#if ONECLASH_COMPAT
            FolderBundle.CheckRuntime(AppContext.BaseDirectory);
#endif
            DesktopStartup.At(LaunchStep.Wpf);
            return RunDesktop();
        }
        catch(Exception error){return DesktopStartup.Failed(error);}
    }

    // Keep WPF out of the entry point's JIT dependencies so even an early
    // presentation failure can be reported with the native Windows dialog.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static int RunDesktop()
    {
#if ONECLASH_COMPAT
        // Also isolates display driver failures on machines with hybrid graphics.
        System.Windows.Media.RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
#endif
        var app=new App();
        DesktopStartup.At(LaunchStep.Resources);
        app.InitializeComponent();
        return app.Run();
    }

    // Keep the temporary Mihomo working directory independent from the .NET
    // apphost extraction path and from redirected or unavailable %TEMP%.
    internal static string CheckDirectory()=>Path.Combine(Vault.LocalData,"OneClash-check-"+Guid.NewGuid().ToString("N"));
    internal static async Task VerifyDistribution()
    {
        var root=CheckDirectory();
        try
        {
            var vault=new Vault(root);
            var package=new CorePackage(vault);
            var p=new Profile { Title="安装检查", Body="proxies:\n  - {name: Local, type: http, server: 127.0.0.1, port: 1080}" };
            var prefs=new Preferences {Transport=Transport.Local};
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
            await CoreSession.Validate(package,vault,p,prefs,timeout.Token);
            await using var engine=await CoreSession.Start(package,vault,new Journal(),p,prefs,true,timeout.Token);
            if(!engine.Catalog.Nodes.ContainsKey("Local") || !engine.Probe)throw new InvalidDataException();
            if(!CorePackage.License("MihomoLicense").Contains("GENERAL PUBLIC LICENSE") ||
               !CorePackage.License("YamlLicense").Contains("Permission is hereby granted") ||
               !CorePackage.License("Runtime").Contains(".NET Foundation"))
                throw new InvalidDataException();
        }
        finally
        {
            CleanupTemp(root);
        }
    }

    internal static void CleanupTemp(string path)
    {
        var root=Path.GetFullPath(path);
        string leaf=Path.GetFileName(root);
        if(!Regex.IsMatch(leaf,@"\AOneClash-(test|check)-[0-9a-f]{32}\z"))throw new ArgumentException("Unexpected temporary path.");
        var allowed=leaf.StartsWith("OneClash-test-",StringComparison.Ordinal)?Path.GetTempPath():Vault.LocalData;
        if(!string.Equals(Path.GetDirectoryName(root),Path.TrimEndingDirectorySeparator(allowed),StringComparison.OrdinalIgnoreCase) ||
           (Directory.Exists(root)&&File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)))
            throw new ArgumentException("Unexpected temporary path.");
        // Windows may keep an image section mapped briefly after a process has exited.
        for(int retry=0;Directory.Exists(root);retry++)
        {
            try { Directory.Delete(root,true);return; }
            catch(Exception ex) when (retry<15 && ex is UnauthorizedAccessException or IOException) {Thread.Sleep(70+retry*25);}
        }
    }
}
