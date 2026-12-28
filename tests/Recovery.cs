using System.Diagnostics;
using System.IO;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    sealed class CountingProxy:IProxyBackend
    {
        internal int Applied;
        public ProxyValues Current=new(1,"","","");
        public ProxyValues Read()=>Current;
        public void Set(ProxyValues values)
        {
            if((values.Flags&2)!=0)Interlocked.Increment(ref Applied);
            Current=values;
        }
    }
    sealed record OwnerInfo(string Root,int Pid,int Port,ProxyValues Values);
    static async Task RunCrashOwner(Vault vault)
    {
        using var target=new LocalServer();
        var settings=new Preferences{Port=WindowsIntegration.FreePort(),Transport=Transport.SystemProxy};
        var profile=Single($"proxies: [{{name: R, type: http, server: 127.0.0.1, port: {target.Port}}}]");
        vault.Save(new ClientState{Settings=settings}.Put(profile));
        await using var client=new Client(vault,new FakeInternet());
        await client.Initialize();await client.Connect();
        Console.WriteLine(JsonSerializer.Serialize(new OwnerInfo(vault.Root,client.Runtime!.ProcessId,settings.Port,client.Proxy.Current())));
        await Task.Delay(TimeSpan.FromSeconds(35));
    }
    static async Task CrashOwner(Vault root)
    {
        string temp=Directory.CreateDirectory(Path.Combine(root.Root,"crash-owner")).FullName;
        var start=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"OneClash.Tests.exe"),"--crash-owner")
            {UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true};
        start.Environment["TEMP"]=start.Environment["TMP"]=temp;
        using var owner=Process.Start(start)??throw new IOException();
        try
        {
            string line=await owner.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20))??throw new EndOfStreamException();
            var info=JsonSerializer.Deserialize<OwnerInfo>(line)??throw new InvalidDataException();
            if(!Path.GetFullPath(info.Root).StartsWith(temp+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("test owner escaped its temp directory");
            using var core=Process.GetProcessById(info.Pid);
            Expect(!core.HasExited&&!WindowsIntegration.PortAvailable(info.Port),"a separate test client owns a running core");
            owner.Kill(); // parent only; the production job must reap its own child
            await owner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await core.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            var vault=new Vault(info.Root);
            var backend=new FakeInternet{Current=info.Values};
            Expect(File.Exists(vault.CrashRecord)&&WindowsIntegration.PortAvailable(info.Port),
                "abrupt client death releases the real listener and preserves the proxy journal");
            await using var next=new Client(vault,backend);
            await next.Initialize();
            Expect(backend.Current==new FakeInternet().Current&&!File.Exists(vault.CrashRecord)&&!next.Connected,
                "restart restores the owned proxy in isolation without silently starting a session");
            await next.Connect();await next.Disconnect();
            Expect(WindowsIntegration.PortAvailable(info.Port),"a new session works after abrupt parent loss");
        }
        finally{if(!owner.HasExited)owner.Kill();}
    }
    static async Task CheckRecovery(Vault root)
    {
        using var endpoint=new LocalServer();
        var vault=new Vault(Path.Combine(root.Root,"stop-order"));
        var prefs=new Preferences{Port=WindowsIntegration.FreePort(),Transport=Transport.SystemProxy};
        var p=Single($"proxies: [{{name: R, type: http, server: 127.0.0.1, port: {endpoint.Port}}}]");
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        var proxy=new CountingProxy();
        await using var app=new Client(vault,proxy);
        await app.Initialize();
        async Task Eventually(Func<bool> ready)
        {
            var time=Stopwatch.StartNew();
            while(!ready()&&time.ElapsedMilliseconds<7500)await Task.Delay(20);
            if(!ready())throw new Exception("recovery did not reach the expected state");
        }
        void Interrupt()
        {
            using var child=Process.GetProcessById(app.Runtime!.ProcessId);
            if(child.MainModule?.FileName is not {} exe||
                !Path.GetFullPath(exe).StartsWith(vault.Root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new Exception("unexpected core path");
            child.Kill();
        }
        static async Task Canceled(Task pending)
        {
            try{await pending;}catch(OperationCanceledException){}
        }
        int violations=0;
        async Task Queued(string name,Func<Task> start)
        {
            int before=proxy.Applied;
            var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var barrier=app.UpdateTunnel(app.Runtime,Ct,()=>release.Task);
            var earlier=start();
            var stop=app.Disconnect();
            release.SetResult();
            await Task.WhenAll(barrier,Canceled(earlier),stop).WaitAsync(TimeSpan.FromSeconds(10));
            int tookOver=proxy.Applied-before;
            Console.WriteLine($"STOP_ORDER {name} takeover={tookOver} end={app.Connected} flags={proxy.Read().Flags}");
            if(tookOver!=0)violations+=tookOver;
            Expect(!app.Connected&&app.Runtime==null&&proxy.Read().Flags==1&&WindowsIntegration.PortAvailable(prefs.Port),
                name+" ends with a clean disconnect");
        }
        await Queued("pending automatic connect",()=>app.ConnectAutomatically());
        Task? stopWhileStarting=null;
        void CancelStartup()
        {
            if(app.Connecting&&stopWhileStarting==null)stopWhileStarting=app.Disconnect();
        }
        app.Changed+=CancelStartup;
        try{await Canceled(app.Connect());}finally{app.Changed-=CancelStartup;}
        await stopWhileStarting!;
        Expect(!app.Connected&&proxy.Applied==0,"disconnect interrupts an active startup before proxy changes");
        await app.Connect();
        await Queued("pending restart",()=>app.Restart());
        await app.Connect();
        await Queued("pending transport edit",()=>app.Customize(app.Prefs with {Port=WindowsIntegration.FreePort()}));
        await app.Connect();
        Interrupt();await Eventually(()=>app.Recovering);
        int applied=proxy.Applied;
        await app.Disconnect();
        app.Resumed();
        await Task.Delay(1150);
        Expect(!app.Recovering&&!app.Connected&&proxy.Applied==applied&&proxy.Read().Flags==1,
            "stop cancels scheduled retry and a later resume does not reclaim the proxy");
        await app.Customize(app.Prefs with {Reconnect=false});
        await app.Connect();Interrupt();
        await Eventually(()=>app.Runtime==null&&!app.Changing);
        Expect(!app.Recovering&&proxy.Read().Flags==1&&!vault.Load().Settings.Reconnect,
            "ordinary recovery leaves a failed session offline and persists the policy");
        await app.Customize(app.Prefs with {Reconnect=true});
        await app.Connect();Interrupt();await Eventually(()=>app.Recovering);
        await Eventually(()=>app.Connected&&!app.Recovering);
        Expect(proxy.Applied==applied+3&&app.Proxy.OwnsCurrent(),"new explicit start and automatic recovery work after a stop");
        await app.Disconnect();
        Expect(violations==0,"stop prevents even transient old connections");
        await CrashOwner(root);
    }
}
