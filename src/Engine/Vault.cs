using System.Security.Cryptography;
using System.IO.Compression;

namespace OneClash.Engine;

internal sealed class Vault
{
    public static string LocalData
    {
        get
        {
            string parent=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if(!Path.IsPathFullyQualified(parent))throw new UserError("无法定位 Windows 当前用户的本地应用数据目录。");
            return parent;
        }
    }
    public static string DefaultDirectory => Path.Combine(LocalData, "OneClash");
    public string Root { get; }
    public string Data { get; }
    public string CrashRecord => Path.Combine(Root, "proxy-restore.dat");
    public string EngineFolder => Path.Combine(Root, "engine");
    public bool Recovered { get; private set; }

    public Vault(string root)
    {
        Root=Path.GetFullPath(root);
        Directory.CreateDirectory(Root);
        Data=Path.Combine(Root,"profiles.dat");
        Directory.CreateDirectory(EngineFolder);
    }

#if !ONECLASH_TUNNEL
    public ClientState Load()
    {
        if (!File.Exists(Data) && !File.Exists(Data+".bak")) return new();
        try { return Read<ClientState>(Data); }
        catch(Exception e)
        {
            try
            {
                var backup=Read<ClientState>(Data+".bak");
                if (File.Exists(Data)) File.Move(Data,Data+".failed-"+DateTime.UtcNow.Ticks);
                Recovered=true;
                return backup;
            }
            catch { throw new UserError("无法解密本机数据。请使用保存配置时的 Windows 账号启动 OneClash。原始文件已保留。", e); }
        }
    }

    public void Save(ClientState state, bool dropBackup=false)
    {
        Write(Data,state,true);
        if(dropBackup && File.Exists(Data+".bak")) File.Delete(Data+".bak");
    }

    public static void Write<T>(string file,T obj,bool backup=false)
    {
        using var packed=new MemoryStream();
        using(var gzip=new GZipStream(packed,CompressionLevel.Fastest,true))
            JsonSerializer.Serialize(gzip,obj);
        var bytes=ProtectedData.Protect(packed.ToArray(),"OneClash.storage.v1"u8.ToArray(),DataProtectionScope.CurrentUser);
        string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var fs=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                fs.Write(bytes);
                fs.Flush(true);
            }
            if(File.Exists(file)) File.Replace(temp,file,backup ? file+".bak" : null);
            else File.Move(temp,file);
        }
        finally { if(File.Exists(temp)) File.Delete(temp); }
    }

    public static T Read<T>(string file)
    {
        using var data=new MemoryStream(ProtectedData.Unprotect(File.ReadAllBytes(file),"OneClash.storage.v1"u8.ToArray(),DataProtectionScope.CurrentUser));
        using var gzip=new GZipStream(data,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<T>(gzip) ?? throw new InvalidDataException("保存文件无效。");
    }
#endif
}
