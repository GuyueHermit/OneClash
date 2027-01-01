using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using OneClash.Engine;
using OneClash.UI;
using static OneClash.Engine.YamlTools;
using static OneClash.Tests.MihomoEvidence;
using Map=YamlDotNet.RepresentationModel.YamlMappingNode;
using Seq=YamlDotNet.RepresentationModel.YamlSequenceNode;

namespace OneClash.Tests;

internal static partial class Program
{
    static int RecordSelection(Vault root,string cache,string output,string archive)
    {
        if(!File.Exists(archive))return 2;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/OneClash;component/UI/Styles.xaml",UriKind.Absolute)});
        Ui.Palette(Appearance.Light);
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var frame=new DispatcherFrame();
        int outcome=2;
        bool unhandled=false;
        app.DispatcherUnhandledException+=(_,e)=>{e.Handled=true;unhandled=true;};
        app.Dispatcher.BeginInvoke(async ()=>
        {
            try{outcome=await SelectionCases(root,cache,output,archive);}
            catch(Exception ex){Console.WriteLine(ProfileProblem(ex));outcome=1;}
            finally{frame.Continue=false;}
        });
        Dispatcher.PushFrame(frame);app.Shutdown();
        return unhandled?1:outcome;
    }

    static async Task<int> SelectionCases(Vault root,string cache,string output,string archive)
    {
        var kits=OrderedKits();
        if(kits.Length!=2||kits.Any(k=>!File.Exists(Path.Combine(cache,"mihomo-"+k.Release.Tag,k.Release.Asset))))return 2;
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(12));
        var ct=limit.Token;
        var peerStore=new EngineStore(new Vault(Path.Combine(root.Root,"recipients")));
        await using var peer=new ProfileLab();
        var vault=new Vault(root.Root){SessionAuthority=peer.Authority.Root};
        using var lab=new RouteLab(vault,kits,ct){Peer=peer};
        try
        {
            await peer.Start(peerStore,archive,ct);
            await lab.Warm("selection",cache,output);
            await lab.Selection();
            return lab.Run.Complete(await lab.Clean());
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            Console.WriteLine("Selection "+ProfileProblem(ex));
            return lab.Run?.Complete(false,false)??1;
        }
    }

    sealed partial class RouteLab
    {
        internal ProfileLab Peer=null!;
        Profile Mixed=null!,Automatic=null!,Control=null!;
        string[] Variants=[];
        readonly Dictionary<string,Profile> Faults=new();
        readonly string[] names=["East","West","TLS-1","TLS-2","QUIC"];

        static Fixture Bound(Profile p,IEnumerable<string>? variants=null)=>new(p.Id,EngineRules.Fingerprint(p),
            ProfileOracle.Hash(p.Body),Hash(Serialize(new{p.Stars,p.Selection,variants=variants?.ToArray()??[]})));

        void PrepareSelection(Dictionary<string,Fixture> inputs)
        {
            var providers=Read(Peer.Build("recommended")).Seq("proxies")!.Children.Cast<Map>()
                .Where(n=>n.Text("type")=="naive").ToArray();
            var data=Read($$"""
                proxies:
                  - {name: East, type: http, server: 127.0.0.1, port: {{Left.Port}}, future: {yes-flag: true, count: 7, code: '0042'} }
                  - {name: West, type: http, server: 127.0.0.1, port: {{Right.Port}}}
                proxy-groups:
                  - {name: Main, type: select, proxies: [East, West, TLS-1, TLS-2, QUIC]}
                rules: ['MATCH,Main']
                """);
            for(int i=2;i<names.Length;i++)
            {
                var row=Read(providers[i==4?1:0].ToYaml());
                row.Set("name",S(names[i]));
                data.Seq("proxies")!.Add(row);
            }
            Mixed=Single(data.ToYaml()) with{Stars=["West","TLS-2","QUIC"],Selection=new(){{"Main","West"},{"GLOBAL","Main"}}};
            inputs.Add("mixed",Bound(Mixed));
            data.Set("proxy-groups",Read($$"""
                groups:
                  - {name: Auto, type: fallback, url: '{{Target.Url}}/delay', interval: 120, lazy: true, proxies: [West, TLS-1, East, DIRECT]}
                  - {name: Outer, type: select, proxies: [Auto, East]}
                """).Seq("groups")!);
            data.Set("rules",Strings(["MATCH,Outer"]));
            Automatic=Single(data.ToYaml()) with{Selection=new(){{"Outer","Auto"},{"GLOBAL","Outer"}}};
            Variants=new[]{"default","all","off","anytls,hy2,https"}.Select(x=>Peer.Build("full",x)).ToArray();
            inputs.Add("automatic",Bound(Automatic,Variants));
            Control=Single($$"""
                proxies:
                  - {name: West, type: http, server: 127.0.0.1, port: {{Right.Port}}}
                rules: ['MATCH,West']
                """);
            var zero=Read(Mixed.Body);
            zero.Set("proxies",new Seq(zero.Seq("proxies")!.Children.Skip(2)));
            zero.Children.Remove("proxy-groups");zero.Set("rules",Strings(["MATCH,TLS-1"]));
            Faults.Add("zero",Control with{Body=zero.ToYaml()});
            Faults.Add("invalid-pin",Mixed with{Id=Control.Id,Selection=new(){{"Main","TLS-1"}}});
            Faults.Add("nested",Control with{Body=Control.Body.Replace("MATCH,West","MATCH,Outer")+
                "\nproxy-groups: [{name: Outer, type: select, proxies: [Empty]}, {name: Empty, type: select, proxies: []}]"});
            Faults.Add("nested-filter",Control with{Body=Control.Body.Replace("MATCH,West","MATCH,Outer")+
                "\nproxy-providers: {Feed: {type: inline, payload: [{name: X, type: http, server: 127.0.0.1, port: 10001}]}}"+
                "\nproxy-groups: [{name: Outer, type: select, proxies: [Empty]}, {name: Empty, type: select, use: [Feed], filter: '^Y$'}]"});
            Faults.Add("dns",Control with{Body=Control.Body+"\ndns: {enable: true, nameserver: [127.0.0.1], nameserver-policy: {'rule-set:absent': [127.0.0.1]}}"});
            Faults.Add("chain",Control with{Body=Control.Body.Replace("type: http","type: http, dialer-proxy: absent")});
            Faults.Add("authentication",Control with{Body=Control.Body.Replace("type: http","type: http, username: {nested: [invalid]}")});
            Faults.Add("certificate",Control with{Body=Control.Body.Replace("type: http","type: http, tls: true, ca-file: ./outside.pem")});
            inputs.Add("invalid",Bound(Control,Faults.Values.Select(p=>Hash(Serialize(p)))));
        }

        async Task<Event> Forward(Client client,Profile sample,int kit,string name)
        {
            string ticket=Ticket(),expected=ticket+"/chunk/4096";
            var current=(CoreSession)client.Runtime!;
            int pid=current.ProcessId;
            Processes.Add((pid,current.ControllerPort));
            bool naive=name is "TLS-1" or "TLS-2" or "QUIC";
            bool response=await RouteRequest(Settings.Port,naive?Peer.Direct:Target,ticket,"/chunk/4096",timeout:7000);
            bool delivered=naive?await Peer.Received(name=="QUIC"?"naive-quic":"naive-https",expected,ct):
                (name=="East"?Left:Right).Seen.TryDequeue(out var item)&&item==expected;
            int wrong=Left.Seen.Count+Right.Seen.Count+Peer.Receivers.Values.Sum(p=>p.Seen.Count);
            int direct=Target.Seen.Count+Peer.Direct.Seen.Count;
            bool owner=current.Alive&&current==client.Runtime&&current.Package==kits[kit]&&client.Active?.Id==sample.Id&&
                client.Active.Body==sample.Body&&WindowsIntegration.OwnsMixedPort(Settings.Port,pid);
            if(!delivered||!response||wrong!=0||direct!=0||!owner)
                Console.WriteLine($"member {name} response={response} receiver={delivered} wrong={wrong} direct={direct} owner={owner}");
            return new(kit==0?"A":"B",current.Package.Digest.ToLowerInvariant(),pid,current.ConfigDigest,
                ticket,"proxy",delivered&&response?ticket:"",wrong,direct,owner&&delivered&&response&&wrong==0&&direct==0);
        }

        static async Task<bool> Refuses(Func<Task> action)
        {
            try{await action();return false;}catch(UserError){return true;}
        }
        bool DirectoryMatches(Client app,int usable)=>app.Catalog.Count==5&&app.Catalog.Usable==usable&&
            names.All(n=>app.Catalog.Nodes.ContainsKey(n))&&names.Skip(2).All(n=>usable==2?
                app.Catalog.Nodes[n].Restriction?.Contains(kits[0].Release.Tag)==true:app.Catalog.Nodes[n].Restriction==null);
        internal async Task Selection()
        {
            var local=Settings with{Mode=Routing.Rule};
            await Case("S01",async (flags,events)=>{
                OfficialSeed(vault,local,Mixed,kits[1]);
                await using var client=new Client(vault,new FakeInternet());
                await client.Initialize();await client.Connect(ct);
                var before=client.Runtime;
                var preview=await client.ReviewEngine(kits[0],false,false,null,ct);
                flags["five"]=DirectoryMatches(client,5)&&preview.Active?.Status==EngineStatus.Limited&&
                    preview.Ready&&preview.Directory is {Usable:2,Count:5}&&client.Runtime==before&&before!.Alive;
                await client.UseEngine(kits[0],true,ct,review:preview);
                flags["two"]=DirectoryMatches(client,2)&&client.Active!.Body==Mixed.Body;
                var live=(CoreSession)client.Runtime!;
                var api=(await live.Get("proxies",ct)).Get("proxies");
                int count=Peer.Receivers.Values.Sum(p=>p.Requests)+Peer.Probes.Values.Sum(p=>p.Requests);
                bool restricted=true;
                foreach(string key in names.Skip(2))
                    restricted&=api.Get(key).ValueKind!=JsonValueKind.Object&&
                        await Refuses(()=>client.Choose("Main",key,ct))&&await Refuses(()=>client.TestNodes([key],ct));
                flags["disabled-silent"]=restricted&&live==client.Runtime&&count==Peer.Receivers.Values.Sum(p=>p.Requests)+Peer.Probes.Values.Sum(p=>p.Requests);
                foreach(string key in names.Take(2))
                {
                    await client.Choose("Main",key,ct);
                    events.Add(await Forward(client,Mixed,0,key));
                }
                await client.UseEngine(kits[1],true,ct);
                foreach(string key in names)
                {
                    await client.Choose("Main",key,ct);
                    events.Add(await Forward(client,Mixed,1,key));
                }
                int originalPid=client.Runtime!.ProcessId;
                var pinned=await client.ReviewEngine(kits[0],false,false,null,ct);
                var proposed=await client.ReviewEngine(kits[0],false,false,new Dictionary<string,string>{{"Main","West"}},ct);
                flags["restored-five"]=DirectoryMatches(client,5)&&client.Active!.Body==Mixed.Body&&events.All(e=>e.Owner)&&
                    pinned is {Ready:false,Reselect.Name:"Main"}&&pinned.Active?.Status==EngineStatus.Blocked&&
                    proposed.Ready&&proposed.Active?.Status==EngineStatus.Limited&&client.Runtime.ProcessId==originalPid&&
                    client.Active.Selection["Main"]=="QUIC"&&client.Catalog.Nodes["Main"].Now=="QUIC";
                flags["favorites"]=client.Active!.Stars.SequenceEqual(Mixed.Stars)&&vault.Load().Profiles.Single().Stars.SequenceEqual(Mixed.Stars);
                await client.Disconnect();
            });
            await Case("S02",async (flags,_)=>await CheckSelectionView(flags,local));
            await Case("S03",async (flags,events)=>{
                string[] policies=["default","all","off","anytls,hy2,https"];
                for(int i=0;i<policies.Length;i++)
                {
                    var map=Read(Variants[i]);
                    ProfileOracle.Verify(map,"full",true,policies[i]);
                    var auto=map.Seq("proxy-groups")!.Children.Cast<Map>().Skip(1).Take(2).ToArray();
                    flags[i==3?"explicit":policies[i]]=auto.All(g=>g.Seq("proxies")!.Children.All(
                        item=>item.Str()!=ProfileOracle.Label("https")));
                }
                OfficialSeed(vault,local,Automatic,kits[0]);
                await using var client=new Client(vault,new FakeInternet());
                await client.Initialize();await client.Connect(ct);
                for(int i=0;i<2;i++)
                {
                    if(i>0)await client.UseEngine(kits[i],true,ct);
                    var live=(CoreSession)client.Runtime!;
                    var directory=(await live.Get("proxies",ct)).Get("proxies");
                    var group=directory.Get("Auto");
                    var members=group.Get("all").EnumerateArray().Select(n=>n.GetString()).ToArray();
                    flags["order"]=flags.GetValueOrDefault("order",true)&&members.SequenceEqual(
                        i==0?new[]{"West","East","DIRECT"}:new[]{"West","TLS-1","East","DIRECT"});
                    flags["direct"]=flags.GetValueOrDefault("direct",true)&&members.LastOrDefault()=="DIRECT"&&group.Str("now")!="DIRECT";
                    flags["nested"]=flags.GetValueOrDefault("nested",true)&&directory.Get("Outer").Str("now")=="Auto";
                    if(i==0)
                    {
                        flags["restricted"]=client.Catalog.Nodes["TLS-1"].Restriction!=null&&!members.Contains("TLS-1");
                        var prior=Peer.Checks("naive-https");
                        flags["silent"]=await Refuses(()=>client.Choose("Auto","TLS-1",ct))&&prior==Peer.Checks("naive-https");
                    }
                    events.Add(await Forward(client,Automatic,i,"West"));
                }
                await client.Disconnect();
            });
            await Case("S04",async (flags,events)=>{
                OfficialSeed(vault,local,Control,kits[0]);
                await using var client=new Client(vault,new FakeInternet());
                await client.Initialize();await client.Connect(ct);
                events.Add(await Forward(client,Control,0,"West"));
                int pid=client.Runtime!.ProcessId,before=Left.Requests+Right.Requests+Target.Requests;
                foreach(var (fault,p) in Faults)
                {
                    flags[fault]=await Refuses(async ()=>
                    {
                        await using var trial=await EngineWorker.Prepare(Store,kits[0],p,local,ct);
                        await trial.Start(ct);
                    });
                }
                flags["previous-active"]=pid==client.Runtime.ProcessId&&client.Runtime.Alive&&
                    Left.Requests+Right.Requests+Target.Requests==before&&client.Active!.Body==Control.Body;
                events.Add(await Forward(client,Control,0,"West"));
                await client.Disconnect();
            });
            await Case("S05",async (flags,events)=>{
                // Independent authorized refresh fixtures have their own
                // counters. The frozen subscription never authorizes a GET.
                await OfficialFeeds(vault,kits[0],ct);
                flags["race"]=true;
                await ProviderCredentials(vault);await DownloadPath(vault);await ProviderTimers(vault);
                flags["refresh"]=true;
                OfficialSeed(vault,Settings,Frozen,kits[0]);
                var prior=Frozen.ProxySnapshot!;
                var damaged=prior with{Feeds=new(prior.Feeds)};
                damaged.Feeds["Lab"]=damaged.Feeds["Lab"] with{Text="proxies: []"};
                flags["bindings"]=RouteInput(Frozen,Feed)==Run.Plan.Fixtures["route"]&&EngineRules.Fingerprint(Frozen)==prior.Revision;
                await using(var first=new Client(vault,new FakeInternet()))
                {
                    await first.Initialize();await first.Connect(ct);
                    events.Add(await Packet(first,0));
                    int pid=first.Runtime!.ProcessId;
                    flags["missing"]=await Refuses(()=>first.Runtime.Reload(Frozen with{ProxySnapshot=null},Settings,ct));
                    flags["corrupt"]=await Refuses(()=>first.Runtime.Reload(Frozen with{ProxySnapshot=damaged},Settings,ct));
                    flags["no-change"]=first.Runtime.ProcessId==pid&&first.Runtime.Alive;
                    await first.UseEngine(kits[1],true,ct);events.Add(await Packet(first,1));await first.Disconnect();
                }
                await using(var next=new Client(vault,new FakeInternet()))
                {
                    await next.Initialize();await next.Connect(ct);events.Add(await Packet(next,1));
                    await next.UseEngine(kits[0],true,ct);events.Add(await Packet(next,0));
                    flags["sealed"]=RouteInput(next.Active!,Feed)==Run.Plan.Fixtures["route"]&&next.Active!.Stars.SequenceEqual(Frozen.Stars);
                    flags["offline"]=AfterWarmup(Feed)==Requests.None;
                    await next.Disconnect();
                }
            });
        }
    }
}
