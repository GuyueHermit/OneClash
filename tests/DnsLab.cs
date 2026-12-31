using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    // Explicit integration entry. Never called by CheckTunnel or the build.
    static async Task<int> RunDnsLab(string suffix,string resolver,int rounds,int cycles)
    {
        if(WindowsIntegration.IsAdministrator||!TunService.Installed||TunService.InspectHost().UpdateAvailable||
            rounds is <1 or >10000||cycles is <1 or >1000||
            suffix!="."&&!Regex.IsMatch(suffix,@"\A\.oc-[a-f0-9]{32}\.example\.com\z")||
            !IPAddress.TryParse(resolver,out var ip)||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork||
            ip.ToString()!=resolver||IPAddress.IsLoopback(ip))return 2;
        var profile=Single($$"""
            ipv6: false
            dns:
              enable: true
              ipv6: false
              nameserver: [{{ip}}]
              default-nameserver: [{{ip}}]
              enhanced-mode: fake-ip
            proxies: [{name: lab, type: http, server: 127.0.0.1, port: 9}]
            rules: ['MATCH,REJECT']
            """);
        string zone=suffix=="."?"example.com":suffix[1..];
        using var quit=new CancellationTokenSource();
        Console.CancelKeyPress+=(_,args)=>{args.Cancel=true;quit.Cancel();};
        var ct=quit.Token;
        for(int i=1;i<=cycles;i++)
        {
            var session=Guid.NewGuid();
            var prefs=new Preferences{Transport=Transport.Tun,StrictRoute=true,Port=WindowsIntegration.FreePort()};
            await using var pipe=await TunSession.Connect(new Journal(),profile,prefs,ct);
            async Task Sample(string phase,string testZone)
            {
                var target=DnsTarget.Find()??throw new InvalidOperationException("Unverified TUN");
                var at=DateTimeOffset.UtcNow;
                var rows=await DnsProbe.Run(testZone,target,ct,testZone=="example.com"?pipe:null);
                if(!await pipe.Healthy(prefs.Port,ct)||target!=DnsTarget.Find())throw new InvalidOperationException("Session changed");
                foreach(var row in rows)
                    Console.WriteLine(JsonSerializer.Serialize(new{at,session,cycle=i,phase,row.Id,row.Path,row.Type,row.Ms,row.Code,row.Count,
                        row.V4,row.V6,policy=pipe.PolicyState.ToString(),physical="unverified"}));
                if(phase is "B" or "C"&&pipe.PolicyState!=DnsState.Effective)throw new InvalidOperationException("NRPT lost");
            }
            if(cycles==1)await Sample("A",zone);
            await pipe.ConfigureDns(true,ct);
            if(pipe.PolicyState!=DnsState.Effective)throw new InvalidOperationException(pipe.PolicyState.Describe());
            for(int j=0;j<rounds;j++)
            {
                if(j>0)await Task.Delay(1000,ct);
                await Sample("B",zone);
                if(suffix!=".")await Sample("C","oc-"+Guid.NewGuid().ToString("N")+".example.com");
            }
            if(cycles==1)
            {
                await pipe.ConfigureDns(false,ct);
                if(pipe.PolicyState!=DnsState.Off)throw new InvalidOperationException("Cleanup failed");
                await Sample("A2",zone);
            }
            await pipe.DisposeAsync();
            if(pipe.PolicyState==DnsState.Repair)throw new InvalidOperationException("Repair required");
        }
        return 0;
    }
}
