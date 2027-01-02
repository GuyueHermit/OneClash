using System.IO;
using System.Net;
using System.Security.Principal;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task CheckTunStartup(SecurityIdentifier sid,CancellationToken ct)
    {
        var active=new TunAdapter("OneClash",true,[IPAddress.Parse("198.18.0.1")]);
        var down=active with {Up=false};
        var suffix=active with {Name="OneClash 2"};
        var foreign=suffix with {Name="Another VPN"};
        var wrong=active with {Addresses=[IPAddress.Parse("192.0.2.1")]};
        var tun=JsonSerializer.SerializeToElement(new Dictionary<string,object>{
            ["enable"]=true,["device"]="OneClash",["inet4-address"]=new[]{"198.18.0.1/30"}});
        Expect(TunHealth.Match(tun,[down,active])==TunLink.Ready&&TunHealth.Match(tun,[down])==TunLink.Pending,
            "TUN startup checks the live adapter after Windows initialization");
        Expect(TunHealth.Match(tun,[down,suffix])==TunLink.Ready&&TunHealth.Match(tun,[suffix with{Name="OneClash #2"}])==TunLink.Ready,
            "numbered Windows adapter accepted with the controller IPv4 address");
        Expect(TunHealth.Match(tun,[foreign])==TunLink.Absent&&TunHealth.Match(default,[suffix])==TunLink.Absent&&
            TunHealth.Match(tun,[wrong])==TunLink.Pending&&TunHealth.Match(tun,[wrong with{Name="OneClash 2"}])==TunLink.Absent,
            "unrelated VPN, unverified suffix and stale IP cannot certify a connection");

        var later=TimeSpan.FromSeconds(14);
        Expect(TunHealth.Decide(true,TunLink.Pending,null,later,false)==TunStep.Wait&&
            TunHealth.Decide(true,TunLink.Ready,null,later,false)==TunStep.Ready,
            "a slow Windows adapter can become ready beyond the old 12 second limit");
        Expect(TunHealth.Decide(false,TunLink.Absent,null,TimeSpan.Zero,false)==TunStep.Wait&&
            TunHealth.Decide(false,TunLink.Absent,null,later,false)==TunStep.Retry,
            "only a controller reporting TUN disabled can request a retry");
        static string Failed(bool enabled,TunLink link,string? issue=null,bool retried=false)
        {
            try{TunHealth.Decide(enabled,link,issue,TimeSpan.FromSeconds(25),retried);return "";}
            catch(UserError error){return error.Message;}
        }
        Expect(Failed(false,TunLink.Absent,null,true)==TunHealth.Rejected&&
            Failed(false,TunLink.Ready)==TunHealth.Busy&&Failed(true,TunLink.Absent)==TunHealth.Missing&&
            Failed(true,TunLink.Unavailable)==TunHealth.Unavailable&&Failed(true,TunLink.Pending)==TunHealth.Pending,
            "startup errors distinguish absent, busy, blocked, pending and unreadable adapters");
        const string marker="Start TUN listening error: ";
        Expect(TunHealth.CoreFailure(marker+"Access is denied.")==TunHealth.Permission&&
               TunHealth.CoreFailure(marker+"拒绝访问。")==TunHealth.Permission&&
               TunHealth.CoreFailure(marker+"set ipv4 address: 192.0.2.1")==TunHealth.Routing&&
               TunHealth.CoreFailure(marker+"failed to load wintun.dll")==TunHealth.Driver&&
               TunHealth.CoreFailure("access is denied")==null&&
               TunHealth.Summary(marker+"do-not-share") is null&&
               TunHealth.CoreFailure(marker+"do-not-share")==TunHealth.Rejected,
               "Mihomo TUN failure classification uses fixed messages and drops private details");
        Expect(TunHealth.LogFailure("time=\"2027-01-02T00:00:00Z\" level=error msg=\"Start TUN listening error: Access is denied.\"")==TunHealth.Permission&&
               TunHealth.LogFailure("Start TUN listening error: failed to load wintun.dll")==TunHealth.Driver&&
               TunHealth.LogFailure("Start TUN listening error: Cannot create a file when that file already exists.")==TunHealth.Busy&&
               TunHealth.LogFailure("Start TUN listening error: set ipv4 address: 192.0.2.1")==TunHealth.Routing&&
               TunHealth.LogFailure("unrelated log line") is null,
               "Mihomo TUN log lines map to fixed failure categories without keeping raw text");
        Expect(TunHealth.Summary(TunHealth.Unknown)==TunHealth.Unknown&&
               TunHealth.Summary(TunHealth.OtherAccount)==TunHealth.OtherAccount,
               "unclassified and account-conflict TUN failures produce safe diagnostics");
        Expect(Failed(false,TunLink.Absent,TunHealth.Permission)==TunHealth.Permission&&
            Failed(false,TunLink.Absent,TunHealth.Driver)==TunHealth.Driver,
            "driver and permission failures do not trigger retry");
        int probes=0;
        await TunHealth.WaitForRelease(ct,()=>++probes<4?TunLink.Ready:TunLink.Absent,0);
        Expect(probes==4,"reconnect waits for the previous interface to disappear");
        await Reject(()=>TunHealth.WaitForRelease(ct,()=>TunLink.Ready,0),"persistent active adapter is left alone");
        Expect(TunHealth.RecoveryWait>=TimeSpan.FromSeconds(30)&&TunHealth.RecoveryWait>=TunHealth.ReadinessWait&&
            TunHealth.RecoveryWait<TimeSpan.FromSeconds(45),
            "W2 the unified TUN recovery budget covers enable and readiness windows below the outer rollback");
        Expect(await TunHealth.Recover(async token=>{await Task.Delay(TimeSpan.FromMilliseconds(60),token);return 17;},
            CancellationToken.None)==17,"W2 the TUN recovery helper returns the restored entry");
        using var stopRecovery=new CancellationTokenSource();
        var pendingRecovery=TunHealth.Recover(async token=>{await Task.Delay(TimeSpan.FromSeconds(30),token);return 0;},stopRecovery.Token);
        stopRecovery.Cancel();
        bool interrupted=false;
        try{await pendingRecovery;}catch(OperationCanceledException){interrupted=true;}
        Expect(interrupted,"W2 user stop cancels a pending TUN recovery without waiting for its deadline");
        int calls=0;
        var log=new Journal();
        Task<int> Old() => ++calls==1?Task.FromException<int>(new UserError(TunHealth.LegacyFailure)):Task.FromResult(17);
        var restored=await TunHealth.Connect(Old,log,ct,()=>Task.CompletedTask);
        Expect(calls==2&&restored==17,"legacy service generic startup failure retries exactly once");
        calls=0;
        Task<int> Fail(string error){calls++;return Task.FromException<int>(new UserError(error));}
        try{await TunHealth.Connect(()=>Fail(TunHealth.LegacyFailure),log,ct,()=>Task.CompletedTask);throw new Exception();}
        catch(UserError e){Expect(calls==2&&e.Message==TunHealth.LegacyTip,"repeat failure recommends one service update");}
        calls=0;
        await Reject(()=>TunHealth.Connect(()=>Fail("unrelated error"),log,ct),"service protocol errors are not retried");
        Expect(calls==1,"unrelated error was returned immediately");
        using var cancel=new CancellationTokenSource();
        calls=0;
        try{await TunHealth.Connect(()=>Fail(TunHealth.LegacyFailure),log,cancel.Token,()=>{
            cancel.Cancel();return Task.CompletedTask;});throw new Exception();}
        catch(OperationCanceledException){Expect(calls==1,"cancellation preempts legacy reconnect");}

        var id="OneClash.IdleTest."+Guid.NewGuid().ToString("N");
        bool end=false;
        using var server=TunBroker.Listen(id,sid);
        using var caller=TunService.NewPipe(id);
        var wait=server.WaitForConnectionAsync(ct);
        await caller.ConnectAsync(3000,ct);await wait;
        var serving=TunBroker.Serve(server,sid,(_,_,_,_)=>throw new Exception("no core"),ct,()=>end=true);
        var ack=await TunService.RequestIdleExit(caller,ct);
        await serving.WaitAsync(TimeSpan.FromSeconds(4),ct);
        Expect(ack&&end,"authenticated quit handshake exits an idle service without starting Mihomo");
    }
}
