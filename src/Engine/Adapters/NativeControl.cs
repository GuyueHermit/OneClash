using System.Net.Sockets;
using System.Net.Http.Json;
using static OneClash.Engine.EnginePlan;

namespace OneClash.Engine;

internal sealed partial class EngineWorker
{
    internal static void CheckStatus(HttpMethod method,HttpStatusCode status)
    {
        if(status==HttpStatusCode.OK||method!=HttpMethod.Get&&status==HttpStatusCode.NoContent)return;
        if(status is HttpStatusCode.GatewayTimeout or HttpStatusCode.RequestTimeout)throw new TimeoutException();
        throw new UserError($"Mihomo 请求未完成（{(int)status}）。");
    }

    // Reject ambiguous responses while allowing new optional API fields.
    internal static JsonDocument? DecodeControl(HttpMethod method,ReadOnlyMemory<byte> bytes)
    {
        if(bytes.IsEmpty&&method!=HttpMethod.Get)return null;
        try
        {
            var document=JsonDocument.Parse(bytes,new(){AllowDuplicateProperties=false});
            if(document.RootElement.ValueKind==JsonValueKind.Object)return document;
            document.Dispose();
        }
        catch(JsonException){}
        throw Unsupported("控制接口响应格式");
    }

    async Task<JsonDocument?> RequestControl(HttpClient api,HttpMethod method,string path,object? body,CancellationToken ct)
    {
        if(!Owns())throw new UserError("当前内核已停止，请重新连接。");
        using var request=new HttpRequestMessage(method,path);
        if(body!=null)request.Content=JsonContent.Create(body);
        using var response=await api.SendAsync(request,ct);
        CheckStatus(method,response.StatusCode);
        var bytes=await response.Content.ReadAsByteArrayAsync(ct);
        if(!Owns())throw Unsupported("控制器归属");
        return DecodeControl(method,bytes);
    }
    Task<JsonDocument?> RequestControl(HttpMethod method,string path,object? body,CancellationToken ct)=>
        RequestControl(_api,method,path,body,ct);

    internal async Task<JsonElement> Send(HttpClient api,HttpMethod method,string path,object? body,CancellationToken ct)
    {
        using var reply=await RequestControl(api,method,path,body,ct);
        return reply?.RootElement.Clone()??default;
    }
    internal Task<JsonElement> Send(HttpMethod method,string path,object? body,CancellationToken ct)=>
        Send(_api,method,path,body,ct);
    internal Task<JsonElement> Get(string path,CancellationToken ct)=>Send(HttpMethod.Get,path,null,ct);

    // Retain a single bounded response buffer for large directories and connections.
    async Task<JsonDocument> ReadDirectoryJson(string path,CancellationToken ct)=>
        (await RequestControl(HttpMethod.Get,path,null,ct))!;

