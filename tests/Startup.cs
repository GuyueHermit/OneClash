using System.IO;
using System.IO.Compression;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static void CheckDesktop(Vault vault)
    {
        Expect(!DesktopStartup.StartHidden([],true,true)&&!DesktopStartup.StartHidden([],false,true),
            "double-click always requests the main window");
        Expect(DesktopStartup.StartHidden(["--startup"],true,true)&&DesktopStartup.StartHidden(["--silent"],false,true)&&
            !DesktopStartup.StartHidden(["--startup"],false,true),"logon and explicit silent switches stay supported");
        Expect(!DesktopStartup.StartHidden(["--startup","--silent"],true,false)&&
            !DesktopStartup.StartHidden(["--updated","show"],true,true)&&!DesktopStartup.StartHidden(["--uri","url"],true,true),
            "no hidden desktop when the tray or activation path is unavailable");
        var record=DesktopStartup.Record(LaunchStep.Profile,new UserError("sensitive",
            new IOException(@"C:\Users\private\https://example.invalid/password")));
        Expect(record.Contains("IOException/0x")&&!record.Contains("sensitive")&&!record.Contains("private")&&!record.Contains("example"),
            "startup record omits exception text, paths and addresses");
        var tmp=Bootstrap.CheckDirectory();
        Expect(Path.GetDirectoryName(tmp)==Vault.LocalData&&tmp.StartsWith(Path.Combine(Vault.LocalData,"OneClash-check-")),
            "engine test paths do not inherit unsuitable TEMP");
        try {Bootstrap.CleanupTemp(Path.Combine(vault.Root,Path.GetFileName(tmp)));throw new Exception("accepted wrong scratch root");}
        catch(ArgumentException){Expect(true,"cleanup rejects unexpected parents");}

        var names=FolderBundle.NativeFiles.Keys.Append(FolderBundle.MainName).ToArray();
        static MemoryStream Archive(IEnumerable<string> paths)
        {
            var bytes=new MemoryStream();
            using(var zip=new ZipArchive(bytes,ZipArchiveMode.Create,true))
                foreach(var item in paths)
                {
                    var entry=zip.CreateEntry(item);
                    using var stream=entry.Open();
                    stream.Write("fixture"u8);
                }
            return bytes;
        }
        var root=Path.Combine(vault.Root,"compat");
        using var bundle=Archive(names);
        bundle.Position=0;System.IO.Compression.ZipFile.ExtractToDirectory(bundle,root);
        var expected=FolderBundle.Digests(bundle);
        Expect(names.Length==6&&names.All(n=>FolderBundle.Hash(Path.Combine(root,n))==expected[n]),
            "legacy compatibility update binds the installer and five Windows x64 dependencies");
        try{FolderBundle.CheckRuntime(root);throw new Exception("accepted incorrect runtime libraries");}
        catch(UserError){Expect(true,"corrupt Windows components are rejected before loading WPF");}
        foreach(var set in new[] { names.Skip(1),names.Append("extra.exe"),names.Skip(1).Append(names[1]),
            names.Skip(1).Append("../"+names[0]),names.Skip(1).Append("app/"+names[0]) })
        {
            using var invalid=Archive(set);
            var bad=Path.Combine(vault.Root,"malformed");
            try{FolderBundle.Digests(invalid);throw new Exception("unexpected archive accepted");}
            catch(InvalidDataException) { Expect(!Directory.Exists(bad),"reject missing, duplicate or unexpected package files before writing"); }
        }
        Expect(SetupGate.StartupMode(@"""C:\Downloads\OneClash-1.2.3-win-x64-standalone.exe"" --startup --silent")==true&&
            SetupGate.StartupMode(@"""C:\Program Files\OneClash.exe"" --startup")==false&&
            SetupGate.StartupMode(@"""C:\下载\OneClash-1.2.4-win-arm64-standalone (1).exe"" --startup")==false,
            "migrate legacy startup opt-in and preserve silent startup after a move");
        Expect(SetupGate.StartupMode(null)==null&&SetupGate.StartupMode(@"""C:\work\different.exe"" --startup")==null&&
            SetupGate.StartupMode(@"""C:\work\OneClash.exe"" --startup --more")==null,
            "never enable autostart or overwrite a custom command during installation");
        var id=Guid.NewGuid().ToString("N");
        Expect(SetupGate.ValidRequest(Environment.ProcessId+1,id,"resume")&&SetupGate.ValidRequest(Environment.ProcessId+1,id,"show")&&
            !SetupGate.ValidRequest(Environment.ProcessId,id,"resume")&&!SetupGate.ValidRequest(-1,id,"resume")&&
            !SetupGate.ValidRequest(Environment.ProcessId+1,id,"other")&&!SetupGate.ValidRequest(Environment.ProcessId+1,"../x","show"),
            "legacy and installed update handshakes require a parent, nonce and exact mode");
        var desktop=@"Local\OneClash.Test."+id;
        Expect(SetupGate.DesktopIdle(desktop),"fresh installation can proceed");
        using(var instance=new Mutex(true,desktop))
        {
            try{Expect(!Task.Run(()=>SetupGate.DesktopIdle(desktop)).GetAwaiter().GetResult(),"manual setup refuses to replace running desktop");}
            finally{instance.ReleaseMutex();}
        }
        Expect(SetupGate.DesktopIdle(desktop),"desktop exit allows setup to resume");
        Expect(!SetupGate.InstalledPath.StartsWith(Vault.DefaultDirectory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&
            Path.GetFileName(SetupGate.InstalledPath)=="OneClash.exe","uninstall target excludes subscription data");
    }
}
