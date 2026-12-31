using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;

namespace OneClash.Engine;

internal static partial class TunService
{
    [DllImport("advapi32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
    static extern ServiceHandle CreateServiceW(ServiceHandle scm,string name,string display,int access,int serviceType,int startType,int error,
        string binary,string? group,IntPtr tag,string? dependencies,string? account,string? password);
    [DllImport("advapi32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
    static extern bool ChangeServiceConfigW(ServiceHandle service,int serviceType,int startType,int error,string binary,
        string? group,IntPtr tag,string? dependencies,string? account,string? password,string display);
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool DeleteService(ServiceHandle service);
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool QueryServiceObjectSecurity(ServiceHandle service,int security,byte[]? buffer,int size,out int needed);
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool SetServiceObjectSecurity(ServiceHandle service,int security,byte[] descriptor);

    const int Rights=0x000F01FF; // SERVICE_ALL_ACCESS, only held by the elevated installation task
    const string Display="OneClash 虚拟网卡服务";
    internal static bool AccountAllowed(SecurityIdentifier id)
        =>id.IsAccountSid()||id.Value.StartsWith("S-1-12-1-",StringComparison.Ordinal);
    internal static RawSecurityDescriptor AddStartPermission(byte[] descriptor,SecurityIdentifier user)
    {
        var sd=new RawSecurityDescriptor(descriptor,0);
        var dacl=sd.DiscretionaryAcl??throw new InvalidDataException();
        if(!dacl.OfType<CommonAce>().Any(a=>a.SecurityIdentifier==user&&a.AceQualifier==AceQualifier.AccessAllowed&&(a.AccessMask&0x14)==0x14))
            dacl.InsertAce(dacl.Count,new CommonAce(AceFlags.None,AceQualifier.AccessAllowed,0x14,user,false,null));
        return sd;
    }
    static void GrantStart(ServiceHandle service,SecurityIdentifier user)
    {
        QueryServiceObjectSecurity(service,4,null,0,out int size);
        if(size is <=0 or >65536)throw new Win32Exception(Marshal.GetLastWin32Error());
        var buffer=new byte[size];
        if(!QueryServiceObjectSecurity(service,4,buffer,size,out _))throw new Win32Exception(Marshal.GetLastWin32Error());
        var result=AddStartPermission(buffer,user);
        var encoded=new byte[result.BinaryLength];
        result.GetBinaryForm(encoded,0);
        if(!SetServiceObjectSecurity(service,4,encoded))throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    static void ProtectDirectory(string path,bool readable)
    {
        var entry=new DirectoryInfo(path);
        if(entry.Exists&&entry.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
        var security=new DirectorySecurity();
        security.SetAccessRuleProtection(true,false);
        var admins=new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null);
        security.SetOwner(admins);
        void Allow(SecurityIdentifier who,FileSystemRights rights)=>
            security.AddAccessRule(new FileSystemAccessRule(who,rights,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,
                PropagationFlags.None,AccessControlType.Allow));
        Allow(admins,FileSystemRights.FullControl);
        Allow(new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),FileSystemRights.FullControl);
        if(readable)Allow(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid,null),FileSystemRights.ReadAndExecute);
        if(!entry.Exists)entry.Create(security);
        else entry.SetAccessControl(security);
    }

    internal static ProcessStartInfo Request(bool remove,string executable,string user)
    {
        // runas is used only for an explicitly requested install/repair or uninstall.
        return new ProcessStartInfo(executable)
        {
            UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden,
            Arguments=(remove?"--tun-uninstall ":"--tun-install ")+new SecurityIdentifier(user).Value,
            WorkingDirectory=Environment.SystemDirectory
        };
    }
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("SingleFile","IL3000",Justification="An empty assembly location explicitly identifies a bundled executable.")]
    static bool Bundled=>string.IsNullOrEmpty(typeof(Bootstrap).Assembly.Location);
#if !ONECLASH_TUNNEL
    internal const string WorkerName="OneClash.TunnelHost.exe";
    internal static FileStream OpenWorker()
    {
        string path=Path.Combine(AppContext.BaseDirectory,WorkerName);
        string? pin=typeof(TunService).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute),false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>().SingleOrDefault(a=>a.Key=="TunnelHostHash")?.Value;
        if(pin?.Length!=64||!File.Exists(path)||File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new UserError("缺少虚拟网卡服务组件，请重新运行 OneClash 安装包。");
        // Keep the verified image locked against writes/deletions until the
        // requested service operation completes. Never elevate the WPF host.
        var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file))!=pin||
               FileVersionInfo.GetVersionInfo(path).FileVersion!=ProductInfo.Version+".0")
                throw new UserError("虚拟网卡服务组件校验失败，请重新运行 OneClash 安装包。");
            return file;
        }
        catch {file.Dispose();throw;}
    }
    public static async Task Manage(bool remove)
    {
        if(Conflict)throw new UserError("同名服务已绑定其他账户或路径，未做更改。");
        try
        {
            using var verified=await Task.Run(OpenWorker);
            using var process=Process.Start(Request(remove,verified.Name,Sid))??throw new UserError("无法启动服务管理程序。");
            await process.WaitForExitAsync();
            if(process.ExitCode!=0)
                throw new UserError(process.ExitCode switch{
                    42=>"服务由其他账户或应用管理，未做更改。",
                    43=>"Windows 拒绝了服务权限，请确认使用管理员账户授权。",
                    44=>"服务文件被占用或不可写，请断开虚拟网卡后重试。",
                    45=>"服务安装目录不符合安全要求，未继续操作。",
                    47=>"DNS 策略待修复，已保留服务和恢复记录。",
                    46=>"服务仍在启动或停止，请稍后重试。",
                    _=>"无法管理 Windows 服务，错误码 "+process.ExitCode+"。"
                });
            if(!remove&&!Ready)throw new UserError("安装后未找到匹配的虚拟网卡服务，请尝试修复。");
            if(!remove)await CheckInstalled();
        }
        catch(Win32Exception e) when(e.NativeErrorCode==1223){throw new UserError("已取消授权，未更改当前接入方式。");}
    }
