using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace OneClash.Engine;

// All mutable control is limited to opening or closing the verified listener.
// A different route graph, snapshot or package always means a fresh process.
internal sealed partial class EngineWorker : IAsyncDisposable
{
    readonly EngineFiles _files;
    readonly ChildJob _job=new();
    readonly string _dir;
    string? _tunFailure;
    internal EnginePackage Package {get;}
    EngineRelease _release=>Package.Release;
    readonly HttpClient _api;
    readonly HttpClient _tunApi;
    EngineLease? _lease;
    Process? _process;
    bool _closed;
    public EnginePlan Plan {get;private set;}
    public string Digest {get;private set;}
    public int Pid=>_process!.Id;
    public bool Alive=>!_closed&&_process is {HasExited:false};
    public event Action<EngineWorker>? Exited;
    EngineWorker(EngineFiles files,EnginePackage package,EnginePlan plan,string dir)
    {
        _files=files;_dir=dir;Package=package;Plan=plan;
        Digest=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(plan.Text)));
        _api=ControlClient(TimeSpan.FromSeconds(8));
        _tunApi=ControlClient(TimeSpan.FromSeconds(30));
    }
    HttpClient ControlClient(TimeSpan timeout)
    {
        var api=new HttpClient(new SocketsHttpHandler{UseProxy=false,UseCookies=false,AllowAutoRedirect=false,
            ConnectCallback=ConnectController})
        {
            BaseAddress=new Uri("http://127.0.0.1:"+Plan.Api+"/"),
            Timeout=timeout,MaxResponseContentBufferSize=48*1024*1024
        };
        api.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",Plan.Secret);
        return api;
    }
    void CaptureLog(string? line)
    {
        if(TunHealth.LogFailure(line) is {} failure)Volatile.Write(ref _tunFailure,failure);
    }
    internal void ResetTunFailure()=>Volatile.Write(ref _tunFailure,null);
    // Mihomo logs the real reason before returning from the config PATCH.
    // Allow its line reader a moment to deliver that line, then keep only
    // the fixed category already classified by TunHealth.
    internal async Task<string?> TunFailure(CancellationToken ct)
    {
        for(int i=0;i<20;i++)
        {
            if(Volatile.Read(ref _tunFailure) is {} failure)return failure;
            if(ct.IsCancellationRequested)return null;
            try{await Task.Delay(50,ct);}
            catch(OperationCanceledException){return null;}
        }
        return Volatile.Read(ref _tunFailure);
    }

    async ValueTask<Stream> ConnectController(SocketsHttpConnectionContext context,CancellationToken ct)
    {
        if(context.DnsEndPoint.Host!="127.0.0.1"||context.DnsEndPoint.Port!=Plan.Api||Plan.Api==0)
            throw new IOException("控制地址已变化。");
        var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(IPAddress.Loopback,Plan.Api,ct);
            // Verify after connect, before HttpClient sends the bearer.
            if(!Alive||!WindowsIntegration.OwnsPort(Plan.Api,Pid))throw new IOException("控制器已停止。");
            return new NetworkStream(socket,true);
        }
        catch{socket.Dispose();throw;}
    }
    static string Nonce()=>Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    public static async Task<EngineWorker> Prepare(EngineStore store,EnginePackage package,Profile profile,
        Preferences prefs,CancellationToken ct,string? target=null,bool probe=false)
    {
        static int PrivatePort()=>WindowsIntegration.FreePort(after:Random.Shared.Next(16384,44000));
        int port,api;
        do{port=PrivatePort();}while(port==prefs.Port);
        do{api=PrivatePort();}while(api==port||api==prefs.Port);
        var excluded=new HashSet<string>(StringComparer.Ordinal);
        while(true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var plan=await Task.Run(()=>FrozenPlan(store,package,profile,prefs,port,api,target,ct,probe,excluded),ct);
                if(plan.Capture&&!prefs.TunRealDns&&TunSafety.UsesFakeIp(plan.Text))
                    await RequireFakeIp(store,package,ct);
                return await PreparePlan(store,package,plan,ct);
            }
            catch(UnknownOutbound e)
            {
                // Only a deterministic error repeated on a synthetic, credential-free node
                // is eligible. Never infer unsupported protocols from a dial or a timeout.
                if(excluded.Count>=16||!excluded.Add(e.Protocol))
                    throw EnginePlan.Unsupported("节点类型无法确认");
            }
        }
    }

    // Imports may contain HTTP providers. The official parser is invoked in check
    // mode only. No running process can ever receive these unmaterialized URLs.
    internal static async Task<Catalog> Validate(EngineStore store,EnginePackage package,Profile p,Preferences prefs,CancellationToken ct)
    {
        if(ExternalInputs.Missing(p))
        {
            if(store.Trusted)throw new UserError("服务缺少本地集合快照。"+TunSafety.Refresh);
            var cfg=Configuration.Build(p,prefs);
            TunSafety.CheckInput(YamlTools.Read(cfg.Yaml),prefs,false);
            var plan=new EnginePlan(cfg.Catalog,cfg.Yaml,0,0,"");
            await using var check=await PreparePlan(store,package,plan,ct);
            return cfg.Catalog;
        }
        await using var local=await Prepare(store,package,p,prefs,ct);
        return local.Plan.Catalog;
    }
    static async Task<EngineWorker> PreparePlan(EngineStore store,EnginePackage package,EnginePlan plan,CancellationToken ct)
    {
        plan=store.ApplySessionTrust(package.Release,plan);
        EngineLease.Recover(store.Root);
        var files=await store.Lock(package,ct);
        var dir=Path.Combine(store.Root,"session-"+Guid.NewGuid().ToString("N"));
        var worker=new EngineWorker(files,package,plan,dir);
        try
        {
            Directory.CreateDirectory(dir);
            worker._lease=EngineLease.Acquire(dir);
            await plan.WriteResourcesAsync(dir,ct);
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(40));
            await OfflineGeo.Prepare(store.Vault.EngineFolder,dir,plan.Text,limit.Token);
            await worker.Check(limit.Token);
            return worker;
        }
        catch{await worker.DisposeAsync();throw;}
    }
    Process Spawn(params string[] args)=>Launch(_files.Exe,args);
    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,ExactSpelling=true)]
    static extern uint GetShortPathNameW(string path,StringBuilder output,uint size);
    Process Launch(string exe,string[] args)
    {
        // A package folder includes an entire digest. Unlike File.Open,
        // CreateProcess can otherwise fail to find the very file we locked.
        if(exe.Length>=260)
        {
            string full=exe.StartsWith(@"\\",StringComparison.Ordinal)?@"\\?\UNC\"+exe[2..]:@"\\?\"+exe;
            var shortName=new StringBuilder(260);
            if(GetShortPathNameW(full,shortName,260) is 0 or >=260)
                throw new UserError("内核存放路径过长，请将应用数据目录移至较短的路径后重试。");
            exe=shortName.ToString();
        }
        var info=new ProcessStartInfo(exe)
        {
            WorkingDirectory=_dir,UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardError=true,RedirectStandardOutput=true,StandardInputEncoding=new UTF8Encoding(false),
            StandardErrorEncoding=Encoding.UTF8,StandardOutputEncoding=Encoding.UTF8
        };
        string windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        info.Environment.Clear();
        info.Environment["SystemRoot"]=windows;info.Environment["WINDIR"]=windows;
        info.Environment["PATH"]=Path.Combine(windows,"System32");
        foreach(var key in new[]{"HOME","USERPROFILE","APPDATA","LOCALAPPDATA","TEMP","TMP"})info.Environment[key]=_dir;
        foreach(string arg in args)info.ArgumentList.Add(arg);
        var p=new Process{StartInfo=info};
        try
        {
            p.Start();
            try{_job.Assign(p);}catch{if(!p.HasExited)p.Kill(true);throw;}
            return p;
        }
        catch{p.Dispose();throw;}
    }
    internal string[] Arguments(bool check)=>check?["-t","-d",_dir,"-f","-"]:["-d",_dir,"-f","-"];
    static async Task Input(Process p,string? input,CancellationToken ct)
    {
        await using var stream=p.StandardInput.BaseStream;
        if(input!=null)await stream.WriteAsync(Encoding.UTF8.GetBytes(input),ct);
    }
    static async Task<string> Read(StreamReader reader,CancellationToken ct)
    {
        var sb=new StringBuilder();var buffer=new char[4096];
        for(int n;(n=await reader.ReadAsync(buffer.AsMemory(),ct))>0;)
            if(sb.Length<128*1024)sb.Append(buffer,0,n);
        return sb.ToString();
    }
    async Task<string> Inspect(string[] args,CancellationToken ct,string? input=null,bool confirm=false)
    {
        using var child=Spawn(args);
        var output=Read(child.StandardOutput,ct);var err=Read(child.StandardError,ct);
        try
        {
            await Input(child,input,ct);
            await child.WaitForExitAsync(ct);
            var text=await output;var error=await err;
            if(child.ExitCode!=0)
            {
                string both=text+"\n"+error;
                var m=Regex.Match(both,@"\bproxy ([0-9]{1,6}): unsupport proxy type: ([a-zA-Z][a-zA-Z0-9_-]{0,47})(?:[""\s]|$)");
                if(input!=null&&m.Success&&int.TryParse(m.Groups[1].Value,out int index)&&
                   YamlTools.Seq(YamlTools.Read(input),"proxies")?.Children.ElementAtOrDefault(index) is YamlDotNet.RepresentationModel.YamlMappingNode proxy&&
                   YamlTools.Text(proxy,"type")==m.Groups[2].Value)
                {
                    var protocol=m.Groups[2].Value;
                    if(confirm)throw new UnknownOutbound(protocol);
                    if(Plan.Api!=0)
                        await Inspect(Arguments(true),ct,"proxies:\n  - {name: probe, type: '"+protocol+
                            "', server: 127.0.0.1, port: 1}\nrules: ['MATCH,REJECT']\n",true);
                }
                var position=Regex.Match(both,@"(?i)(?:line|column|行)\s*\d{1,7}").Value;
                throw new UserError($"Mihomo 预检失败（{child.ExitCode}）{position}。请检查原生配置及依赖。");
            }
            return text.Trim();
        }
        finally{if(!child.HasExited)child.Kill(true);}
    }
    async Task Check(CancellationToken ct)
    {
        var text=await Inspect(["-v"],ct);
        string expected="Mihomo Meta "+_release.Tag+" windows "+ProductInfo.CoreArch+" ";
        if(!text.StartsWith(expected,StringComparison.Ordinal))throw new UserError("内核版本与发布记录不符。");
        await Inspect(Arguments(true),ct,Plan.Text);
    }

    public async Task Start(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(Plan.Api==0||Plan.Probe&&!WindowsIntegration.PortAvailable(Plan.Port)||!WindowsIntegration.PortAvailable(Plan.Api))
            throw new UserError("候选内核的临时端口已被占用，请重试。");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(22));ct=limit.Token;
        _process=Spawn(Arguments(false));
        _process.Exited+=(_,_)=>{if(!_closed)Exited?.Invoke(this);};
        _process.EnableRaisingEvents=true;
        _process.OutputDataReceived+=(_,e)=>CaptureLog(e.Data);
        _process.ErrorDataReceived+=(_,e)=>CaptureLog(e.Data);
        _process.BeginOutputReadLine();_process.BeginErrorReadLine();
        await Input(_process,Plan.Text,ct);
        bool reparse=Plan.ReparseTrust;
        while(Alive)
        {
            ct.ThrowIfCancellationRequested();
            if((!Plan.Probe||WindowsIntegration.OwnsPort(Plan.Port,Pid))&&WindowsIntegration.OwnsPort(Plan.Api,Pid))
            {
                try
                {
                    await VerifyReady(ct);
                    if(reparse)
                    {
                        // Some Mihomo dialers capture the CA pool while parsing,
                        // before the process installs the configured roots. Parse
                        // the same sealed input again while the public gate is shut.
                        using var req=new StringContent(JsonSerializer.Serialize(new{payload=Plan.Text}),Encoding.UTF8,"application/json");
                        using var rsp=await _api.PutAsync("configs?force=true",req,ct);
                        if(!rsp.IsSuccessStatusCode)throw EnginePlan.Unsupported("会话证书未生效");
                        reparse=false;continue;
                    }
                    return;
                }
                catch(HttpRequestException e) when(e.StatusCode==null){}
                catch(SocketException){}
            }
            await Task.Delay(20,ct);
        }
        throw new UserError(_release.Name+" 在就绪前退出。");
    }
    internal bool Owns()=>Alive&&WindowsIntegration.OwnsPort(Plan.Api,Pid)&&
        (!Plan.Probe||WindowsIntegration.OwnsPort(Plan.Port,Pid));
    public async ValueTask DisposeAsync()
    {
        if(_closed)return;_closed=true;
        try
        {
            _api.Dispose();_tunApi.Dispose();_job.Dispose();
            if(_process is {} p)
            {
                try{if(!p.HasExited)await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));}
                finally{p.Dispose();}
            }
        }
        finally
        {
            _files.Dispose();
            _lease?.Dispose();
            // The process handle can be signalled before Windows releases
            // the last file and socket objects. Never touch another PID or
            // remove a directory without the exact lease.
            if(_lease!=null)
            {
                for(int i=0;i<7;i++)
                {
                    if(Directory.Exists(_dir))EngineLease.Recover(Path.GetDirectoryName(_dir)!,Path.GetFileName(_dir));
                    if(!Directory.Exists(_dir)&&(_publicPort==0||WindowsIntegration.PortAvailable(_publicPort,_publicLan)))break;
                    if(i<6)await Task.Delay(10<<i);
                }
            }
        }
    }
}
