using System.Text.Json.Serialization;

namespace OneClash.Engine;

// Public, read-only package inventory. Contains only release metadata and
// local integrity receipts, never a profile, file name, SID or access token.
internal sealed record TunInventory
{
    internal const string Factory="factory";
    internal const string Missing="未找到匹配的受保护内核。请在「内核更新 → 服务副本」中准备同一版本。";
    internal const string Changed="虚拟网卡内核状态已变化，请重新确认。";
    public int Protocol {get;init;}=2;
    public long Revision {get;init;}
    public EnginePackage[] Installed {get;init;}=[];
    public string Selected {get;init;}=Factory;
    public string? Previous {get;init;}
    public string? Pending {get;init;}
    public Guid? Trial {get;init;}
    public string? Interrupted {get;init;}
    internal static string Key(EnginePackage? package)=>package==null?Factory:package.Release.Id+"@"+package.Release.Tag;
    internal static (string Id,string Tag) Parse(string? key)
    {
        if(key is not {Length:>0 and <48}||key.Split('@') is not [var id,var tag]||
           id!="mihomo"||!EngineRelease.ValidTag(tag))
            throw new UserError("服务只接受正式内核的标识和版本号。");
        return (id,tag);
    }
    internal static async Task<EngineRelease> Official(string key,CancellationToken ct)
    {
        var (id,tag)=Parse(key);
        var release=await EngineStore.Official(tag,ct);
        release.Check();
        if(release.Id!=id||release.Tag!=tag)
            throw new UserError("官方正式版已变化，请重新检查更新。");
        return release;
    }
    internal EnginePackage? Find(string key)
    {
        if(key==Factory)return null;
        Parse(key);
        return Installed.SingleOrDefault(e=>Key(e)==key)??throw new UserError(Missing);
    }
    internal void Validate()
    {
        if(Protocol!=2||Revision<0||Installed is not {Length:<=64}||Selected==null||
           Trial==Guid.Empty||Trial!=null&&Pending==null)throw new InvalidDataException();
        var unique=new HashSet<string>(StringComparer.Ordinal);
        var factory=MihomoLock.Factory.Release;
        foreach(var pkg in Installed)
        {
            if(pkg?.Release is not {} release||!unique.Add(Key(pkg))||
               !Regex.IsMatch(pkg.Digest,@"\A[a-f0-9]{64}\z")||!Regex.IsMatch(pkg.Seal,@"\A[a-f0-9]{64}\z"))
                throw new InvalidDataException();
            release.Check();
            // A published tag cannot replace any byte of a locked release.
            if(factory.Tag==release.Tag&&!release.SameArtifact(factory))
                throw new UserError("已锁定的官方版本信息不符。");
        }
        foreach(var key in new[]{Selected,Previous,Pending,Interrupted})if(key!=null)Find(key);
    }
    internal TunInventory Add(EnginePackage package)
    {
        var current=Installed.SingleOrDefault(p=>Key(p)==Key(package));
        if(current!=null&&current!=package)throw new UserError("同一内核版本已有不同内容，已拒绝覆盖。");
        if(current!=null)return this;
        var next=this with{Installed=[..Installed,package]};
        next.Validate();return next;
    }
    internal TunInventory Remove(string key)
    {
        if(key==Factory||key==Selected||key==Pending||Trial!=null)
            throw new UserError("随附、在用或待验证的服务内核不能移除，请先切换或取消待应用版本。");
        var package=Find(key);
        return this with{Installed=Installed.Where(item=>item!=package).ToArray(),
            Previous=Previous==key?null:Previous,Interrupted=Interrupted==key?null:Interrupted};
    }
    internal TunInventory Queue(string target)
    {
        if(Trial!=null)throw new UserError(Changed);
        Find(target);
        return this with{Pending=target==Selected?null:target,Interrupted=null};
    }
    internal TunInventory Cancel(string key)
    {
        if(Trial!=null||Pending!=key)throw new UserError(Changed);
        return this with{Pending=null};
    }
    internal TunInventory Begin(string target,Guid trial)
    {
        if(Trial!=null||trial==Guid.Empty||Pending!=null&&target!=Pending||
           target==Interrupted)throw new UserError("请确认服务上次未完成的切换，或选择上次可用版本。");
        Find(target);
        return this with{Pending=target,Trial=trial};
    }
    internal TunInventory Finish(Guid trial,bool verified)
    {
        if(Trial!=trial||Pending==null||trial==Guid.Empty)throw new UserError(Changed);
        return this with{Previous=verified&&Pending!=Selected?Selected:Previous,
            Selected=verified?Pending:Selected,Pending=null,Trial=null,
            Interrupted=verified?null:Pending==Selected?Interrupted:Pending};
    }
}

