using System.IO.Compression;
using System.Security.Cryptography;

namespace OneClash.Engine;

// The .NET host normally extracts WPF native libraries under %TEMP% before
// Main. In this distribution the SDK publishes them beside the executable.
// Only the GUI depends on these files. TUN and proxy workers remain one EXE.
internal static class FolderBundle
{
    internal const string MainName="OneClash.exe";
    internal const string Description="OneClash · Windows 兼容版";
#if ONECLASH_COMPAT
    internal static bool Enabled=>true;
#else
    internal static bool Enabled=>false;
#endif
    // Microsoft.WindowsDesktop.App.Runtime 10.0.16, pinned alongside the SDK.
    internal static IReadOnlyDictionary<string,string> NativeFiles {get;}=new Dictionary<string,string>(StringComparer.Ordinal)
    {
#if ONECLASH_ARM64
        ["PenImc_cor3.dll"]="CDEC5C867570C62975529FC6FB9EC5A769B9529D200AEB6CDD4ADC6BBED81E1A",
        ["PresentationNative_cor3.dll"]="D78C11485BC1F868564E3E70880ABBF13414ECB0A796CEED5119DE80A3D9D34D",
        ["vcruntime140_cor3.dll"]="D8A8513921544569837E400D37CC71302819967AE6DEFA932266A7ECB41DBAF9",
        ["wpfgfx_cor3.dll"]="9389F757E9B4ADA3A96FF186943E9F3ADA1AEDFE7433CF252FFE75C48D32D523",
#else
        ["D3DCompiler_47_cor3.dll"]="A05F99734F7C4822FEFC12B367AF21FD0976ED6608752FB1E1E80B6ECE7ECBBB",
        ["PenImc_cor3.dll"]="9C04983E0A31CCFFB3A331E21B99B02067C88AE0E7ADEE8D814D48804E1059C7",
        ["PresentationNative_cor3.dll"]="0EE58932EFBE967AA303F344295242AC0DF86AC160FF7511E236FF7BCA3AF75A",
        ["vcruntime140_cor3.dll"]="D5E4D9A3E835FA679450145D6A7D94E36573A509317111904D9B3712C30D9066",
        ["wpfgfx_cor3.dll"]="2DF695DA6DBC67E4C1EDCD61755401289821F8C53814F3C0B9BEB381229AF12C",
#endif
    };

    internal static string Hash(string path)
    {
        if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
        using var file=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }
    internal static void CheckRuntime(string folder)
    {
        foreach(var (name,expected) in NativeFiles)
        {
            string path=Path.Combine(folder,name);
            if(!File.Exists(path)||Hash(path)!=expected)
                throw new UserError($"缺少组件或文件不匹配（{name}）。请将兼容版 ZIP 全部解压到新文件夹，再打开其中的 OneClash.exe。");
        }
    }

    // Call only after checking the signed download, using the same open stream.
    // The archive never supplies a destination path. All entries are mandatory.
    static ZipArchiveEntry[] Entries(ZipArchive archive)
    {
        var names=NativeFiles.Keys.Append(MainName).ToArray();
        if(archive.Entries.Count!=names.Length)throw new InvalidDataException();
        return names.Select(name=>
        {
            var entry=archive.GetEntry(name);
            long cap=name==MainName?300L<<20:24L<<20;
            if(entry==null||entry.FullName!=name||entry.Length<=0||entry.Length>cap)
                throw new InvalidDataException();
            return entry;
        }).ToArray();
    }
    internal static void Unpack(Stream verified,string folder)
    {
        verified.Position=0;
        using var archive=new ZipArchive(verified,ZipArchiveMode.Read,true);
        var entries=Entries(archive);
        if(Path.Exists(folder))throw new IOException();
        Directory.CreateDirectory(folder);
        if(File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
        foreach(var entry in entries)
        {
            using var src=entry.Open();
            using var dest=new FileStream(Path.Combine(folder,entry.Name),FileMode.CreateNew,FileAccess.Write,FileShare.None);
            src.CopyTo(dest);
            if(dest.Length!=entry.Length)throw new InvalidDataException();
        }
    }
    internal static IReadOnlyDictionary<string,string> Digests(Stream verified)
    {
        verified.Position=0;
        using var archive=new ZipArchive(verified,ZipArchiveMode.Read,true);
        return Entries(archive).ToDictionary(x=>x.Name,x=>{
            using var stream=x.Open();
            return Convert.ToHexString(SHA256.HashData(stream));
        });
    }
}
