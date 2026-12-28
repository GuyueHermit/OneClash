using System.Diagnostics;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task CheckWake(Client app,int port)
    {
        var checks=new SessionChecks();
        checks.Restart(0);
        Expect(!checks.Due(29999)&&checks.Due(30000),"healthy controller receives infrequent, local-only checks");
        checks.Suspect(600);
        Expect(checks.Due(600)&&!checks.Observe(600,false)&&!checks.Due(4599),"a slow state read schedules confirmation, not a restart");
        Expect(!checks.Observe(4600,true)&&checks.Misses==0,"a good health probe clears transient errors");
        Expect(!checks.Observe(35000,false)&&!checks.Observe(39000,false)&&!checks.Observe(100000,false)&&checks.Misses==1,
            "separate wake cycles cannot accumulate false failures");
        checks.Restart(101000,true);
        Expect(!checks.Due(103499)&&checks.Due(103500)&&!checks.Observe(103500,false)&&
                !checks.Observe(107500,false)&&checks.Observe(111500,false),"wake grace and three consecutive local failures are required");

        // Change only the listener of this isolated local test child. The
        // authenticated API stays responsive and the original port goes dark.
        var session=app.Runtime!;
        int pid=session.ProcessId;
        var profile=app.Active!;
        var mode=app.Prefs;
        Expect(mode.Transport==Transport.Local&&await session.Healthy(port,Ct),"healthy local listener and controller agree");
        app.Resumed();
        Expect(app.Connected&&app.Runtime?.ProcessId==pid&&app.History.Count==0,"wake keeps a working session alive and resets stale rate history");
        int spare=WindowsIntegration.FreePort();
        await session.Reload(profile,mode with{Port=spare},Ct);
        Expect(session.Alive&&!await session.Healthy(port,Ct)&&await session.Healthy(spare,Ct),
            "detect a live controller whose expected proxy listener disappeared");
        for(int i=0;i<3;i++)
        {
            await Task.Delay(i==0?2650:4150);
            await app.Poll(false);
            if(i<2)Expect(app.Runtime?.ProcessId==pid,"a single missed local check does not tear down the core");
        }
        Expect(app.Connected&&app.Runtime?.ProcessId!=pid&&app.Runtime!=null&&await app.Runtime.Healthy(port,Ct)&&
            app.Active==profile&&WindowsIntegration.PortAvailable(spare),"stalled session recovers the correct port without changing the subscription");
    }
}
