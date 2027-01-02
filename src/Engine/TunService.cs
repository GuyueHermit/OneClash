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
    internal const string Channel2="OneClash.Tunnel.v2";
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
            try
            {
                using var svc=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+Name);
                return svc==null?null:svc.GetValue("ImagePath") as string??"";
            }
            // An unreadable registration cannot be taken over as a new install.
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {return "";}
        }
    }
    public static bool Installed=>string.Equals(RegisteredPath,ImagePath(Sid),StringComparison.OrdinalIgnoreCase);
    public static bool Conflict=>RegisteredPath is {} path && !path.Equals(ImagePath(Sid),StringComparison.OrdinalIgnoreCase);
    // An installed 1.x service is recognized for maintenance but cannot speak
    // the v2 protocol. Ask for an update instead of failing only at connect.
    internal static bool NeedsSetup(bool installed,bool ready,bool administrator,bool hasV2)=>installed&&!hasV2||!ready&&!administrator;
    // v1 pipe compatibility is independent of the new optional member
    // proofs. Older services keep route guards and UDP isolation.
    private static bool IsLegacyV2Host(string? version)=>version is "2.0.0.0" or "2.0.1.0" or "2.0.2.0" or "2.0.3.0" or "2.0.4.0";
    private static bool IsV2Host(string? version)=>IsLegacyV2Host(version)||version==ProductInfo.Version+".0";
    private static bool SupportsRouteGuard(string? version)=>IsV2Host(version)||
        version is "1.3.7.0" or "1.4.0.0" or "1.5.0.0" or "1.6.0.0" or "1.7.0.0" or "1.7.1.0" or "1.8.0.0" or "1.8.1.0" or "1.8.2.0";
    private static bool SupportsUdpIsolation(string? version)=>SupportsRouteGuard(version)||version is "1.3.5.0" or "1.3.6.0";
    internal static bool SupportsIdleExit(string? version)=>SupportsUdpIsolation(version)||
        version is "1.3.0.0" or "1.3.1.0" or "1.3.2.0" or "1.3.3.0" or "1.3.4.0";
    internal static bool CompatibleHost(string? version)=>SupportsIdleExit(version)||version is "1.1.0.0" or "1.2.0.0" or "1.2.1.0" or "1.2.2.0" or "1.2.3.0" or "1.2.4.0" or "1.2.5.0" or "1.2.6.0";
    internal static bool CurrentHost
    {
        get
        {
            try{return Installed&&SupportsIdleExit(FileVersionInfo.GetVersionInfo(Binary).FileVersion);}
            catch{return false;}
        }
    }
    // Read only. Opening diagnostics must not start the service, claim the
    // single controller pipe, or imply a VPN is connected merely from a PID.
    internal readonly record struct HostStatus(string? FileVersion,uint State,bool Disabled)
    {
        internal bool Supported=>CompatibleHost(FileVersion);
        internal bool Modern=>SupportsIdleExit(FileVersion);
        internal bool HasUdpIsolation=>SupportsUdpIsolation(FileVersion);
        internal bool HasRouteGuard=>SupportsRouteGuard(FileVersion);
        // A known service binary permits attempting negotiation. It does not
        // imply support for an engine, its network stack or an address family.
        internal bool HasV2=>IsV2Host(FileVersion);
        internal bool CanMaintain=>HasV2&&FileVersion==ProductInfo.Version+".0";
        internal bool SupportsFamily=>FileVersion=="1.8.2.0"||HasV2;
        internal bool ReadsAddressPolicy=>HasUdpIsolation||FileVersion=="1.3.4.0";
        internal bool UpdateAvailable=>Supported&&Version.TryParse(FileVersion,out var v)&&v<new Version(ProductInfo.Version+".0");
        internal bool UpgradeWithApp=>!Disabled&&UpdateAvailable;
        internal bool LegacyGeo=>Supported&&Version.TryParse(FileVersion,out var v)&&v<new Version(1,2,6,0);
        internal string Summary
        {
            get
            {
                string label=Supported?"服务 "+new Version(FileVersion!).ToString(3):"服务版本未知";
                string state=State switch
                {
                    1=>"未运行",2=>"正在启动",3=>"正在停止",4=>"运行中",
                    5=>"正在恢复",6=>"正在暂停",7=>"已暂停",_=>"状态未知"
                };
                return label+" · "+state+(Disabled?" · 已禁用":"");
            }
        }
    }
    internal static HostStatus InspectHost()
    {
        if(!Installed)return default;
        string? version=null;
        bool disabled=false;
        uint state=0;
        try{version=FileVersionInfo.GetVersionInfo(Binary).FileVersion;}
        catch(Exception e) when(e is not OutOfMemoryException){}
        try
        {
            using var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+Name);
            disabled=key?.GetValue("Start") is 4;
            using var manager=OpenSCManagerW(null,null,1);manager.Check();
            using var service=OpenServiceW(manager,Name,4);service.Check();
            state=Status(service).State;
        }
        catch(Exception e) when(e is not OutOfMemoryException){}
        return new(version,state,disabled);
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
#if ONECLASH_TUNNEL
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool QueryServiceConfig2W(ServiceHandle service,int level,IntPtr data,int size,out int needed);
    [StructLayout(LayoutKind.Sequential)]
    struct Failures
    {
        public uint Reset;
        public IntPtr Message,Command;
        public uint Count;
        public IntPtr Actions;
    }
    internal static bool HasRecovery()
    {
        using var manager=OpenSCManagerW(null,null,1);manager.Check();
        using var service=OpenServiceW(manager,Name,1);service.Check();
        var buffer=Marshal.AllocHGlobal(8192);
        try
        {
            if(!QueryServiceConfig2W(service,2,buffer,8192,out _))return false;
            var config=Marshal.PtrToStructure<Failures>(buffer);
            if(config.Count<2||config.Count>32||config.Actions==IntPtr.Zero)return false;
            for(int i=0;i<2;i++)
                if(Marshal.ReadInt32(config.Actions,i*8)!=1||Marshal.ReadInt32(config.Actions,i*8+4) is <1000 or >30000)return false;
            return true;
        }
        finally{Marshal.FreeHGlobal(buffer);}
    }
