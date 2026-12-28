using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;

namespace OneClash.Engine;

internal static class JsonFields
{
    public static JsonElement Get(this JsonElement el,string key)=>
        el.ValueKind==JsonValueKind.Object && el.TryGetProperty(key,out var child)?child:default;
    public static string Str(this JsonElement el,string key)=>el.Get(key).ToString();
    public static long Num(this JsonElement el,string key)=>el.Get(key) is { ValueKind:JsonValueKind.Number } n && n.TryGetInt64(out var value)?value:0;
    public static IEnumerable<JsonElement> Items(this JsonElement el)=>el.ValueKind==JsonValueKind.Array?el.EnumerateArray():[];
    public static IEnumerable<JsonProperty> Fields(this JsonElement el)=>el.ValueKind==JsonValueKind.Object?el.EnumerateObject():[];
}

internal sealed class CoreSession : IEngineSession
{
    private readonly ChildJob _job = new();
    private readonly Process _process;
    private readonly Journal _log;
    private readonly HttpClient _client;
    private readonly CancellationTokenSource _lifetime=new();
    readonly string _secret;
    readonly bool _probe;
    bool _tun;
    int _closed;
    string _lastError="";
    volatile string? _tunFailure;
    int _failedProviders;
    public Catalog Catalog { get;private set; }
    public int ApiPort { get; }
    public int ProcessId=>_process.Id;
    public bool Alive=>_closed==0&&!_process.HasExited;
    public bool Probe=>_probe;
    public event Action<IEngineSession>? Exited;

