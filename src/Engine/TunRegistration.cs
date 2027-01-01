using System.ComponentModel;
using System.Security.Principal;
using System.ServiceProcess;

namespace OneClash.Engine;

internal static partial class TunService
{
    static string ProbeRequest=>Path.Combine(Folder,"check-installation-v2");
    static string ProbeReceipt=>Path.Combine(Data,"installation-confirmed-v2");

    // Keep the old image until both registration and a real v2 negotiation
    // have succeeded. A failed undo is distinct from a restored installation.
    internal static int CompleteRegistration(Action register,Action verify,Action undo)
    {
        bool registered=false;
        try
        {
            register();registered=true;
            verify();return 0;
        }
        catch
        {
            try{undo();}catch{return 54;}
            if(registered)return 53;
            throw;
        }
    }
    internal static bool ProbeMatches(string? challenge,string? receipt,uint pid)
        =>pid!=0&&Guid.TryParseExact(challenge,"N",out var id)&&id!=Guid.Empty&&
          receipt==challenge+"/"+pid.ToString(CultureInfo.InvariantCulture);

#if !ONECLASH_TUNNEL
    static async Task MonitorInstallation(Process installing)
    {
        var exit=installing.WaitForExitAsync();
        string? acknowledged=null;
        while(!exit.IsCompleted)
        {
            // A standard user may enter a different administrator's credentials
            // at UAC. Only the bound user can perform the pipe handshake.
            if(File.Exists(ProbeRequest))
            {
                try
                {
                    var marker=new FileInfo(ProbeRequest);
                    TunPermissions.Verify(marker,readable:true);
                    if(marker.Length==32)
                    {
                        string challenge=await File.ReadAllTextAsync(ProbeRequest);
                        if(challenge!=acknowledged&&Guid.TryParseExact(challenge,"N",out _))
                        {
                            await CheckInstalled(challenge);
                            acknowledged=challenge;
                        }
                    }
                }
                catch(Exception e) when(e is not OutOfMemoryException)
                {
                    // The elevated side owns the timeout and rollback. Never
                    // signal success based on a file's presence alone.
                }
            }
            await Task.WhenAny(exit,Task.Delay(250));
        }
        await exit;
    }
#else
    // Shared by service repair, removal and package maintenance. The fixed
    // parent already exists, so two simultaneous first installs cannot race.
    static FileStream MaintenanceLock()
    {
        TunPermissions.CheckParents(Folder);
        return new FileStream(Folder+".maintenance",FileMode.CreateNew,FileAccess.ReadWrite,
            FileShare.None,4096,FileOptions.DeleteOnClose);
    }
    internal static TunReply Acknowledge(TunRequest request)
    {
        using var identity=WindowsIdentity.GetCurrent();
        if(!identity.IsSystem||request.Value is not {Length:32} challenge||
           request!=new TunRequest("verify-install-v2",Value:challenge)||!Guid.TryParseExact(challenge,"N",out var id)||
           id==Guid.Empty)throw new UserError(TunInventory.Changed);
        var file=new FileInfo(ProbeRequest);
        TunPermissions.Verify(file,readable:true);
        if(file.Length!=32||File.ReadAllText(ProbeRequest)!=challenge)throw new UserError(TunInventory.Changed);
        using var receipt=File.Open(ProbeReceipt,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        receipt.Write(Encoding.ASCII.GetBytes(challenge+"/"+Environment.ProcessId.ToString(CultureInfo.InvariantCulture)));
        receipt.Flush(true);
        return new(Environment.ProcessId,Answers:["verified"]);
    }
    static void VerifyRegisteredService(SecurityIdentifier account)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var vault=new Vault(Data);
        var sample=new Profile{Title="服务检查",Body="proxies:\n  - {name: Test, type: socks5, server: 127.0.0.1, port: 9}\nrules: ['MATCH,REJECT']"};
        // Exercise the embedded engine in the private root with -t only.
        CoreSession.Validate(new(vault),vault,sample,new(){Transport=Transport.Local},timeout.Token).GetAwaiter().GetResult();
        if(account.Value==Sid)
        {
            CheckInstalled().GetAwaiter().GetResult();
            return;
        }
        using var manager=OpenSCManagerW(null,null,1);manager.Check();
        using var service=OpenServiceW(manager,Name,4);service.Check();
        string challenge=Guid.NewGuid().ToString("N");
        try
        {
            using(var marker=File.Open(ProbeRequest,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                marker.Write(Encoding.ASCII.GetBytes(challenge));marker.Flush(true);
            }
            while(!timeout.IsCancellationRequested)
            {
                if(File.Exists(ProbeReceipt))
                {
                    var info=new FileInfo(ProbeReceipt);
                    TunPermissions.Verify(info);
                    if(info.Length is >32 and <50)
                    {
                        try
                        {
                            if(ProbeMatches(challenge,File.ReadAllText(ProbeReceipt),RunningPid(service)))return;
                        }
                        catch(IOException){}
                    }
                }
                Thread.Sleep(125);
            }
            throw new UserError(TunInventory.Changed);
        }
        finally
        {
            foreach(string file in new[]{ProbeRequest,ProbeReceipt})
                if(File.Exists(file)){TunPermissions.Verify(new FileInfo(file),readable:file==ProbeRequest);File.Delete(file);}
        }
    }
    static void StopRegistered(ServiceHandle scm)
    {
        using var controller=new ServiceController(Name);
        var watch=Stopwatch.StartNew();
        // A crashing worker may transition directly from StartPending to
        // Stopped. Waiting for Running would prevent registration rollback.
        while(controller.Status==ServiceControllerStatus.StartPending)
        {
            if(watch.Elapsed>=TimeSpan.FromSeconds(15))throw new System.ServiceProcess.TimeoutException();
            Thread.Sleep(100);
            controller.Refresh();
        }
        if(controller.Status==ServiceControllerStatus.Stopped)return;
        using var handle=OpenServiceW(scm,Name,4);handle.Check();
        var pid=Status(handle).Pid;
        Process? worker=null;
        if(pid>0)
        {
            try{worker=Process.GetProcessById((int)pid);}catch(ArgumentException){}
        }
        using var running=worker;
        if(controller.Status!=ServiceControllerStatus.StopPending)controller.Stop(false);
        controller.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(20));
        if(running!=null&&!running.WaitForExit(5000))throw new System.ServiceProcess.TimeoutException();
    }
    static void Unregister(ServiceHandle manager)
    {
        using var service=OpenServiceW(manager,Name,Rights);service.Check();
        if(!DeleteService(service))throw new Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error());
    }
    static void RemovePrivateData()
    {
        foreach(string name in new[]{TunLedger.Name,TunLedger.Name+".bak",Path.GetFileName(ProbeRequest)})
        {
            var path=Path.Combine(Folder,name);
            if(!File.Exists(path))continue;
            TunPermissions.Verify(new FileInfo(path),readable:true);
            File.Delete(path);
        }
        if(Directory.Exists(Data))
        {
            var entries=TunPermissions.PrivateTree(Data);
            foreach(var item in entries.AsEnumerable().Reverse())
            {
                TunPermissions.Verify(item);
                item.Delete();
            }
        }
        if(Directory.Exists(Folder)&&!Directory.EnumerateFileSystemEntries(Folder).Any())Directory.Delete(Folder);
    }
#endif
}
