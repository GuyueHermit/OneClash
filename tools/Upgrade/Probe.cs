// Built only by tools/Test-ProfileUpgrade.ps1 against each version's desktop DLL.
// The parent process owns all three loopback servers for the entire sequence.
using System.Diagnostics;
using System.Security.Principal;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OneClash.Engine;

static class ProfileUpgrade
{
    sealed class NoProxy : IProxyBackend
    {
        public ProxyValues Read()=>new(0,"","","");
        public void Set(ProxyValues value)=>throw new InvalidOperationException("Unexpected system proxy write");
    }

    static void Require(bool ok,string label)
    {
        if(!ok)throw new InvalidOperationException(label);
    }

    static async Task ReadPayload(int proxy,int target,string version)
    {
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var client=new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback,proxy,limit.Token);
        using var stream=client.GetStream();
        string address="127.0.0.1:"+target;
        string req=$"GET http://{address}/route/{version}/chunk/1048576 HTTP/1.1\r\nHost: {address}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(req),limit.Token);
        using var reader=new StreamReader(stream);
        Require((await reader.ReadLineAsync(limit.Token))?.Contains(" 200 ")==true,"HTTP status");
        while(await reader.ReadLineAsync(limit.Token) is {Length:>0}){}
        string body=await reader.ReadToEndAsync(limit.Token);
        Require(body.Length==1048576&&body.All(c=>c=='a'),"Truncated payload");
    }

    // Load the broker and core of the requested version in their own process.
    // Only the launch factory changes transport. No service control manager,
    // network adapter, firewall or system proxy is involved.
    static async Task Serve(string version,string channel)
    {
        Require(channel=="OneClash.Upgrade."+Path.GetFileName(Directory.GetCurrentDirectory())+"."+version,"Pipe name");
        using var identity=WindowsIdentity.GetCurrent();
        using var server=TunBroker.Listen(channel,identity.User!);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var vault=new Vault(Path.GetFullPath("broker-"+version));
        Task<CoreSession> Local(Journal log,Profile p,Preferences settings,CancellationToken ct)
        {
            Require(settings.Transport==Transport.Tun&&!settings.AllowLan,"Expected test transport");
            Require(!settings.StrictRoute,"Service did not receive explicit strict-route=false");
            return CoreSession.Start(new CorePackage(vault),vault,log,p,settings with {Transport=Transport.Local},false,ct);
        }
        await server.WaitForConnectionAsync(timeout.Token);
        await TunBroker.Serve(server,identity.User!,Local,timeout.Token);
    }

#if FINAL
    static async Task TestBroker(string version,string stage,int a,int b,int target)
    {
        var options=new Preferences{Transport=Transport.Tun,Mode=Routing.Global,StrictRoute=false,Port=WindowsIntegration.FreePort()};
        var p=new Profile{Title="Static",Body=$$"""
            proxies:
              - {name: A, type: http, server: 127.0.0.1, port: {{a}}}
              - {name: B, type: http, server: 127.0.0.1, port: {{b}}}
            proxy-groups: [{name: Main, type: select, proxies: [B, A]}]
            rules: ['MATCH,Main']
            """,Selection=new(){{"Main","B"},{"GLOBAL","Main"}}};
        var host=new TunService.HostStatus(version+".0",4,false);
        Require(host.Supported&&host.ReadsAddressPolicy,"Unknown host version");
        if(!host.HasRouteGuard)Configuration.CheckLegacy(p,options,true);
        string channel="OneClash.Upgrade."+stage+"."+version;
        var info=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};
        info.ArgumentList.Add(Path.GetFullPath(Path.Combine(version,"bin","Release","net10.0-windows","OneClash.Tests.dll")));
        info.ArgumentList.Add(version);info.ArgumentList.Add(channel);
        using var worker=Process.Start(info)??throw new Exception("Test worker could not start");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct=timeout.Token;
        try
        {
            using var pipe=await TunService.ConnectToHost(channel,(uint)worker.Id,
                ()=>worker.HasExited?0:(uint)worker.Id,8000,ct)??throw new Exception("Missing test worker");
            await using var session=await TunSession.Start(pipe,new Journal(),p,options,ct,readsAddressPolicy:true);
            Require(await session.Healthy(options.Port,ct)&&session.Catalog.CurrentNode(Routing.Global)=="B","Host startup");
#if HAS_DNS_POLICY
            if(Version.Parse(version)<new Version(1,8,0))
            {
                await session.ConfigureDns(true,ct);
                Require(session.PolicyState==DnsState.Legacy,"Unexpected capability on old service");
                await session.ConfigureDns(false,ct);
                Require(session.PolicyState==DnsState.Off&&await session.Healthy(options.Port,ct),"Lost the old service");
            }
#endif
            await ReadPayload(options.Port,target,"pipe-"+version+"-b");
            await session.Select("Main","A",ct);
            var catalog=host.HasRouteGuard?await session.Observe(ct):await session.Nodes(ct);
            Require(catalog.CurrentNode(Routing.Global)=="A","Host member change");
            await ReadPayload(options.Port,target,"pipe-"+version+"-a");
            var stats=await session.Stats(false,ct);
            Require(stats.Down>=2097152&&(stats.Usage!=null)==(Version.Parse(version)>=new Version(1,4,0)),"Host statistics");
            Console.WriteLine($"broker {version} B to A, usage={stats.Usage!=null}, download={stats.Down}");
        }
        finally{await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(40));}
        Require(worker.ExitCode==0&&WindowsIntegration.PortAvailable(options.Port),"Worker did not release its port");
    }