    static Process NewProcess(string exe,string dir,bool test)
    {
        var start=new ProcessStartInfo(exe) {
            UseShellExecute=false, CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardOutput=true,RedirectStandardError=true,StandardInputEncoding=new UTF8Encoding(false),
            StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8,
            WorkingDirectory=dir
        };
        foreach(var key in start.Environment.Keys.ToArray())
            if(key.StartsWith("CLASH_",StringComparison.OrdinalIgnoreCase)||key.StartsWith("MIHOMO_",StringComparison.OrdinalIgnoreCase)||
               key.Equals("SAFE_PATHS",StringComparison.OrdinalIgnoreCase)||key.Equals("SKIP_SAFE_PATH_CHECK",StringComparison.OrdinalIgnoreCase))
                start.Environment.Remove(key);
        if(test) start.ArgumentList.Add("-t");
        start.ArgumentList.Add("-d");start.ArgumentList.Add(dir);
        start.ArgumentList.Add("-f");start.ArgumentList.Add("-");
        return new Process {StartInfo=start,EnableRaisingEvents=true};
    }
    static async Task WriteInput(Process p,string yaml,CancellationToken ct)
    {
        await p.StandardInput.WriteAsync(yaml.AsMemory(),ct);
        p.StandardInput.Close();
    }
    static string Failure(string raw)
    {
        var lines=raw.Split(['\n','\r'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        var msg=lines.LastOrDefault(l=>l.Contains("level=error")||l.Contains("level=fatal")||l.Contains("error:",StringComparison.OrdinalIgnoreCase));
        if(msg==null) return "配置未通过 Mihomo 校验，请检查节点、策略组及规则引用。";
        if(OfflineGeo.DownloadFailed(msg))
            return "Mihomo 无法加载离线 IP 或域名规则库，请检查数据目录并尝试重新安装。";
        msg=Extract(msg);
        if(msg.Length>240)msg=msg[..240]+"…";
        return "Mihomo 校验失败 · "+msg;
    }
    static string Extract(string raw)
    {
        var msg=Journal.Clean(raw);
        int i=msg.IndexOf("msg=",StringComparison.Ordinal);
        return (i>=0?msg[(i+4)..].Trim('"'):msg).Replace("\\\"","\"");
    }
    public static async Task<Catalog> Validate(CorePackage pkg,Vault vault,Profile profile,Preferences prefs,CancellationToken ct)
    {
        var config=await Task.Run(()=>Configuration.Build(profile,prefs),ct);
        await pkg.Verify(ct);
        await OfflineGeo.Ensure(vault.EngineFolder,config.Yaml,ct);
        using var job=new ChildJob();
        using var p=NewProcess(pkg.PathToExe,vault.EngineFolder,true);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(75));
        var deadline=timeout.Token;
        p.Start();job.Assign(p);
        var output=p.StandardOutput.ReadToEndAsync(deadline);
        var err=p.StandardError.ReadToEndAsync(deadline);
        try
        {
            await WriteInput(p,config.Yaml,deadline);
            await p.WaitForExitAsync(deadline);
            string logs=(await output)+"\n"+(await err);
            if(p.ExitCode!=0) throw new UserError(Failure(logs));
            return config.Catalog;
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested)
        { throw new UserError("内核校验超时。若规则引用 GEO 数据，请检查网络或在设置中更新数据。"); }
        finally { if(!p.HasExited) p.Kill(true); }
    }

    private CoreSession(string exe,string directory,Journal log,int port,string secret,bool probe,Catalog catalog)
    {
        _log=log; _secret=secret; ApiPort=port;_probe=probe;Catalog=catalog;
        _client=new HttpClient(new SocketsHttpHandler {
            UseProxy=false,UseCookies=false,AllowAutoRedirect=false,ConnectTimeout=TimeSpan.FromSeconds(2)
        }) {
            BaseAddress=new Uri($"http://127.0.0.1:{ApiPort}/"),
            Timeout=TimeSpan.FromSeconds(100),MaxResponseContentBufferSize=64*1024*1024
        };
        _client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",secret);
        _process=NewProcess(exe,directory,false);
        _process.OutputDataReceived+=(_,e)=>Receive(e.Data);
        _process.ErrorDataReceived+=(_,e)=>Receive(e.Data);
        _process.Exited+=(_,_)=>{ if(_closed==0) Exited?.Invoke(this); };
    }

    public static async Task<CoreSession> Start(CorePackage pkg,Vault vault,Journal log, Profile profile,Preferences prefs,bool probe,CancellationToken ct,bool measurement=false)
    {
        if(!probe && !WindowsIntegration.PortAvailable(prefs.Port,prefs.AllowLan))
            throw new UserError($"端口 {prefs.Port} 已被占用。请在设置中更改混合端口。");
        if(!probe && prefs.Transport==Transport.Tun && !WindowsIntegration.IsAdministrator)
            throw new UserError("虚拟网卡服务尚未就绪，请前往设置中的网络页安装服务。");
        if(!probe&&prefs.Transport==Transport.Tun)await TunHealth.WaitForRelease(ct);
        await pkg.Verify(ct);
        int port;
        do { port=WindowsIntegration.FreePort(); } while(port==prefs.Port);
        var secret=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var config=await Task.Run(()=>Configuration.Build(profile,prefs,port,secret,probe,measurement),ct);
        await OfflineGeo.Ensure(vault.EngineFolder,config.Yaml,ct);
        var session=new CoreSession(pkg.PathToExe,vault.EngineFolder,log,port,secret,probe,config.Catalog);
        try
        {
            session._tun=!probe&&prefs.Transport==Transport.Tun;
            session._process.Start();
            session._job.Assign(session._process);
            session._process.BeginOutputReadLine();
            session._process.BeginErrorReadLine();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(95));
            await WriteInput(session._process,config.Yaml,timeout.Token);
            await session.WaitReady(prefs,timeout.Token);
            await session.Sync(profile,prefs.Mode,timeout.Token);
            return session;
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    void Receive(string? s)
    {
        if(string.IsNullOrWhiteSpace(s)) return;
        if(s.Contains("initial proxy provider ",StringComparison.OrdinalIgnoreCase)&&s.Contains(" error:",StringComparison.OrdinalIgnoreCase))
            Interlocked.Increment(ref _failedProviders);
        string level=s.Contains("level=error")||s.Contains("level=fatal")?"error":
            s.Contains("level=warning")?"warning":s.Contains("level=debug")?"debug":"info";
        string line=Extract(s.Replace(_secret,"•••",StringComparison.Ordinal));
        if(OfflineGeo.DownloadFailed(line))line="加载 IP 或域名规则库失败，请检查本地数据目录和可用空间。";
        if(level=="error")
        {
            _lastError=line;
            if(_tun&&TunHealth.CoreFailure(line) is {} hint)_tunFailure=hint;
        }
        _log.Add(line,level);
    }

    async Task WaitReady(Preferences prefs,CancellationToken ct)
    {
        Stopwatch? apiClock=null,tunClock=null;
        bool apiFound=false,retried=false;
        while(!ct.IsCancellationRequested)
        {
            if(_process.HasExited)throw new UserError(_tunFailure??((_probe?"测速内核未能启动。":"内核已退出。")+_lastError));
            if(!apiFound)apiFound=WindowsIntegration.OwnsPort(ApiPort,_process.Id);
            if(apiFound)
            {
                try
                {
                    var cfg=await Get("configs",ct);
                    if(_probe) { if(cfg.Num("mixed-port")!=0) throw new UserError("测速环境异常，已停止内核。"); return; }
                    apiClock??=Stopwatch.StartNew();
                    if(cfg.Num("mixed-port")!=prefs.Port||!WindowsIntegration.OwnsPort(prefs.Port,_process.Id))
                    {
                        if(apiClock.Elapsed>TimeSpan.FromSeconds(12))
                            throw new UserError("内核未能监听混合端口，请检查端口设置。"+_lastError);
                    }
                    else if(!_tun)return;
                    else
                    {
                        tunClock??=Stopwatch.StartNew();
                        var tun=cfg.Get("tun");
                        bool enabled=tun.Get("enable").ValueKind==JsonValueKind.True;
                        var step=TunHealth.Decide(enabled,TunHealth.Inspect(enabled?tun:default),_tunFailure,tunClock.Elapsed,retried);
                        if(step==TunStep.Ready)return;
                        if(step==TunStep.Retry)
                        {
                            // Mihomo records enable=false after a failed open. Reuse
                            // this authenticated controller, never a second core.
                            retried=true;
                            _log.Add("虚拟网卡暂未启用，正在重试一次。","warning");
                            _tunFailure=null;
                            await Send(HttpMethod.Patch,"configs",new{tun=new{enable=true}},ct);
                            tunClock.Restart();
                        }
                    }
                }
                catch(HttpRequestException) { }
            }
            await Task.Delay(apiFound?180:65,ct);
        }
        ct.ThrowIfCancellationRequested();
    }

    public async Task Reload(Profile profile,Preferences prefs,CancellationToken ct)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct,_lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(95));
        ct=timeout.Token;
        var config=await Task.Run(()=>Configuration.Build(profile,prefs,ApiPort,_secret,_probe),ct);
        await OfflineGeo.Ensure(_process.StartInfo.WorkingDirectory,config.Yaml,ct);
        _tunFailure=null;
        Interlocked.Exchange(ref _failedProviders,0);
        await Send(HttpMethod.Put,"configs?force=true",new{payload=config.Yaml},ct);
        _tun=!_probe&&prefs.Transport==Transport.Tun;
        Catalog=config.Catalog;
        await WaitReady(prefs,ct);
        await Sync(profile,prefs.Mode,ct);
    }

