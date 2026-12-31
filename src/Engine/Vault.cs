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
        try
        {
            var state=ReadState(Data);
            ReconcileRetired(Data);
            return state;
        }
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
        // Pre-1.6.1 accepted URL fragments in the latency field. Fragments
        // were never sent. Ignore just the invalid setting, not the vault.
        var target=state.Settings.TestUrl.Split('#')[0];
        try { Preferences.ValidateTarget(target,"测速地址"); }
        catch(UserError){target=ProductInfo.DefaultTestUrl;}
        return state with {Settings=state.Settings with {Ipv6=true,TestUrl=target}};
    }

    // Keep compatibility with earlier schemas. Missing members receive the record
    // defaults, but an explicit null or ambiguous identity cannot be used safely.
    static void CheckStructure(ClientState state)
    {
        if(state.Engines is {} engines)
        {
            if(engines.Default==null||engines.Installed==null||engines.Profiles==null||engines.Installed.Count>256||engines.Disabled==null||
                engines.Choices==null||engines.Choices.Any(x=>x.Value==null||x.Value.Any(v=>v.Value==null))||
                engines.Installed.Any(p=>p?.Release==null||p.Digest==null||p.Seal==null)||
                engines.Installed.Distinct().Count()!=engines.Installed.Count||
                engines.Profiles.Any(x=>!Guid.TryParseExact(x.Key,"N",out _)||x.Value==null)||
                engines.Profiles.Values.Append(engines.Default).Any(c=>new[]{c.Selected,c.Verified,c.Previous}
                    .Any(p=>p!=null&&!engines.Installed.Contains(p))||c.Selected!=null&&engines.Disabled.Contains(c.Selected.Release.Key)))
                throw new InvalidDataException("内核选择记录不完整。");
            foreach(var p in engines.Installed)
            {
                try{p.Release.Check();}
                catch(Exception e) when(e is ArgumentException or UserError){throw new InvalidDataException("无法识别内核记录。",e);}
            }
        }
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

    // Save already made the last committed settings the backup. Never
    // promote a failed candidate to .bak while undoing its port change.
    internal void RestorePort(ClientState state)
    {
        CheckStructure(state);
        Write(Data,state);
    }

    // A retired backup is never a recovery candidate for a *different*
    // primary. Its suffix binds it to the exact pre-commit ciphertext.
    static string RetiredName(string file)
    {
        using var input=File.OpenRead(file);
        return file+".bak.retired-"+Convert.ToHexString(SHA256.HashData(input));
    }
    internal static string RetireBackup(string file)
    {
        string retired=RetiredName(file);
        File.Move(file+".bak",retired);
        return retired;
    }
    static void ReconcileRetired(string file)
    {
        try
        {
            foreach(var retired in Directory.EnumerateFiles(Path.GetDirectoryName(file)!,Path.GetFileName(file)+".bak.retired-*"))
            {
                if((File.GetAttributes(retired)&FileAttributes.ReparsePoint)!=0)continue;
                var suffix=retired[(file.Length+".bak.retired-".Length)..];
                if(suffix.Length!=64||!suffix.All(Uri.IsHexDigit))continue;
                if(!File.Exists(file+".bak")&&retired==RetiredName(file))File.Move(retired,file+".bak");
                else File.Delete(retired);
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { /* Retry after the next valid load. */ }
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
            // Reserve the backup first, without destroying it. A lock on either
            // file, or a failed atomic replacement, leaves both originals usable.
            string? retired=discardBackup&&File.Exists(file+".bak")?RetireBackup(file):null;
            try
            {
                if(File.Exists(file))File.Replace(temp,file,backup ? file+".bak" : null);
                else File.Move(temp,file);
            }
            catch
            {
                if(retired!=null)File.Move(retired,file+".bak");
                throw;
            }
            if(retired!=null)
                try { File.Delete(retired); }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException) { /* Already committed. */ }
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
