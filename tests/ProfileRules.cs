using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OneClash.Engine;
using static OneClash.Tests.MihomoEvidence;

namespace OneClash.Tests;

internal static partial class Program
{
    const string ProcessTarget="process.inside.test";
    // Only callable by the temporary copy of this test program, with a
    // loopback controller and a fixed .test hostname. No OS proxy inheritance.
    static async Task<int> ProfileCaller(string entry,string target,string number)
    {
        if(!int.TryParse(entry,out int port)||port is <1024 or >65535||
            !int.TryParse(target,out int destination)||destination is <1024 or >65535||!Digest(number,32)||
            Path.GetFileName(Environment.ProcessPath)!="steam.exe"||
            !AppContext.BaseDirectory.StartsWith(Path.GetTempPath(),StringComparison.OrdinalIgnoreCase))return 2;
        using var limit=new CancellationTokenSource(8000);
        try
        {
            using var socket=new TcpClient();
            await socket.ConnectAsync(IPAddress.Loopback,port,limit.Token);
            using var stream=socket.GetStream();
            string url=ProcessTarget+":"+destination;
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET http://{url}/route/{number}/chunk/4096 HTTP/1.1\r\nHost: {url}\r\nConnection: close\r\n\r\n"),limit.Token);
            using var reader=new StreamReader(stream);
            if((await reader.ReadLineAsync(limit.Token))?.Contains(" 200 ")!=true)return 1;
            while(await reader.ReadLineAsync(limit.Token) is {Length:>0}){}
            return (await reader.ReadToEndAsync(limit.Token))==new string('a',4096)?0:1;
        }
        catch{return 1;}
    }

