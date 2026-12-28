namespace OneClash;

internal static partial class Bootstrap
{
    [STAThread]
    public static int Main(string[] args)
    {
        if(args is [var action,..] && action.StartsWith("--setup-",StringComparison.Ordinal))
            return SetupGate.Run(args).GetAwaiter().GetResult();
        if(args is ["--check-feed",var manifest])
        {
            try
            {
                if(new FileInfo(manifest).Length>ClientUpdate.Limit)return 25;
                return ClientUpdate.Parse(File.ReadAllBytes(manifest)).Version==ProductInfo.Version?0:23;
            }
            catch {return 25;}
        }
        if(args is [var command,..] && command.StartsWith("--tun-",StringComparison.Ordinal))return 2;
        if(args is ["--check-worker"])
        {
            try {using var worker=TunService.OpenWorker();return 0;}
            catch {return 26;}
        }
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
            if(!DesktopStartup.Probe&&SetupGate.SetupRunning)
            {
                if(!args.Contains("--startup")&&!args.Contains("--silent"))
                    DesktopStartup.Installing();
                return 30;
            }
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
        // Avoid WPF driver-dependent startup failures on hybrid-GPU laptops.
        System.Windows.Media.RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
        var app=new App();
        DesktopStartup.At(LaunchStep.Resources);
        app.InitializeComponent();
        return app.Run();
    }
}
