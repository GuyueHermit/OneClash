using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OneClash.Engine;
using static OneClash.Engine.YamlTools;
using Map=YamlDotNet.RepresentationModel.YamlMappingNode;

namespace OneClash.Tests;

// Every service, listener and generated credential belongs to this run.
// The fixture peer is a server only. It cannot be selected as a client
// engine, and its native route table has no unrestricted outbound rule.
internal sealed partial class ProfileLab : IAsyncDisposable
{
    internal readonly LabAuthority Authority=new();
    internal readonly LoopbackHttps Source,Mirror,Health;
    internal readonly LoopbackHttps[] Dns,Via;
    internal readonly Dictionary<string,LocalServer> Receivers=new();
    internal readonly Dictionary<string,LoopbackHttps> Probes=new();
    internal readonly LocalServer Direct=new();
    internal readonly HashSet<string> Available=new(StringComparer.Ordinal);
    readonly ChildJob job=new();
    readonly HashSet<int> allocated=[];
    readonly Dictionary<string,int> ports=new();
    readonly Dictionary<string,string> passwords=new(),uuids=new();
    readonly string ss=Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    readonly string psk=Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    readonly string sid=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
    readonly string wrap="-----BEGIN OpenVPN Static key V1-----\n"+
        string.Join('\n',Enumerable.Range(0,16).Select(i=>Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))))+
        "\n-----END OpenVPN Static key V1-----";
    string work="";
    EngineLease? lease;
    Process? peer;
    FileStream? peerLock;
    string executable="";
    internal const string PeerArchive="1f26cda2c91e9b295ca9d19d593bfa31cc42265638c36df7c0d24400d22eab11";
    internal const string PeerDigest="a6cef9c2aea0d2bfa6497e21b84ef2405cef0304183e668a5f598309e8b55978";
    // A test-only loopback server. The app never sees this archive. Only
    // the pinned, unmodified server member is copied into the test vault.
    void OpenPeer(string zip,string parent)
    {
        using var stream=File.OpenRead(zip);
        if(stream.Length!=31412280||Convert.ToHexStringLower(SHA256.HashData(stream))!=PeerArchive)
            throw new InvalidDataException("Unexpected server archive");
        stream.Position=0;
        using var archive=new ZipArchive(stream,ZipArchiveMode.Read);
        var entry=archive.Entries.Single(e=>e.FullName=="sing-box-1.14.13-windows-amd64/sing-box.exe");
        if(entry.Length!=73861120)throw new InvalidDataException("Unexpected server binary");
        executable=Path.Combine(parent,"observer-"+Guid.NewGuid().ToString("N")+".exe");
        using(var file=new FileStream(executable,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        using(var input=entry.Open()){input.CopyTo(file);file.Flush(true);}
        peerLock=File.OpenRead(executable);
        if(Convert.ToHexStringLower(SHA256.HashData(peerLock))!=PeerDigest)throw new InvalidDataException("Wrong test server");
    }
    string publicKey="",clientPrivate="",serverPublic="";
    int hop;
    internal ProfileLab()
    {
        Source=new(Authority);Mirror=new(Authority);Health=new(Authority);
        Dns=Enumerable.Range(0,7).Select(i=>new LoopbackHttps(Authority,i>=5)).ToArray();
        Via=Dns.Select(_=>new LoopbackHttps(Authority)).ToArray();
        foreach(var entry in Program.RuleMirrors)Mirror.Files.AddOrUpdate("/samples/"+entry.Key,
            Convert.FromBase64String(entry.Value),(_,x)=>x);
        foreach(var key in ProfileOracle.Full)
        {
            Receivers[key]=new();
            Probes[key]=new(Authority);
            passwords[key]=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
            uuids[key]=Guid.NewGuid().ToString();
        }
        passwords["naive-quic"]=passwords["naive-https"];
        foreach(string key in ProfileOracle.Full)ports[key]=key=="naive-quic"?ports["naive-https"]:Port();
        do{hop=Port();}while(allocated.Contains(hop+1)||!WindowsIntegration.PortAvailable(hop+1));
        allocated.Add(hop+1);
    }
    internal int Port()
    {
        int port;
        do{port=WindowsIntegration.FreePort(after:Random.Shared.Next(16000,44000));}while(!allocated.Add(port));
        return port;
    }
    Process Launch(params string[] args)
    {
        var info=new ProcessStartInfo(executable){
            WorkingDirectory=work,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,
            RedirectStandardError=true,RedirectStandardInput=true};
        info.Environment.Clear();
        info.Environment["SystemRoot"]=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach(string arg in args)info.ArgumentList.Add(arg);
        var proc=Process.Start(info)!;
        job.Assign(proc);proc.StandardInput.Close();
        return proc;
    }
    async Task<(string Secret,string Public)> Identity(string algorithm,CancellationToken ct)
    {
        using var proc=Launch("generate",algorithm+"-keypair");
        var text=await proc.StandardOutput.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        string[] lines=text.Split('\n',StringSplitOptions.RemoveEmptyEntries);
        if(proc.ExitCode!=0||lines.Length!=2)throw new InvalidDataException("Protocol identity unavailable");
        return (lines[0].Split(':',2)[1].Trim(),lines[1].Split(':',2)[1].Trim());
    }
    internal async Task Start(EngineStore store,string serverArchive,CancellationToken ct)
    {
        if(store.Trusted||!Path.GetFullPath(store.Root).StartsWith(Path.GetTempPath(),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Temporary test vault required");
        Directory.CreateDirectory(store.Root);
        OpenPeer(serverArchive,store.Root);
        work=Path.Combine(store.Root,"session-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);lease=EngineLease.Acquire(work);
        var reality=await Identity("reality",ct);
        publicKey=reality.Public;
        var wgClient=await Identity("wg",ct);
        var wgServer=await Identity("wg",ct);
        clientPrivate=wgClient.Secret;serverPublic=wgServer.Public;
        await OpenReceiver(wgServer.Secret,wgClient.Public,ct);
        var tls=new JsonObject{
            ["enabled"]=true,["certificate"]=Authority.Server.ExportCertificatePem(),
            ["key"]=LabAuthority.Private(Authority.Server)};
        JsonObject Tls(params string[] alpn)
        {
            var node=tls.DeepClone().AsObject();
            if(alpn.Length!=0)node["alpn"]=JsonSerializer.SerializeToNode(alpn);
            return node;
        }
        JsonArray Usr(string key,bool id=false,bool login=false)
        {
            var user=new JsonObject{["password"]=passwords[key]};
            if(id)user["uuid"]=uuids[key];
            if(login)user["username"]="onevpn";
            return new JsonArray(user);
        }
        var inputs=new JsonArray();var routes=new JsonArray();var endpoints=new JsonArray();
        var config=new JsonObject{
            ["log"]=new JsonObject{["disabled"]=true},["inbounds"]=inputs,["endpoints"]=endpoints,
            ["outbounds"]=new JsonArray(new JsonObject{["type"]="direct",["tag"]="observer"}),
            ["route"]=new JsonObject{["rules"]=routes}};
        void Register(string key,string tag)
        {
            routes.Add(JsonSerializer.SerializeToNode(new{inbound=new[]{tag},network="tcp",port=Health.Port,
                action="route",outbound="observer",override_address="127.0.0.1",override_port=Probes[key].Port}));
            routes.Add(JsonSerializer.SerializeToNode(new{inbound=new[]{tag},network="tcp",port=Direct.Port,
                action="route",outbound="observer",override_address="127.0.0.1",override_port=Receivers[key].Port}));
        }
        for(int i=0;i<Dns.Length;i++)
            routes.Add(JsonSerializer.SerializeToNode(new{network="tcp",ip_cidr=new[]{"127.0.0.1/32","::1/128","10.0.2.2/32"},
                port=Dns[i].Port,action="route",outbound="observer",override_address="127.0.0.1",override_port=Via[i].Port}));
        void Listen(string key,string type,JsonObject node,int? alternate=null)
        {
            string tag=key+(alternate==null?"":"-"+alternate);
            node["tag"]=tag;node["type"]=type;node["listen"]="127.0.0.1";node["listen_port"]=alternate??ports[key];
            inputs.Add(node);Register(key,tag);Available.Add(key);
        }
        Listen("trojan","trojan",new(){["users"]=Usr("trojan"),["tls"]=Tls("h2","http/1.1")});
        Listen("reality","vless",JsonSerializer.SerializeToNode(new{
            users=new[]{new{uuid=uuids["reality"],flow="xtls-rprx-vision"}},
            tls=new{enabled=true,server_name="local.invalid",reality=new{enabled=true,private_key=reality.Secret,
                short_id=new[]{sid},handshake=new{server="127.0.0.1",server_port=ports["trojan"]}}}})!.AsObject());
        Listen("anytls","anytls",new(){["tls"]=Tls(),["users"]=Usr("anytls")});
        foreach(int? alt in new int?[]{null,hop,hop+1})
            Listen("hy2","hysteria2",new(){["users"]=Usr("hy2"),["tls"]=Tls("h3")},alt);
        Listen("tuic","tuic",new(){["users"]=Usr("tuic",true),["tls"]=Tls("h3"),
            ["congestion_control"]="bbr",["zero_rtt_handshake"]=false});
        Listen("ss","shadowsocks",new(){["method"]="2022-blake3-aes-256-gcm",["password"]=ss});
        foreach(var key in new[]{"vmess","vless"})
            Listen(key,key,new(){["users"]=new JsonArray(new JsonObject{["uuid"]=uuids[key]}),
                ["tls"]=Tls("http/1.1"),["transport"]=new JsonObject{["type"]="ws",["path"]="/ws/"+key}});
        Listen("https","http",new(){["users"]=Usr("https",login:true),["tls"]=Tls("http/1.1")});
        Listen("snell","snell",new(){["version"]=6,["psk"]=passwords["snell"]});
        foreach(var key in new[]{"naive-https","naive-quic"})
            Listen(key,"naive",new(){["network"]=key=="naive-https"?"tcp":"udp",["users"]=Usr(key,login:true),["tls"]=Tls()});
        var ovpn=JsonSerializer.SerializeToNode(new{type="openvpn-server",tag="ovpn",listen="127.0.0.1",listen_port=ports["ovpn"],
            network="udp",system=false,address=new[]{"10.73.0.1/24","fd33:73::1/64"},topology="subnet",auth="SHA256",
            tls=new{certificate=Authority.Server.ExportCertificatePem(),key=LabAuthority.Private(Authority.Server),
                client_certificate=Authority.Root.ExportCertificatePem(),verify_client_certificate="require",
                client_name="onevpn-client",control_wrap=new{type="tls_crypt",key=wrap}},
            push=new{ping_interval="10s",ping_restart="60s"}});
        endpoints.Add(ovpn);Register("ovpn","ovpn");Available.Add("ovpn");
        routes.Add(new JsonObject{["action"]="reject"});
        var input=Path.Combine(work,"input.json");
        await File.WriteAllTextAsync(input,config.ToJsonString(),ct);
        using(var check=Launch("check","-c","input.json"))
        {
            string report=await check.StandardError.ReadToEndAsync(ct);
            await check.WaitForExitAsync(ct);
            if(check.ExitCode!=0)throw new InvalidDataException("Server contract "+SafeCode(report));
        }
        peer=Launch("run","-c","input.json");
        var errors=peer.StandardError.ReadToEndAsync(ct);
        _=peer.StandardOutput.BaseStream.CopyToAsync(Stream.Null,ct);
        for(int i=0;i<150&&!peer.HasExited;i++)
        {
            if(WindowsIntegration.OwnsPort(ports["reality"],peer.Id)&&WindowsIntegration.OwnsPort(ports["ss"],peer.Id)&&
                WindowsIntegration.OwnsPort(ports["naive-https"],peer.Id)&&WindowsIntegration.OwnsPort(ports["tuic"],peer.Id,true))return;
            await Task.Delay(50,ct);
        }
        throw new InvalidDataException("Server startup "+(peer.HasExited?SafeCode(await errors):"timeout"));
    }
    // A pinned in-memory WireGuard receiver. The receiver has no
    // forwarding operation. It replies only to a numbered HTTP request.
    internal const string ReceiverDigest="87fe0abbd44a88d7f82b1fd6f491fdfcef3fe6760a16b7fc57285416e7667c44";
    Process? receiver;
    int wgHealth;
    readonly System.Threading.Channels.Channel<string> wire=System.Threading.Channels.Channel.CreateBounded<string>(4);
    internal int Checks(string key)=>key=="wg"?Volatile.Read(ref wgHealth):Probes[key].Requests;
    internal async Task WatchReceiver(Process process,CancellationToken ct)
    {
        try
        {
            while(await process.StandardOutput.ReadLineAsync(ct) is {} line)
                if(line=="health")Interlocked.Increment(ref wgHealth);
                else if(!wire.Writer.TryWrite(line))break;
        }
        finally{wire.Writer.TryComplete();}
    }
    FileStream? receiverLock;
    async Task OpenReceiver(string secret,string client,CancellationToken ct)
    {
        string path=Path.Combine(AppContext.BaseDirectory,"OneClash.TestReceiver.exe");
        if(!File.Exists(path))return;
        if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException("Receiver link");
        receiverLock=File.OpenRead(path);
        if(Convert.ToHexStringLower(SHA256.HashData(receiverLock))!=ReceiverDigest)throw new InvalidDataException("Receiver digest");
        var start=new ProcessStartInfo(path){
            WorkingDirectory=work,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardError=true,RedirectStandardOutput=true};
        start.Environment.Clear();
        start.Environment["SystemRoot"]=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        receiver=Process.Start(start)!;
        job.Assign(receiver);
        _=receiver.StandardError.BaseStream.CopyToAsync(Stream.Null,ct);
        static string B64(string text)=>Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
        await receiver.StandardInput.WriteLineAsync($"{ports["wg"]} {Direct.Port} {Health.Port} {secret} {client} {psk} "+
            B64(Authority.Server.ExportCertificatePem())+" "+B64(LabAuthority.Private(Authority.Server)));
        string? ready=await receiver.StandardOutput.ReadLineAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5),ct);
        if(ready!="ready"||!WindowsIntegration.OwnsPort(ports["wg"],receiver.Id,true))
            throw new InvalidDataException("Server WireGuard bind failed");
        _=WatchReceiver(receiver,ct);
        Available.Add("wg");
    }
    internal async Task<bool> Received(string key,string expected,CancellationToken ct)
    {
        if(key!="wg")return Receivers[key].Seen.TryDequeue(out var line)&&line==expected;
        if(receiver==null||receiver.HasExited)return false;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(2000);
        return await wire.Reader.ReadAsync(limit.Token)==expected;
    }
    static string SafeCode(string value)
    {
        string[] categories=["unknown field","unknown inbound","unknown endpoint","unknown type","certificate","port",
            "private key","not included","not supported","collision","listen","failed to initialize","missing","disabled"];
        string[] kinds=["snell","naive","openvpn","wireguard","tuic","vless","quic","hysteria2","tls","reality"];
        return string.Join('-',categories.Concat(kinds).Where(s=>value.Contains(s,StringComparison.OrdinalIgnoreCase)));
    }
    public async ValueTask DisposeAsync()
    {
        job.Dispose();
        if(peer!=null){await peer.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));peer.Dispose();}
        if(receiver!=null){await receiver.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));receiver.Dispose();}
        receiverLock?.Dispose();
        peerLock?.Dispose();
        if(executable!=""&&File.Exists(executable)&&!File.GetAttributes(executable).HasFlag(FileAttributes.ReparsePoint)&&
            MihomoEvidence.FileHash(executable)==PeerDigest)File.Delete(executable);
        if(lease!=null)
        {
            File.Delete(Path.Combine(work,"input.json"));
            lease.Dispose();EngineLease.Recover(Path.GetDirectoryName(work)!,Path.GetFileName(work));
        }
        foreach(var listener in Receivers.Values)listener.Dispose();
        Direct.Dispose();
        foreach(var listener in Dns.Concat(Via).Concat(Probes.Values).Append(Health).Append(Mirror).Append(Source))
            await listener.DisposeAsync();
        Authority.Dispose();
    }
}
