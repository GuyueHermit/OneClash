using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;

namespace OneClash.Engine;

internal static partial class TunService
{
    internal const string Name="OneClashTunnel";
    internal const string Channel="OneClash.Tunnel.v1";
    internal static string Folder=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"OneClash Tunnel");
    internal static string Binary=>Path.Combine(Folder,"OneClash.Tunnel.exe");
    internal static string Data=>Path.Combine(Folder,"ServiceData");
    static string ImagePath(string sid)=>$"\"{Binary}\" --tun-service {sid}";
    static string Sid
    {
        get
        {
            using var user=WindowsIdentity.GetCurrent();
            return user.User?.Value??throw new UserError("无法识别当前 Windows 账户。");
        }
    }
    static string? RegisteredPath
    {
        get
        {
            using var svc=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+Name);
            return svc==null?null:svc.GetValue("ImagePath") as string??"";
        }
    }
    public static bool Installed=>string.Equals(RegisteredPath,ImagePath(Sid),StringComparison.OrdinalIgnoreCase);
    public static bool Conflict=>RegisteredPath is {} path && !path.Equals(ImagePath(Sid),StringComparison.OrdinalIgnoreCase);
    // Desktop startup changes still use the v1 pipe. Embedded
    // Mihomo build and ACLs are unchanged. Do not force a service reinstall.
    internal static bool SupportsIdleExit(string? version)=>version==ProductInfo.Version+".0"||version=="1.3.0.0";
    internal static bool CompatibleHost(string? version)=>SupportsIdleExit(version)||version is "1.1.0.0" or "1.2.0.0" or "1.2.1.0" or "1.2.2.0" or "1.2.3.0" or "1.2.4.0" or "1.2.5.0" or "1.2.6.0";
    internal static bool CurrentHost
    {
        get
        {
            try{return Installed&&SupportsIdleExit(FileVersionInfo.GetVersionInfo(Binary).FileVersion);}
            catch{return false;}
        }
    }
    public static bool LegacyGeo
    {
        get
        {
            try
            {
                var version=FileVersionInfo.GetVersionInfo(Binary).FileVersion;
                return CompatibleHost(version)&&System.Version.TryParse(version,out var build)&&build<new System.Version(1,2,6,0);
            }
            catch{return false;}
        }
    }
    public static bool Ready
    {
        get
        {
            try
            {
                if(!Installed||!File.Exists(Binary))return false;
                return CompatibleHost(FileVersionInfo.GetVersionInfo(Binary).FileVersion);
            }
            catch {return false;}
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ServiceState
    {
        public uint Type,State,Controls,Exit,SpecificExit,Checkpoint,WaitHint,Pid,Flags;
    }
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool QueryServiceStatusEx(ServiceHandle service,int level,out ServiceState status,int size,out int needed);
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool StartServiceW(ServiceHandle service,int count,IntPtr arguments);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint pid);
    [DllImport("advapi32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
    static extern ServiceHandle OpenSCManagerW(string? machine,string? database,int access);
    [DllImport("advapi32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
    static extern ServiceHandle OpenServiceW(ServiceHandle handle,string name,int access);
    [DllImport("advapi32.dll")]
    static extern bool CloseServiceHandle(IntPtr handle);
    sealed class ServiceHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ServiceHandle():base(true){}
        protected override bool ReleaseHandle()=>CloseServiceHandle(handle);
        public void Check()
        {
            if(IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }
    static ServiceState Status(ServiceHandle service)
    {
        if(!QueryServiceStatusEx(service,0,out var state,Marshal.SizeOf<ServiceState>(),out _))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return state;
    }
    internal static NamedPipeClientStream NewPipe(string channel)=>new(".",channel,
        PipeAccessRights.ReadWrite|PipeAccessRights.Synchronize,PipeOptions.Asynchronous,
        TokenImpersonationLevel.Identification,HandleInheritability.None);
    internal static bool IsPeer(NamedPipeClientStream pipe,uint pid)
        =>pid!=0&&GetNamedPipeServerProcessId(pipe.SafePipeHandle,out uint server)&&server==pid;

    internal static async Task VerifyVersion(Stream pipe,CancellationToken token)
    {
        await TunProtocol.Write(pipe,new TunRequest("version"),token);
        var result=await TunProtocol.Read<TunReply>(pipe,token);
        if(result.Error!=null||result.Answers is not [var host,ProductInfo.CoreVersion]||!CompatibleHost(host+".0"))
            throw new UserError("虚拟网卡服务版本不匹配，请在网络设置中修复。");
    }
    static async Task CheckInstalled()
    {
        try
        {
            using var pipe=await Open(CancellationToken.None);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await VerifyVersion(pipe,timeout.Token);
        }
        catch(Exception e) when(e is OperationCanceledException or IOException or JsonException or InvalidDataException)
        { throw new UserError("虚拟网卡服务已安装，但通信检查失败。请在网络设置中修复。",e); }
    }

    internal static async Task<bool> RequestIdleExit(Stream pipe,CancellationToken ct)
    {
        await TunProtocol.Write(pipe,new TunRequest("exit-idle"),ct).ConfigureAwait(false);
        var reply=await TunProtocol.Read<TunReply>(pipe,ct).ConfigureAwait(false);
        return reply.Error==null&&reply.Answers is ["stopping"];
    }

    // Quit is not disconnect: do not leave a warm idle worker in Task Manager.
    // Query only. Never start a stopped service or terminate a process by name.
    internal static async Task StopIfIdle()
    {
        if(!CurrentHost)return;
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var manager=OpenSCManagerW(null,null,1);manager.Check();
            using var service=OpenServiceW(manager,Name,4);service.Check();
            var state=Status(service);
            if(state.State!=4||state.Pid==0)return;
            using(var pipe=NewPipe(Channel))
            {
                await pipe.ConnectAsync(600,timeout.Token).ConfigureAwait(false);
                if(Status(service).Pid!=state.Pid||!IsPeer(pipe,state.Pid))return;
                if(!await RequestIdleExit(pipe,timeout.Token).ConfigureAwait(false))return;
            }
            while(Status(service) is {State:4} current&&current.Pid==state.Pid)
                await Task.Delay(60,timeout.Token).ConfigureAwait(false);
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            // If busy or already stopped, the idle timer remains the fallback.
        }
    }

    public static async Task<NamedPipeClientStream> Open(CancellationToken cancel)
    {
        if(!Ready)throw new UserError("请先安装或更新虚拟网卡服务。");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var ct=timeout.Token;
        try
        {
            using var manager=OpenSCManagerW(null,null,1);manager.Check();
            using var service=OpenServiceW(manager,Name,0x14);service.Check(); // query status, start
            int starts=0;
            while(true)
            {
                ct.ThrowIfCancellationRequested();
                var state=Status(service);
                if(state.State==1)
                {
                    if(++starts>2)throw new UserError("服务未能保持运行，请在网络设置中修复服务。");
                    if(!StartServiceW(service,0,IntPtr.Zero)&&Marshal.GetLastWin32Error()!=1056)
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                else if(state.State==4)
                {
                    var pipe=NewPipe(Channel);
                    try
                    {
                        await pipe.ConnectAsync(900,ct);
                        // Check the live SCM PID before transmitting even one byte of credentials.
                        if(!IsPeer(pipe,Status(service).Pid))
                            throw new UserError("无法确认服务身份，未向其发送配置。");
                        return pipe;
                    }
                    catch(System.TimeoutException){pipe.Dispose();}
                    catch {pipe.Dispose();throw;}
                }
                await Task.Delay(100,ct);
            }
        }
        catch(OperationCanceledException) when(!cancel.IsCancellationRequested)
        { throw new UserError(TunHealth.ServiceBusy); }
        catch(Win32Exception ex) when(ex.NativeErrorCode==1058)
        { throw new UserError(TunHealth.Disabled,ex); }
        catch(Win32Exception ex) when(ex.NativeErrorCode==5)
        { throw new UserError(TunHealth.Permission,ex); }
        catch(Exception ex) when(ex is Win32Exception or UnauthorizedAccessException or IOException)
        { throw new UserError("无法访问虚拟网卡服务，请在网络设置中检查或修复服务。",ex); }
    }
}

// Runs under the Windows Service Control Manager. An idle service exits on its
// own. Closing the pipe tears down the session even if the desktop process died.
internal sealed class TunnelHost(SecurityIdentifier account) : ServiceBase
{
    readonly CancellationTokenSource _shutdown=new();
    Task? _worker;
    protected override void OnStart(string[] args)
    {
        _worker=Task.Run(RunLoop);
    }
    protected override void OnStop()
    {
        _shutdown.Cancel();
        try{_worker?.Wait(TimeSpan.FromSeconds(12));}catch(AggregateException){}
    }
    protected override void OnShutdown()=>OnStop();
    async Task RunLoop()
    {
        var stop=_shutdown.Token;
        try
        {
            var vault=new Vault(TunService.Data);
            var core=new CorePackage(vault);
            while(!stop.IsCancellationRequested)
            {
                using var pipe=TunBroker.Listen(TunService.Channel,account);
                using(var idle=CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    idle.CancelAfter(TimeSpan.FromSeconds(15));
                    await pipe.WaitForConnectionAsync(idle.Token);
                }
                bool endIdle=false;
                try
                {
                    await TunBroker.Serve(pipe,account,
                        (log,p,prefs,ct)=>CoreSession.Start(core,vault,log,p,prefs,false,ct),stop,()=>endIdle=true);
                }
                catch(Exception e) when(e is UnauthorizedAccessException or InvalidOperationException or Win32Exception or IOException){}
                if(endIdle)break;
            }
        }
        catch(OperationCanceledException){}
        catch {ExitCode=1064;}
        finally
        {
            if(!stop.IsCancellationRequested)_=Task.Run(Stop);
        }
    }
    public static int Dispatch(SecurityIdentifier account)
    {
        using var identity=WindowsIdentity.GetCurrent();
        if(!identity.IsSystem||!string.Equals(Environment.ProcessPath,TunService.Binary,StringComparison.OrdinalIgnoreCase))return 51;
        using var host=new TunnelHost(account){ServiceName=TunService.Name,CanStop=true,CanShutdown=true,AutoLog=false};
        Run(host);
        return host.ExitCode;
    }
}
