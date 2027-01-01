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
        Action? endIdle=null,bool recoveryRequired=false,TunLease? lease=null)
    {
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(stop);
        var ct=lifetime.Token;
        ITunInstance? active=null;
        int activePort=0;
        var queries=new Dictionary<bool,(string Id,Task<(int Code,int Count)> Result)>();
        string? scope=null;
        // Compare observations with the last directory sent over this pipe. A selection
        // may have replaced the entire process and catalog between two observations.
        Catalog? published=null;
        Catalog Directory(Catalog c)
        {
            published=c;
            return scope==null?c with{MemberProofs=null}:c;
        }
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
            if(lease==null&&input?.Snapshots!=null)throw new UserError(TunProtocol.UpgradeService);
#if ONECLASH_TUNNEL
            if(lease!=null&&active==null&&command.Action=="verify-install-v2")
                return TunService.Acknowledge(command);
#endif
            if(lease!=null&&(command.Action=="check-v2"||active==null&&command.Action is "choose-v2" or "rollback-v2" or "cancel-v2"))
                return await lease.Prepare(command,ct);
            if(lease!=null&&command.Action is "start-v2" or "start-dual-v2" or "start-v4-v2")
                command=command with{Action=command.Action switch{
                    "start-v2"=>"start","start-dual-v2"=>"start-dual-v1",_=>"start-v4-v1"}};
            else if(lease!=null&&active==null)throw new UserError(TunInventory.Changed);
            if(command.Action is "start" or "start-dual-v1" or "start-v4-v1" && input!=null && active==null)
            {
                // Older clients reject unknown fields. Send proofs only to a client
                // that opted in with an ephemeral scope for its own isolated probes.
                if(command.Value is {Length:41} key&&key.StartsWith("scope-v1/",StringComparison.Ordinal)&&
                    Guid.TryParseExact(key[9..],"N",out _))scope=key[9..];
                var family=TunProtocol.Decode(command.Action);
                if((family!=TunFamily.Auto||lease!=null)&&scope==null)throw new UserError(TunProtocol.Upgrade);
                if(lease!=null&&(command.Name==null||command!=new TunRequest(command.Action,input,command.Name,command.Value)))
                    throw new UserError(TunInventory.Changed);
                var profile=input.AsProfile(family);
                active=lease==null?await launch(log,profile,input.Settings,ct):
                    await lease.Start(launch,command.Name!,log,profile,input.Settings,ct);
                activePort=input.Settings.Port;
                active.Exited+=Lost;
                if(!active.Alive)throw new UserError("虚拟网卡内核未能启动。");
                string[] capabilities=scope==null?["health-v1"]:["health-v1","identity-v2"];
                if(scope!=null&&active is CoreSession)capabilities=[..capabilities,"dns-aaaa"];
                if(scope!=null&&active.HasFamily)capabilities=[..capabilities,"family-v1"];
                if(scope!=null&&active.DnsCapable)capabilities=[..capabilities,"nrpt-v1"];
                return new(active.ProcessId,Directory(active.Catalog),Answers:capabilities);
            }
            var engine=active??throw new UserError("请先建立虚拟网卡连接。");
            if(lease?.AwaitingCommit==true&&command.Action is not ("identity-v2" or "commit-v2"))
                throw new UserError(TunInventory.Changed);
            switch(command.Action)
            {
                case "commit-v2" when lease!=null:
                    await lease.Confirm(engine,command,activePort,ct);
                    return new(engine.ProcessId,Answers:["committed"]);
                case "identity-v2" when scope!=null&&command==new TunRequest("identity-v2")&&engine.Alive:
                    return new(engine.ProcessId,Answers:[JsonSerializer.Serialize(engine.Identity)]);
                case "view-v1" when scope!=null&&command==new TunRequest("view-v1"):
                    var (config,epoch)=await engine.TunnelState(ct);
                    return new(engine.ProcessId,Answers:[config.GetRawText(),epoch]);
                case "reload-dual-v1" or "reload-v4-v1" when input!=null&&scope!=null:
                case "reload" when input!=null:
                    var profile=input.AsProfile(TunProtocol.Decode(command.Action));
                    await engine.Reload(profile,input.Settings,ct);
                    activePort=input.Settings.Port;
                    return new(engine.ProcessId,Directory(engine.Catalog));
                case "nodes":
                    return new(Nodes:Directory(await engine.Nodes(ct)));
                case "observe":
                    var current=await engine.Observe(ct);
                    return new(Nodes:ReferenceEquals(published,current)?null:Directory(current));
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
                case "drop" when command.Name==null || Guid.TryParse(command.Name,out _)||
                    command.Name.Split('/') is [var ownerId,var flowId]&&Guid.TryParseExact(ownerId,"N",out _)&&Guid.TryParseExact(flowId,"D",out _):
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
            next=lease!=null?TunProtocol.Read<TunRequest>(pipe,first.Token,512):TunProtocol.Read<TunRequest>(pipe,first.Token);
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
            if(lease==null&&request==new TunRequest("version"))
            {
                await TunProtocol.Write(pipe,new TunReply(Answers:[ProductInfo.Version,ProductInfo.CoreVersion]),first.Token);
                return;
            }
            if(lease!=null)
            {
                if(request!=new TunRequest("hello-v2"))return;
                var hello=lease.Hello();
                await TunProtocol.Write(pipe,new TunReply(Environment.ProcessId,Answers:[JsonSerializer.Serialize(hello)]),first.Token);
                next=TunProtocol.Read<TunRequest>(pipe,first.Token);
                request=await next;
                if(!VerifyOwner(pipe,owner))return;
            }
            while(!ct.IsCancellationRequested)
            {
                if(lease!=null&&active!=null&&!lease.AwaitingCommit)
                {
                    if(request.Proof!=active.Identity.Proof)
                    {
                        await TunProtocol.Write(pipe,new TunReply(Error:TunInventory.Changed),ct);
                        return;
                    }
                    request=request with{Proof=null};
                }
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
                if(lease!=null&&active!=null&&TunProtocol.ChangesProcess(request.Action))
                {
                    if(!active.Alive)return;
                    reply=reply with{Pid=active.ProcessId,Instance=active.Identity};
                }
                var notes=log.Drain();
                using(var send=CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    send.CancelAfter(TimeSpan.FromSeconds(12));
                    await TunProtocol.Write(pipe,reply with {Log=notes.Length>0?notes:null},send.Token);
                }
                if(active==null)return;
                if(lease?.AwaitingCommit==true)
                {
                    try{request=await next.WaitAsync(TimeSpan.FromSeconds(12),ct);}
                    catch(TimeoutException){return;}
                }
                else request=await next;
                if(!VerifyOwner(pipe,owner))return;
            }
        }
        catch(Exception e) when(e is OperationCanceledException or IOException or InvalidDataException or JsonException or ObjectDisposedException){}
        finally
        {
            lifetime.Cancel();
            try{await Shutdown();}
            finally
            {
                lease?.Abort();
                if(next!=null)try{await next;}catch{}
            }
        }
    }
}
