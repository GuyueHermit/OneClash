using System.IO;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task HealthPin(Vault root)
    {
        int unsafeRoutes=0,legacyAccepted=0;
        foreach(string type in new[]{"fallback","url-test"})
        {
            using var direct=new LocalServer();
            using var b=new LocalServer();
            var prefs=new Preferences{Transport=Transport.Local,Mode=Routing.Global,Port=WindowsIntegration.FreePort(),
                TestUrl=direct.Url+"/delay",Timeout=1000};
            var p=Single($$"""
                proxies:
                  - {name: B, type: http, server: 127.0.0.1, port: {{b.Port}}}
                proxy-groups:
                  - {name: Auto, type: {{type}}, proxies: [DIRECT, B], url: '{{prefs.TestUrl}}', interval: 86400}
                rules: ['MATCH,Auto']
                """) with {Selection=new(){{"GLOBAL","Auto"},{"Auto","B"}}};
            // A legacy core can still handle the original unpinned policy.
            foreach(bool service in new[]{true,false})
            {
                Configuration.CheckLegacy(p with {Selection=new(){{"GLOBAL","Auto"}}},prefs,service);
                try{Configuration.CheckLegacy(p,prefs,service);legacyAccepted++;}
                catch(UserError){}
                var index=Configuration.Build(p,prefs).Catalog;
                Configuration.CheckLegacyPin(index,"Auto","",service);
                Configuration.CheckLegacyPin(index,"GLOBAL","Auto",service);
                try{Configuration.CheckLegacyPin(index,"Auto","B",service);legacyAccepted++;}
                catch(UserError){}
            }
            var vault=new Vault(Path.Combine(root.Root,"health-pin-"+type));
            vault.Save(new ClientState{Settings=prefs}.Put(p));
            await using var app=new Client(vault,new FakeInternet());
            await app.Initialize();
            await app.Connect();
            await RouteRequest(prefs.Port,direct,"before");
            var core=(CoreSession)app.Runtime!;
            await Task.Delay(250);
            // The proxy still carries real traffic. Only its delay probe fails.
            // Let the upstream URL-test cache (10 s) expire before observing.
            b.FailHealth=true;
            int delay=await core.Test(app.Catalog.Nodes["B"],prefs,Ct);
            await Task.Delay(type=="url-test"?10500:350);
            await RouteRequest(prefs.Port,direct,"failed-health");
            var catalog=await core.Nodes(Ct);
            b.FailHealth=false;
            int restored=await core.Test(app.Catalog.Nodes["B"],prefs,Ct);
            await Task.Delay(type=="url-test"?10500:350);
            await RouteRequest(prefs.Port,direct,"back");
            Console.WriteLine($"health pin {type} health={delay}/{restored} actual={catalog.Nodes["Auto"].Now} "+
                $"B={string.Join(',',b.Seen)} direct={string.Join(',',direct.Seen)}");
            if(delay!=0||restored<=0||catalog.Nodes["Auto"].Now!="B"||
               !b.Seen.SequenceEqual(["before","failed-health","back"])||!direct.Seen.IsEmpty)unsafeRoutes++;
            await app.Choose("Auto","");
            if(app.Active!.Selection.ContainsKey("Auto"))unsafeRoutes++;
            await app.Disconnect();
        }
        Console.WriteLine($"legacy automatic pins accepted={legacyAccepted}");
        Expect(legacyAccepted==0,"old cores and services require an upgrade for explicit automatic-group pins");
        Expect(unsafeRoutes==0,"a failed health check cannot clear an explicit automatic-group pin");
    }
}
