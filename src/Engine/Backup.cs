namespace OneClash.Engine;

// No startup entries, executables or transport settings are ever restored from an archive.
internal sealed record ProfileBackup(int Format,DateTimeOffset Created,List<Profile> Profiles)
{
    public static ProfileBackup Open(string file)
    {
        try
        {
            var info=new FileInfo(file);
            if(info.Length is <1 or >134217728) throw new UserError("不支持的备份文件大小。");
            var backup=Vault.Read<ProfileBackup>(file);
            if(backup.Format!=1 || backup.Profiles==null||backup.Profiles.Count==0)
                throw new UserError("备份为空或版本不兼容。");
            foreach(var p in backup.Profiles)p.Check();
            return backup;
        }
        catch(UserError){throw;}
        catch(Exception e) { throw new UserError("无法读取备份，请确认文件完整，并使用同一台电脑、同一 Windows 账户。",e); }
    }
}

internal sealed partial class Client
{
    public Task Backup(string destination)
    {
        var content=State.Profiles.OrderByDescending(x=>x.Id==State.ActiveId).ToList();
        if(content.Count==0)throw new UserError("还没有可备份的配置。");
        return Task.Run(()=>Vault.Write(destination,new ProfileBackup(1,DateTimeOffset.Now,content)));
    }
    public Task Merge(ProfileBackup archive,CancellationToken token=default)=>Exclusive(async ct=>
    {
        var result=State;
        var imported=new Dictionary<string,Catalog>();
        Catalog? first=null;
        foreach(var candidate in archive.Profiles)
        {
            ct.ThrowIfCancellationRequested();
            if(result.Profiles.Any(x=>candidate.Remote?x.Url==candidate.Url:!x.Remote&&x.Body==candidate.Body)) continue;
            var copy=candidate with {Family=TunFamily.Auto,Id=Guid.NewGuid().ToString("N"),Error="",LastAttempt=null};
            var parsed=await CoreSession.Validate(Package,Vault,copy,Prefs,ct);
            if(result.Active==null) first=parsed;
            imported[copy.Id]=parsed;
            result=result.Put(copy);
        }
        if(imported.Count==0)throw new UserError("备份中的配置都已存在，本机数据未更改。");
        await Save(result);
        if(first!=null)Catalog=first;
        foreach(var (id,catalog) in imported)IndexProfile(id,catalog);
        Log.Add("已从本机备份恢复 "+imported.Count+" 份配置。");
        Alert?.Invoke("已恢复 "+imported.Count+" 份配置。",false);
    },token);
}