    async Task Handshake(int port,CancellationToken ct)
    {
        // SOCKS method negotiation stops before any destination is sent.
        using var socket=new TcpClient();
        await socket.ConnectAsync(IPAddress.Loopback,port,ct);
        if(!Alive||!WindowsIntegration.OwnsPort(port,Pid))throw Unsupported("入口进程归属");
        using var stream=socket.GetStream();
        await stream.WriteAsync(new byte[]{5,1,0},ct);
        var reply=new byte[2];await stream.ReadExactlyAsync(reply,ct);
        if(reply[0]!=5||reply[1]!=0)throw Unsupported("SOCKS5 入口");
    }
    internal async Task<JsonElement> CheckEntry(int port,bool lan,bool capture,CancellationToken ct)
    {
        var cfg=await Get("configs",ct);
        CheckSettings(cfg,port,lan,capture,Plan.Mode);
        if(port!=0&&!WindowsIntegration.OwnsMixedPort(port,Pid))throw Unsupported("TCP 和 UDP 端口归属");
        return cfg;
    }
    internal static void CheckSettings(JsonElement cfg,int port,bool lan,bool capture,string mode)
    {
        if(!cfg.TryCount("mixed-port",out long actual)||actual!=port)
            throw Unsupported("混合端口回读");
        if(cfg.Get("allow-lan").ValueKind!=(lan?JsonValueKind.True:JsonValueKind.False))
            throw Unsupported("局域网访问回读");
        if(!cfg.Str("mode").Equals(mode,StringComparison.OrdinalIgnoreCase))
            throw Unsupported("路由模式回读");
        if(cfg.Get("tun").Get("enable").ValueKind!=(capture?JsonValueKind.True:JsonValueKind.False))
            throw Unsupported("虚拟网卡状态");
    }
    async Task VerifyReady(CancellationToken ct)
    {
        using var challenge=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,
            ConnectCallback=ConnectController}){BaseAddress=_api.BaseAddress};
        using var unauthorized=await challenge.GetAsync("version",ct);
        if(unauthorized.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
            throw new UserError("本机控制接口未拒绝未授权请求。");
        var version=await Get("version",ct);
        if(version.Str("version")!=_release.Tag)throw Unsupported("控制器版本与程序身份不符");
        int initial=Plan.Probe&&!Plan.Targeted?Plan.Port:0;
        // The REST server can bind before the executor has installed the
        // initial General and provider tables. Keep all public listeners shut
        // until their actual state, membership and routes have been verified.
        // A missing field stays a contract failure, never a default.
        for(int attempt=0;attempt<32;attempt++)
        {
            var config=await Get("configs",ct);
            if(!config.TryCount("mixed-port",out long observed)||observed!=initial||
                config.Get("allow-lan").ValueKind!=JsonValueKind.False||config.Str("mode").Length==0||
                config.Str("mode").Equals(Plan.Mode,StringComparison.OrdinalIgnoreCase))break;
            await Task.Delay(20,ct);
        }
        await CheckEntry(initial,false,false,ct);
        if(Plan.Probe)await Handshake(Plan.Port,ct);
        // Discovery has no public listener. Its caller reads the complete
        // /proxies graph once, after all individual sources have loaded.
        if(Plan.SourceAliases==null)return;
        if(Plan.SourceAliases.Count!=0)await VerifySources(ct);
        using(var graph=await ReadDirectoryJson("proxies",ct))
        {
            var live=graph.RootElement.Get("proxies");
            if(live.ValueKind!=JsonValueKind.Object)throw Unsupported("控制器节点");
            VerifyFrozen(live);
        }
        if(Plan.Catalog.RuleSets.Count!=0)
        {
            // Mihomo publishes the rule table before loading provider files.
            // A zero during this interval is not an initialized empty ruleset.
            // Never expose the candidate until every named provider is ready.
            var clock=Stopwatch.StartNew();
            int pause=5;
            while(!RulesLoaded((await Get("providers/rules",ct)).Get("providers"),Plan.Catalog.RuleSets))
            {
                if(clock.ElapsedMilliseconds>=5000)throw Unsupported("规则集合为空或载入失败");
                await Task.Delay(pause,ct);
                pause=Math.Min(150,pause*2);
            }
        }
        await Counters(false,ct);
    }

    internal static bool RulesLoaded(JsonElement providers,IEnumerable<string> required)
    {
        if(providers.ValueKind!=JsonValueKind.Object)throw Unsupported("规则集合目录格式错误");
        bool ready=true;
        foreach(string key in required)
        {
            var provider=providers.Get(key);
            if(provider.ValueKind==JsonValueKind.Undefined){ready=false;continue;}
            var value=provider.Get("ruleCount");
            if(provider.ValueKind!=JsonValueKind.Object||provider.Get("name").RequiredName()!=key||
               value.ValueKind!=JsonValueKind.Number||!value.TryGetInt32(out int count)||count<0)
                throw Unsupported("规则集合身份或计数不符");
            if(count==0)ready=false;
        }
        return ready;
    }

    int _publicPort;
    bool _publicLan;
    internal async Task Expose(Preferences? settings,CancellationToken ct)
    {
        if(Plan.Probe||Plan.FixedRoutes==null)throw Unsupported("探测实例不得接入业务端口");
        int port=settings?.Port??0;
        bool lan=settings?.AllowLan==true,capture=settings?.Transport==Transport.Tun;
        if(capture&&!Plan.Capture)throw Unsupported("未预检虚拟网卡");
        if(port!=0&&!WindowsIntegration.PortAvailable(port,lan))throw new UserError(WindowsIntegration.PortBusy(port));
        var patch=new Dictionary<string,object>
        {
            ["mixed-port"]=port,["allow-lan"]=lan,["bind-address"]=lan?"*":"127.0.0.1",
            ["tun"]=new{enable=capture}
        };
        if(capture)
        {
            ResetTunFailure();
            try
            {
                // Creating the Wintun device and routes can exceed the normal
                // controller timeout on a first start or with scanning security
                // software. TUN enable gets its own longer timeout.
                await Send(_tunApi,HttpMethod.Patch,"configs",patch,ct);
                await CheckEntry(port,lan,capture,ct);
            }
            catch(Exception e) when(!(e is OperationCanceledException&&ct.IsCancellationRequested))
            {
                bool state=e is UserError unsupported&&unsupported.Message==Unsupported("虚拟网卡状态").Message;
                bool timeout=e is OperationCanceledException or TimeoutException||
                    e is UserError failed&&failed.Message.StartsWith("Mihomo 请求未完成",StringComparison.Ordinal);
                if(!state&&!timeout)throw;
                if(await TunFailure(ct) is {} failure)throw new UserError(failure,e);
                throw new UserError(TunHealth.Rejected,e);
            }
        }
        else
        {
            await Send(HttpMethod.Patch,"configs",patch,ct);
            await CheckEntry(port,lan,capture,ct);
        }
        _publicPort=port;_publicLan=lan;
        if(port!=0)await Handshake(port,ct);
    }

    internal async Task<(long Down,long Up)> Rate(CancellationToken ct)
    {
        if(!Owns())throw Unsupported("流量接口归属");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(_api.Timeout);
        ct=deadline.Token;
        using var result=await _api.GetAsync("traffic",HttpCompletionOption.ResponseHeadersRead,ct);
        CheckStatus(HttpMethod.Get,result.StatusCode);
        await using var body=await result.Content.ReadAsStreamAsync(ct);
        using var line=new StreamReader(body,Encoding.UTF8,false,1024);
        var buffer=new char[4096];
        int n=0;
        while(n<buffer.Length)
        {
            int got=await line.ReadAsync(buffer.AsMemory(n,1),ct);
            if(got==0||buffer[n]=='\n')break;
            n++;
        }
        if(n==buffer.Length)throw Unsupported("流量采样大小");
        if(!Owns())throw Unsupported("流量接口归属");
        using var doc=DecodeControl(HttpMethod.Get,Encoding.UTF8.GetBytes(buffer,0,n))!;
        return ReadRate(doc.RootElement);
    }
    internal static (long Down,long Up) ReadRate(JsonElement item)
    {
        if(!item.TryCount("down",out long down)||!item.TryCount("up",out long up))
            throw Unsupported("流量速率采样");
        return (down,up);
    }
}
