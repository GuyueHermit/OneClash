using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    // Only previously registered, randomized questions below .invalid have an
    // answer. No forwarding, hosts file, system resolver, TUN or public target.
    sealed class DnsAuthority : IAsyncDisposable
    {
        readonly UdpClient server=LocalUdp(IPAddress.Loopback,0);
        readonly CancellationTokenSource stop=new();
        readonly Task worker;
        readonly ConcurrentDictionary<string,DnsInput> requests=new(StringComparer.OrdinalIgnoreCase);
        int unexpected;
        public int Unexpected=>Volatile.Read(ref unexpected);
        public int TotalRequests=>requests.Values.Sum(x=>Volatile.Read(ref x.Asked));
        public int TotalReplies=>requests.Values.Sum(x=>Volatile.Read(ref x.Replies));
        public string Address=>server.Client.LocalEndPoint!.ToString()!;
        public DnsAuthority()=>worker=Receive();
        public void Register(DnsInput input)
        {
            if(!requests.TryAdd(input.Host,input))throw new InvalidDataException();
        }
        async Task Receive()
        {
            var ct=stop.Token;
            try
            {
                while(true)
                {
                    var p=await server.ReceiveAsync(ct);
                    var b=p.Buffer;
                    if(!IPAddress.IsLoopback(p.RemoteEndPoint.Address)||b.Length<17||
                        b[4]!=0||b[5]!=1||(b[2]&0xf8)!=0){Interlocked.Increment(ref unexpected);continue;}
                    var labels=new List<string>();
                    int at=12;
                    while(at<b.Length&&b[at] is >0 and <64&&at+b[at]<b.Length)
                    {
                        int n=b[at++];labels.Add(Encoding.ASCII.GetString(b,at,n));at+=n;
                    }
                    if(at+5>b.Length||b[at]!=0||b[at+1]!=0||b[at+3]!=0||b[at+4]!=1||
                        !requests.TryGetValue(string.Join('.',labels),out var input)||input.Type!=b[at+2])
                    {Interlocked.Increment(ref unexpected);continue;}
                    Interlocked.Increment(ref input.Asked);
                    if(input.Silent)continue;
                    byte[] answer=b[..(at+5)];
                    answer[2]=0x81;answer[3]=(byte)(0x80|input.Rcode);Array.Clear(answer,6,6);
                    if(input.Data.Length!=0)
                    {
                        answer[7]=1;
                        answer=[..answer,0xc0,12,0,input.Type,0,1,0,0,0,60,0,(byte)input.Data.Length,..input.Data];
                    }
                    Interlocked.Increment(ref input.Replies);
                    await server.SendAsync(answer,p.RemoteEndPoint,ct);
                }
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        }
        public async ValueTask DisposeAsync()
        {
            stop.Cancel();
            try{await worker;}finally{server.Dispose();stop.Dispose();}
        }
    }

    sealed class DnsInput(string kind,byte type,string path)
    {
        public readonly string Kind=kind;
        public readonly byte Type=type;
        public readonly string Host="oc-"+Guid.NewGuid().ToString("N")+"."+path+".oneclash.invalid";
        public int Asked,Replies;
        public volatile bool Silent;
        public readonly int Rcode=kind switch{"nxdomain"=>3,"servfail"=>2,_=>0};
        // Priority one and root target, no optional parameters for SVCB / HTTPS.
        public readonly byte[] Data=(kind,type) switch
        {
            ("a" or "dual",1)=>[192,0,2,20],
            ("aaaa" or "dual",28)=>IPAddress.Parse("2001:db8::20").GetAddressBytes(),
            ("svc",64 or 65)=>[0,1,0],
            _=>[]
        };
        public byte[] Question()
        {
            var b=new List<byte>{(byte)Random.Shared.Next(256),(byte)Random.Shared.Next(256),1,0,0,1,0,0,0,0,0,0};
            foreach(var s in Host.Split('.')){b.Add((byte)s.Length);b.AddRange(Encoding.ASCII.GetBytes(s));}
            return [..b,0,0,Type,0,1];
        }
    }

    sealed record DnsCell(string Tag,string Path,bool Dual,string Transport,int Type)
    {
        public string Key=>$"{Tag}/{Path}/{(Dual?"dual":"v4")}/{Transport}/{Type}";
    }
    static readonly int[] RecoveryWaits=[0,0,100,1000];
    sealed record DnsStep(int Upstream,int EarlierReplies,int Replies,int Status,double Ms,bool Passed);
    sealed record DnsDrop(int Trial,int RequestedMs,double ActualMs,DnsStep Offline,DnsStep Same,DnsStep Fresh);
    sealed record DnsResult(string Case,int Warmup,int Hot,int Cold,int Upstream,int Wrong,int Censored,
        double P50,double P95,double P99,double Max,int Slow,int Eleven,int Outages,int Recovered,DnsDrop[] Recovery,
        Dictionary<string,int> Responses,bool Passed);

    static byte[] ReadSingleData(byte[] b,byte[] query,int type)
    {
        // For this experiment the entire answer must be the one requested
        // record, with no CNAME, additional data, or substitution of the owner.
        if(b[6]!=0||b[7]>1||b[8]!=0||b[9]!=0||b[10]!=0||b[11]!=0)throw new InvalidDataException();
        if(b[7]==0)return [];
        int p=query.Length;
        if(b.AsSpan(p).StartsWith(new byte[]{0xc0,12}))p+=2;
        else if(b.AsSpan(p).StartsWith(query.AsSpan(12,query.Length-16)))p+=query.Length-16;
        else throw new InvalidDataException();
        if(p+10>b.Length||BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(p))!=type||
           BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(p+2))!=1||
           BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(p+8))!=b.Length-p-10)throw new InvalidDataException();
        return b[(p+10)..];
    }

    static (int Code,bool Passed) AssessDns(DnsCell cell,bool source6,DnsInput input,bool warm,int asked,
        int status,int count,byte[] data,byte[]? previous,bool same=false,int earlier=0,int replies=0)
    {
        bool fake=cell.Path=="pool",suppressed=fake||cell.Type==28&&!cell.Dual;
        bool generate=fake&&(cell.Type==1||cell.Type==28&&cell.Dual&&source6);
        int code=generate?0:suppressed?9501:input.Silent?9002:
            input.Rcode!=0?9000+input.Rcode:input.Data.Length==0?9501:0;
        bool value=generate?data.Length==(cell.Type==1?4:16)&&(cell.Type==1?
            IPNetwork.Parse("198.18.0.0/16"):IPNetwork.Parse("fdfe:dcba:9876::/64")).Contains(new IPAddress(data)):
            code==0?data.AsSpan().SequenceEqual(input.Data):data.Length==0;
        // The resolver may retry in the background after its first timeout.
        // Require a real reply for this name, including during the pause. A
        // silent phase always starts with a fresh name and never has replies.
        bool observed=suppressed?asked==0&&earlier==0&&replies==0:
            input.Silent?asked>0&&earlier==0&&replies==0:
            (asked>0||warm||same)&&(earlier+replies)>0;
        return (code,input.Type==cell.Type&&observed&&status==code&&count==(code==0?1:0)&&value&&
            (!warm||previous!=null&&data.AsSpan().SequenceEqual(previous)));
    }

    static void CheckDnsMatrix()
    {
        var route=new DnsCell("test","pass",true,"UDP",1);
        var pool=route with{Path="pool"};
        var a=new DnsInput("a",1,"pass");
        var aaaa=new DnsInput("aaaa",28,"pass");
        var nx=new DnsInput("nxdomain",1,"pass");
        var svc=new DnsInput("svc",65,"pass");
        bool Check(DnsCell cell,DnsInput input,int n,int status,int count,byte[] body,byte[]? prior=null)=>
            AssessDns(cell,true,input,prior!=null,n,status,count,body,prior,earlier:prior!=null?1:0,
                replies:cell.Path=="pool"?0:n).Passed;
        Expect(AssessDns(route,true,a,false,0,0,1,a.Data,null,true,1,0).Passed&&
            !AssessDns(route,true,a,false,0,0,1,a.Data,null,true,0,0).Passed&&
            !AssessDns(route,true,a,false,0,9002,0,[],null,true,1,0).Passed,
            "A recovered name needs its own receipt and the correct answer");
        Expect(Check(route,a,1,0,1,a.Data)&&Check(route,a,0,0,1,a.Data,a.Data),"Cold and cached control answers");
        Expect(!Check(route,a,0,0,1,a.Data)&&!Check(route,a,1,0,1,[192,0,2,21]),"Require upstream receipt and address");
        Expect(!Check(route,nx,1,9501,0,[])&&!Check(route,nx,1,9002,0,[])&&Check(route,nx,1,9003,0,[]),"Never collapse negative answers");
        Expect(!Check(route,nx,1,9003,0,a.Data)&&!Check(route,a,1,1460,0,[]),"Reject contradictory data and timeouts");
        Expect(Check(pool,a,0,0,1,[198,18,0,3])&&!Check(pool,a,1,0,1,[198,18,0,3])&&!Check(pool,a,0,0,1,a.Data),
            "Pool answers check both the range and the absence of upstream queries");
        Expect(!Check(pool,a,0,0,1,[198,18,0,3],[198,18,0,4]),"Warm address changed");
        Expect(!Check(route,aaaa,1,0,1,aaaa.Data)&&Check(route with{Type=28,Dual=false},aaaa,0,9501,0,[]),
            "Correct address family and explicit IPv4 mode");
        Expect(!Check(route with{Type=65},svc,1,0,1,[0,0,0])&&Check(route with{Type=65},svc,1,0,1,svc.Data),
            "Validate HTTPS answer data, not just type and count");
    }

    static readonly string[] DnsKinds=["a","aaaa","dual","nodata","nxdomain","servfail","svc"];
    static readonly JsonSerializerOptions PointFormat=new(MihomoEvidence.Format){WriteIndented=false};
    sealed record DnsPoint(string Key,string Id,string NameId,string Phase,int Trial,string Kind,int Asked,
        int Earlier,int Replies,double Ms,int Code,int Status,int Count,string Answer,bool Ok,double Pause);
    sealed record DnsImage(string Tag,string Sha256,string Digest);
    sealed record DnsPlan(MihomoEvidence.Build Build,bool V4,bool V6,bool Source6,DnsImage[] Images,
        string[] Cells,int Warmup,int Hot,int Cold,int TimeoutMs,int[] RecoveryWaitsMs,int P99BelowMs);
    sealed record DnsProcess(string Tag,bool Dual,string Mode,int Id,string Digest,int Unexpected,
        int TotalRequests,int TotalReplies,bool Released,string? Error);
    sealed record DnsReport(MihomoEvidence.Build Build,string Binding,int Code,bool V4,bool V6,bool Source6,
        string Samples,string Scope,int Required,List<DnsProcess> Events,List<DnsResult> Rows);
    static DnsCell[] DnsCases()=>
        (from k in OrderedKits() from dual in new[]{false,true} from path in new[]{"redir","pass","pool"}
         from wire in new[]{"UDP","TCP"} from type in new[]{1,28,64,65}
         select new DnsCell(k.Release.Tag,path,dual,wire,type)).ToArray();
    static DnsPlan DnsSchedule(MihomoEvidence.Build build,bool v4,bool v6,bool source6)=>
        new(build,v4,v6,source6,OrderedKits().Select(k=>new DnsImage(k.Release.Tag,k.Release.Sha256,k.Digest)).ToArray(),
            DnsCases().Select(p=>p.Key).ToArray(),35,35,1000,20000,RecoveryWaits,50);

    static async Task<DnsResult> ExerciseDns(DnsCell cell,DnsAuthority upstream,int port,bool source6,
        StreamWriter raw,CancellationToken ct)
    {
        bool tcp=cell.Transport=="TCP";
        byte type=(byte)cell.Type;
        using var batch=new DnsBatch(port);
        int censored=0;
        var points=new List<DnsPoint>();
        byte[]? previous=null;
        async Task Ask(DnsInput sample,string phase,int trial=0,double pause=0)
        {
            bool warm=phase=="hot";
            if(!warm&&phase!="same")upstream.Register(sample);
            var q=sample.Question();
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(20000);
            var token=limit.Token;
            var before=Volatile.Read(ref sample.Asked);
            var earlier=Volatile.Read(ref sample.Replies);
            int status=-1,count=0;
            byte[] data=[];
            double ms;
            var sw=Stopwatch.StartNew();
            try
            {
                byte[] response;
                if(tcp)response=await batch.Exchange(q,token);
                else
                {
                    using var udp=LocalUdp(IPAddress.Loopback,0);
                    udp.Connect(IPAddress.Loopback,port);
                    await udp.SendAsync(q,token);
                    response=(await udp.ReceiveAsync(token)).Buffer;
                }
                (status,count)=DnsProbe.Parse(response,q,type);
                data=ReadSingleData(response,q,type);
            }
            catch(OperationCanceledException) when(!ct.IsCancellationRequested){status=1460;censored++;}
            catch(InvalidDataException){status=-2;}
            catch(SocketException e){status=e.NativeErrorCode;}
            catch(IOException){status=-3;}
            ms=Math.Round(sw.Elapsed.TotalMilliseconds,3);
            int asked=Volatile.Read(ref sample.Asked)-before;
            int replies=Volatile.Read(ref sample.Replies)-earlier;
            var (code,ok)=AssessDns(cell,source6,sample,warm,asked,status,count,data,previous,
                phase=="same",earlier,replies);
            previous=data;
            var point=new DnsPoint(cell.Key,MihomoEvidence.Ticket(),sample.Host[3..35],phase,trial,sample.Kind,
                asked,earlier,replies,ms,code,status,count,ok||data.AsSpan().SequenceEqual(sample.Data)?
                    Convert.ToHexStringLower(data):"invalid",ok,pause);
            raw.WriteLine(JsonSerializer.Serialize(point,PointFormat));
            points.Add(point);
        }
        for(int round=0;round<5;round++)
        foreach(string kind in DnsKinds)
        {
            var input=new DnsInput(kind,type,cell.Path);
            await Ask(input,"warmup");
            await Ask(input,"hot");
        }
        for(int round=0;round<1000&&censored<2;round++)
            await Ask(new(DnsKinds[round%DnsKinds.Length],type,cell.Path),"cold");
        bool blackhole=cell.Path=="redir"&&(type==1||type==28&&cell.Dual);
        int trial=0;
        if(blackhole)
        foreach(int wait in RecoveryWaits)
        {
            trial++;
            var interrupted=new DnsInput("dual",type,cell.Path){Silent=true};
            await Ask(interrupted,"outage",trial);
            interrupted.Silent=false;
            var elapsed=Stopwatch.StartNew();
            if(wait>0)await Task.Delay(wait,ct);
            double actual=Math.Round(elapsed.Elapsed.TotalMilliseconds,3);
            await Ask(interrupted,"same",trial,actual);
            await Ask(new("dual",type,cell.Path),"fresh",trial);
        }
        using var stream=points.GetEnumerator();
        return SummarizeDns(cell,source6,stream,[],[]);
    }

    static DnsResult SummarizeDns(DnsCell cell,bool source6,IEnumerator<DnsPoint> stream,
        HashSet<string> ids,HashSet<string> names)
    {
        var durations=new List<double>();
        var hist=new Dictionary<string,int>();
        int warmup=0,hot=0,wrong=0,censored=0,questions=0,outages=0,recovered=0;
        byte[]? previous=null;
        string? priorName=null;
        int priorReplies=0;
        var drops=new List<DnsDrop>();
        double pause=0;
        DnsStep Take(string kind,string phase,int trial=0)
        {
            if(!stream.MoveNext())throw new EndOfStreamException();
            var p=stream.Current;
            bool warm=phase=="hot",same=phase=="same";
            if(p.Key!=cell.Key||p.Phase!=phase||p.Trial!=trial||p.Kind!=kind||
                !MihomoEvidence.Digest(p.Id,32)||!ids.Add(p.Id)||!MihomoEvidence.Digest(p.NameId,32)||
                (warm||same?p.NameId!=priorName||p.Earlier<priorReplies:!names.Add(p.NameId)||p.Earlier!=0)||
                p.Asked is <0 or >10000||p.Replies is <0 or >10000||p.Earlier is <0 or >10000||
                p.Count is <0 or >65535||!double.IsFinite(p.Ms)||p.Ms is <0 or >480000||
                !double.IsFinite(p.Pause)||p.Pause>480000||
                (same?p.Pause<RecoveryWaits[trial-1]-2||p.Pause<0:p.Pause!=0))
                throw new InvalidDataException("DNS sequence");
            var input=new DnsInput(kind,(byte)cell.Type,cell.Path){Silent=phase=="outage"};
            byte[] data=p.Answer=="invalid"?[]:Convert.FromHexString(p.Answer);
            var (code,ok)=AssessDns(cell,source6,input,warm,p.Asked,p.Status,p.Count,data,previous,
                same,p.Earlier,p.Replies);
            if(p.Answer=="invalid")ok=false;
            if(code!=p.Code||ok!=p.Ok)throw new InvalidDataException("DNS verdict");
            priorName=p.NameId;priorReplies=p.Replies+p.Earlier;
            previous=data;
            if(!ok)wrong++;
            if(p.Status==1460)censored++;
            questions+=p.Asked;
            if(phase=="cold")durations.Add(p.Ms);
            if(phase=="warmup")warmup++;
            if(warm)hot++;
            if(phase=="outage"&&ok)outages++;
            if((same||phase=="fresh")&&ok)recovered++;
            if(same)pause=p.Pause;
            string group=kind+"/"+p.Status;
            hist[group]=hist.GetValueOrDefault(group)+1;
            return new(p.Asked,p.Earlier,p.Replies,p.Status,p.Ms,ok);
        }
        for(int round=0;round<5;round++)
        foreach(string kind in DnsKinds){Take(kind,"warmup");Take(kind,"hot");}
        for(int round=0;round<1000&&censored<2;round++)Take(DnsKinds[round%DnsKinds.Length],"cold");
        bool blackhole=cell.Path=="redir"&&(cell.Type==1||cell.Type==28&&cell.Dual);
        if(blackhole)
        foreach(int wait in RecoveryWaits)
        {
            int trial=drops.Count+1;
            var offline=Take("dual","outage",trial);
            var same=Take("dual","same",trial);
            var fresh=Take("dual","fresh",trial);
            drops.Add(new(trial,wait,pause,offline,same,fresh));
        }
        durations.Sort();
        double P(int p)=>durations.Count==0?-1:durations[(int)Math.Ceiling(durations.Count*p/100.0)-1];
        int eleven=durations.Count(d=>d is >=11000 and <13000);
        bool pass=warmup==35&&hot==35&&durations.Count==1000&&wrong==0&&censored==0&&
            P(99)<50&&eleven==0&&(!blackhole||outages==RecoveryWaits.Length&&recovered==2*outages);
        return new(cell.Key,warmup,hot,durations.Count,questions,wrong,censored,P(50),P(95),P(99),P(100),
            durations.Count(d=>d>=1000),eleven,outages,recovered,drops.ToArray(),hist,pass);
    }

    static async Task<int> ObserveDnsMatrix(Vault vault,string cache,string output)
    {
        if(WindowsIntegration.IsAdministrator)return 2;
        if(ReplayReleases().Any(r=>!File.Exists(Path.Combine(cache,r.Id+"-"+r.Tag,r.Asset))))return 2;
        var build=MihomoEvidence.Current("dns-matrix","loopback");
        var kits=ReplayReleases().OrderBy(r=>r.Tag).ToArray();
        if(kits.Length!=2||kits[0].Tag==kits[1].Tag)return 2;
        var plan=DnsCases();
        var target=Path.GetFullPath(output);
        if(Directory.Exists(target)&&Directory.EnumerateFileSystemEntries(target).Any())return 2;
        var network=AddressPolicy.Inspect();
        var planBytes=MihomoEvidence.Serialize(DnsSchedule(build,network.V4,network.V6,network.Source6));
        string binding=MihomoEvidence.Hash(planBytes);
        Console.WriteLine($"DNS plan {binding}");
        MihomoEvidence.Save(Path.Combine(target,"dns-plan.json"),planBytes);
        var events=new List<DnsProcess>();
        var rows=new List<DnsResult>();
        var store=new EngineStore(vault);
        bool bad=false,incomplete=false;
        string samples=Path.Combine(target,"dns-samples.jsonl.gz");
        using(var gz=new GZipStream(new FileStream(samples,FileMode.CreateNew,FileAccess.Write,FileShare.None),CompressionLevel.Fastest))
        using(var raw=new StreamWriter(gz,new UTF8Encoding(false)))
        foreach(var release in kits)
        foreach(bool dual in new[]{false,true})
        foreach(bool fake in new[]{false,true})
        {
            string tag=release.Tag,mode=fake?"fake-ip":"redir-host";
            try
            {
                using var duration=new CancellationTokenSource(TimeSpan.FromMinutes(8));
                var ct=duration.Token;
                string zip=Path.Combine(cache,release.Id+"-"+tag,release.Asset);
                var package=await Replay(store,release,zip,ct);
                using var held=await store.Lock(package,ct);
                string dir=Directory.CreateDirectory(Path.Combine(vault.Root,Guid.NewGuid().ToString("N"))).FullName;
                await using var authority=new DnsAuthority();
                int port=WindowsIntegration.FreePort(),api=WindowsIntegration.FreePort(false,port);
                string secret=Guid.NewGuid().ToString("N");
                using var job=new ChildJob();
                using var process=PacketProcess(held.Exe,dir,false);
                process.Start();
                try
                {
                    job.Assign(process);process.BeginOutputReadLine();process.BeginErrorReadLine();
                    string enable=dual?"true":"false";
                    await process.StandardInput.WriteAsync($$"""
                        ipv6: {{enable}}
                        mode: rule
                        allow-lan: false
                        tun: {enable: false}
                        mixed-port: 0
                        external-controller: 127.0.0.1:{{api}}
                        secret: '{{secret}}'
                        dns:
                          enable: true
                          listen: 127.0.0.1:{{port}}
                          ipv6: {{enable}}
                          nameserver: ['{{authority.Address}}']
                          default-nameserver: [127.0.0.1]
                          enhanced-mode: {{mode}}
                          fake-ip-range: 198.18.0.1/16
                          fake-ip-range6: "{{AddressPlan.DefaultPool}}"
                          fake-ip-filter: ['+.pass.oneclash.invalid']
                          use-hosts: false
                          use-system-hosts: false
                        rules: ['MATCH,REJECT']
                        """);
                    process.StandardInput.Close();
                    bool Owner()=>!process.HasExited&&WindowsIntegration.OwnsMixedPort(port,process.Id)&&
                        WindowsIntegration.OwnsPort(api,process.Id);
                    for(int i=0;!Owner();i++)
                    {
                        if(i>160||process.HasExited)throw new InvalidOperationException();
                        await Task.Delay(50,ct);
                    }
                    using var http=new HttpClient(new SocketsHttpHandler{UseProxy=false,UseCookies=false,AllowAutoRedirect=false})
                        {BaseAddress=new($"http://127.0.0.1:{api}/"),Timeout=TimeSpan.FromSeconds(4),MaxResponseContentBufferSize=1048576};
                    http.DefaultRequestHeaders.Authorization=new("Bearer",secret);
                    var version=await http.GetFromJsonAsync<JsonElement>("version",ct);
                    var config=await http.GetFromJsonAsync<JsonElement>("configs",ct);
                    if(version.Str("version")!=tag||config.GetProperty("ipv6").GetBoolean()!=dual||
                        config.GetProperty("mixed-port").GetInt32()!=0||!Owner())throw new InvalidDataException();
                    foreach(var cell in plan.Where(c=>c.Tag==tag&&c.Dual==dual&&fake==(c.Path!="redir")))
                    {
                        if(!Owner())throw new InvalidDataException();
                        var row=await ExerciseDns(cell,authority,port,network.Source6,raw,ct);
                        rows.Add(row);
                        bad|=!row.Passed;
                        Console.WriteLine($"{row.Case} cold={row.Cold} wrong={row.Wrong} p99={row.P99} ms");
                        if(!Owner())throw new InvalidDataException();
                    }
                    bad|=authority.Unexpected!=0;
                }
                finally
                {
                    if(!process.HasExited)process.Kill();
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                }
                bool released=WindowsIntegration.PortAvailable(port)&&WindowsIntegration.PortAvailable(api);
                incomplete|=!released;
                events.Add(new(tag,dual,mode,process.Id,package.Digest,authority.Unexpected,
                    authority.TotalRequests,authority.TotalReplies,released,null));
            }
            catch(Exception e) when(e is not OutOfMemoryException)
            {
                bad|=e is not (FileNotFoundException or DirectoryNotFoundException);
                incomplete=true;
                events.Add(new(tag,dual,mode,0,OrderedKits().Single(k=>k.Release.Tag==tag).Digest,0,0,0,false,e.GetType().Name));
                Console.WriteLine($"{tag} dual={dual} fake={fake} {e.GetType().Name}");
            }
        }
        if(plan.Length!=96||plan.Select(c=>c.Key).Distinct().Count()!=96||
            !plan.Select(c=>c.Key).SequenceEqual(rows.Select(r=>r.Case))||events.Count!=8)incomplete=true;
        int code=bad?1:incomplete?2:0;
        var summary=new DnsReport(build,binding,code,network.V4,network.V6,network.Source6,
            MihomoEvidence.FileHash(samples),"loopback only",plan.Length,events,rows);
        MihomoEvidence.Save(Path.Combine(target,"dns-result.json"),MihomoEvidence.Serialize(summary));
        MihomoEvidence.Save(Path.Combine(target,"dns-result.md"),DnsMarkdown(summary));
        Console.WriteLine($"DNS loopback code={code} groups={rows.Count}/{plan.Length} failed={rows.Count(r=>!r.Passed)}");
        return code;
    }

    static byte[] DnsMarkdown(DnsReport summary)
    {
        var md=new StringBuilder("# OneClash · 回环 DNS 观测\n\n");
        md.AppendLine($"仅本机回环。未接管 TUN 或系统 DNS。退出 {summary.Code}，已记录 {summary.Rows.Count}/{summary.Required} 组。");
        md.AppendLine().AppendLine($"代码 `{summary.Build.Commit}`，平台 {summary.Build.Platform} {summary.Build.Abi}，可用 IPv6 源地址 {(summary.Source6?"有":"无")}。");
        md.AppendLine().AppendLine($"计划 `{summary.Binding}`，原始样本 `{summary.Samples}`。");
        md.AppendLine().AppendLine("|内核|IPv6 配置|模式|进程|上游问 / 答|意外查询|端口释放|异常|")
            .AppendLine("|---|---|---|---:|---:|---:|---|---|");
        foreach(var e in summary.Events)
            md.AppendLine($"|{e.Tag}|{(e.Dual?"开":"关")}|{e.Mode}|{e.Id}|{e.TotalRequests} / {e.TotalReplies}|{e.Unexpected}|{(e.Released?"是":"否")}|{e.Error??"无"}|");
        md.AppendLine().AppendLine("|组别|预热|热|冷|客户端等待时上游问次|不符|截尾|P50 ms|P95 ms|P99 ms|最大 ms|11–13 秒|断流|恢复|判定|")
          .AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|");
        foreach(var r in summary.Rows)
            md.AppendLine($"|{r.Case}|{r.Warmup}|{r.Hot}|{r.Cold}|{r.Upstream}|{r.Wrong}|{r.Censored}|{r.P50}|{r.P95}|{r.P99}|{r.Max}|{r.Eleven}|{r.Outages}|{r.Recovered}|{(r.Passed?"通过":"失败")}|");
        md.AppendLine().AppendLine("以下是受控上游静默试验。恢复后先问同一名字，再问新名字。各格依次为本次上游问次、重查前答次、本次答次、状态码和耗时（毫秒）。")
            .AppendLine().AppendLine("|组别|次数|计划 / 实际间隔 ms|断流|原名|新名|")
            .AppendLine("|---|---:|---:|---|---|---|");
        static string Step(DnsStep s)=>$"{s.Upstream} / {s.EarlierReplies} / {s.Replies} / {s.Status} / {s.Ms}"+(s.Passed?"":" ×");
        foreach(var r in summary.Rows)
        foreach(var d in r.Recovery)
            md.AppendLine($"|{r.Case}|{d.Trial}|{d.RequestedMs} / {d.ActualMs}|{Step(d.Offline)}|{Step(d.Same)}|{Step(d.Fresh)}|");
        return Encoding.UTF8.GetBytes(md.ToString().ReplaceLineEndings("\n"));
    }

    static IEnumerable<DnsPoint> ReadDnsPoints(byte[] bytes)
    {
        using var gz=new GZipStream(new MemoryStream(bytes),CompressionMode.Decompress);
        using var input=new MemoryStream();
        byte[] buffer=new byte[32768];
        int n;
        while((n=gz.Read(buffer))>0)
        {
            if(input.Length+n>64*1024*1024)throw new InvalidDataException();
            input.Write(buffer,0,n);
        }
        input.Position=0;
        using var reader=new StreamReader(input,new UTF8Encoding(false,true),false);
        int count=0;
        while(reader.ReadLine() is {} line)
        {
            if(line.Length>1024||++count>102864)throw new InvalidDataException();
            yield return JsonSerializer.Deserialize<DnsPoint>(line,PointFormat)??throw new InvalidDataException();
        }
    }

    static int VerifyDns(string source,string binding,string output)
    {
        int code;
        bool bad=false;
        string message;
        try
        {
            var path=Path.GetFullPath(source);
            var plan=MihomoEvidence.Read<DnsPlan>(Path.Combine(path,"dns-plan.json"));
            var build=plan.Build;
            var local=MihomoEvidence.Current("dns-matrix","loopback");
            var expected=DnsSchedule(build,plan.V4,plan.V6,plan.Source6);
            if(!MihomoEvidence.Digest(binding)||!MihomoEvidence.Digest(build.Run,32)||
                build.Started<1||build.Started>local.Started+300||build!=local with{Run=build.Run,Started=build.Started}||
                binding!=MihomoEvidence.Hash(MihomoEvidence.Serialize(expected))||
                binding!=MihomoEvidence.Hash(MihomoEvidence.ReadBytes(Path.Combine(path,"dns-plan.json"))))
                throw new InvalidDataException("DNS plan");
            var report=MihomoEvidence.Read<DnsReport>(Path.Combine(path,"dns-result.json"));
            if(report.Build!=build||report.Binding!=binding||!MihomoEvidence.Digest(report.Samples)||
                report.Scope!="loopback only"||report.Required!=96||report.V4!=plan.V4||
                report.V6!=plan.V6||report.Source6!=plan.Source6||report.Code is <0 or >2)
                throw new InvalidDataException("DNS identity");
            // A missing file cannot clear an already observed failure.
            bad=report.Code==1;
            var data=MihomoEvidence.ReadBytes(Path.Combine(path,"dns-samples.jsonl.gz"));
            if(report.Samples!=MihomoEvidence.Hash(data))throw new InvalidDataException("DNS sample digest");
            using var stream=ReadDnsPoints(data).GetEnumerator();
            var ids=new HashSet<string>();
            var names=new HashSet<string>();
            var rows=new List<DnsResult>();
            bool incomplete=false;
            bool failed=false;
            int at=0;
            foreach(var image in expected.Images)
            foreach(bool dual in new[]{false,true})
            foreach(bool fake in new[]{false,true})
            {
                if(at>=report.Events.Count)throw new EndOfStreamException();
                var e=report.Events[at++];
                if(e.Tag!=image.Tag||e.Dual!=dual||e.Mode!=(fake?"fake-ip":"redir-host")||
                    !image.Digest.Equals(e.Digest,StringComparison.OrdinalIgnoreCase)||e.Unexpected<0||
                    e.TotalRequests<0||e.TotalReplies<0||e.TotalReplies>e.TotalRequests)
                    throw new InvalidDataException("DNS process");
                if(e.Error!=null){failed|=e.Error is not ("FileNotFoundException" or "DirectoryNotFoundException");incomplete=true;continue;}
                if(e.Id<1)throw new InvalidDataException("DNS PID");
                failed|=e.Unexpected!=0;
                incomplete|=!e.Released;
                int asked=0;
                foreach(var cell in DnsCases().Where(c=>c.Tag==e.Tag&&c.Dual==dual&&fake==(c.Path!="redir")))
                {
                    var row=SummarizeDns(cell,plan.Source6,stream,ids,names);
                    failed|=!row.Passed;
                    bad|=failed;
                    asked+=row.Upstream;
                    rows.Add(row);
                }
                if(asked>e.TotalRequests)throw new InvalidDataException("DNS questions");
            }
            code=failed?1:incomplete?2:0;
            if(at!=8||at!=report.Events.Count||stream.MoveNext()||report.Code!=code||
                !MihomoEvidence.Serialize(rows).SequenceEqual(MihomoEvidence.Serialize(report.Rows))||
                !DnsMarkdown(report).SequenceEqual(MihomoEvidence.ReadBytes(Path.Combine(path,"dns-result.md"))))
                throw new InvalidDataException("DNS observations");
            message=$"已从 {ids.Count} 条样本核对 {rows.Count}/96 组，{rows.Count(r=>!r.Passed)} 组未通过。";
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            code=!bad&&ex is (FileNotFoundException or DirectoryNotFoundException or EndOfStreamException)?2:1;
            message=code==2?"原始样本不完整。":"计划、原始样本或报告核验失败。";
        }
        MihomoEvidence.Save(Path.Combine(output,"verify.json"),MihomoEvidence.Serialize(new{code,message,
            plan=MihomoEvidence.Digest(binding)?binding:"invalid"}));
        MihomoEvidence.Save(Path.Combine(output,"verify.md"),Encoding.UTF8.GetBytes($"# 回环 DNS 复核\n\n退出 {code}。{message}\n"));
        Console.WriteLine(message);
        return code;
    }
}
