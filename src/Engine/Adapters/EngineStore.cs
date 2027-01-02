using System.IO.Compression;
using System.Security.Cryptography;
using System.Reflection.PortableExecutable;
using System.Text.Json.Serialization;

namespace OneClash.Engine;

internal sealed record EnginePackage(EngineRelease Release,string Digest,string Seal)
{
    internal string Label=>Release.Name+" "+Release.Tag;
}
internal sealed class EngineFiles(string exe,List<FileStream> handles) : IDisposable
{
    public string Exe {get;}=exe;
    public void Dispose(){foreach(var h in handles)h.Dispose();}
}

// The tunnel worker uses a separate, service-owned store. A pipe request
// never supplies the root, binary location, executable hash or download URL.
internal sealed partial class EngineStore(Vault vault)
{
    internal Vault Vault=>vault;
    internal string Root=>Path.Combine(vault.Root,"engines");
    static readonly SemaphoreSlim Updates=new(1,1);
    static readonly JsonSerializerOptions Strict=new(){UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,AllowDuplicateProperties=false};
    static void Safe(string path)
    {
        for(var p=new FileInfo(path);p!=null;p=p.Directory==null?null:new FileInfo(p.Directory.FullName))
            if((File.Exists(p.FullName)||Directory.Exists(p.FullName))&&File.GetAttributes(p.FullName).HasFlag(FileAttributes.ReparsePoint))
                throw new UserError("内核目录不可使用重解析点。");
    }
    static async Task<string> Hash(Stream input,CancellationToken ct)=>Convert.ToHexStringLower(await SHA256.HashDataAsync(input,ct));
    static void Digest(bool pass){if(!pass)throw new UserError("官方内核包不完整或校验失败，请重新下载。");}

