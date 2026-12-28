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
        FolderBundle.Unpack(bundle,root);
        var expected=FolderBundle.Digests(bundle);
        Expect(names.Length==6&&names.All(n=>FolderBundle.Hash(Path.Combine(root,n))==expected[n]),
            "compatibility update unpacks exactly the signed app and five Windows x64 dependencies");
        try{FolderBundle.CheckRuntime(root);throw new Exception("accepted incorrect runtime libraries");}
        catch(UserError){Expect(true,"corrupt Windows components are rejected before loading WPF");}
        try{FolderBundle.Unpack(bundle,root);throw new Exception("overwrote populated staging area");}
        catch(IOException){Expect(true,"updates never reuse an existing extraction directory");}
        foreach(var set in new[] { names.Skip(1),names.Append("extra.exe"),names.Skip(1).Append(names[1]),
            names.Skip(1).Append("../"+names[0]),names.Skip(1).Append("app/"+names[0]) })
        {
            using var invalid=Archive(set);
            var bad=Path.Combine(vault.Root,"malformed");
            try{FolderBundle.Unpack(invalid,bad);throw new Exception("unexpected archive accepted");}
            catch(InvalidDataException) { Expect(!Directory.Exists(bad),"reject missing, duplicate or unexpected package files before writing"); }
        }
        var dest=Path.Combine(root,"first.bin");
        var dest2=Path.Combine(root,"second.bin");
        var stage=dest+".new";
        var stage2=dest2+".new";
        File.WriteAllText(dest,"old");File.WriteAllText(dest2,"old2");
        File.WriteAllText(stage,"new");File.WriteAllText(stage2,"new2");
        try {ClientUpdate.ReplaceAll([(stage,dest),(stage2,dest2)],()=>throw new IOException());}
        catch(IOException){}
        Expect(File.ReadAllText(dest)=="old"&&File.ReadAllText(dest2)=="old2","rollback restores the full set after failed relaunch");
        File.WriteAllText(stage,"new");File.WriteAllText(stage2,"new2");
        using(var held=new FileStream(dest2,FileMode.Open,FileAccess.Read,FileShare.None))
        {
            try{ClientUpdate.ReplaceAll([(stage,dest),(stage2,dest2)],()=>throw new InvalidOperationException("unexpected launch"));}
            catch(IOException){}
            catch(UnauthorizedAccessException){}
        }
        Expect(File.ReadAllText(dest)=="old"&&File.ReadAllText(dest2)=="old2","locked component leaves previous package intact");
        File.WriteAllText(stage,"new");File.WriteAllText(stage2,"new2");
        ClientUpdate.ReplaceAll([(stage,dest),(stage2,dest2)],()=>{});
        Expect(File.ReadAllText(dest)=="new"&&File.ReadAllText(dest2)=="new2"&&!Directory.GetFiles(root,"*.previous").Any(),
            "successful update commits both files and retires backups");
    }
}
