using System.Diagnostics;
using System.IO;
using System.Reflection;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    sealed class RecoverySession(Catalog catalog) : IEngineSession
    {
        internal int SelectCalls,ReloadCalls;
        internal bool Restored,RolledBack;
        internal TimeSpan ReadyAfter=TimeSpan.FromSeconds(18);
        public Catalog Catalog {get;}=catalog;
        public int ProcessId=>4242;
        public bool Alive=>true;
        public bool Probe=>false;
        public event Action<IEngineSession>? Exited {add{} remove{}}
        public Task Reload(Profile profile,Preferences settings,CancellationToken ct)
        {
            ReloadCalls++;RolledBack=true;return Task.CompletedTask;
        }
        public async Task Select(string group,string name,CancellationToken ct)
        {
            SelectCalls++;
            if(SelectCalls==1)throw new UserError("模拟入口切换失败。");
            await TunHealth.Recover(async token=>{await Task.Delay(ReadyAfter,token);return true;},ct);
            Restored=true;
        }
        public Task ChangeMode(Routing mode,CancellationToken ct)=>Task.CompletedTask;
        public Task Drop(string? id,CancellationToken ct)=>Task.CompletedTask;
        public Task RefreshProvider(string name,bool rules,CancellationToken ct)=>Task.CompletedTask;
        public Task Flush(bool fake,CancellationToken ct)=>Task.CompletedTask;
        public Task UpdateGeo(CancellationToken ct)=>Task.CompletedTask;
        public Task<string[]> Resolve(string host,CancellationToken ct,bool ipv6=false)=>Task.FromResult(Array.Empty<string>());
        public Task<Catalog> Nodes(CancellationToken ct)=>Task.FromResult(Catalog);
        public Task<Traffic> Stats(bool details,CancellationToken ct)=>Task.FromResult(Traffic.Zero);
        public Task<bool> Healthy(int port,CancellationToken ct)=>Task.FromResult(true);
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }

    // A TUN switch that fails after releasing the old entry must wait for the
    // normal readiness window before the client's 8s compensation or the core's
    // old 15s restore budget cancels it. This uses a session substitute; it does
    // not create an adapter, change routes/DNS or touch a real service.
    static async Task CheckRecoveryWindow(Vault parent)
    {
        var root=new Vault(Path.Combine(parent.Root,"recovery-window"));
        var profile=Single("""
            proxies:
              - {name: A, type: http, server: 127.0.0.1, port: 1}
              - {name: B, type: http, server: 127.0.0.1, port: 2}
            proxy-groups:
              - {name: Group, type: select, proxies: [A, B]}
            rules: ['MATCH,Group']
            """) with {Selection=new(){{"Group","A"}}};
        var prefs=new Preferences{Transport=Transport.Tun,Port=WindowsIntegration.FreePort()};
        root.Save(new ClientState{Settings=prefs}.Put(profile,true));
        await using var client=new Client(root,new FakeInternet());
        await client.Initialize();
        var session=new RecoverySession(client.Catalog);
        typeof(Client).GetProperty(nameof(Client.Runtime))!.SetValue(client,session);
        var clock=Stopwatch.StartNew();
        UserError? failure=null;
        try{await client.Choose("Group","B",CancellationToken.None);}
        catch(UserError error){failure=error;}
        clock.Stop();
        Expect(failure!=null&&session.SelectCalls==2&&session.Restored&&!session.RolledBack&&session.ReloadCalls==0,
            "W2 a failed TUN switch waits beyond the old 8s/15s cutoffs and restores the original entry once");
        Expect(clock.Elapsed>=session.ReadyAfter-TimeSpan.FromMilliseconds(250)&&clock.Elapsed<TimeSpan.FromSeconds(30),
            "W2 TUN switch compensation reaches the simulated 18s readiness without starting a second restore");
    }
}
