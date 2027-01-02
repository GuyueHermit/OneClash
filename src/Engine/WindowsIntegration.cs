using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.Net.Sockets;

namespace OneClash.Engine;

internal static class WindowsIntegration
{
    public static bool IsAdministrator
    {
        get
        {
            using var token=WindowsIdentity.GetCurrent();
            return token.IsSystem||new WindowsPrincipal(token).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }
    private const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    public static string StartupCommand(bool silent)=>$"\"{Environment.ProcessPath}\" --startup"+(silent?" --silent":"");
    internal static string? RegisteredStartup
    {
        get { using var key=Registry.CurrentUser.OpenSubKey(RunKey); return key?.GetValue("OneClash") as string; }
    }
    public static bool StartupEnabled=>RegisteredStartup!=null;
    internal static bool StartupMatches(string? command,bool silent)=>string.Equals(command?.Trim(),StartupCommand(silent),StringComparison.OrdinalIgnoreCase);
    public static void SetStartup(bool enabled,bool silent)
    {
        using var key=Registry.CurrentUser.CreateSubKey(RunKey,true);
        if(enabled) key.SetValue("OneClash",StartupCommand(silent),RegistryValueKind.String);
        else key.DeleteValue("OneClash",false);
    }
    // A bind is a preflight, never a reservation. Recheck ownership after
    // the core starts. Mixed HTTP/SOCKS needs the same port for TCP and UDP.
    static bool TryPort(int preferred,bool lan,out int selected)
    {
        selected=0;
        try
        {
            var address=lan?(Socket.OSSupportsIPv6?IPAddress.IPv6Any:IPAddress.Any):IPAddress.Loopback;
            using var tcp=new Socket(address.AddressFamily,SocketType.Stream,ProtocolType.Tcp){ExclusiveAddressUse=true};
            using var udp=new Socket(address.AddressFamily,SocketType.Dgram,ProtocolType.Udp){ExclusiveAddressUse=true};
            if(address==IPAddress.IPv6Any)tcp.DualMode=udp.DualMode=true;
            tcp.Bind(new IPEndPoint(address,preferred));
            var endpoint=(IPEndPoint)tcp.LocalEndPoint!;
            udp.Bind(endpoint);
            selected=endpoint.Port;
            return selected is >=1024 and <=65535;
        }
        catch(SocketException){return false;}
    }
    public static bool PortAvailable(int port,bool lan=false)=>port is >=1024 and <=65535&&TryPort(port,lan,out _);
    public static int FreePort(bool lan=false,int after=0)
    {
        // Prefer a nearby port, then skip long Windows reservation ranges.
        for(int i=1;after>=1024&&i<=16&&after+i<=65535;i++)
            if(TryPort(after+i,lan,out int next))return next;
        for(int attempt=0;attempt<32;attempt++)
            if(TryPort(attempt==0?0:Random.Shared.Next(16384,65536),lan,out int port)&&port!=after)return port;
        throw new UserError("暂时没有可用的混合端口，请稍后重试。");
    }
    internal static string PortBusy(int port)=>$"端口 {port} 已被占用。请在设置中更改混合端口。";
    internal static Preferences AvailablePort(Preferences settings)
    {
        settings.ValidatePort();
        if(PortAvailable(settings.Port,settings.AllowLan))return settings;
        if(settings.FixedPort)throw new UserError(PortBusy(settings.Port));
        return settings with{Port=FreePort(settings.AllowLan,settings.Port)};
    }
    [DllImport("iphlpapi.dll")] static extern uint GetExtendedTcpTable(IntPtr p,ref int size,bool order,int family,int cls,uint reserved);
    [DllImport("iphlpapi.dll")] static extern uint GetExtendedUdpTable(IntPtr p,ref int size,bool order,int family,int cls,uint reserved);
    public static bool OwnsMixedPort(int port,int pid)=>OwnsPort(port,pid)&&OwnsPort(port,pid,true);
    public static bool OwnsPort(int port,int pid,bool udp=false)
    {
        uint Query(IntPtr table,ref int length,int af)=>udp
            ?GetExtendedUdpTable(table,ref length,false,af,1,0)
            :GetExtendedTcpTable(table,ref length,false,af,3,0);
        // IPv4 or dual-stack IPv6 listener. Read only the local owner, never remote endpoints.
        foreach(int af in new[]{2,23})
        {
            int len=0;
            Query(IntPtr.Zero,ref len,af);
            if(len<=4 || len>16*1024*1024) continue;
            len+=4096; // Other applications can open sockets between the two queries.
            var table=Marshal.AllocHGlobal(len);
            try
            {
                if(Query(table,ref len,af)!=0) continue;
                int size=udp?(af==2?12:28):(af==2?24:56);
                int offset=af==2?(udp?4:8):20;
                int count=Marshal.ReadInt32(table);
                for(int i=0; i<count && 4+(i+1)*size<=len; i++)
                {
                    var row=table+4+i*size;
                    if(Marshal.ReadInt32(row,size-4)==pid && Marshal.ReadByte(row,offset)*256+Marshal.ReadByte(row,offset+1)==port)
                        return true;
                }
            }
            finally { Marshal.FreeHGlobal(table); }
        }
        return false;
    }
}

// Children never outlive the process, including if the UI is ended by Task Manager.
internal sealed class ChildJob : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long PerProcessTime,PerJobTime;
        public uint Flags;
        public nuint MinimumSet, MaximumSet;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass,SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Limits
    {
        public BasicLimits Basic;
        public ulong ReadOps,WriteOps,OtherOps,ReadBytes,WriteBytes,OtherBytes;
        public nuint ProcessMemory,JobMemory,PeakProcessMemory,PeakJobMemory;
    }
    [DllImport("kernel32.dll",SetLastError=true)] static extern SafeFileHandle CreateJobObjectW(IntPtr attributes,IntPtr name);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetInformationJobObject(SafeFileHandle job,int cls,ref Limits limits,int size);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool AssignProcessToJobObject(SafeFileHandle job,SafeProcessHandle process);
    readonly SafeFileHandle handle;
    public ChildJob()
    {
        handle=CreateJobObjectW(IntPtr.Zero,IntPtr.Zero);
        Limits limits=new() { Basic=new(){Flags=0x2000} }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if(handle.IsInvalid || !SetInformationJobObject(handle,9,ref limits,Marshal.SizeOf<Limits>()))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    public void Assign(Process p)
    {
        if(!AssignProcessToJobObject(handle,p.SafeHandle))
        {
            var error=new Win32Exception(Marshal.GetLastWin32Error());
            if(!p.HasExited) p.Kill();
            throw error;
        }
    }
    public void Dispose()=>handle.Dispose();
}

#if !ONECLASH_TUNNEL
internal sealed record ProxyValues(int Flags,string Server,string Bypass,string Pac)
{
    public bool Enabled=>(Flags&2)!=0;
}
internal interface IProxyBackend
{
    ProxyValues Read();
    void Set(ProxyValues value);
}
internal sealed class InternetOptions : IProxyBackend
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Option { public int Key; public IntPtr Value; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Options { public int Size; public IntPtr Connection; public int Count; public int Error; public IntPtr Pointer; }
    [DllImport("wininet.dll",SetLastError=true)] static extern bool InternetQueryOptionW(IntPtr internet,int option,ref Options list,ref int size);
    [DllImport("wininet.dll",SetLastError=true)] static extern bool InternetSetOptionW(IntPtr internet,int option,ref Options list,int size);
    [DllImport("wininet.dll",SetLastError=true,EntryPoint="InternetSetOptionW")] static extern bool Notify(IntPtr internet,int option,IntPtr ptr,int size);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr p);

