namespace OneClash;

internal static partial class Bootstrap
{
    public static int Main(string[] args)
    {
        if(args is [var operation,var approved,var key]&&operation is
            "--tun-stage" or "--tun-remove" or "--direct-stage" or "--direct-remove")
            return TunService.Maintain(operation,approved,key);
        if(args is [var command,var sid] && command is "--tun-service" or "--tun-install" or "--tun-uninstall" or "--tun-upgrade")
            return TunService.Handle(command,sid);
        if(args is ["--recover-dns"])
        {
            using var identity=System.Security.Principal.WindowsIdentity.GetCurrent();
            return identity.User is {} owner?TunService.Handle("--tun-dns-recover",owner.Value):43;
        }
        if(args is ["--check-engine"])
        {
            try {VerifyDistribution().GetAwaiter().GetResult();return 0;}
            catch {return 22;}
        }
        return 2;
    }
}
