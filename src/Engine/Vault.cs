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
        Recovered=false;
        try { return ReadState(Data); }
        catch(Exception original) when (original is FileNotFoundException || Damaged(original))
        {
            // A sharing violation, access failure or transient I/O error is not evidence of
            // corruption. Never switch to an older profile just because a file is locked.
            ClientState backup;
            try { backup=ReadState(Data+".bak"); }
            catch(FileNotFoundException) when(original is FileNotFoundException){return new();}
            catch(Exception e) when (e is FileNotFoundException || Damaged(e))
            {
                throw new UserError("配置无法读取或解密。请使用保存配置时的 Windows 账号启动 OneClash。原始文件已保留。",original);
            }
            catch(Exception e) when (e is IOException or UnauthorizedAccessException){throw Unavailable(e);}
            try
            {
                if(original is not FileNotFoundException)
                    File.Move(Data,Data+".failed-"+DateTime.UtcNow.Ticks);
                // Retain the working backup until a new primary has been durably written.
                Write(Data,backup);
                Recovered=true;
                return backup;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){throw Unavailable(e);}
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){throw Unavailable(e);}
    }

    static UserError Unavailable(Exception e)=>new("配置暂时无法读写。请确认文件未被占用，并检查磁盘空间和访问权限。",e);
    static bool Damaged(Exception e)=>e is InvalidDataException or EndOfStreamException or CryptographicException or JsonException;

    static ClientState ReadState(string path)
    {
        var state=Read<ClientState>(path);
        CheckStructure(state);
        return state with {Settings=state.Settings with {Ipv6=true}};
    }

    // Keep compatibility with earlier schemas. Missing members receive the record
    // defaults, but an explicit null or ambiguous identity cannot be used safely.
    static void CheckStructure(ClientState state)
    {
        if(state.Settings is not {Bypass:not null,LanUser:not null,LanPassword:not null,DnsServers:not null,
            TunStack:not null,TestUrl:not null,Level:not null} || state.Shortcuts==null || state.Profiles==null ||
            state.Upgrade is {Version:null} or {Digest:null})
            throw new InvalidDataException("设置内容不完整。");
        var ids=new HashSet<string>(StringComparer.Ordinal);
        foreach(var p in state.Profiles)
        {
            if(p==null || string.IsNullOrEmpty(p.Id) || !ids.Add(p.Id) || p.Title==null || p.Body==null ||
                p.Url==null || p.Previous==null || p.Quota==null || p.UserAgent==null || p.ETag==null ||
                p.Error==null || p.Selection==null || p.Selection.Values.Any(v=>v==null) ||
                p.Stars==null || p.Stars.Any(v=>v==null) || p.Overrides==null ||
                p.Overrides.Any(r=>r is not {Type:not null,Match:not null,Target:not null}))
                throw new InvalidDataException("订阅内容不完整或编号重复。");
        }
    }

    public void Save(ClientState state,bool dropBackup=false)
    {
        CheckStructure(state);
        try { Write(Data,state,!dropBackup,dropBackup); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){throw Unavailable(e);}
    }

    public static void Write<T>(string file,T obj,bool backup=false)=>Write(file,obj,backup,false);

    static void Write<T>(string file,T obj,bool backup,bool discardBackup)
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
            // A locked old backup must fail the deletion before committing the new
            // primary, so a failed delete cannot silently diverge from the UI state.
            if(discardBackup) File.Delete(file+".bak");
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
