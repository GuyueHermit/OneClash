using System.ComponentModel;
using System.Security.Cryptography;
using System.Security.Principal;

namespace OneClash.Engine;

internal static partial class TunService
{
    internal static ProcessStartInfo EngineRequest(bool remove,bool direct,string verified,string owner,string key)
    {
        var account=new SecurityIdentifier(owner);
        if(!AccountAllowed(account)||owner!=account.Value)throw new UserError(TunHealth.Permission);
        TunInventory.Parse(key);
        // UAC receives exactly one canonical identifier. No path, hash,
        // network location, profile, controller secret or desktop receipt.
        var info=new ProcessStartInfo(direct?verified:Binary)
        {
            UseShellExecute=!direct,Verb=direct?"":"runas",CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
            WorkingDirectory=Environment.SystemDirectory
        };
        info.ArgumentList.Add((direct?"--direct-":"--tun-")+(remove?"remove":"stage"));
        info.ArgumentList.Add(owner);
        info.ArgumentList.Add(key);
        return info;
    }
    internal static UserError MaintenanceError(int status)=>new(status switch
    {
        42=>TunHealth.OtherAccount,
        43=>"需要在服务绑定的 Windows 账户下授权。",
        44=>"内核文件或更新目录正被占用，请稍后重试。",
        45=>"服务目录、文件权限或安装位置异常，请修复服务。",
        46=>"服务正忙，请等待当前操作结束。",
        47=>DnsStatus.RepairNotice,
        48=>"只能移除未使用的独立副本，请先切换或取消待应用版本。",
        50=>"受保护副本下载或官方校验失败，请检查网络与上游发布记录。",
        51=>"受保护副本未通过内核自检，请检查版本、架构及系统依赖。",
        52=>"服务清单写入失败，未切换正在使用的内核。",
        53=>"服务启动或协议自检失败，已撤销安装操作。",
        54=>"服务自检失败，原版本未能完全恢复，请修复虚拟网卡服务。",
        1223=>"已取消管理员授权，受保护副本没有变更。",
        _=>"未能维护受保护副本，错误码 "+status+"。"
    });
#if !ONECLASH_TUNNEL
    // The file in Program Files must be the actual worker paired with this
    // desktop, not merely a binary of the right name or version. Both handles
    // stay locked until the elevated operation exits.
    internal static FileStream VerifyWorker(FileStream distributed)
    {
        TunPermissions.CheckParents(Folder);
        TunPermissions.Verify(new DirectoryInfo(Folder),true,true);
        TunPermissions.Verify(new FileInfo(Binary),readable:true);
        var installed=File.Open(Binary,FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            distributed.Position=0;
            if(distributed.Length!=installed.Length||!SHA256.HashData(distributed).SequenceEqual(SHA256.HashData(installed)))
                throw new UserError(TunProtocol.UpgradeService);
            return installed;
        }
        catch{installed.Dispose();throw;}
    }
    // Runtime connects may keep an already installed 2.0.0/2.0.1/2.0.2 service
    // whose binary is pinned by the protected Program Files ACL and known
    // protocol/version. The current version must still match the bundled
    // worker byte for byte. Maintenance keeps using VerifyWorker above.
    internal static bool CompatibleRuntimeWorker(string? version,string? installedSha256,string? bundledSha256)
        =>version==ProductInfo.Version+".0"?installedSha256!=null&&installedSha256==bundledSha256:
          IsLegacyV2Host(version);
    internal static FileStream VerifyCompatibleWorker(FileStream distributed)
    {
        TunPermissions.CheckParents(Folder);
        TunPermissions.Verify(new DirectoryInfo(Folder),true,true);
        TunPermissions.Verify(new FileInfo(Binary),readable:true);
        var installed=File.Open(Binary,FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            distributed.Position=0;installed.Position=0;
            string bundled=Convert.ToHexString(SHA256.HashData(distributed));
            string actual=Convert.ToHexString(SHA256.HashData(installed));
            if(!CompatibleRuntimeWorker(FileVersionInfo.GetVersionInfo(Binary).FileVersion,actual,bundled))
                throw new UserError(TunProtocol.UpgradeService);
            return installed;
        }
        catch{installed.Dispose();throw;}
    }
    internal static async Task MaintainEngine(EnginePackage package,bool remove,TunRoot location,CancellationToken ct)
    {
        if(package.Release.Id!="mihomo")throw new UserError(TunInventory.Missing);
        string key=TunInventory.Key(package);
        TunInventory.Parse(key);
        if(Conflict)throw MaintenanceError(42);
        if(location.Direct)
        {
            if(!WindowsIntegration.IsAdministrator||Installed)throw MaintenanceError(43);
        }
        else if(!Installed||!InspectHost().HasV2)throw new UserError(TunProtocol.UpgradeService);
        try
        {
            using var worker=await Task.Run(OpenWorker,ct);
            using var running=location.Direct?null:await Task.Run(()=>VerifyWorker(worker),ct);
            var command=EngineRequest(remove,location.Direct,worker.Name,Sid,key);
            ct.ThrowIfCancellationRequested();
            using var process=Process.Start(command)??throw MaintenanceError(46);
            // Stopping the desktop must not terminate a partially committed
            // maintenance action. The worker enforces its own deadline.
            await process.WaitForExitAsync();
            if(process.ExitCode!=0)throw MaintenanceError(process.ExitCode);
            var inventory=TunLedger.Inspect(location)??throw MaintenanceError(52);
            var current=inventory.Installed.SingleOrDefault(p=>TunInventory.Key(p)==key);
            if(remove?current!=null:current!=package)throw new UserError(TunInventory.Missing);
        }
        catch(Win32Exception e) when(e.NativeErrorCode==1223){throw MaintenanceError(1223);}
    }
#else
    internal static int Maintain(string operation,string raw,string key)
    {
        try
        {
            if(!Bundled||!WindowsIntegration.IsAdministrator)return 43;
            var account=new SecurityIdentifier(raw);
            if(!AccountAllowed(account)||raw!=account.Value||raw!=Sid)return 42;
            if(operation is not ("--tun-stage" or "--tun-remove" or "--direct-stage" or "--direct-remove"))return 42;
            TunInventory.Parse(key);
            using var maintenance=MaintenanceLock();
            var root=new TunRoot(operation.StartsWith("--direct-",StringComparison.Ordinal));
            if(root.Direct)
            {
                if(Installed||Conflict)return 42;
                root.Create();
            }
            else
            {
                if(!Installed||!string.Equals(Environment.ProcessPath,Binary,StringComparison.OrdinalIgnoreCase))return 42;
                TunPermissions.Verify(new FileInfo(Binary),readable:true);
            }
            root.Verify();
            using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(9));
            return MaintainCore(root,key,operation.EndsWith("-remove",StringComparison.Ordinal),deadline.Token).GetAwaiter().GetResult();
        }
        catch(UnauthorizedAccessException){return 43;}
        catch(IOException){return 44;}
        catch(Exception e) when(e is not OutOfMemoryException){return 45;}
    }
    static async Task<int> MaintainCore(TunRoot root,string key,bool remove,CancellationToken ct)
    {
        var ledger=TunLedger.Open(root);
        var store=EngineStore.ProtectedReplica(root);
        var before=ledger.Snapshot();
        var existing=before.Installed.SingleOrDefault(p=>TunInventory.Key(p)==key);
        if(remove)
        {
            if(existing==null)return 48;
            try
            {
                // Hold the same short catalog lock across the in-use check
                // and the actual unlink. Lock() also checks the complete set.
                ledger.Change(s=>
                {
                    var after=s.Remove(key);
                    store.Remove(existing,ct).GetAwaiter().GetResult();
                    return after;
                },before.Revision);
                return 0;
            }
            catch(UserError){return before.Trial!=null||before.Selected==key||before.Pending==key?48:44;}
        }
        EnginePackage candidate;
        try
        {
            // Resolve independently even if the desktop has already downloaded
            // a file. A changed "latest" cannot be substituted for this tag.
            var release=await TunInventory.Official(key,ct);
            candidate=await store.Download(release,null,ct);
        }
        catch(Exception e) when(e is not OutOfMemoryException){return 50;}
        bool saved=false;
        try
        {
            try
            {
                await TunSafety.VerifyInstallation(store,candidate,ct);
                ct.ThrowIfCancellationRequested();
            }
            catch(Exception e) when(e is not OutOfMemoryException){return 51;}
            try{ledger.Change(s=>s.Add(candidate));saved=true;}
            catch(Exception e) when(e is not OutOfMemoryException){return 52;}
            return 0;
        }
        finally
        {
            if(!saved&&existing==null)await store.Remove(candidate,CancellationToken.None);
        }
    }
#endif
}
