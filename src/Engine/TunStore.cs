using System.Security.AccessControl;
using System.Security.Principal;

namespace OneClash.Engine;

// Both roots are constants under Program Files. The administrator-only
// launch path never enters the service root or the desktop's package cache.
internal readonly record struct TunRoot(bool Direct=false)
{
    internal string Folder=>Direct?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "OneClash Direct"):TunService.Folder;
    internal string Data=>Direct?Path.Combine(Folder,"AdminData"):TunService.Data;
    internal void Verify()=>TunPermissions.VerifyRoot(this);
    internal void Create()
    {
        if(!WindowsIntegration.IsAdministrator||!Direct)throw new UserError(TunHealth.Permission);
        TunPermissions.CheckParents(Folder);
        if(!Directory.Exists(Folder))TunService.ProtectDirectory(Folder,true);
        TunPermissions.Verify(new DirectoryInfo(Folder),true,true);
        if(!Directory.Exists(Data))TunService.ProtectDirectory(Data,false);
        Verify();
    }
}

// Package parsing is shared, storage authority is not. There is no switch
// exposing an elevated desktop store, including via a saved desktop receipt.
internal sealed partial class EngineStore
{
    readonly TunRoot? _protectedReplica;
    internal bool Trusted=>_protectedReplica.HasValue;
    EngineStore(Vault storage,TunRoot root):this(storage)=>_protectedReplica=root;
    internal static EngineStore ProtectedReplica(TunRoot root=default)
    {
        root.Verify();
        return new(new Vault(root.Data),root);
    }
    void CheckAccess(EngineRelease release,bool writing)
    {
        if(_protectedReplica is not {} root)
        {
            // Self-test and registration can only unpack the sealed factory
            // image. A request cannot supply a local update on this path.
            if(!writing&&release==MihomoLock.Factory.Release)return;
#if ONECLASH_TUNNEL
            throw new UserError("服务只能访问自己的内核目录。");
#else
            if(WindowsIntegration.IsAdministrator)throw new UserError("请使用普通用户权限管理桌面内核。");
            return;
#endif
        }
        if(vault.Root!=root.Data||release.Id!="mihomo")
            throw new UserError("服务只允许使用独立核验的官方内核。");
#if !ONECLASH_TUNNEL
        if(writing)throw new UserError("请通过已安装的服务维护受保护的内核副本。");
#else
        if(!root.Direct&&!string.Equals(Environment.ProcessPath,TunService.Binary,StringComparison.OrdinalIgnoreCase))
            throw new UserError("服务程序位置不正确。");
#endif
        root.Verify();
        Safe(Root);
        if(Directory.Exists(Root))TunPermissions.Verify(new DirectoryInfo(Root));
        var path=Path.Combine(Root,release.Key);
        Safe(path);
        if(Directory.Exists(path))
        {
            var dir=new DirectoryInfo(path);
            TunPermissions.Verify(dir);
            foreach(var file in dir.EnumerateFileSystemInfos())
            {
                if(file is not FileInfo item)throw new UserError("受保护的内核目录包含意外目录。");
                TunPermissions.Verify(item);
            }
        }
    }
}

internal static class TunPermissions
{
    internal static void CheckParents(string folder)
    {
        for(var parent=new DirectoryInfo(folder).Parent;parent!=null;parent=parent.Parent)
            if(!parent.Exists||parent.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new UserError("服务目录包含链接或已不可用，请修复服务。");
    }
    internal static void VerifyRoot(TunRoot location=default)
    {
        if(!WindowsIntegration.IsAdministrator)throw new UserError(TunHealth.Permission);
        var root=new DirectoryInfo(location.Folder);
        CheckParents(root.FullName);
        Verify(root,true,true);
        Verify(new DirectoryInfo(location.Data),true);
        // Vault creates the engine directory. Check an existing object first,
        // including the historical directory used before the native adapters.
        foreach(string child in new[]{"engine","versions","engines"})
        {
            var dir=new DirectoryInfo(Path.Combine(location.Data,child));
            if(dir.Exists)Verify(dir);
        }
    }
    internal static List<FileSystemInfo> PrivateTree(string path)
    {
        var root=new DirectoryInfo(path);
        Verify(root,true);
        var entries=new List<FileSystemInfo>{root};
        for(int i=0;i<entries.Count;i++)
        {
            if(entries[i] is not DirectoryInfo parent)continue;
            foreach(var entry in parent.EnumerateFileSystemInfos())
            {
                if(entries.Count>=50000||!entry.FullName.StartsWith(root.FullName+Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))throw new UserError(TunHealth.Permission);
                Verify(entry);
                entries.Add(entry);
            }
        }
        return entries;
    }
    internal static void Verify(FileSystemInfo info,bool protect=false,bool readable=false)
    {
        if(!info.Exists||info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new UserError("服务文件缺失或属于链接。");
        const AccessControlSections sections=AccessControlSections.Owner|AccessControlSections.Access;
        FileSystemSecurity acl=info is DirectoryInfo directory?directory.GetAccessControl(sections):
            ((FileInfo)info).GetAccessControl(sections);
        if(!Trusted(new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(),0),protect,readable))
            throw new UserError("服务目录权限异常，请修复虚拟网卡服务。");
    }
    internal static bool Trusted(RawSecurityDescriptor acl,bool protect,bool readable)
    {
        static bool Privileged(SecurityIdentifier id)=>id.IsWellKnown(WellKnownSidType.LocalSystemSid)||
            id.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
        if(acl.Owner==null||!Privileged(acl.Owner)||acl.DiscretionaryAcl is not {Count:>0} rules||
            protect&&!acl.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected))return false;
        foreach(GenericAce ace in rules)
        {
            if(ace is not CommonAce rule||rule.IsCallback)return false;
            if(rule.AceQualifier==AceQualifier.AccessDenied||Privileged(rule.SecurityIdentifier))continue;
            if(!readable||!rule.SecurityIdentifier.IsWellKnown(WellKnownSidType.BuiltinUsersSid)||
               (rule.AccessMask&~(int)(FileSystemRights.ReadAndExecute|FileSystemRights.Synchronize))!=0)return false;
        }
        return true;
    }
}
