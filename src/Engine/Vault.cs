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
    // Supplied by the embedding host in memory only. This is never a setting
    // the subscription, a portable backup or an extension can provide.
    internal System.Security.Cryptography.X509Certificates.X509Certificate2? SessionAuthority {get;init;}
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
            catch(FileNotFoundException) when(original is FileNotFoundException){return new(){MihomoFormat=ClientState.CurrentFormat};}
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

    static byte[] ReadOriginal(string path)
    {
        if((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)throw new IOException();
        return File.ReadAllBytes(path);
    }

    static ClientState ReadState(string path)
    {
        var original=ReadOriginal(path);
        var state=Decode<ClientState>(original);
        if(state.MihomoFormat is not (0 or ClientState.CurrentFormat))
            throw new UserError("配置由其他版本写入。请用对应版本打开，原文件已保留。");
        if(state.MihomoFormat==0||state.Upgrade!=null||state.Engines is {LegacyReview:true} or {Retired.Count:>0})
        {
            CheckStructure(state,true);
            state=Migrate(state);
            CheckStructure(state);
            Preserve(path,original);
            if(!path.EndsWith(".bak",StringComparison.Ordinal))
            {
                if(!original.AsSpan().SequenceEqual(ReadOriginal(path)))throw new IOException();
                Write(path,state);
            }
        }
        else CheckStructure(state);
        // Pre-1.6.1 accepted URL fragments in the latency field. Fragments
        // were never sent. Ignore just the invalid setting, not the vault.
        var target=state.Settings.TestUrl.Split('#')[0];
        try { Preferences.ValidateTarget(target,"测速地址"); }
        catch(UserError){target=ProductInfo.DefaultTestUrl;}
        // A restored old opt-out cannot enable the affected factory/service image.
        bool real=state.Settings.TunRealDns||!TunSafety.CanTestFakeIp(state.Engines?.Tunnel.Artifact??MihomoLock.Factory);
        // Before 2.0.4 the node page opened as a compact list. States written
        // before the explicit choice flag existed should now open with the
        // full-width group cards and multi-column member subcards.
        if(!state.NodeCardsChosen)state=state with {NodeCards=true};
        return state with {Settings=state.Settings with {Ipv6=true,TestUrl=target,TunRealDns=real}};
    }

    // Back up the actual bytes decoded, including fields unknown to this host.
    // A failed copy must never leave a truncated file under the final digest.
    static void Preserve(string path,byte[] bytes)
    {
        var backup=path+".before-mihomo-"+Convert.ToHexStringLower(SHA256.HashData(bytes));
        if(!File.Exists(backup))
        {
            var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            bool created=false;
            try
            {
                using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    created=true;
                    file.Write(bytes);
                    file.Flush(true);
                }
                try{File.Move(temp,backup);created=false;}
                catch(IOException)when(File.Exists(backup)){/* Verify the winning copy below. */}
            }
            finally{if(created)File.Delete(temp);}
        }
        if(!ReadOriginal(backup).AsSpan().SequenceEqual(bytes))throw new IOException();
    }

    static ClientState Migrate(ClientState state)
    {
        var e=state.Engines??new();
        var factory=MihomoLock.Factory;
        bool oldUpgrade=state.Upgrade!=null&&(state.Upgrade.Version!=factory.Release.Tag||
            !factory.Digest.Equals(state.Upgrade.Digest,StringComparison.OrdinalIgnoreCase));
        // Old development receipts don't carry an upstream asset id. Neither
        // their paths nor linked endpoints are used by any v2 session.
        static bool Removed(EnginePackage? package)=>package!=null&&package.Release is not {Id:"mihomo",AssetId:>0};
        static EngineChoice Clean(EngineChoice c,bool reset=false)=>
            reset||Removed(c.Selected)||Removed(c.Verified)||Removed(c.Previous)
            ?new(){RequiresConfirmation=true}:c;
        bool endpoint=e.Retired?.TryGetValue("Endpoint",out var link)==true&&link.ValueKind!=JsonValueKind.Null;
        bool disabled=e.Retired?.TryGetValue("Disabled",out var old)==true&&old.ValueKind==JsonValueKind.Array&&old.GetArrayLength()>0;
        e=e with{Installed=e.Installed.Where(p=>!Removed(p)).ToList(),
            Default=Clean(e.Default,oldUpgrade||e.LegacyReview||endpoint||disabled),
            Tunnel=Clean(e.Tunnel),Profiles=e.Profiles.ToDictionary(p=>p.Key,p=>Clean(p.Value)),
            Retired=null,LegacyReview=false};
        return state with{MihomoFormat=ClientState.CurrentFormat,Upgrade=null,
            Engines=state.Engines==null&&!e.NeedsReview?null:e,
            Settings=e.NeedsReview?state.Settings with{AutoConnect=false}:state.Settings};
    }

    // Keep compatibility with earlier schemas. Missing members receive the record
    // defaults, but an explicit null or ambiguous identity cannot be used safely.
    static void CheckStructure(ClientState state,bool legacy=false)
    {
        if(state.Engines is {} engines)
        {
            if(engines.Default==null||engines.Installed==null||engines.Profiles==null||engines.Installed.Count>256||engines.Tunnel==null||
                engines.Installed.Any(p=>p?.Release==null||p.Digest==null||p.Seal==null)||
                !legacy&&engines.Installed.Distinct().Count()!=engines.Installed.Count||
                engines.Profiles.Any(x=>!Guid.TryParseExact(x.Key,"N",out _)||x.Value==null)||
                !legacy&&engines.Profiles.Values.Append(engines.Default).Append(engines.Tunnel).Any(c=>new[]{c.Selected,c.Verified,c.Previous}
                    .Any(p=>p!=null&&p!=MihomoLock.Factory&&!engines.Installed.Contains(p))))
                throw new InvalidDataException("内核选择记录不完整。");
            if(!legacy)foreach(var p in engines.Installed)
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

    public void Save(ClientState state,bool dropBackup=false)=>SaveData(state,!dropBackup,dropBackup,null);

    // The first write already preserves the committed settings. Finishing a
    // connection (or undoing it) must not move provisional data into .bak.
    internal void SaveConnection(ClientState state,bool preserveBackup,Action? verify=null)=>
        SaveData(state,!preserveBackup,false,verify);

    void SaveData(ClientState state,bool backup,bool dropBackup,Action? verify)
    {
        CheckStructure(state);
        try { Write(Data,state with{MihomoFormat=ClientState.CurrentFormat},backup,dropBackup,verify:verify); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){throw Unavailable(e);}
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

    internal static void WriteReport<T>(string file,T obj)=>
        Write(file,obj,false,false,"OneClash.measurements.v1"u8.ToArray());

    static void Write<T>(string file,T obj,bool backup,bool discardBackup,byte[]? purpose=null,Action? verify=null)
    {
        using var packed=new MemoryStream();
        using(var gzip=new GZipStream(packed,CompressionLevel.Fastest,true))
            JsonSerializer.Serialize(gzip,obj);
        var bytes=ProtectedData.Protect(packed.ToArray(),purpose??"OneClash.storage.v1"u8.ToArray(),DataProtectionScope.CurrentUser);
        string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var fs=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                fs.Write(bytes);
                fs.Flush(true);
            }
            verify?.Invoke();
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

    public static T Read<T>(string file)=>Decode<T>(File.ReadAllBytes(file));
    internal static T ReadReport<T>(string file,int limit)
    {
        using var source=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(source.Length>limit+64*1024)throw new InvalidDataException();
        var bytes=new byte[(int)source.Length];
        source.ReadExactly(bytes);
        return Decode<T>(bytes,limit,"OneClash.measurements.v1"u8.ToArray());
    }
    static T Decode<T>(byte[] bytes,int limit=0,byte[]? purpose=null)
    {
        using var data=new MemoryStream(ProtectedData.Unprotect(bytes,purpose??"OneClash.storage.v1"u8.ToArray(),DataProtectionScope.CurrentUser));
        using var gzip=new GZipStream(data,CompressionMode.Decompress);
        if(limit>0)
        {
            using var raw=new MemoryStream();
            byte[] buffer=new byte[16384];
            for(int count;(count=gzip.Read(buffer))!=0;)
            {
                if(raw.Length+count>limit)throw new InvalidDataException();
                raw.Write(buffer,0,count);
            }
            raw.Position=0;
            return JsonSerializer.Deserialize<T>(raw)??throw new InvalidDataException();
        }
        return JsonSerializer.Deserialize<T>(gzip) ?? throw new InvalidDataException("保存文件无效。");
    }
#endif
}
