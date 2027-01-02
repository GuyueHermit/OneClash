using System.Security.Principal;

namespace OneClash.Engine;

// The installer runs these checks out of its staging folder. It never receives
// a destination chosen by another process, and cannot terminate a running app.
internal static class SetupGate
{
    internal const string SetupLock=@"Local\OneClash.Setup.v1";
    internal static string DesktopLock=>@"Local\OneClash."+WindowsIdentity.GetCurrent().User?.Value;
    internal static string InstalledPath=>Path.Combine(Vault.LocalData,"Programs","OneClash","app","OneClash.exe");
    internal static bool SetupRunning
    {
        get
        {
            if(!Mutex.TryOpenExisting(SetupLock,out var gate))return false;
            gate.Dispose();
            return true;
        }
    }

    internal static bool DesktopIdle(string key)
    {
        if(!Mutex.TryOpenExisting(key,out var desktop))return true;
        using(desktop)
        {
            try {if(!desktop.WaitOne(0))return false;}
            catch(AbandonedMutexException) { }
            desktop.ReleaseMutex();
            return true;
        }
    }

    internal static bool? StartupMode(string? entry)
    {
        if(string.IsNullOrWhiteSpace(entry))return null;
        var match=Regex.Match(entry.Trim(),@"\A""(?<app>[^""]+\.exe)"" --startup(?<silent> --silent)?\z",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        // Do not create an opt-in when the Run value was absent or customized.
        if(!match.Success||!Path.IsPathFullyQualified(match.Groups["app"].Value))return null;
        var name=Path.GetFileName(match.Groups["app"].Value);
        if(!Regex.IsMatch(name,@"\AOneClash(?:-\d+\.\d+\.\d+-win-(?:x64|arm64)(?:-standalone)?)?(?: \(\d+\))?\.exe\z",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))return null;
        return match.Groups["silent"].Success;
    }

    internal static async Task<int> Run(string[] args)
    {
        try
        {
            if(args is ["--setup-verify"])
            {
                using var worker=TunService.OpenWorker();
                using var rsa=System.Security.Cryptography.RSA.Create();
                rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(ClientUpdate.PublicKey()),out _);
                await Bootstrap.VerifyDistribution();
                return 0;
            }
            if(args is ["--setup-idle"])return DesktopIdle(DesktopLock)?0:30;
            if(args is ["--setup-update",var file,"--apply-update",var value,var nonce,var mode]&&
               int.TryParse(value,out int pid))return await Handoff(file,pid,nonce,mode);
            if(!string.Equals(Environment.ProcessPath,InstalledPath,StringComparison.OrdinalIgnoreCase)||!SetupRunning)return 23;
            if(args is ["--setup-register"])
            {
                if(StartupMode(WindowsIntegration.RegisteredStartup) is bool silent)
                    WindowsIntegration.SetStartup(true,silent);
                ImportLink.Register(true,true);
                return 0;
            }
            if(args is ["--setup-has-tun"])return TunService.Installed?0:1;
            if(args is ["--setup-upgrade-tun"])
            {
                if(!TunService.InspectHost().UpgradeWithApp)return 0;
                if(!DesktopIdle(DesktopLock))return 30;
                try{await TunService.Manage(false,upgradeOnly:true);}
                catch(System.ComponentModel.Win32Exception e) when(e.NativeErrorCode==1223){return 26;}
                return 0;
            }
            if(args is ["--setup-remove-tun"]&&TunService.Installed)
            {
                await TunService.Manage(true);
                return 0;
            }
        }
        catch {return 25;}
        return 23;
    }

    internal static bool ValidRequest(int pid,string nonce,string mode)=>
        pid>0&&pid!=Environment.ProcessId&&Guid.TryParseExact(nonce,"N",out _)&&mode is "resume" or "show";

    // Legacy updaters have fixed names for EXE and ZIP assets. Both now carry
    // exactly the same offline setup. A ZIP update must also match its signed
    // archive, not just an executable on disk after extraction.
    internal static async Task VerifyInstaller(string installer,string nonce)
    {
        if(!Path.IsPathFullyQualified(installer)||File.GetAttributes(installer).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException();
        string folder=Path.GetDirectoryName(installer)!;
        bool zip=Path.GetFileName(installer)==FolderBundle.MainName&&Path.GetFileName(folder)=="ready-"+nonce;
        string source=zip?Path.GetDirectoryName(folder)!:folder;
        var manifest=Path.Combine(source,ClientUpdate.Manifest);
        if(new FileInfo(manifest).Length>ClientUpdate.Limit)throw new InvalidDataException();
        byte[] envelope=await File.ReadAllBytesAsync(manifest);
        var rid=ProductInfo.Rid;
        var variant=zip?rid+"-compat":Path.GetFileName(installer) switch
        {
            var n when n==$"OneClash-{ProductInfo.Version}-{rid}-standalone.exe"=>rid+"-standalone",
            var n when n==$"OneClash-{ProductInfo.Version}-{rid}.exe"=>rid,
            _=>ClientUpdate.Variant
        };
        var release=ClientUpdate.Parse(envelope,null,variant);
        if(release.Version!=ProductInfo.Version||(!zip&&Path.GetFileName(installer)!=release.Asset.Name))
            throw new InvalidDataException();
        await using var download=File.OpenRead(Path.Combine(source,release.Asset.Name));
        await ClientUpdate.Verify(download,release.Asset,CancellationToken.None);
        if(zip)
        {
            var files=FolderBundle.Digests(download);
            if(FolderBundle.Hash(installer)!=files[FolderBundle.MainName])throw new InvalidDataException();
            FolderBundle.CheckRuntime(folder);
        }
    }

    static async Task<int> Handoff(string file,int pid,string nonce,string mode)
    {
        if(!ValidRequest(pid,nonce,mode)||!SetupRunning)return 23;
        using var ready=EventWaitHandle.OpenExisting(ClientUpdate.Prefix+nonce);
        using var approval=EventWaitHandle.OpenExisting(ClientUpdate.Prefix+nonce+".apply");
        using var parent=Process.GetProcessById(pid);
        using var self=Process.GetCurrentProcess();
        if(parent.SessionId!=self.SessionId)return 23;
        var path=parent.MainModule!.FileName;
        var old=FileVersionInfo.GetVersionInfo(path);
        if(old.ProductName!="OneClash"||old.CompanyName!="OneClash"||old.OriginalFilename!="OneClash.dll"||
           !Version.TryParse(old.FileVersion,out var version)||version>=new Version(ProductInfo.Version)||
           !Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase)||
           Path.GetFileName(path).Equals("OneClash.Tunnel.exe",StringComparison.OrdinalIgnoreCase)||
           File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))return 23;
        await VerifyInstaller(file,nonce);
        if(parent.HasExited)return 23;
        ready.Set();
        if(!approval.WaitOne(5000)||!parent.WaitForExit(45000))return 24;
        return mode=="resume"?10:0;
    }
}