    public ProxyValues Read()=>Exchange(null);
    public void Set(ProxyValues value)
    {
        Exchange(value);
        Notify(0,39,0,0); Notify(0,37,0,0);
    }
    static ProxyValues Exchange(ProxyValues? desired)
    {
        const int PerConnection=75;
        int stride=Marshal.SizeOf<Option>();
        var data=new Options { Size=Marshal.SizeOf<Options>(), Count=4, Pointer=Marshal.AllocHGlobal(4*stride) };
        IntPtr At(int i)=>data.Pointer+i*stride;
        Option ReadAt(int i)=>Marshal.PtrToStructure<Option>(At(i));
        string Text(int i)=>Marshal.PtrToStringUni(ReadAt(i).Value)??"";
        string[] values=["",desired?.Server??"",desired?.Bypass??"",desired?.Pac??""];
        for(int i=0;i<4;i++)
        {
            var opt=new Option { Key=i==0 ? (desired==null?10:1) : i+1,
                Value=i==0?(IntPtr)(desired?.Flags??0):desired==null?IntPtr.Zero:Marshal.StringToHGlobalUni(values[i]) };
            Marshal.StructureToPtr(opt,At(i),false);
        }
        try
        {
            int size=data.Size;
            if(desired!=null)
            {
                if(!InternetSetOptionW(0,PerConnection,ref data,size)) throw new UserError("Windows 拒绝写入系统代理设置。",new Win32Exception());
                return desired;
            }
            if(!InternetQueryOptionW(0,PerConnection,ref data,ref size)) throw new UserError("无法读取系统代理，已停止切换以保护原设置。",new Win32Exception());
            return new((int)ReadAt(0).Value,Text(1),Text(2),Text(3));
        }
        finally
        {
            for(int i=1;i<4;i++)
            {
                var ptr=ReadAt(i).Value;
                if(ptr==IntPtr.Zero) continue;
                if(desired==null) GlobalFree(ptr); else Marshal.FreeHGlobal(ptr);
            }
            Marshal.FreeHGlobal(data.Pointer);
        }
    }
}