#endif

    static async Task<int> Main(string[] args)
    {
        try{await Run(args);return 0;}
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }

    static async Task Run(string[] args)
    {
        string version=args[0];
        Require(version==ProductInfo.Version,"Wrong application version");
        var stage=new DirectoryInfo(Directory.GetCurrentDirectory());
        Require(stage.Parent?.Name==".cache"&&stage.Name.StartsWith("stage-")&&
            Guid.TryParseExact(stage.Name[6..],"N",out _)&&File.ReadAllText("probe.id")==stage.Name,"Not a test directory");
        var versions=File.ReadAllLines("versions.txt");
#if PAIR
        if(args is [_, "feed", var path])
        {
            Require(version==versions[0],"Check the signed feed with the old version");
            string destination=versions[^1];
            var envelope=File.ReadAllBytes(path);
            foreach(string variant in new[]{"win-x64-setup","win-arm64-setup"})
            {
                var update=ClientUpdate.Parse(envelope,variant:variant);
                Require(update.Newer&&update.Version==destination&&update.Asset.Name==$"OneClash-{destination}-{variant}.exe","Upgrade selection");
                using var input=File.OpenRead(Path.Combine(Path.GetDirectoryName(path)!,update.Asset.Name));
                await ClientUpdate.Verify(input,update.Asset,CancellationToken.None);
                Console.WriteLine($"PASS {version} signed update to {update.Asset.Name}");
            }
            return;
        }
#endif
        if(args.Length==2){await Serve(version,args[1]);return;}
        string id=stage.Name[6..];
        int a=int.Parse(args[1]),b=int.Parse(args[2]),target=int.Parse(args[3]);
#if FINAL
        if(args.Length==5&&args[4]=="pipes")
        {
            foreach(string v in versions)await TestBroker(v,stage.Name,a,b,target);
            return;
        }
#endif
        bool directUpgrade=args.Length==5&&args[4]=="upgrade";
        var vault=new Vault(Path.Combine(stage.FullName,directUpgrade?"jump":"profile"));
        string yaml=$$"""
            proxies:
              - {name: A, type: http, server: 127.0.0.1, port: {{a}}}
            proxy-providers:
              Feed: {type: inline, payload: [{name: B, type: http, server: 127.0.0.1, port: {{b}}}]}
            proxy-groups:
              - {name: Main, type: select, proxies: [DIRECT, A], use: [Feed]}
            rules: ['MATCH,Main']
            """;
        bool first=version==versions[0];
        if(first)
        {
            Require(!File.Exists(vault.Data),"Test data must be fresh");
            var settings=new Preferences{Transport=Transport.Local,Mode=Routing.Global,Reconnect=false,
                Port=WindowsIntegration.FreePort()};
            var seed=new Profile{Id=id,Title="Upgrade",Body=yaml};
#if PAIR
            // Exercise both stored values using the previous two releases.
            settings=settings with{Theme=Appearance.Dark,StrictRoute=version!="1.7.1"};
            seed=seed with{Overrides=[new OverrideRule("DOMAIN","upgrade.invalid","Main")]};
            File.WriteAllText("configured-port",settings.Port.ToString());
#endif
            var initial=new ClientState{Settings=settings}.Put(seed);
#if HAS_AUTO_PORT
            initial=initial with{Settings=settings with{FixedPort=true},SystemHeadings=true};
#endif
            vault.Save(initial);
        }
        bool from136=version=="1.3.7"||directUpgrade&&!first;
        if(from136)
        {
            var backup=new Vault(Path.Combine(stage.FullName,directUpgrade?"damaged-jump":"damaged-copy"));
            File.Copy(vault.Data+".bak",backup.Data+".bak");
            File.WriteAllBytes(backup.Data,[0,1,2]);
            var restored=backup.Load();
            Require(backup.Recovered&&restored.Active?.Id==id&&restored.Active.Selection["Main"]=="B"&&
                restored.Active.Stars.SequenceEqual(["B"]),"Recover the 1.3.6 backup");
            Console.WriteLine("Restored original encrypted backup in an independent copy.");
        }
        await using var app=new Client(vault,new NoProxy());
        await app.Initialize();
        const string named="⟦Feed⟧ B";
        string saved=from136?"B":named;
        Require(!vault.Recovered&&app.Active?.Id==id&&app.Active.Body==yaml&&app.Prefs.Transport==Transport.Local&&
            !app.Prefs.Reconnect&&app.Prefs.Mode==Routing.Global,"Unexpected settings or profile");
#if PAIR
        Require(app.Prefs.Theme==Appearance.Dark&&app.Active!.Overrides.Count==1&&
            app.Active.Overrides[0].Text=="DOMAIN,upgrade.invalid,Main"&&app.Prefs.Port.ToString()==File.ReadAllText("configured-port"),
            "Lost theme, rule or preferred port");
        Require(app.Prefs.StrictRoute==(versions[0]!="1.7.1"),"Lost saved strict routing preference");
#if HAS_AUTO_PORT
        bool optedOut=Version.Parse(versions[0])>=new Version(1,7,0);
        Require(app.Prefs.FixedPort==optedOut&&app.State.SystemHeadings==optedOut,
            "Incorrect migration of port and font preferences");
        Console.WriteLine($"{version} fixed port={app.Prefs.FixedPort}, system headings={app.State.SystemHeadings}");
#if HAS_DNS_POLICY
        Require(!app.State.AutoTunDns,"A new DNS policy must never be enabled on upgrade");
#endif
#endif
        Console.WriteLine($"{version} preserved dark theme, manual rule and preferred port");
#endif
        if(!first)Require(app.Active!.Selection["GLOBAL"]=="Main"&&app.Active.Selection["Main"]==saved&&
            app.Active.Stars.SequenceEqual([saved]),"Lost the saved exit on cold start");
#if HAS_USAGE || FINAL
        var before=app.Usage.Read(DateTimeOffset.Now,true);
        if(first||version=="1.4.0"||from136)
        {
            Require(before.Total.Sum==0&&app.Usage.LimitMiB==0,"Usage migration must start empty");
            await app.ConfigureUsage(32,false);
        }
        else Require(app.Usage.LimitMiB==32&&File.ReadAllText("totals")==$"{before.Total.Down}/{before.Total.Up}"&&
            before.Nodes.Count==1,"Usage persistence");
#endif
        string expected=version=="1.3.6"?"B":named;
        await app.Connect();
        if(first)
        {
            await app.Choose("Main",expected);
            await app.Choose("GLOBAL","Main");
            await app.Star(expected);
        }
        Require(app.Catalog.CurrentNode(Routing.Global)==expected&&app.Active!.Selection["Main"]==expected&&
            app.Active.Stars.SequenceEqual([expected]),"Catalog and persisted identity must agree");
        await ReadPayload(app.Prefs.Port,target,directUpgrade?"upgrade-"+version:version);
        await app.Poll(false);
        await app.Disconnect();
        await app.Edit(id,p=>p with {Title="Upgrade "+version});
        var disk=vault.Load();
        Require(!vault.Recovered&&disk.Active?.Selection["Main"]==expected&&disk.Active.Stars.SequenceEqual([expected]),
            "Exit or favorite lost on save");
        Console.WriteLine($"{version} manual + favorite {expected}, body=1048576, reconnect={app.Prefs.Reconnect}");
#if HAS_USAGE || FINAL
        var after=app.Usage.Read(DateTimeOffset.Now,true);
        Require(after.Total.Down-before.Total.Down is >=1048576 and <1052672&&after.Nodes.Count==1,
            "Usage must accumulate once on the same source");
        Console.WriteLine($"ledger {before.Total.Down}/{before.Total.Up} -> {after.Total.Down}/{after.Total.Up}, one source");
        if(first||version=="1.4.0")File.WriteAllText("totals",$"{after.Total.Down}/{after.Total.Up}");
#endif
    }
}