    [System.Runtime.InteropServices.DllImport("kernel32.dll",ExactSpelling=true)]
    static extern int DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle handle,uint code,
        ref ushort format,uint size,nint output,uint capacity,out uint returned,nint overlapped);

    // A new image may live outside the install folder. Ask for transparent NTFS
    // compression on its own handle before writing. Unsupported volumes fall
    // back to a regular file. Always check the original upstream bytes below.
    static FileStream CreateImage(string path)
    {
        var file=File.Open(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
        ushort format=1; // COMPRESSION_FORMAT_DEFAULT
        _=DeviceIoControl(file.SafeFileHandle,0x9C040,ref format,sizeof(ushort),0,0,out _,0);
        return file;
    }

    static void Platform(Stream fs)
    {
        fs.Position=0;
        using var pe=new PEReader(fs,PEStreamOptions.LeaveOpen);
        Digest(pe.PEHeaders.CoffHeader.Machine==(EngineRelease.Architecture=="x64"?Machine.Amd64:Machine.Arm64)&&
            pe.PEHeaders.PEHeader?.Magic==PEMagic.PE32Plus&&!pe.PEHeaders.IsDll&&
            pe.PEHeaders.CoffHeader.Characteristics.HasFlag(Characteristics.ExecutableImage));
    }
    internal static string[] Required(string id)=>id=="mihomo"?["mihomo.exe"]:throw new UserError("仅支持 Mihomo。");
    sealed record Receipt(EnginePackage Package,Dictionary<string,string> Hashes);
    static async Task CommitReceipt(string stage,EnginePackage pkg,Dictionary<string,string> hashes,CancellationToken ct)
    {
        await using var file=new FileStream(Path.Combine(stage,"package.json"),FileMode.CreateNew,
            FileAccess.Write,FileShare.None,4096,FileOptions.Asynchronous|FileOptions.WriteThrough);
        await JsonSerializer.SerializeAsync(file,new Receipt(pkg,hashes),Strict,ct);
        file.Flush(true);
    }
    static async Task<bool> ValidReceipt(FileStream info,EnginePackage package,CancellationToken ct)
    {
        if(info.Length is <2 or >=16384)return false;
        try
        {
            var receipt=await JsonSerializer.DeserializeAsync<Receipt>(info,Strict,ct);
            return receipt?.Package==package&&receipt.Hashes is {Count:1} hashes&&
                hashes.GetValueOrDefault("mihomo.exe")==package.Digest&&Seal(hashes)==package.Seal;
        }
        catch(JsonException){return false;}
    }
    // Locking a program to launch it never repairs or replaces an existing
    // file. Only a fresh, verified import or explicit factory repair may do so.
    async Task VerifyStaged(EnginePackage pkg,string stage,CancellationToken ct)
    {
#if !ONECLASH_TUNNEL
        if(!Trusted&&Directory.Exists(stage))
        {
            try{using var valid=await LockImage(pkg,ct,false);return;}
            catch(Exception error)when(error is IOException or UnauthorizedAccessException)
            {
                throw RepairBusy(error);
            }
            catch(UserError)
            {
                CheckAccess(pkg.Release,true);
                if(!Known(pkg.Release))throw;
                await RepairPair(pkg,stage,ct);
            }
        }
#endif
        using var locked=await LockImage(pkg,ct,false);
    }
#if !ONECLASH_TUNNEL
    internal async Task RepairFactory(CancellationToken ct)
    {
        if(Trusted)throw new UserError(TunHealth.Permission);
        CheckAccess(MihomoLock.Factory.Release,true);
        await EnsureFactory(ct,true);
    }
    static UserError RepairBusy(Exception error)=>new("内核文件正被占用或无法替换，请断开连接并关闭测速后重试。",error);
    async Task RepairPair(EnginePackage pkg,string stage,CancellationToken ct)
    {
        const string binary="mihomo.exe",record="package.json";
        static UserError Refuse()=>new("无法确认原有文件归属。已保留内核目录，请先从备份恢复。");
        var dir=Path.Combine(Root,pkg.Release.Key);
        Safe(dir);Safe(stage);
        var entries=Directory.GetFileSystemEntries(dir);
        if(entries.Length is 0 or >2)throw Refuse();
        foreach(string path in entries)
        {
            Safe(path);
            if(!File.Exists(path)||Path.GetFileName(path) is not (binary or record))throw Refuse();
        }
        FileStream? Guard(string name)
        {
            var path=Path.Combine(dir,name);
            if(!entries.Contains(path,StringComparer.Ordinal))return null;
            return new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None,131072,true);
        }
        try
        {
            // Keep the independent good half locked through a single same-volume
            // rename. No in-place writes, no detach of a running installation.
            using var receipt=Guard(record);
            using var exe=Guard(binary);
            bool trustedRecord=receipt!=null&&await ValidReceipt(receipt,pkg,ct);
            bool trustedExe=exe!=null&&exe.Length==new FileInfo(Path.Combine(stage,binary)).Length&&
                await Hash(exe,ct)==pkg.Digest;
            if(trustedRecord&&trustedExe)return;
            if(!trustedRecord&&!trustedExe)throw Refuse();
            string name=trustedRecord?binary:record;
            string source=Path.Combine(stage,name),target=Path.Combine(dir,name);
            Safe(source);Safe(target);
            using var replacement=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,131072,true);
            if(trustedRecord)
            {
                Digest(replacement.Length is >0 and <=240_000_000&&await Hash(replacement,ct)==pkg.Digest);
            }
            else
            {
                Digest(await ValidReceipt(replacement,pkg,ct));
            }
            if(!trustedRecord&&receipt!=null)
            {
                // A different, complete receipt may refer to a conflicting
                // upstream identity. Only replace a torn prefix of this one.
                if(receipt.Length>=replacement.Length)throw Refuse();
                replacement.Position=0;
                var expected=new byte[receipt.Length];
                await replacement.ReadExactlyAsync(expected,ct);
                receipt.Position=0;
                var partial=new byte[receipt.Length];
                await receipt.ReadExactlyAsync(partial,ct);
                if(!expected.AsSpan().SequenceEqual(partial))throw Refuse();
            }
            var damaged=trustedRecord?exe:receipt;
            damaged?.Dispose();
            ct.ThrowIfCancellationRequested();
            File.Move(source,target,overwrite:damaged!=null);
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException)
        {
            throw RepairBusy(error);
        }
    }