internal sealed class ProxyChangedException() : Exception("系统代理已在其他应用中修改，已取消连接并保留当前设置。");

internal sealed class ProxyLease(Vault vault,IProxyBackend backend,bool watch)
{
    private sealed record Snapshot(ProxyValues Before, ProxyValues Applied, string Id);
    private EventWaitHandle? _stop;
    private string? _id;
    static string GuardEvent(string id)=>@"Local\OneClash.Proxy."+id;
    public bool Active => _id!=null;
    ProxyValues? _applied;
    public ProxyValues? Previous { get; private set; }
    public bool OwnsCurrent()=>_applied!=null && Matches(backend.Read(),_applied);
    public ProxyValues Current()=>backend.Read();
    public bool HasExternalProxy=>(Current().Flags&6)!=0;
    public void CheckUnchanged(ProxyValues? expected)
    {
        if(expected!=null && backend.Read()!=expected)throw new ProxyChangedException();
    }
    public void Apply(int port,string bypass,ProxyValues? expected=null)
    {
        if(Active||File.Exists(vault.CrashRecord)) Restore();
        var before=backend.Read();
        if(expected!=null && before!=expected)throw new ProxyChangedException();
        var desired=new ProxyValues(3,"127.0.0.1:"+port,bypass,"");
        var id=Guid.NewGuid().ToString("N");
        Vault.Write(vault.CrashRecord,new Snapshot(before,desired,id));
        _id=id;Previous=before;_applied=desired;
        try
        {
            if(watch)
            {
                _stop=new EventWaitHandle(false,EventResetMode.ManualReset,GuardEvent(_id));
                using var watcher=Process.Start(new ProcessStartInfo(Environment.ProcessPath!) {
                    Arguments=$"--proxy-guard {Environment.ProcessId} {_id}",UseShellExecute=false,CreateNoWindow=true
                }) ?? throw new UserError("无法启动系统代理恢复助手。");
            }
            CheckUnchanged(expected);
            backend.Set(desired);
            var actual=backend.Read();
            if(!Matches(actual,desired))
            {
                throw new UserError("代理设置已被 Windows 策略或其他应用接管。");
            }
            _applied=actual;
            if(actual!=desired) Vault.Write(vault.CrashRecord,new Snapshot(before,actual,_id));
        }
        catch { Restore();throw; }
    }
    static bool SameEndpoint(ProxyValues current,ProxyValues applied)=>current.Enabled &&
        current.Server.Equals(applied.Server,StringComparison.OrdinalIgnoreCase);
    static bool SameBypass(ProxyValues a,ProxyValues b)=>a.Bypass.TrimEnd(';')==b.Bypass.TrimEnd(';');
    static bool SameAutomatic(ProxyValues a,ProxyValues b)=>(a.Flags&12)==(b.Flags&12) && a.Pac==b.Pac;
    static bool Matches(ProxyValues a,ProxyValues b)=>SameEndpoint(a,b)&&SameAutomatic(a,b)&&SameBypass(a,b);

