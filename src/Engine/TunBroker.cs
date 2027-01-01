using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace OneClash.Engine;

// The installer binds the service to one interactive Windows account. The desktop
// never supplies the engine path, working directory, or a raw controller route.
internal static class TunBroker
{
    internal static NamedPipeServerStream Listen(string name,SecurityIdentifier account)
    {
        var permissions=new PipeSecurity();
        permissions.SetAccessRuleProtection(true,false);
        permissions.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        permissions.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),PipeAccessRights.FullControl,AccessControlType.Allow));
        permissions.AddAccessRule(new PipeAccessRule(account,PipeAccessRights.ReadWrite|PipeAccessRights.Synchronize,AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous|PipeOptions.FirstPipeInstance,32768,32768,permissions);
    }

    internal static bool VerifyOwner(NamedPipeServerStream pipe,SecurityIdentifier account)
    {
        bool permitted=false;
        pipe.RunAsClient(()=>
        {
            using var identity=WindowsIdentity.GetCurrent(true);
            permitted=identity?.User==account;
        });
        return permitted;
    }

    internal delegate Task<CoreSession> Factory(Journal log,Profile p,Preferences prefs,CancellationToken ct);

    internal static async Task Serve(NamedPipeServerStream pipe,SecurityIdentifier owner,Factory launch,CancellationToken stop,
        Action? endIdle=null,bool recoveryRequired=false,CorePackage? serviceCore=null)
    {
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(stop);
        var ct=lifetime.Token;
        CoreSession? active=null;
        int activePort=0;
        var queries=new Dictionary<bool,(string Id,Task<(int Code,int Count)> Result)>();
        string? scope=null;
        Catalog Directory(Catalog c)=>scope==null?c with{MemberProofs=null}:c;
        var log=new Journal();
        Task<TunRequest>? next=null;
        void Lost(IEngineSession _)
        {
            try {lifetime.Cancel();}catch(ObjectDisposedException){}
        }
        async Task Shutdown()
        {
            if(active==null)return;
            var original=active;
            active=null;
            original.Exited-=Lost;
            await original.DisposeAsync();
        }
        async Task<TunReply> Handle(TunRequest command)
        {
            var input=command.Input;
            if(command.Action is "start" or "start-dual-v1" or "start-v4-v1" && input!=null && active==null)
            {
                // Older clients reject unknown fields. Send proofs only to a client
                // that opted in with an ephemeral scope for its own isolated probes.
                if(command.Value is {Length:41} key&&key.StartsWith("scope-v1/",StringComparison.Ordinal)&&
                    Guid.TryParseExact(key[9..],"N",out _))scope=key[9..];
                var family=TunProtocol.Decode(command.Action);
                if(family!=TunFamily.Auto&&scope==null)throw new UserError(TunProtocol.Upgrade);
                var profile=input.AsProfile(family) with{MeasurementScope=scope};
                active=await launch(log,profile,input.Settings,ct);
                activePort=input.Settings.Port;
                active.Exited+=Lost;
                if(!active.Alive)throw new UserError("虚拟网卡内核未能启动。");
                return new(active.ProcessId,Directory(active.Catalog),Answers:scope==null?["health-v1"]:active.DnsCapable?["health-v1","dns-aaaa","nrpt-v1","family-v1"]:["health-v1","dns-aaaa","family-v1"]);
            }
            var engine=active??throw new UserError("请先建立虚拟网卡连接。");
            switch(command.Action)
            {
                case "view-v1" when scope!=null&&command==new TunRequest("view-v1"):
                    var (config,epoch)=await engine.TunnelState(ct);
                    return new(engine.ProcessId,Answers:[config.GetRawText(),epoch]);
                case "reload-dual-v1" or "reload-v4-v1" when input!=null&&scope!=null:
                case "reload" when input!=null:
                    var profile=input.AsProfile(TunProtocol.Decode(command.Action)) with {MeasurementScope=scope};
                    await engine.Reload(profile,input.Settings,ct);
                    activePort=input.Settings.Port;
                    return new(engine.ProcessId,Directory(engine.Catalog));
                case "nodes":
                    return new(Nodes:Directory(await engine.Nodes(ct)));
                case "observe":
                    var prior=engine.Catalog;
                    var current=await engine.Observe(ct);
                    return new(Nodes:ReferenceEquals(prior,current)?null:Directory(current));
                case "nrpt-v1" when scope!=null&&engine.DnsCapable&&command==new TunRequest("nrpt-v1",Flag:command.Flag):
                    await engine.ConfigureDns(command.Flag,ct);
                    return new(Answers:[engine.PolicyState.ToString()]);
                case "health":
                    using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(3));
                        string status=await engine.Healthy(activePort,timeout.Token)?"ready":"unavailable";
                        return new(Answers:command.Value=="nrpt-v1"?[status,engine.PolicyState.ToString()]:[status]);
                    }
                case "stats":
                    var traffic=await engine.Stats(command.Flag,ct);
                    return new(Traffic:command.Value=="usage-v1"?traffic:traffic with{Usage=null});
                case "select" when command.Name!=null && command.Value!=null:
                    if(!engine.Catalog.Nodes.TryGetValue(command.Name,out var group)||!group.Accepts(Catalog.Unwrap(command.Value)))
                        throw new UserError("节点不属于当前策略组。");
                    await engine.Select(command.Name,command.Value,ct);break;
                case "mode" when Enum.IsDefined(command.Mode):
                    await engine.ChangeMode(command.Mode,ct);break;
                case "provider" when command.Name!=null:
                    if(!(command.Flag?engine.Catalog.RuleSets:engine.Catalog.Providers).Contains(command.Name))
                        throw new UserError("此集合不存在。");
                    await engine.RefreshProvider(command.Name,command.Flag,ct);break;
                case "flush": await engine.Flush(command.Flag,ct);break;
                case "geo":await engine.UpdateGeo(ct);break;
                case "drop" when command.Name==null || Guid.TryParse(command.Name,out _):
                    await engine.Drop(command.Name,ct);break;
                case "dns-check" when scope!=null&&engine.DnsCapable&&command.Name is {} name&&
                    Regex.IsMatch(name,@"\Aoc-[a-f0-9]{32}\.example\.com\z"):
                    if(!queries.TryGetValue(command.Flag,out var pending)||pending.Id!=name)
                    {
                        if(pending.Result is {IsCompleted:false})return new(Answers:["busy"]);
                        async Task<(int,int)> Lookup()
                        {
                            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                            timeout.CancelAfter(9000);
                            try{return await engine.QueryStatus(name,command.Flag,timeout.Token);}
                            catch(OperationCanceledException){return (1460,0);}
                            catch{return (-1,0);}
                        }
                        queries[command.Flag]=pending=(name,Lookup());
                    }
                    if(!pending.Result.IsCompleted)return new(Answers:["pending"]);
                    var (code,count)=await pending.Result;
                    queries.Remove(command.Flag);
                    return new(Answers:[code.ToString(),count.ToString()]);
                case "dns" when command.Name!=null&&Uri.CheckHostName(command.Name)==UriHostNameType.Dns:
                    return new(Answers:await engine.Resolve(command.Name,ct,command.Flag));
                default:throw new UserError("虚拟网卡服务不接受此操作。");
            }
            return new();
        }

        try
        {
            using var first=CancellationTokenSource.CreateLinkedTokenSource(ct);
            first.CancelAfter(TimeSpan.FromSeconds(12));
            next=TunProtocol.Read<TunRequest>(pipe,first.Token);
            var request=await next;
            // Impersonation identifies the writer of the last pipe message. No operations
            // or filesystem access take place under the impersonated token.
            if(!VerifyOwner(pipe,owner))return;
            // Available only as the first, owner-authenticated message of an
            // idle lease. It cannot interrupt an active connection.
            if(request==new TunRequest("exit-idle")&&endIdle!=null)
            {
                endIdle();
                await TunProtocol.Write(pipe,new TunReply(Answers:["stopping"]),first.Token);
                return;
            }
            // Retain the protected journal and tell the authenticated owner why
            // startup is blocked. Never report a healthy installation in this case.
            if(recoveryRequired)
            {
                await TunProtocol.Write(pipe,new TunReply(Error:DnsStatus.RepairNotice),first.Token);
                return;
            }
            // This handshake proves the installed service can answer the desktop
            // without starting Mihomo, sending a profile or changing routing.
            if(request==new TunRequest("version"))
            {
                await TunProtocol.Write(pipe,new TunReply(Answers:[ProductInfo.Version,ProductInfo.CoreVersion]),first.Token);
                return;
            }
            if(request.Action=="route4-v1")
            {
                if(serviceCore==null||request.Value is not {Length:>0 and <=CoreChannel.Limit} ticket||
                    request!=new TunRequest("route4-v1",Value:ticket))return;
                using var transfer=CancellationTokenSource.CreateLinkedTokenSource(ct);
                transfer.CancelAfter(TimeSpan.FromSeconds(60));
                try{await serviceCore.ReceiveFromOwner(pipe,ticket,transfer.Token);}
                catch(Exception e) when(e is UserError or IOException or UnauthorizedAccessException)
                {
                    await TunProtocol.Write(pipe,new TunReply(Error:e is UserError?e.Message:"虚拟网卡服务无法保存内核。"),transfer.Token);
                    return;
                }
                request=await TunProtocol.Read<TunRequest>(pipe,transfer.Token);
                if(!VerifyOwner(pipe,owner))return;
            }
            while(!ct.IsCancellationRequested)
            {
                if(request.Action=="stop")
                {
                    var ending=active;
                    await Shutdown();
                    await TunProtocol.Write(pipe,new TunReply(Error:ending?.PolicyState==DnsState.Repair?DnsState.Repair.Describe():null),ct);
                    return;
                }

                // A read ahead detects client termination even during a long import.
                // This is a single-flight protocol, so pipelined requests are invalid.
                next=TunProtocol.Read<TunRequest>(pipe,ct);
                TunReply reply;
                try
                {
                    var action=Handle(request);
                    if(await Task.WhenAny(action,next)==next)
                    {
                        lifetime.Cancel();
                        try{await action;}catch{}
                        return;
                    }
                    reply=await action;
                }
                catch(Exception e) when(!ct.IsCancellationRequested)
                {
                    reply=new(Error:e is UserError?Journal.Clean(e.Message):"虚拟网卡操作失败，请检查服务和配置。");
                }
                var notes=log.Drain();
                using(var send=CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    send.CancelAfter(TimeSpan.FromSeconds(12));
                    await TunProtocol.Write(pipe,reply with {Log=notes.Length>0?notes:null},send.Token);
                }
                if(active==null)return;
                request=await next;
            }
        }
        catch(Exception e) when(e is OperationCanceledException or IOException or InvalidDataException or JsonException or ObjectDisposedException){}
        finally
        {
            lifetime.Cancel();
            await Shutdown();
            if(next!=null)try{await next;}catch{}
        }
    }
}