    async Task<JsonElement> Get(string route,CancellationToken ct)=>await Send(HttpMethod.Get,route,null,ct);
    async Task<JsonElement> Send(HttpMethod method,string route, object? data, CancellationToken ct)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct,_lifetime.Token);
        using var request=new HttpRequestMessage(method,route);
        if(data!=null) request.Content=JsonContent.Create(data);
        using var response=await _client.SendAsync(request,timeout.Token);
        if(!response.IsSuccessStatusCode)
        {
            string msg="";
            try { msg=Journal.Clean((await response.Content.ReadFromJsonAsync<JsonElement>(timeout.Token)).Str("message")); }
            catch { }
            if(msg.Length>240) msg=msg[..240]+"…";
            throw new UserError($"内核请求未完成 · {(int)response.StatusCode} {msg}");
        }
        if(response.StatusCode==HttpStatusCode.NoContent || response.Content.Headers.ContentLength==0) return default;
        var bytes=await response.Content.ReadAsByteArrayAsync(timeout.Token);
        return bytes.Length==0?default:JsonSerializer.Deserialize<JsonElement>(bytes);
    }

    static string Encode(string name)
    {
        if(name is "" or "." or ".." || name.Any(char.IsControl)) throw new UserError("无效的内核对象名称。");
        return Uri.EscapeDataString(name);
    }
    public Task ChangeMode(Routing mode,CancellationToken ct)=>Send(HttpMethod.Patch,"configs",new {mode=mode.ToString().ToLowerInvariant()},ct);
    public Task Select(string group,string name,CancellationToken ct)=>name.Length==0
        ? Send(HttpMethod.Delete,"proxies/"+Encode(group),null,ct)
        : Send(HttpMethod.Put,"proxies/"+Encode(group),new {name},ct);
    public Task Drop(string? id,CancellationToken ct)=>Send(HttpMethod.Delete,"connections"+(id==null?"":"/"+Encode(id)),null,ct);
    public Task RefreshProvider(string name,bool rules,CancellationToken ct)=>Send(HttpMethod.Put,"providers/"+(rules?"rules/":"proxies/")+Encode(name),null,ct);
    public Task Flush(bool fake,CancellationToken ct)=>Send(HttpMethod.Post,fake?"cache/fakeip/flush":"cache/dns/flush",null,ct);
    public Task UpdateGeo(CancellationToken ct)=>Send(HttpMethod.Post,"configs/geo",null,ct);
    public async Task<string[]> Resolve(string host,CancellationToken ct)
    {
        var root=await Get("dns/query?type=A&name="+Encode(host),ct);
        return root.Get("Answer").Items().Select(x=>x.Str("data")).Where(x=>x.Length>0).ToArray();
    }
    public async Task<int> Test(Node node,Preferences prefs,CancellationToken ct)
    {
        var url=node.Provider==null?"proxies/"+Encode(node.Name)+"/delay":
            "providers/proxies/"+Encode(node.Provider)+"/"+Encode(node.Name)+"/healthcheck";
        url+="?timeout="+prefs.Timeout+"&url="+Uri.EscapeDataString(prefs.TestUrl);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(prefs.Timeout+3000);
        try { return (int)(await Get(url,timeout.Token)).Num("delay"); }
        catch(Exception e) when(!ct.IsCancellationRequested && (e is UserError or HttpRequestException or OperationCanceledException)) { return 0; }
    }
    static Node ReadNode(JsonElement item,string? provider=null)
    {
        var members=item.Get("all").Items().Select(x=>x.ToString()).ToArray();
        var history=item.Get("history").Items().LastOrDefault();
        return new(item.Str("name"),item.Str("type"),members,item.Str("now"),
            history.ValueKind==JsonValueKind.Object?(int)history.Num("delay"):null,provider,item.Get("hidden").ValueKind==JsonValueKind.True);
    }

    async Task Sync(Profile profile,Routing mode,CancellationToken ct)
    {
        // The controller can answer before the first HTTP provider fetch.
        // Restoring pins against that partial list would discard valid choices.
        if(Catalog.Providers.Count>0)
        {
            var wait=Stopwatch.StartNew();
            int delay=120;
            while(wait.Elapsed<TimeSpan.FromSeconds(20))
            {
                var providers=(await Get("providers/proxies",ct)).Get("providers");
                int pending=0;
                foreach(var name in Catalog.Providers)
                {
                    var p=providers.Get(name);
                    if(p.ValueKind==JsonValueKind.Undefined ||
                       (p.Str("vehicleType").Equals("HTTP",StringComparison.OrdinalIgnoreCase)&&
                        p.Str("updatedAt").StartsWith("0001-",StringComparison.Ordinal)&&!p.Get("proxies").Items().Any()))
                        pending++;
                }
                if(pending<=Volatile.Read(ref _failedProviders))break;
                await Task.Delay(delay,ct);
                delay=Math.Min(1200,delay*2);
            }
        }
        var live=await Nodes(ct);
        bool changed=false;
        foreach(var (group,choice) in profile.Selection)
        {
            if(!live.Nodes.TryGetValue(group,out var g)||!g.Selectable||!g.Members.Contains(choice) || (g.Now==choice&&!g.Automatic)) continue;
            if(group=="GLOBAL"&&!g.Automatic)continue;
            try { await Select(group,choice,ct); changed=true; }
            catch(UserError e) { _log.Add("未能恢复策略选择 · "+e.Message,"warning"); }
        }
        Catalog=changed ? await Nodes(ct) : live;
        await EnsureGlobal(this,profile,mode,_log,ct);
    }
    // Also run on the desktop after connecting to a previously installed
    // tunnel service. Its older Sync may have left a missing pin on DIRECT.
    internal static async Task EnsureGlobal(IEngineSession session,Profile profile,Routing mode,Journal log,CancellationToken ct)
    {
        var current=session.Catalog;
        if(current.GlobalChoice(profile,!session.Probe&&mode==Routing.Global) is not {} target)return;
        var global=current.Nodes["GLOBAL"];
        if(global.Now==target)return;
        await session.Select("GLOBAL",target,ct);
        if((await session.Nodes(ct)).Nodes.GetValueOrDefault("GLOBAL")?.Now!=target)
            throw new UserError("全局节点切换未生效，请重新选择节点。");
        if(profile.Selection.TryGetValue("GLOBAL",out var previous)&&previous!=target)
            log.Add("原全局节点已失效，已改用当前配置中的可用线路。","warning");
    }
    public async Task<Catalog> Nodes(CancellationToken ct)
    {
        var received=(await Get("proxies",ct)).Get("proxies");
        var parsed=new Dictionary<string,Node>(StringComparer.Ordinal);
        foreach(var item in received.Fields()) parsed[item.Name]=ReadNode(item.Value);
        if(Catalog.HideInitialReject&&parsed.TryGetValue("GLOBAL",out var guarded))
            parsed["GLOBAL"]=guarded with {Members=guarded.Members.Where(name=>name!="REJECT").ToArray()};
        if(Catalog.Providers.Count>0)
        {
            var providers=(await Get("providers/proxies",ct)).Get("providers");
            foreach(var entry in providers.Fields())
            {
                if(!Catalog.Providers.Contains(entry.Name)) continue;
                foreach(var raw in entry.Value.Get("proxies").Items())
                {
                    var n=ReadNode(raw,entry.Name);
                    parsed.TryAdd(n.Name,n);
                }
            }
        }
        var ordered=new Dictionary<string,Node>(StringComparer.Ordinal);
        foreach(var name in Catalog.Nodes.Keys)
            if(parsed.TryGetValue(name,out var item))ordered.Add(name,item);
        foreach(var kv in parsed)ordered.TryAdd(kv.Key,kv.Value);
        return Catalog=Catalog with { Nodes=ordered };
    }

    public async Task<bool> Healthy(int port,CancellationToken ct)
    {
        if(!Alive||_probe)return false;
        var cfg=await Get("configs",ct);
        if(cfg.Num("mixed-port")!=port||!WindowsIntegration.OwnsPort(port,_process.Id))return false;
        if(!_tun)return true;
        var tun=cfg.Get("tun");
        if(tun.Get("enable").ValueKind!=JsonValueKind.True)return false;
        // Failure to enumerate Windows interfaces alone is not proof of loss.
        return TunHealth.Inspect(tun) is TunLink.Ready or TunLink.Unavailable;
    }

    public async Task<Traffic> Stats(bool details,CancellationToken ct)
    {
        var snapshot=await Get("connections",ct);
        var items=snapshot.Get("connections");
        int count=items.ValueKind==JsonValueKind.Array?items.GetArrayLength():0;
        var flows=new List<Flow>();
        if(details) foreach(var item in items.Items())
        {
            var meta=item.Get("metadata");
            DateTimeOffset.TryParse(item.Str("start"),out var start);
            var host=meta.Str("host"); var ip=meta.Str("destinationIP");
            var process=meta.Str("process");
            if(process.Length==0) process=Path.GetFileName(meta.Str("processPath"));
            var chain=string.Join("  ›  ",item.Get("chains").Items().Select(x=>x.ToString()).Reverse());
            flows.Add(new(item.Str("id"),host.Length==0?ip:host,ip,meta.Str("destinationPort"),
                process,meta.Str("network").ToUpperInvariant(),(item.Str("rule")+" "+item.Str("rulePayload")).Trim(),
                chain,item.Num("download"),item.Num("upload"),start));
        }
        var bytes=snapshot.Num("memory");
        if(details && bytes<=0 && Alive)
        {
            // Snapshot.memory is initially zero until Mihomo serves its /memory stream.
            try { _process.Refresh();bytes=_process.WorkingSet64; }
            catch(InvalidOperationException) { }
            catch(System.ComponentModel.Win32Exception) { }
        }
        return new(snapshot.Num("downloadTotal"),snapshot.Num("uploadTotal"),bytes,count,flows);
    }
    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref _closed,1)!=0)return;
        try
        {
            if(_tun && !_process.HasExited)
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await Send(HttpMethod.Patch,"configs",new{tun=new{enable=false}},deadline.Token);
            }
        }
        catch { }
        _lifetime.Cancel();
        _client.Dispose();
        _job.Dispose();
        try { await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
        catch { try { if(!_process.HasExited)_process.Kill(true); }catch {} }
        _process.Dispose();
        _lifetime.Dispose();
    }
}
