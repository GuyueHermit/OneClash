using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OneClash.Engine;
using static OneClash.Engine.YamlTools;
using Map=YamlDotNet.RepresentationModel.YamlMappingNode;

namespace OneClash.Tests;

// Private AVD lab. Only the test driver references this code. One test
// process owns all credentials, numbered receivers and both offline mirrors.
// No URL, host, port or file supplied by the emulator is ever opened here.
internal sealed class AndroidProfilePeer
{
    readonly ProfileLab lab;
    readonly UdpClient datagrams;
    int udpPositive,udpDenied;
    readonly string secret=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
    readonly HashSet<string> downloads=new(StringComparer.Ordinal),tickets=new(StringComparer.Ordinal);
    readonly Dictionary<string,string> profiles=new(StringComparer.Ordinal);
    int extra,wrong,direct,missing,answered,expectedDirect,blocked,positive;
    bool frozen;
    internal AndroidProfilePeer(ProfileLab instance,UdpClient udp)
    {
        lab=instance;datagrams=udp;
        foreach(var dns in lab.Dns.Concat(lab.Via))dns.Answer4=IPAddress.Parse("10.0.2.2");
        foreach(string sample in new[]{"recommended","full","fixed"})
        {
            // Verify the original full graph before replacing *only* laboratory
            // addresses. The emulator reaches host loopback via 10.0.2.2.
            var source=lab.Build(sample=="fixed"?"recommended":sample,hopping:sample!="fixed");
            var doc=Read(source);
            foreach(var row in doc.Seq("proxies")!.Children.Cast<Map>())
            {
                if(row.Text("server") is not ("127.0.0.1" or "nodes.test"))throw new InvalidDataException("Unexpected laboratory endpoint");
                row.Set("server",S("10.0.2.2"));
            }
            var text=doc.ToYaml().Replace(lab.Health.Url+"/","https://10.0.2.2:"+lab.Health.Port+"/");
            foreach(var d in lab.Dns.Take(5))
            {
                var destination="https://10.0.2.2:"+d.Port+"/";
                text=text.Replace(d.Url+"/",destination).Replace("https://resolver.test:"+d.Port+"/",destination);
            }
            if(text.Contains("://resolver.test")||text.Contains("skip-cert-verify: true"))throw new InvalidDataException("Local trust required");
            profiles.Add(sample,text);
        }
    }
    static byte[] Data(object obj)=>JsonSerializer.SerializeToUtf8Bytes(obj);
    object Status()=>new{
        count=downloads.Count,sources=downloads.Count(x=>x.StartsWith("source/",StringComparison.Ordinal)),
        rules=downloads.Count(x=>x.StartsWith("rules/",StringComparison.Ordinal)),extra,frozen,wrong,direct,missing,answered,expectedDirect,blocked,positive,udpPositive,udpDenied,udpLate=datagrams.Available,
        late=lab.Direct.Seen.Count+lab.Receivers.Values.Sum(s=>s.Seen.Count),external=lab.Authority.External};
    async Task<byte[]?> Query(string path,int reverse,CancellationToken ct)
    {
        if(path=="root")return Encoding.ASCII.GetBytes(lab.Authority.Root.ExportCertificatePem());
        if(path=="status")return Data(Status());
        if(path=="freeze"){
            if(downloads.Count!=profiles.Count*5||extra!=0)return null;
            frozen=true;
            return Data(Status());
        }
        string[] fields=path.Split('/');
        if(fields[0] is "source" or "rules")
        {
            if(frozen||!downloads.Add(path)){extra++;return null;}
            if(fields is ["source",var name]&&profiles.TryGetValue(name,out string? text))
            {
                string local=$"http://127.0.0.1:{reverse}/{secret}/rules/{name}/";
                return Encoding.UTF8.GetBytes(text.Replace(lab.Mirror.Url+"/samples/",local));
            }
            if(fields is ["rules",var sample,var key]&&profiles.ContainsKey(sample)&&Program.RuleMirrors.TryGetValue(key,out var raw))
                return Convert.FromBase64String(raw);
            extra++;
            return null;
        }
        if(fields is ["observed",var protocol,var number]&&frozen&&lab.Available.Contains(protocol)&&
            Regex.IsMatch(number,"^[0-9a-f]{24}$")&&tickets.Add(number))
        {
            bool exact;
            try{exact=await lab.Received(protocol,number+"/chunk/4096",ct);}
            catch(OperationCanceledException) when(!ct.IsCancellationRequested){exact=false;}
            int other=0,bypass=0;
            foreach(var receiver in lab.Receivers.Values)
                while(receiver.Seen.TryDequeue(out _))other++;
            while(lab.Direct.Seen.TryDequeue(out _))bypass++;
            wrong+=other;direct+=bypass;
            if(exact)answered++;else missing++;
            return Data(new{exact,other,bypass,number,extra});
        }
        if(fields is ["udp",var destinationKind,var message]&&frozen&&destinationKind is "direct" or "deny"&&
            Regex.IsMatch(message,"^[0-9a-f]{24}$")&&tickets.Add(message))
        {
            bool echo=false,unexpected=false;
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(destinationKind=="direct"?2000:400);
            try{
                var packet=await datagrams.ReceiveAsync(limit.Token);
                echo=packet.Buffer.SequenceEqual(Encoding.ASCII.GetBytes(message));
                unexpected=destinationKind!="direct"||!echo||datagrams.Available!=0;
            }
            catch(OperationCanceledException) when(!ct.IsCancellationRequested){}
            if(unexpected)wrong++;
            else if(echo)udpPositive++;
            else if(destinationKind=="deny")udpDenied++;
            else missing++;
            return Data(new{message,echo,unexpected});
        }
        if(fields is ["route",var receiverKey,var ticket]&&frozen&&
            (receiverKey is "direct" or "deny"||lab.Probes.ContainsKey(receiverKey)&&receiverKey!="wg")&&
            Regex.IsMatch(ticket,"^[0-9a-f]{24}$")&&tickets.Add(ticket))
        {
            bool arrived=receiverKey switch{
                "direct"=>lab.Direct.Seen.TryDequeue(out var line)&&line==ticket+"/chunk/4096",
                "deny"=>false,
                _=>await lab.Received(receiverKey,ticket+"/chunk/4096",ct)};
            int other=0,bypass=0;
            foreach(var destination in lab.Receivers.Values)
                while(destination.Seen.TryDequeue(out _))other++;
            bool directMatch=false;
            while(lab.Direct.Seen.TryDequeue(out var missed))
            {
                bypass++;
                if(missed==ticket+"/chunk/4096")directMatch=true;
            }
            wrong+=other;direct+=bypass;
            if(receiverKey=="deny")blocked++;
            else if(!arrived)missing++;
            else if(receiverKey=="direct")expectedDirect++;
            else positive++;
            return Data(new{ticket,arrived,other,bypass,directMatch});
        }
        if(fields is ["dns",var category,var id,var kind]&&frozen&&Regex.IsMatch(id,"^[0-9a-f]{24}$")&&
            kind is "1" or "28")
        {
            string suffix=category switch{
                "cn"=>"qq.com","inside"=>"inside.test","download"=>"steamcontent.com","community"=>"steamcommunity.com",
                "other"=>"unlisted.invalid",_=>""};
            if(suffix=="")return null;
            string fqdn="probe-"+id+"."+suffix;
            var rows=lab.Dns.Concat(lab.Via).SelectMany((dns,i)=>dns.Questions.Where(q=>q.Name==fqdn&&q.Type.ToString()==kind)
                .Select(q=>new{index=i%7,proxied=i>=7,answer=q.Answer})).ToArray();
            return Data(new{rows});
        }
        if(fields is ["compare",var responseTime]&&frozen&&int.TryParse(responseTime,out int delay)&&delay is >=12 and <=100)
        {
            lab.Probes["anytls"].Delay=72;
            lab.Probes["reality"].Delay=delay;
            return Data(new{delay});
        }
        if(fields is ["control",var command,var label]&&frozen&&ProfileOracle.Recommended.Contains(label))
        {
            var target=lab.Probes[label];
            switch(command)
            {
                case "reset":
                    foreach(var probe in lab.Probes.Values){probe.Delay=0;probe.Status=204;}
                    break;
                case "fail":target.Status=503;break;
                case "timeout":target.Delay=5300;break;
                case "fast":
                    foreach(var probe in lab.Probes.Values){probe.Delay=190;probe.Status=204;}
                    target.Delay=20;
                    break;
                case "far":lab.Probes["anytls"].Delay=135;lab.Probes["reality"].Delay=4;break;
                default:return null;
            }
            return Data(new{count=lab.Checks(label)});
        }
        if(fields is ["health",var keyName]&&lab.Available.Contains(keyName))return Data(new{count=lab.Checks(keyName)});
        return null;
    }
    async Task Serve(TcpClient socket,CancellationToken ct)
    {
        using var stream=socket.GetStream();
        var buffer=new byte[8192];
        int size=0;
        while(size<buffer.Length)
        {
            int read=await stream.ReadAsync(buffer.AsMemory(size),ct);
            if(read==0)return;
            size+=read;
            if(buffer.AsSpan(0,size).IndexOf("\r\n\r\n"u8)>=0)break;
        }
        string header=Encoding.ASCII.GetString(buffer,0,size);
        Match first=Regex.Match(header,@"\AGET /([0-9a-f]{48})/([a-z0-9/-]{1,160}) HTTP/1\.[01]\r\n");
        Match host=Regex.Match(header,@"\r\nHost: 127\.0\.0\.1:([0-9]{4,5})\r\n",RegexOptions.IgnoreCase);
        byte[]? body=null;
        if(size<buffer.Length&&first.Success&&host.Success&&first.Groups[1].Value==secret&&
            int.TryParse(host.Groups[1].Value,out var reverse)&&reverse is >1024 and <=65535)
            body=await Query(first.Groups[2].Value,reverse,ct);
        else if(header.Contains("/"+secret+"/",StringComparison.Ordinal))extra++;
        string status=body==null?"403 Forbidden":"200 OK";
        body??=[];
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nConnection: close\r\nCache-Control: no-store\r\nContent-Length: {body.Length}\r\n\r\n"),ct);
        await stream.WriteAsync(body,ct);
    }
    async Task Listen(TcpListener server,CancellationToken ct)
    {
        while(!ct.IsCancellationRequested)
        {
            using var socket=await server.AcceptTcpClientAsync(ct);
            using var active=CancellationTokenSource.CreateLinkedTokenSource(ct);
            active.CancelAfter(TimeSpan.FromSeconds(8));
            try{await Serve(socket,active.Token);}
            catch(Exception ex) when(ex is IOException or OperationCanceledException or SocketException){extra++;}
        }
    }
    internal static async Task<int> Run(Vault vault,string peer)
    {
        if(!Console.IsInputRedirected||!Console.IsOutputRedirected)return 2;
        using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(75));
        await using var lab=new ProfileLab();
        await lab.Start(new EngineStore(vault),peer,stop.Token);
        if(lab.Available.Count!=14){Console.WriteLine("missing-receiver");return 2;}
        using var datagrams=new UdpClient(AddressFamily.InterNetwork);
        datagrams.Client.ExclusiveAddressUse=true;
        datagrams.Client.Bind(new IPEndPoint(IPAddress.Loopback,lab.Direct.Port));
        var host=new AndroidProfilePeer(lab,datagrams);
        using var listener=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
        listener.Start();
        // Only the private pipe to the owner gets the short-lived challenge.
        Console.WriteLine(JsonSerializer.Serialize(new{port=((IPEndPoint)listener.LocalEndpoint).Port,
            direct=lab.Direct.Port,challenge=host.secret}));
        var accept=host.Listen(listener,stop.Token);
        var shutdown=Console.In.ReadLineAsync(stop.Token).AsTask();
        if(await Task.WhenAny(shutdown,accept)==accept)await accept;
        stop.Cancel();
        try{await accept;}catch(OperationCanceledException){}
        Console.WriteLine(JsonSerializer.Serialize(host.Status()));
        return 0;
    }
}
