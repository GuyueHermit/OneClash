using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace OneClash.Engine;

// A process never changes its inputs. Even a successful PUT /configs does not
// establish that routing actually changed on every Clash-compatible API.
internal sealed partial class EngineWorker : IAsyncDisposable
{
    readonly EngineFiles _files;
    readonly ChildJob _job=new();
    readonly string _dir;
    readonly EngineRelease _release;
    readonly HttpClient _api;
    Process? _process;
    bool _closed;
    public EnginePlan Plan {get;private set;}
    public string Digest {get;private set;}
    public int Pid=>_process!.Id;
    public bool Alive=>!_closed&&_process is {HasExited:false};
    public event Action<EngineWorker>? Exited;
    EngineWorker(EngineFiles files,EngineRelease release,EnginePlan plan,string dir)
    {
        _files=files;_dir=dir;_release=release;Plan=plan;
        Digest=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(plan.Text)));
        _api=new(new SocketsHttpHandler{UseProxy=false,UseCookies=false,AllowAutoRedirect=false})
        {
            BaseAddress=new Uri("http://127.0.0.1:"+plan.Api+"/"),
            Timeout=TimeSpan.FromSeconds(3),MaxResponseContentBufferSize=8*1024*1024
        };
        _api.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",plan.Secret);
    }

    static string Nonce()=>Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    public static async Task<EngineWorker> Prepare(EngineStore store,EnginePackage package,Profile profile,
        Preferences prefs,CancellationToken ct)
    {
        int port,api;
        do{port=WindowsIntegration.FreePort();}while(port==prefs.Port);
        do{api=WindowsIntegration.FreePort();}while(api==port||api==prefs.Port);
        var plan=await Task.Run(()=>EnginePlan.Build(package,profile,prefs,port,api,Nonce()),ct);
        var files=await store.Lock(package,ct);
        var dir=Path.Combine(store.Root,"session-"+Guid.NewGuid().ToString("N"));
        var worker=new EngineWorker(files,package.Release,plan,dir);
        try
        {
            Directory.CreateDirectory(dir);
            if(package.Release.Extension is {} ext)
            {
                var input=await worker.CompileExternal(ext,ct);
                worker.Plan=plan=plan with{Text=input};
                worker.Digest=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
            }
            await File.WriteAllTextAsync(Path.Combine(dir,plan.FileName),plan.Text,new UTF8Encoding(false),ct);
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(40));
            if(package.Release.Id is "mihomo" or "concord")await OfflineGeo.Ensure(dir,plan.Text,limit.Token);
            await worker.Check(limit.Token);
            return worker;
        }
        catch{await worker.DisposeAsync();throw;}
    }
    Process Spawn(params string[] args)=>Launch(_files.Exe,args,false);
    Process Launch(string exe,string[] args,bool rpc)
    {
        var info=new ProcessStartInfo(exe)
        {
            WorkingDirectory=_dir,UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardError=true,RedirectStandardOutput=true,StandardErrorEncoding=Encoding.UTF8,StandardOutputEncoding=Encoding.UTF8
        };
        string windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        info.Environment.Clear();
        info.Environment["SystemRoot"]=windows;info.Environment["WINDIR"]=windows;
        info.Environment["PATH"]=Path.Combine(windows,"System32");
        foreach(var key in new[]{"HOME","USERPROFILE","APPDATA","LOCALAPPDATA","TEMP","TMP"})info.Environment[key]=_dir;
        if(_release.Id=="xray")info.Environment["XRAY_LOCATION_ASSET"]=Path.GetDirectoryName(_files.Exe);
        foreach(string arg in args)info.ArgumentList.Add(arg);
        var p=new Process{StartInfo=info};
        try
        {
            p.Start();
            try{_job.Assign(p);}catch{if(!p.HasExited)p.Kill(true);throw;}
            if(!rpc)p.StandardInput.Close();return p;
        }
        catch{p.Dispose();throw;}
    }
    internal string[] Arguments(bool check)=>_release.Id switch
    {
        "mihomo"=>check?["-t","-d",_dir,"-f",Plan.FileName]:["-d",_dir,"-f",Plan.FileName],
        "concord"=>check?["-t","-c",Plan.FileName]:["run","-d",_dir,"-c",Plan.FileName],
        "singbox"=>[check?"check":"run","-D",_dir,"-c",Plan.FileName],
        "xray"=>check?["run","-test","-c",Plan.FileName]:["run","-c",Plan.FileName],
        _ when _release.Extension!=null=>[check?"--check":"--serve",Plan.FileName],
        _=>throw EnginePlan.Unsupported("缺少适配器")
    };
    static async Task<string> Read(StreamReader reader,CancellationToken ct)
    {
        var sb=new StringBuilder();var buffer=new char[4096];
        for(int n;(n=await reader.ReadAsync(buffer.AsMemory(),ct))>0;)
            if(sb.Length<128*1024)sb.Append(buffer,0,n);
        return sb.ToString();
    }
    async Task<string> Inspect(string[] args,CancellationToken ct)
    {
        using var child=Spawn(args);
        var output=Read(child.StandardOutput,ct);var err=Read(child.StandardError,ct);
        try
        {
            await child.WaitForExitAsync(ct);
            var text=await output;var error=await err;
            if(child.ExitCode!=0)
            {
                string position=Regex.Match(text+"\n"+error,@"(?i)(?:line|column|行)\s*\d{1,7}").Value;
                throw new UserError($"{_release.Name} 预检失败（{child.ExitCode}）{position}。请检查原生配置及依赖。");
            }
            return text.Trim();
        }
        finally{if(!child.HasExited)child.Kill(true);}
    }
    async Task Check(CancellationToken ct)
    {
        var id=_release.Id;
        if(_release.Extension!=null)
        {
            if(await Inspect(["--version"],ct)!=_release.Tag)throw EnginePlan.Unsupported("外部内核版本");
            await Inspect(Arguments(true),ct);
            return;
        }
        // Concord's first release supports run/check, but treats --version as an IPC endpoint.
        if(id!="concord"||_release.Tag!="v0.1.0+3")
        {
            var text=await Inspect([id switch {"mihomo"=>"-v","concord"=>"--version",_=>"version"}],ct);
            string expected=id switch
            {
                "mihomo"=>"Mihomo Meta "+_release.Tag+" windows "+ProductInfo.CoreArch+" ",
                "concord"=>_release.Tag[1..].Split('+')[0],
                "singbox"=>"sing-box version "+_release.Tag[1..],
                _=>"Xray "+_release.Tag[1..]+" "
            };
            if(id is "concord" or "singbox"?text.Split('\n')[0].Trim()!=expected:!text.StartsWith(expected,StringComparison.Ordinal))
                throw new UserError("内核版本与发布记录不符。");
        }
        var report=await Inspect(Arguments(true),ct);
        if(id=="concord")
        {
            using var doc=JsonDocument.Parse(report);
            var warnings=doc.RootElement.Get("warnings");
            if(warnings.ValueKind!=JsonValueKind.Array||doc.RootElement.TryGetProperty("error",out _))
                throw new UserError("Concord 未返回有效的校验结果。");
            foreach(var entry in warnings.Items())
                if(entry.Str("level")!="info")
                {
                    var code=entry.Str("code");
                    throw EnginePlan.Unsupported("Concord 警告 "+(Regex.IsMatch(code,@"^[a-z0-9_]{1,48}$")?code:"配置差异"));
                }
        }
    }

    public async Task Start(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(!WindowsIntegration.PortAvailable(Plan.Port)||Plan.Api!=0&&!WindowsIntegration.PortAvailable(Plan.Api))
            throw new UserError("候选内核的临时端口已被占用，请重试。");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(22));ct=limit.Token;
        _process=Spawn(Arguments(false));
        _process.Exited+=(_,_)=>{if(!_closed)Exited?.Invoke(this);};
        _process.EnableRaisingEvents=true;
        _process.BeginOutputReadLine();_process.BeginErrorReadLine();
        while(Alive)
        {
            ct.ThrowIfCancellationRequested();
            if(WindowsIntegration.OwnsPort(Plan.Port,Pid)&&(Plan.Api==0||WindowsIntegration.OwnsPort(Plan.Api,Pid)))
            {
                try
                {
                    await VerifyReady(ct);return;
                }
                catch(HttpRequestException e) when(e.StatusCode==null){}
                catch(SocketException){}
            }
            await Task.Delay(50,ct);
        }
        throw new UserError(_release.Name+" 在就绪前退出。");
    }
    async Task VerifyReady(CancellationToken ct)
    {
        // This handshake has no outbound destination.
        using var socket=new TcpClient();
        await socket.ConnectAsync(IPAddress.Loopback,Plan.Port,ct);
        using var stream=socket.GetStream();
        await stream.WriteAsync(new byte[]{5,1,0},ct);
        var reply=new byte[2];await stream.ReadExactlyAsync(reply,ct);
        if(reply[0]!=5||reply[1]!=0)throw EnginePlan.Unsupported("SOCKS5 入口");
        if(Plan.Api==0)return;
        using var challenge=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=_api.BaseAddress};
        using var unauthorized=await challenge.GetAsync("version",ct);
        if(unauthorized.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
            throw new UserError("本机控制接口未拒绝未授权请求。");
        using var version=JsonDocument.Parse(await _api.GetByteArrayAsync("version",ct));
        if(version.RootElement.Str("version").Length==0)throw EnginePlan.Unsupported("控制器版本");
        using var nodes=JsonDocument.Parse(await _api.GetByteArrayAsync("proxies",ct));
        var live=nodes.RootElement.Get("proxies");
        if(live.ValueKind!=JsonValueKind.Object)throw EnginePlan.Unsupported("控制器节点");
        if(_release.Id=="singbox")
        {
            using var input=JsonDocument.Parse(Plan.Text);
            foreach(var x in input.RootElement.GetProperty("outbounds").EnumerateArray())
                if(x.Str("type")=="selector"&&live.Get(x.Str("tag")).Str("now")!=x.Str("default"))
                    throw EnginePlan.Unsupported("选择器回读不符");
        }
        if(_release.Id is "mihomo" or "concord")
        {
            foreach(var n in Plan.Catalog.Nodes.Values)
            {
                if(n.BuiltIn||n.Hidden||n.Restriction!=null)continue;
                var x=live.Get(n.Name);
                if(x.ValueKind!=JsonValueKind.Object||n.Selectable&&n.Now!=""&&x.Str("now")!=n.Now)
                    throw EnginePlan.Unsupported("实际选线与预期不符");
            }
        }
    }
    public bool Owns()=>Alive&&WindowsIntegration.OwnsPort(Plan.Port,Pid);
    public async ValueTask DisposeAsync()
    {
        if(_closed)return;_closed=true;
        try
        {
            _api.Dispose();_job.Dispose();
            if(_process is {} p)
            {
                try{if(!p.HasExited)await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));}
                finally{p.Dispose();}
            }
        }
        finally
        {
            _files.Dispose();
            for(int retry=0;Directory.Exists(_dir);retry++)
            {
                try{ClearSession(_dir);break;}
                catch(Exception e) when(retry<10&&e is IOException or UnauthorizedAccessException)
                {await Task.Delay(40*(retry+1));}
            }
        }
    }
    static void ClearSession(string dir)
    {
        if(File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))return;
        foreach(var path in Directory.EnumerateFileSystemEntries(dir))
        {
            var attrs=File.GetAttributes(path);
            if(attrs.HasFlag(FileAttributes.ReparsePoint))continue;
            if(attrs.HasFlag(FileAttributes.Directory))ClearSession(path);
            else File.Delete(path);
        }
        if(!Directory.EnumerateFileSystemEntries(dir).Any())Directory.Delete(dir);
    }
}
