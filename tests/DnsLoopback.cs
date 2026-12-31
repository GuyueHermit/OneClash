using System.Diagnostics;
using System.IO;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    // Fixed, verified Route4. No TUN, system lookup, platform policy or public upstream.
    static async Task CheckLoopback(Vault vault,int rounds,bool export)
    {
        var pkg=new CorePackage(vault);
        await pkg.Verify();
        foreach(bool dual in new[]{false,true})
        {
            string phase=dual?"pool-requested":"disabled";
            string dir=Path.Combine(vault.Root,phase);
            Directory.CreateDirectory(dir);
            int port=WindowsIntegration.FreePort();
            using var job=new ChildJob();
            using var process=CoreSession.NewProcess(pkg.PathToExe,dir,false);
            process.Start();job.Assign(process);
            process.BeginOutputReadLine();process.BeginErrorReadLine();
            string enable=dual?"true":"false";
            await process.StandardInput.WriteAsync($$"""
                ipv6: {{enable}}
                mode: rule
                allow-lan: false
                tun: {enable: false}
                mixed-port: 0
                dns:
                  enable: true
                  listen: 127.0.0.1:{{port}}
                  ipv6: {{enable}}
                  nameserver: [127.0.0.1:9]
                  default-nameserver: [127.0.0.1]
                  enhanced-mode: fake-ip
                  fake-ip-range6: "{{AddressPlan.DefaultPool}}"
                rules: ['MATCH,REJECT']
                """);
            process.StandardInput.Close();
            try
            {
                for(int i=0;!WindowsIntegration.OwnsMixedPort(port,process.Id);i++)
                {
                    if(process.HasExited||i>160)throw new Exception("Isolated core unavailable");
                    await Task.Delay(50);
                }
                bool? synthesized=null;
                for(int i=0;i<rounds;i++)
                foreach(bool tcp in new[]{false,true})
                foreach(ushort type in new ushort[]{1,28,64,65})
                {
                    using var timer=new CancellationTokenSource(16000);
                    var row=await DnsProbe.Loopback(type,port,tcp,timer.Token);
                    if(export)Console.WriteLine(JsonSerializer.Serialize(new{phase,version=ProductInfo.Version,core=ProductInfo.CoreBuild,
                        row.Id,row.Type,row.Path,row.Code,row.Ms,row.Count,row.Types,row.Rcode,physical="unverified"}));
                    bool answer=row.Code==0&&row.Count==1;
                    bool empty=row.Code==9501&&row.Count==0;
                    if(row.Rcode!=0||!(type==1?answer:type==28&&dual?answer||empty:empty))
                        throw new Exception($"Unexpected {phase} {row.Path} {type} {row.Code}");
                    if(type==28)
                    {
                        if(synthesized!=null&&synthesized!=answer)throw new Exception("Inconsistent AAAA");
                        synthesized=answer;
                    }
                }
                if(!export)Expect(true,$"Route4 {phase} UDP/TCP A, AAAA (synthetic={synthesized}), SVCB, HTTPS; isolated listener");
            }
            finally
            {
                if(!process.HasExited)process.Kill();
                await process.WaitForExitAsync();
            }
        }
    }
}