    // A change to the exceptions or PAC ends our right to manage the full
    // settings, but the manual endpoint still dies with this session.
    static ProxyValues ReleaseEndpoint(ProxyValues current,Snapshot record)
    {
        var restored=record.Before;
        if(!SameAutomatic(current,record.Applied))
            restored=restored with {Flags=(current.Flags & ~2) | 1,Pac=current.Pac};
        if(!SameBypass(current,record.Applied))
            restored=restored with {Bypass=current.Bypass};
        return restored;
    }
    public bool Restore(string? requiredId=null)
    {
        using var mutex=new Mutex(false,@"Local\OneClash.ProxyRestore."+WindowsIdentity.GetCurrent().User?.Value);
        try { if(!mutex.WaitOne(TimeSpan.FromSeconds(5))) throw new UserError("代理恢复助手忙，请稍后重试。"); }
        catch(AbandonedMutexException) { }
        bool complete=false;
        try
        {
            // A running client also knows the values it actually applied. A deleted or
            // locked crash file must not leave Windows pointing to a stopped local port.
            Snapshot? live=_id!=null && Previous!=null && _applied!=null ? new(Previous,_applied,_id) : null;
            Snapshot? disk=null;
            bool readable=true;
            try { disk=Vault.Read<Snapshot>(vault.CrashRecord); }
            catch(FileNotFoundException){ }
            catch(Exception e) when(live!=null && e is IOException or UnauthorizedAccessException){readable=false;}
            catch(Exception e) when(live!=null && e is InvalidDataException or JsonException or System.Security.Cryptography.CryptographicException){ }
            // A later session owns the file, even if both happened to use the same port.
            if(disk!=null && live!=null && disk.Id!=live.Id){complete=true;return false;}
            var record=live??disk;
            if(record==null || (requiredId!=null && record.Id!=requiredId))return false;
            var current=backend.Read();
            bool ours=SameEndpoint(current,record.Applied);
            if(ours)backend.Set(ReleaseEndpoint(current,record));
            complete=true;
            if(readable)
            {
                try { File.Delete(vault.CrashRecord); }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){ }
            }
            return ours;
        }
        finally
        {
            // If WinINet failed, keep both snapshots and the guard for another attempt.
            if(complete)
            {
                _stop?.Set();_stop?.Dispose();_stop=null;_id=null;_applied=null;Previous=null;
            }
            mutex.ReleaseMutex();
        }
    }

    public static void Guard(int pid,string id)
    {
        if(!Guid.TryParseExact(id,"N",out _)) return;
        try
        {
            using var parent=Process.GetProcessById(pid);
            using var done=EventWaitHandle.OpenExisting(GuardEvent(id));
            while(!parent.HasExited) if(done.WaitOne(1000))return;
        }
        catch(ArgumentException) { }
        catch(WaitHandleCannotBeOpenedException) { }
        var vault=new Vault(Vault.DefaultDirectory);
        var lease=new ProxyLease(vault,new InternetOptions(),false);
        for(int retry=0; ;retry++)
        {
            try { lease.Restore(id);return; }
            catch(Exception e) when(retry<3 && e is IOException or UserError or UnauthorizedAccessException)
            { Thread.Sleep(250*(retry+1)); }
        }
    }
}
#endif