// One inter-process lock serializes catalog changes. A pending trial is
// durable before takeover. A dead host cannot promote a half-started package.
internal sealed class TunLedger
{
    internal const string Name="tunnel-packages-v2.json";
    static readonly JsonSerializerOptions Json=new()
    {
        AllowDuplicateProperties=false,MaxDepth=12,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow
    };
    readonly string path,gate;
    readonly TunRoot? root;
    bool protect=>root.HasValue;
    TunLedger(string folder,string data,TunRoot? location)
    {
        root=location;
        path=Path.Combine(folder,Name);
        gate=Path.Combine(data,"tunnel-packages-v2.lock");
    }
    internal static TunLedger Open(TunRoot location=default)
    {
        location.Verify();
        return new(location.Folder,location.Data,location);
    }
#if !ONECLASH_TUNNEL
    internal static TunLedger Isolated(Vault vault)
    {
        if(WindowsIntegration.IsAdministrator||Path.GetDirectoryName(vault.Root)!=Path.TrimEndingDirectorySeparator(Path.GetTempPath())||
           !Regex.IsMatch(Path.GetFileName(vault.Root),@"\AOneClash-test-[a-f0-9]{32}\z"))throw new UserError(TunHealth.Permission);
        return new(vault.Root,vault.Root,null);
    }
#endif
    internal static TunInventory? Inspect(TunRoot location=default)
    {
        try
        {
            var folder=new DirectoryInfo(location.Folder);
            TunPermissions.CheckParents(folder.FullName);
            TunPermissions.Verify(folder,true,true);
            return Read(Path.Combine(folder.FullName,Name),true);
        }
        catch(Exception e) when(e is not OutOfMemoryException){return null;}
    }
    static TunInventory Read(string file,bool protect)
    {
        try
        {
            if(File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
        }
        catch(FileNotFoundException) when(!File.Exists(file+".bak")){return new();}
        if(protect)TunPermissions.Verify(new FileInfo(file),readable:true);
        using var input=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(input.Length is <=0 or >262144)throw new InvalidDataException();
        var result=JsonSerializer.Deserialize<TunInventory>(input,Json)??throw new InvalidDataException();
        result.Validate();
        return result;
    }
    internal TunInventory Snapshot()=>Read(path,protect);
    internal TunInventory Change(Func<TunInventory,TunInventory> action,long? revision=null)
        =>Update(action,revision,false);
    FileStream Acquire()
    {
        var watch=Stopwatch.StartNew();
        while(true)
        {
            try{return File.Open(gate,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException e) when((e.HResult&0xffff)==32&&watch.ElapsedMilliseconds<1500)
            {
                // A short commit can overlap on-demand startup. Never retry
                // access errors or the mutation itself.
                Thread.Sleep(25);
            }
        }
    }
    TunInventory Update(Func<TunInventory,TunInventory> action,long? revision,bool recover)
    {
        root?.Verify();
        if(File.Exists(gate))
        {
            if(File.GetAttributes(gate).HasFlag(FileAttributes.ReparsePoint))throw new UserError(TunHealth.Permission);
            if(protect)TunPermissions.Verify(new FileInfo(gate));
        }
        using var mutex=Acquire();
        foreach(var file in new[]{path,path+".bak"})
        {
            if(!File.Exists(file))continue;
            if(File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
                throw new UserError("服务版本记录包含链接，已停止操作。");
            if(protect)TunPermissions.Verify(new FileInfo(file),readable:true);
        }
        bool repaired=false;
        TunInventory current;
        try{current=Snapshot();}
        catch(Exception e) when(recover&&File.Exists(path+".bak")&&e is FileNotFoundException or JsonException or InvalidDataException)
        {
            // Read a complete validated prior document. No fallback to an
            // empty set, unsigned receipt or package path discovered on disk.
            current=Read(path+".bak",protect);
            repaired=true;
        }
        if(revision.HasValue&&revision!=current.Revision)throw new UserError(TunInventory.Changed);
        var result=action(current);
        if(current==result&&!repaired)return current;
        result=result with{Revision=checked(current.Revision+1)};
        result.Validate();
        string stage=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var stream=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream,result,Json);stream.Flush(true);
            }
            if(protect)TunPermissions.Verify(new FileInfo(stage),readable:true);
            if(File.Exists(path))File.Replace(stage,path,repaired?null:path+".bak");
            else File.Move(stage,path);
            return result;
        }
        finally{if(File.Exists(stage))File.Delete(stage);}
    }
    internal void Recover()=>Update(s=>s.Trial is {} id?s.Finish(id,false):s,null,true);
}

internal sealed record TunHello(int Protocol,string HostVersion,string[] Operations,long Revision,
    EnginePackage[] Installed,string Selected,string? Previous,string? Pending,EngineIdentity? Running)
{
    internal static TunHello Idle(TunInventory index)=>new(2,ProductInfo.Version,
        ["start-v2","identity-v2","commit-v2","choose-v2","rollback-v2","check-v2","cancel-v2","sealed-input-v1"],
        index.Revision,index.Installed,index.Selected,index.Previous,index.Pending,null);

    internal void Verify(EnginePackage? target)
    {
        if(Protocol!=2||Running!=null||HostVersion is not ("2.0.0" or "2.0.1" or "2.0.2" or "2.0.3" or "2.0.4" or ProductInfo.Version)||Operations==null||
           !new[]{"start-v2","identity-v2","commit-v2"}.All(Operations.Contains))throw new UserError(TunInventory.Changed);
        var inventory=new TunInventory{Revision=Revision,Installed=Installed,Selected=Selected,Previous=Previous,Pending=Pending};
        inventory.Validate();
        if(inventory.Find(TunInventory.Key(target))!=target)throw new UserError(TunInventory.Missing);
    }
}