    sealed partial class ProfileUnit
    {
        async Task<bool> Caller(string ticket)
        {
            string dir=Path.Combine(store.Root,"caller-"+Ticket());
            var files=new Dictionary<string,string>();
            Directory.CreateDirectory(dir);
            try
            {
                foreach(var filename in new[]{"OneClash.Tests.exe","OneClash.Tests.dll","OneClash.Tests.deps.json",
                    "OneClash.Tests.runtimeconfig.json","OneClash.dll","YamlDotNet.dll","ZstdSharp.dll","System.ServiceProcess.ServiceController.dll"})
                {
                    string source=Path.Combine(AppContext.BaseDirectory,filename);
                    if(File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
                    string dest=Path.Combine(dir,filename.EndsWith(".exe")?"steam.exe":filename);
                    files.Add(dest,FileHash(source));
                    File.Copy(source,dest);
                }
                if(files.Any(row=>FileHash(row.Key)!=row.Value))throw new InvalidDataException();
                var info=new ProcessStartInfo(Path.Combine(dir,"steam.exe")){
                    WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,
                    ArgumentList={"--profile-caller",prefs.Port.ToString(),lab.Direct.Port.ToString(),ticket}};
                info.Environment.Clear();
                info.Environment["SystemRoot"]=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                info.Environment["TEMP"]=info.Environment["TMP"]=dir;
                info.Environment["DOTNET_ROOT"]=Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(),"..","..",".."));
                using var child=Process.Start(info)!;
                try
                {
                    await child.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(12),ct);
                    if(child.ExitCode!=0)Console.WriteLine("caller status "+child.ExitCode);
                    return child.ExitCode==0&&child.Id!=Environment.ProcessId;
                }
                finally{if(!child.HasExited){child.Kill();await child.WaitForExitAsync();}}
            }
            finally
            {
                if(!File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
                {
                    foreach(var (path,digest) in files)
                        if(File.Exists(path)&&!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)&&FileHash(path)==digest)File.Delete(path);
                    if(!Directory.EnumerateFileSystemEntries(dir).Any())Directory.Delete(dir);
                }
            }
        }
        internal Task ProcessRules()=>Run("process/"+Id,async (flags,events)=>{
            long count=await Hits("steam.exe","OneVPN");
            events.Add(await Packet("proxy",ProcessTarget,rule:"steam.exe",sender:Caller));
            events.Add(await Packet("direct",ProcessTarget,rule:"onevpn-geosite-cn"));
            flags["original-process"]=events[0].Owner;
            flags["control-process"]=events[1].Owner;
            flags["same-target"]=events.All(item=>item.Owner)&&events[0].Pid==events[1].Pid;
            flags["rule-hit"]=await Hits("steam.exe","OneVPN")==count+1;
            flags["local"]=(await Packet("direct","127.0.0.1",rule:"127.0.0.0/8")).Owner;
            flags["steam"]=(await Packet("proxy","store.steampowered.com",rule:"onevpn-steam")).Owner;
            flags["domestic"]=(await Packet("direct","app.qq.com",rule:"onevpn-domestic")).Owner;
            flags["geosite"]=(await Packet("direct","exact.local.test",rule:"onevpn-geosite-cn")).Owner;
            flags["precedence"]=(await Packet("direct","client-download.steampowered.com",rule:"onevpn-steam-download")).Owner;
            // This address is outside the local fixture. Prove the negative
            // boundary through the unchanged IP rule without dialing TEST-NET.
            async Task<long> Miss()
            {
                var row=(await Live.Get("rules",ct)).Get("rules").Items().Single(r=>r.Str("payload")=="onevpn-geoip-cn");
                return row.Get("extra").Num("missCount");
            }
            long prior=await Miss();
            flags["geoip-miss"]=(await Packet("proxy","ip-miss.invalid",rule:"")).Owner&&await Miss()>prior;
        });
        internal Task RejectRules()=>Run("reject/"+Id,async (flags,events)=>{
            long count=await Hits("onevpn-ads","REJECT");
            events.Add(await Packet("deny","blocked.ads.invalid",rule:"onevpn-ads"));
            events.Add(await Packet("deny","both.double.invalid",rule:"onevpn-ads"));
            events.Add(await Packet("proxy","allowed.ads.invalid",rule:"allowed.ads.invalid"));
            events.Add(await Packet("direct","exact.local.test",rule:"onevpn-geosite-cn"));
            flags["ads"]=events[0].Owner;
            flags["priority"]=events[1].Owner&&events[2].Owner;
            flags["positive-control"]=events[2].Owner&&events[3].Owner;
            flags["no-leak"]=events.All(e=>e.UnexpectedDirect==0&&e.Wrong==0);
            flags["rule-hit"]=await Hits("onevpn-ads","REJECT")==count+2;
            if(name=="full")
            {
                await client.Choose("OneVPN",ProfileOracle.Label("https"),ct);
                try
                {
                    var control=await Packet("proxy","allowed.ads.invalid","https","allowed.ads.invalid");
                    var rejected=await RejectUdp();
                    events.Add(rejected);
                    flags["https-udp"]=control.Owner&&rejected.Owner;
                }
                finally{await client.Choose("OneVPN",ProfileOracle.Label("anytls"),ct);}
            }
        });
        async Task<Event> RejectUdp()
        {
            string ticket=Ticket();
            byte[] id=Encoding.ASCII.GetBytes(ticket);
            const string host="allowed.ads.invalid";
            var current=Live;
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(5000);
            using var target=LocalUdp(IPAddress.Loopback,0);
            int port=((IPEndPoint)target.Client.LocalEndPoint!).Port;
            async Task Send(bool direct)
            {
                using var owner=new TcpClient();
                await owner.ConnectAsync(IPAddress.Loopback,prefs.Port,limit.Token);
                int relay=await SocksRequest(owner.GetStream(),port,true,limit.Token);
                using var source=LocalUdp(IPAddress.Loopback,0);
                source.Connect(IPAddress.Loopback,relay);
                byte[] address=direct?[1,127,0,0,1]:[3,(byte)host.Length,..Encoding.ASCII.GetBytes(host)];
                byte[] packet=[0,0,0,..address,(byte)(port>>8),(byte)port,..id];
                await source.SendAsync(packet,limit.Token);
                if(direct)
                {
                    var actual=await target.ReceiveAsync(limit.Token);
                    if(!actual.Buffer.SequenceEqual(id))throw new InvalidDataException("UDP control payload");
                }
                else
                {
                    long before=await Hits(host,"REJECT");
                    for(int i=0;i<25&&before==0;i++){await Task.Delay(20,limit.Token);before=await Hits(host,"REJECT");}
                    await Task.Delay(150,limit.Token);
                }
            }
            await Send(true);
            long count=await Hits(host,"REJECT");
            await Send(false);
            bool ok=await Hits(host,"REJECT")==count+1&&target.Available==0&&Live==current&&current.Alive&&
                WindowsIntegration.OwnsMixedPort(prefs.Port,current.ProcessId);
            return new(role,kit.Digest.ToLowerInvariant(),current.ProcessId,current.ConfigDigest,ticket,"deny","",0,target.Available,ok);
        }
    }
}