#else
    internal static int Handle(string action,string raw)
    {
        try
        {
            var user=new SecurityIdentifier(raw);
            if(!AccountAllowed(user)||user.Value!=raw)return 42;
            if(action=="--tun-service")return TunnelHost.Dispatch(user);
            if(action=="--tun-dns-recover")
            {
                if(!WindowsIntegration.IsAdministrator||!Bundled||!Installed||user.Value!=Sid||
                   !string.Equals(Environment.ProcessPath,Binary,StringComparison.OrdinalIgnoreCase))return 43;
                using var service=new ServiceController(Name);
                if(service.Status!=ServiceControllerStatus.Stopped)return 46;
                return NrptStore.Recover().GetAwaiter().GetResult()?0:47;
            }
            if(!WindowsIntegration.IsAdministrator || action is not ("--tun-install" or "--tun-uninstall"))return 43;
            return Install(user,action=="--tun-uninstall");
        }
        catch(InvalidDataException){return 45;}
        catch(UnauthorizedAccessException){return 43;}
        catch(Win32Exception e){return e.NativeErrorCode==5?43:1000+e.NativeErrorCode;}
        catch(IOException){return 44;}
        catch(System.ServiceProcess.TimeoutException){return 46;}
        catch {return 49;}
    }

    static int Install(SecurityIdentifier account,bool remove)
    {
        var image=ImagePath(account.Value);
        var registered=RegisteredPath;
        if(registered!=null&&!registered.Equals(image,StringComparison.OrdinalIgnoreCase))return 42;
        if(Directory.Exists(Folder)&&File.GetAttributes(Folder).HasFlag(FileAttributes.ReparsePoint))return 45;
        if(Directory.Exists(Data)&&File.GetAttributes(Data).HasFlag(FileAttributes.ReparsePoint))return 45;
        if(File.Exists(Binary)&&File.GetAttributes(Binary).HasFlag(FileAttributes.ReparsePoint))return 45;
        if(remove&&registered==null)return 0;
        if(registered==null&&Directory.Exists(Folder)&&Directory.EnumerateFileSystemEntries(Folder).Any())return 45;
        if(!remove&&(!Bundled||Environment.ProcessPath==null))return 45;
        using var scm=OpenSCManagerW(null,null,3);scm.Check();
        if(registered!=null)
        {
            using var controller=new ServiceController(Name);
            if(controller.Status==ServiceControllerStatus.StartPending)
                controller.WaitForStatus(ServiceControllerStatus.Running,TimeSpan.FromSeconds(15));
            if(controller.Status!=ServiceControllerStatus.Stopped)
            {
                using var handle=OpenServiceW(scm,Name,4);handle.Check();
                var pid=Status(handle).Pid;
                // Stopped may be reported briefly before Windows releases the image.
                Process? worker=null;
                if(pid>0)
                {
                    try {worker=Process.GetProcessById((int)pid);}
                    catch(ArgumentException){}
                }
                using var running=worker;
                if(controller.Status!=ServiceControllerStatus.StopPending)controller.Stop(false);
                controller.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(20));
                if(running!=null&&!running.WaitForExit(5000))return 46;
            }
        }
        if(registered!=null&&!NrptStore.Recover().GetAwaiter().GetResult())return 47;
        if(registered!=null&&File.Exists(NrptStore.Permit))File.Delete(NrptStore.Permit);
        if(remove)
        {
            using var service=OpenServiceW(scm,Name,Rights);service.Check();
            if(!DeleteService(service))throw new Win32Exception(Marshal.GetLastWin32Error());
            if(File.Exists(Binary))File.Delete(Binary);
            if(Directory.Exists(Data))
            {
                // Only the fixed, service-owned private cache under Program Files.
                var owned=Path.GetFullPath(Data);
                if(Path.GetDirectoryName(owned)!=Folder || Path.GetFileName(owned)!="ServiceData" ||
                   new DirectoryInfo(owned).Attributes.HasFlag(FileAttributes.ReparsePoint))return 45;
                Directory.Delete(owned,true);
            }
            if(Directory.Exists(Folder)&&!Directory.EnumerateFileSystemEntries(Folder).Any())Directory.Delete(Folder);
            return 0;
        }

        ProtectDirectory(Folder,true);
        ProtectDirectory(Data,false);
        string staged=Path.Combine(Folder,Guid.NewGuid().ToString("N")+".tmp");
        string prior=staged+".prior";
        bool previous=File.Exists(Binary);
        try
        {
            File.Copy(Environment.ProcessPath!,staged);
            if(FileVersionInfo.GetVersionInfo(staged).FileVersion!=ProductInfo.Version+".0")return 45;
            if(previous)File.Replace(staged,Binary,prior);
            else File.Move(staged,Binary);
            try
            {
                using var svc=registered==null
                    ?CreateServiceW(scm,Name,Display,Rights,16,3,1,image,null,IntPtr.Zero,null,null,null)
                    :OpenServiceW(scm,Name,Rights);
                svc.Check();
                if(registered!=null&&!ChangeServiceConfigW(svc,16,3,1,image,null,IntPtr.Zero,null,"LocalSystem",null,Display))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                try {GrantStart(svc,account);}
                catch {if(registered==null)DeleteService(svc);throw;}
            }
            catch
            {
                if(previous)File.Move(prior,Binary,true);else File.Delete(Binary);
                throw;
            }
            if(File.Exists(prior))File.Delete(prior);
            return 0;
        }
        finally
        {
            if(File.Exists(staged))File.Delete(staged);
            if(registered==null&&!File.Exists(Binary)&&Directory.Exists(Data)&&!Directory.EnumerateFileSystemEntries(Data).Any())
                Directory.Delete(Data);
        }
    }
#endif
}