#endif

    async Task EnsureFactory(CancellationToken ct,bool repair=false)
    {
        var factory=MihomoLock.Factory;
        var dest=Path.Combine(Root,factory.Release.Key);
        await Updates.WaitAsync(ct);
        try
        {
            Safe(dest);
            if(Directory.Exists(dest)&&!repair)return;
            using var hold=EngineLease.Stage(Root,out var temp);
            string stage=Path.Combine(temp,"image");
            Directory.CreateDirectory(stage);
            Safe(stage);
            using var packed=typeof(EngineStore).Assembly.GetManifestResourceStream("OneClash.PackedCore")
                ??throw new UserError("缺少出厂内核，请修复安装。");
            await using(var input=new BrotliStream(packed,CompressionMode.Decompress))
            await using(var file=CreateImage(Path.Combine(stage,"mihomo.exe")))
            {
                await input.CopyToAsync(file,ct);
                file.Flush(true);file.Position=0;
                Digest(await Hash(file,ct)==factory.Digest);
                Platform(file);
            }
            await CommitReceipt(stage,factory,new(){{"mihomo.exe",factory.Digest}},ct);
            ct.ThrowIfCancellationRequested();Safe(dest);
            if(!Directory.Exists(dest))
                try{Directory.Move(stage,dest);}
                catch(IOException)when(Directory.Exists(dest)){ /* Another instance won. Lock revalidates its result. */ }
            if(repair)await VerifyStaged(factory,stage,ct);
        }
        finally{Updates.Release();}
    }
    public Task<EngineFiles> Lock(EnginePackage package,CancellationToken ct)=>LockImage(package,ct,true);
    async Task<EngineFiles> LockImage(EnginePackage package,CancellationToken ct,bool materialize)
    {
        var release=package.Release;release.Check();
        CheckAccess(release,false);
        if(!Trusted&&!Known(release))throw new UserError("缺少该版本已核验的官方记录，请先检查指定版本。");
        if(release.Tag==MihomoLock.Factory.Release.Tag)Digest(package==MihomoLock.Factory);
        if(materialize&&package==MihomoLock.Factory&&!Directory.Exists(Path.Combine(Root,release.Key)))await EnsureFactory(ct);
        var dir=Path.Combine(Root,release.Key);Safe(dir);
        if(!Directory.Exists(dir))throw new UserError("未安装指定的内核版本。");
        var locks=new List<FileStream>();
        try
        {
            string[] names=Required(release.Id);
            var files=Directory.GetFileSystemEntries(dir);
            Digest(files.Length==names.Length+1);
            foreach(var path in files)
            {
                Safe(path);
                Digest(File.Exists(path)&&Path.GetFileName(path) is "mihomo.exe" or "package.json");
            }
            FileStream Open(string key)
            {
                var f=new FileStream(Path.Combine(dir,key),FileMode.Open,FileAccess.Read,FileShare.Read,131072,true);
                locks.Add(f);return f;
            }
            var info=Open("package.json");
            Digest(await ValidReceipt(info,package,ct));
            foreach(string name in names)
            {
                var f=Open(name);Digest(await Hash(f,ct)==package.Digest);
                if(name.EndsWith(".exe")||name.EndsWith(".dll"))Platform(f);
            }
            return new EngineFiles(Path.Combine(dir,names[0]),locks);
        }
        catch{foreach(var f in locks)f.Dispose();throw;}
    }

    internal static string Seal(Dictionary<string,string> files)=>Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes(string.Join("\n",files.OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>x.Key+"="+x.Value)))));
    public async Task<EnginePackage> Download(EngineRelease r,IProgress<double>? progress,CancellationToken ct)
    {
        r.Check();
        CheckAccess(r,true);
        var actual=Trusted?await Official(r.Tag,ct):await Discover(r.Tag,ct);
        if(actual!=r)throw new UserError("发布信息已变化，请重新检查更新。");
        Safe(Root);Directory.CreateDirectory(Root);
        ReserveSpace(r.Size);
        using var hold=EngineLease.Stage(Root,out var temp);
        var path=Path.Combine(temp,"archive.zip");
        using var http=Web();
        await using(var output=File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            await ReadArchive(http,r,output,progress,ct);
        return await Import(r,path,ct,true);
    }
    internal async Task Remove(EnginePackage package,CancellationToken ct)
    {
        package.Release.Check();
        if(package==MihomoLock.Factory)throw new UserError("不能移除出厂版本。");
        CheckAccess(package.Release,true);
        await Updates.WaitAsync(ct);
        try
        {
            var dir=Path.Combine(Root,package.Release.Key);Safe(dir);
            if(!Directory.Exists(dir))return;
            using(await Lock(package,ct)){}
            ct.ThrowIfCancellationRequested();
            var files=Required(package.Release.Id).Append("package.json").ToArray();
            // Detach both files atomically. If the process dies after the
            // rename, the next owner can reclaim the retired image.
            using var hold=EngineLease.Stage(Root,out var temp);
            for(int attempt=0;;attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    // NTFS rejects a parent rename while our own children are
                    // open. Probe exclusive access, then close them before the
                    // single rename. A competing reader also blocks that rename.
                    Safe(dir);
                    foreach(string name in files)
                    {
                        var path=Path.Combine(dir,name);Safe(path);
                        using var probe=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None);
                    }
                    ct.ThrowIfCancellationRequested();
                    Directory.Move(dir,Path.Combine(temp,"image"));
                    break;
                }
                catch(IOException e)when((e.HResult&0xffff) is 5 or 32 or 33)
                {
                    if(attempt>=10)throw new UserError("内核文件被占用或无法移除，请稍后重试。",e);
                    await Task.Delay(40*(attempt+1),ct);
                }
            }
        }
        finally{Updates.Release();}
    }

    public async Task<EnginePackage> Import(EngineRelease r,string file,CancellationToken ct)=>await Import(r,file,ct,false);
    async Task<EnginePackage> Import(EngineRelease r,string file,CancellationToken ct,bool fetched)
    {
        r.Check();
        CheckAccess(r,true);
        if(!fetched&&!Known(r))throw new UserError("离线包必须匹配已核验的官方版本。");
        Safe(file);Safe(Root);
        await Updates.WaitAsync(ct);
        string dest=Path.Combine(Root,r.Key);
        var names=Required(r.Id);
        try
        {
            using var input=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read);
            Digest(input.Length==r.Size&&await Hash(input,ct)==r.Sha256);
            using var hold=EngineLease.Stage(Root,out var temp);
            string stage=Path.Combine(temp,"image");
            Directory.CreateDirectory(stage);Safe(stage);
            input.Position=0;using var archive=new ZipArchive(input,ZipArchiveMode.Read);
            Digest(archive.Entries.Count==1);
            var hashes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(var e in archive.Entries)
            {
                string name=names[0];
                Digest(e.FullName=="mihomo-windows-"+ProductInfo.CoreAsset+".exe"&&
                    (e.ExternalAttributes&1024)==0&&(e.ExternalAttributes>>16&0xf000) is 0 or 0x8000&&
                    e.Length is >0 and <=240_000_000&&e.CompressedLength>0&&e.Length<=e.CompressedLength*200);
                ReserveSpace(e.Length);
                await using var from=e.Open();
                await using var output=CreateImage(Path.Combine(stage,name));
                byte[] chunk=new byte[131072];
                while(await from.ReadAsync(chunk,ct) is int n&&n!=0){Digest(n+output.Length<=e.Length);await output.WriteAsync(chunk.AsMemory(0,n),ct);}
                Digest(output.Length==e.Length);output.Flush(true);output.Position=0;
                hashes.Add(name,await Hash(output,ct));
                if(name.EndsWith(".exe")||name.EndsWith(".dll"))Platform(output);
            }
            Digest(hashes.Count==names.Length);
            var pkg=new EnginePackage(r,hashes[names[0]],Seal(hashes));
            if(r.Tag==MihomoLock.Factory.Release.Tag&&!r.SameArtifact(MihomoLock.Factory.Release))
                throw new UserError("同标签的出厂安装包与官方记录不一致。");
            if(r.SameArtifact(MihomoLock.Factory.Release))Digest(pkg.Digest==MihomoLock.Factory.Digest);
            await CommitReceipt(stage,pkg,hashes,ct);
            ct.ThrowIfCancellationRequested();Safe(dest);
            if(!Directory.Exists(dest))Directory.Move(stage,dest);
            await VerifyStaged(pkg,stage,ct);
            return pkg;
        }
        finally{Updates.Release();}
    }
}