#endif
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

    // Windows may retire an idle host while a new connection is opening.
    // A new PID requires a fresh attempt, never reuse the previous handle.
    internal static async Task<NamedPipeClientStream?> ConnectToHost(string channel,uint expected,
        Func<uint> livePid,int waitMs,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(expected==0)return null;
        var pipe=NewPipe(channel);
        bool retained=false;
        try
        {
            await pipe.ConnectAsync(waitMs,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if(livePid()!=expected)return null;
            if(!IsPeer(pipe,expected))throw new UserError("无法确认服务身份，未向其发送配置。");
            retained=true;
            return pipe;
        }
        catch(System.TimeoutException){return null;}
        // No request has been sent. Allow a bounded retry if the pipe closed
        // during the handshake, but never retry access or identity failures.
        catch(IOException e) when((e.HResult&0xffff) is 2 or 109 or 231 or 232 or 233){return null;}
        finally{if(!retained)pipe.Dispose();}
    }

    static uint RunningPid(ServiceHandle service)=>Status(service) is {State:4} state?state.Pid:0;

    internal static async Task VerifyVersion(Stream pipe,CancellationToken token)
    {
        await TunProtocol.Write(pipe,new TunRequest("version"),token);
        var result=await TunProtocol.Read<TunReply>(pipe,token);
        if(result.Error==DnsStatus.RepairNotice)throw new UserError(DnsStatus.RepairNotice);
        // Post-install verification must acknowledge the new worker itself.
        // Normal connects may still use a compatible, older installation.
        if(result.Error!=null||result.Answers is not [ProductInfo.Version,var installed]||installed!=ProductInfo.CoreVersion)
            throw new UserError("虚拟网卡服务版本不匹配，请在网络设置中修复。");
    }
    static async Task CheckInstalled(string? challenge=null)
    {
        try
        {
            using var pipe=await Open(CancellationToken.None,true);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var hello=await TunProtocol.Negotiate(pipe,null,timeout.Token);
            if(hello.HostVersion!=ProductInfo.Version)throw new UserError(TunInventory.Changed);
            if(challenge!=null)
            {
                await TunProtocol.Write(pipe,new TunRequest("verify-install-v2",Value:challenge),timeout.Token);
                var result=await TunProtocol.Read<TunReply>(pipe,timeout.Token,1024);
                if(result.Answers is not ["verified"]||result.Error!=null||!IsPeer(pipe,(uint)result.Pid))
                    throw new UserError(TunInventory.Changed);
            }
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
            using(var pipe=await ConnectToHost(Channel,state.Pid,()=>RunningPid(service),1000,timeout.Token).ConfigureAwait(false))
            {
                if(pipe==null||!await RequestIdleExit(pipe,timeout.Token).ConfigureAwait(false))return;
            }
            while(Status(service) is {State:4} current&&current.Pid==state.Pid)
                await Task.Delay(60,timeout.Token).ConfigureAwait(false);
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            // If busy or already stopped, the idle timer remains the fallback.
        }
    }

    public static async Task<NamedPipeClientStream> Open(CancellationToken cancel,bool v2=false)
    {
        if(!Ready)throw new UserError("请先安装或更新虚拟网卡服务。");
        if(v2&&!InspectHost().HasV2)throw new UserError(TunProtocol.UpgradeService);
#if !ONECLASH_TUNNEL
        using var distributed=v2?await Task.Run(OpenWorker,cancel):null;
        using var trusted=distributed!=null?await Task.Run(()=>VerifyCompatibleWorker(distributed),cancel):null;
#endif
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
                    var pipe=await ConnectToHost(v2?Channel2:Channel,state.Pid,()=>RunningPid(service),900,ct).ConfigureAwait(false);
                    if(pipe!=null)return pipe;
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

    // Listen on both *names* but serve exactly one client across them.
    // Close the losing endpoint before reading a single configuration byte.
    internal static async Task<(NamedPipeServerStream Pipe,bool V2)> Accept(string legacy,string modern,
        SecurityIdentifier sid,CancellationToken ct)
    {
        using var wait=CancellationTokenSource.CreateLinkedTokenSource(ct);
        NamedPipeServerStream? first=null,second=null;
        try
        {
            first=TunBroker.Listen(legacy,sid);
            second=TunBroker.Listen(modern,sid);
            var a=first.WaitForConnectionAsync(wait.Token);
            var b=second.WaitForConnectionAsync(wait.Token);
            var ready=await Task.WhenAny(a,b);
            wait.Cancel();
            try{await (ready==a?b:a);}catch(OperationCanceledException){}
            await ready;
            ct.ThrowIfCancellationRequested();
            var winner=ready==a?first:second;
            if(ready==a)first=null;else second=null;
            return(winner,ready==b);
        }
        finally{first?.Dispose();second?.Dispose();}
    }
    protected override void OnStart(string[] args)
    {
        _worker=Task.Run(RunLoop);
    }
    protected override void OnStop()
    {
        _shutdown.Cancel();
        // Allow a bounded DNS rollback before the normal core and adapter shutdown.
        try{_worker?.Wait(TimeSpan.FromSeconds(18));}catch(AggregateException){}
    }
    protected override void OnShutdown()=>OnStop();
    async Task RunLoop()
    {
        var stop=_shutdown.Token;
        try
        {
            var ledger=TunLedger.Open();
            ledger.Recover();
            while(!stop.IsCancellationRequested)
            {
                bool recoveryRequired=false;
#if ONECLASH_TUNNEL
                recoveryRequired=!await NrptStore.Recover();
#endif
                using var idle=CancellationTokenSource.CreateLinkedTokenSource(stop);
                idle.CancelAfter(TimeSpan.FromSeconds(15));
                var opened=await Accept(TunService.Channel,TunService.Channel2,account,idle.Token);
                using var pipe=opened.Pipe;
                var lease=opened.V2?new TunLease(ledger,
                    async (package,log,p,prefs,ct)=>await CoreSession.Start(EngineStore.ProtectedReplica(),package,p,prefs,ct,log),
                    (package,p,prefs,ct)=>EngineWorker.Validate(EngineStore.ProtectedReplica(),package??MihomoLock.Factory,p,prefs,ct)):null;
                bool endIdle=false;
                try
                {
                    await TunBroker.Serve(pipe,account,
                        (log,p,prefs,ct)=>CoreSession.Start(EngineStore.ProtectedReplica(),MihomoLock.Factory,p,prefs,ct,log),stop,()=>endIdle=true,recoveryRequired,lease);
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
