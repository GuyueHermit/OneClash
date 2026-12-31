using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using OneClash.Engine;
using static OneClash.Engine.YamlTools;
using Map=YamlDotNet.RepresentationModel.YamlMappingNode;

namespace OneClash.Tests;

// A single transient inbound on 127.0.0.1. Its outbound can reach only the
// numbered local receiver. Nothing is installed in a machine trust store.
internal sealed class LocalVision : IAsyncDisposable
{
    Process? hello;
    readonly RSA rsa=RSA.Create(2048);
    readonly X509Certificate2 certificate;
    readonly ChildJob job=new();
    readonly string work;
    readonly List<EngineFiles> locks=[];
    readonly LocalServer receiver=new();
    Process? server;
    int port,ssPort;
    readonly string ssPassword=Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    string publicKey="";
    string user=Guid.NewGuid().ToString();
    internal LocalVision(string dir)
    {
        work=Path.Combine(dir,"vision-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var request=new CertificateRequest("CN=local.invalid",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        var names=new SubjectAlternativeNameBuilder();names.AddDnsName("local.invalid");
        request.CertificateExtensions.Add(names.Build());
        certificate=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddHours(1));
    }
    async Task<Process> Launch(EngineStore store,EnginePackage pkg,CancellationToken ct,params string[] args)
    {
        var files=await store.Lock(pkg,ct);locks.Add(files);
        var info=new ProcessStartInfo(files.Exe){UseShellExecute=false,WorkingDirectory=work,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardError=true,RedirectStandardOutput=true};
        info.Environment.Clear();info.Environment["SystemRoot"]=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach(var arg in args)info.ArgumentList.Add(arg);
        var proc=Process.Start(info)!;job.Assign(proc);proc.StandardInput.Close();
        _=proc.StandardError.BaseStream.CopyToAsync(Stream.Null,ct);
        return proc;
    }
    internal async Task Start(EngineStore store,EnginePackage singbox,CancellationToken ct)
    {
        var targetPort=WindowsIntegration.FreePort();
        var tls=new{enabled=true,certificate=certificate.ExportCertificatePem().Split('\n'),
            key=rsa.ExportPkcs8PrivateKeyPem().Split('\n'),alpn=new[]{"h2","http/1.1"}};
        var privateTarget=new{log=new{disabled=true},inbounds=new[]{new{
            type="trojan",listen="127.0.0.1",listen_port=targetPort,tls,
            users=new[]{new{password=Guid.NewGuid().ToString("N")}}}},
            route=new{rules=new[]{new{action="reject"}}}};
        await File.WriteAllTextAsync(Path.Combine(work,"tls.json"),JsonSerializer.Serialize(privateTarget),ct);
        hello=await Launch(store,singbox,ct,"run","-c","tls.json");
        for(int attempt=0;!WindowsIntegration.OwnsPort(targetPort,hello.Id);attempt++)
        {
            if(hello.HasExited||attempt>=100)throw new Exception("Local TLS fixture failed");
            await Task.Delay(50,ct);
        }
        using var pair=await Launch(store,singbox,ct,"generate","reality-keypair");
        var lines=(await pair.StandardOutput.ReadToEndAsync(ct)).Split('\n',StringSplitOptions.RemoveEmptyEntries);
        await pair.WaitForExitAsync(ct);
        if(pair.ExitCode!=0||lines.Length!=2)throw new Exception("Local identity generation failed");
        var secret=lines[0].Split(':',2)[1].Trim();publicKey=lines[1].Split(':',2)[1].Trim();
        port=WindowsIntegration.FreePort();
        do{ssPort=WindowsIntegration.FreePort();}while(ssPort==port);
        var config=new{log=new{disabled=true},inbounds=new object[]{new{
            type="vless",listen="127.0.0.1",listen_port=port,
            users=new[]{new{uuid=user,flow="xtls-rprx-vision"}},
            tls=new{enabled=true,server_name="local.invalid",reality=new{enabled=true,private_key=secret,
                short_id=new[]{"aabbccddeeff0011"},handshake=new{server="127.0.0.1",server_port=targetPort}}}
        },new{type="shadowsocks",listen="127.0.0.1",listen_port=ssPort,network="tcp",
            method="2022-blake3-aes-256-gcm",password=ssPassword}},outbounds=new[]{new{type="direct",tag="observer"}},route=new{rules=new object[]{
            new{ip_cidr=new[]{"127.0.0.1/32"},action="route",outbound="observer",override_address="127.0.0.1",override_port=receiver.Port},
            new{action="reject"}}}};
        await File.WriteAllTextAsync(Path.Combine(work,"local.json"),JsonSerializer.Serialize(config),ct);
        server=await Launch(store,singbox,ct,"run","-c","local.json");
        _=server.StandardOutput.BaseStream.CopyToAsync(Stream.Null,ct);
        for(int i=0;i<100&&!server.HasExited;i++)
        {
            if(WindowsIntegration.OwnsPort(port,server.Id)&&WindowsIntegration.OwnsPort(ssPort,server.Id))return;
            await Task.Delay(60,ct);
        }
        throw new Exception("Local inbound did not become ready");
    }
    internal void Assign(Map fixture)
    {
        var vision=fixture.Seq("proxies")!.Children.OfType<Map>().Single(x=>x.Text("name")=="VLESS REALITY Vision");
        vision.Set("uuid",S(user));vision.Set("port",N(port));vision.Set("servername",S("local.invalid"));
        vision.Map("reality-opts")!.Set("public-key",S(publicKey));
        var ss=fixture.Seq("proxies")!.Children.OfType<Map>().SingleOrDefault(x=>x.Text("name")=="Shadowsocks 2022");
        if(ss!=null){ss.Set("port",N(ssPort));ss.Set("password",S(ssPassword));}
    }
    internal bool Received(string expected)=>receiver.Seen.TryDequeue(out var actual)&&actual==expected;
    public async ValueTask DisposeAsync()
    {
        job.Dispose();
        if(hello!=null){await hello.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));hello.Dispose();}
        if(server!=null){await server.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));server.Dispose();}
        certificate.Dispose();rsa.Dispose();receiver.Dispose();
        File.Delete(Path.Combine(work,"tls.json"));
        foreach(var files in locks)files.Dispose();
        File.Delete(Path.Combine(work,"local.json"));
        for(int i=0;Directory.Exists(work);i++)
            try{Directory.Delete(work);}
            catch(IOException) when(i<12){await Task.Delay(80);}
    }
}
