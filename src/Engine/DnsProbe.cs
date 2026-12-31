using System.Buffers.Binary;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace OneClash.Engine;

internal sealed record DnsTarget(string Id,int Index,string Local,string Server)
{
    internal bool Conflicts(HashSet<IPAddress> peers)=>peers.Contains(IPAddress.Parse(Local))||peers.Contains(IPAddress.Parse(Server));
    [DllImport("iphlpapi.dll")]
    static extern int GetBestInterface(uint destination,out int index);

    internal static DnsTarget? Find(JsonElement tun=default)
    {
        var all=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up).ToArray();
        var links=all.Where(n=>TunHealth.Candidate(n.Name)).ToArray();
        if(links.Length!=1)return null;
        var link=links[0];
        var props=link.GetIPProperties();
        var local=props.UnicastAddresses.Where(a=>a.Address.AddressFamily==AddressFamily.InterNetwork).ToArray();
        if(local.Length!=1||props.DnsAddresses.Count!=1)return null;
        var ip=local[0].Address;
        var dns=props.DnsAddresses[0];
        var index=props.GetIPv4Properties()?.Index;
        if(index is null or <=0||dns.AddressFamily!=AddressFamily.InterNetwork||
           GetBestInterface(BitConverter.ToUInt32(dns.GetAddressBytes()),out int route)!=0)return null;
        bool ambiguous=all.Any(n=>n.Id!=link.Id&&(n.GetIPProperties().DnsAddresses.Contains(dns)||
            n.GetIPProperties().UnicastAddresses.Any(a=>a.Address.Equals(ip)||a.Address.Equals(dns))));
        return Match(tun,link.Id,link.Description,index.Value,ip,local[0].PrefixLength,dns,route,ambiguous);
    }
    // sing-tun v0.4.30 generateGUIDByDeviceName uses these raw bytes for Wintun.
    // The device GUID alone proves neither ownership nor current routing.
    internal static readonly Guid AdapterId=new(System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes("wintun"+TunHealth.Device)));
    internal static DnsTarget? Match(JsonElement tun,string adapter,string description,int index,IPAddress ip,int prefix,
        IPAddress dns,int route,bool ambiguous)
    {
        if(ambiguous||!Guid.TryParse(adapter,out var id)||id!=AdapterId||index<=0||route!=index||
           !description.StartsWith("Meta Tunnel",StringComparison.OrdinalIgnoreCase)||
           ip.AddressFamily!=AddressFamily.InterNetwork||dns.AddressFamily!=AddressFamily.InterNetwork||
           dns.Equals(ip)||IPAddress.IsLoopback(dns)||dns.Equals(IPAddress.Any)||
           prefix is <16 or >31||!SamePrefix(dns,ip,prefix))return null;
        if(tun.ValueKind!=JsonValueKind.Undefined&&
            (tun.Get("enable").ValueKind!=JsonValueKind.True||tun.Get("strict-route").ValueKind!=JsonValueKind.True||
             tun.Get("auto-route").ValueKind!=JsonValueKind.True||!TunHealth.Candidate(tun.Str("device"))||
             !tun.Get("inet4-address").Items().Any(a=>a.ToString()==ip+"/"+prefix)))return null;
        return new(adapter,index,ip.ToString(),dns.ToString());
    }
    static bool SamePrefix(IPAddress a,IPAddress b,int length)=>
        (BinaryPrimitives.ReadUInt32BigEndian(a.GetAddressBytes())>>(32-length))==
        (BinaryPrimitives.ReadUInt32BigEndian(b.GetAddressBytes())>>(32-length));
}

internal sealed record DnsSample(string Id,string Path,int Type,double Ms,int Code,int Count,int V4,int V6)
{
    internal string Label=>Code switch{0=>"成功",9501 or 11004=>"NODATA",9003=>"NXDOMAIN",9002=>"SERVFAIL",
        11001=>"未找到主机",11002=>"暂时无法解析",
        1460 or 10060=>"超时",5 or 10013=>"拒绝访问",50=>"请更新服务",170=>"查询繁忙",_=>"错误"};
    public override string ToString()=>$"{Path}  {(Type switch{1=>"A",28=>"AAAA",65=>"HTTPS",64=>"SVCB",_=>"双栈"})}  {Ms:F2} ms  {Label} ({Code}) ×{Count}";
}

internal static class DnsProbe
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Request
    {
        public uint Version;
        public string Name;
        public ushort Type;
        public ulong Options;
        public nint Servers;
        public uint Index;
        public nint Callback,Context;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Result
    {
        public int Version,Status;
        public ulong Options;
        public nint Records,Reserved;
    }
    [DllImport("dnsapi.dll")]
    static extern int DnsQueryEx(ref Request request,ref Result result,nint cancel);
    [DllImport("dnsapi.dll")]
    static extern void DnsRecordListFree(nint records,int kind);
    internal static (int,int) Query(string host,ushort type,int index,bool cacheOnly=false)
    {
        const ulong noWire=0x10,bypassCache=0x08;
        var req=new Request{Version=1,Name=host+".",Type=type,Index=(uint)index,
            Options=cacheOnly?noWire:index==0?0UL:bypassCache};
        var result=new Result{Version=1};
        int code=DnsQueryEx(ref req,ref result,0);
        try
        {
            int count=0;
            for(nint p=result.Records;p!=0;p=Marshal.ReadIntPtr(p))
                if(Marshal.ReadInt16(p,2*IntPtr.Size)==type&&(Marshal.ReadInt32(p,2*IntPtr.Size+4)&3)==1)count++;
            return (code!=0?code:result.Status!=0?result.Status:count==0?9501:0,count);
        }
        finally{if(result.Records!=0)DnsRecordListFree(result.Records,1);}
    }

    static int Word(byte[] b,int offset)=>BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(offset));
    static void SkipName(byte[] b,ref int p)
    {
        while(true)
        {
            int size=b[p++];
            if(size==0)return;
            if((size&192)==192)
            {
                int pointer=((size&63)<<8)|b[p++];
                if(pointer<12||pointer>=p-2)throw new InvalidDataException();
                return;
            }
            if(size>63)throw new InvalidDataException();
            p+=size;
        }
    }
    internal static (int,int) Parse(byte[] b,byte[] question,int type)
    {
        if(question.Length<17||b.Length<question.Length||Word(b,0)!=Word(question,0)||(b[2]&0xfa)!=0x80||Word(b,4)!=1||
            !b.AsSpan(12,question.Length-12).SequenceEqual(question.AsSpan(12)))throw new InvalidDataException();
        int rcode=b[3]&15;
        if(rcode!=0)return (9000+rcode,0);
        int p=question.Length,count=0;
        for(int i=0;i<Word(b,6);i++)
        {
            SkipName(b,ref p);
            if(p>b.Length-10)throw new InvalidDataException();
            int len=Word(b,p+8);
            if(Word(b,p)==type&&Word(b,p+2)==1)
            {
                if(type==1&&len!=4||type==28&&len!=16)throw new InvalidDataException();
                count++;
            }
            p+=10+len;
            if(p>b.Length)throw new InvalidDataException();
        }
        return (count==0?9501:0,count);
    }
    static async Task<(int,int)> Direct(string host,ushort type,DnsTarget target,bool tcp,CancellationToken ct)
    {
        var data=new List<byte>{(byte)Random.Shared.Next(256),(byte)Random.Shared.Next(256),1,0,0,1,0,0,0,0,0,0};
        foreach(string label in host.Split('.')){data.Add((byte)label.Length);data.AddRange(Encoding.ASCII.GetBytes(label));}
        data.AddRange(new byte[]{0,0,(byte)type,0,1});
        var q=data.ToArray();
        using var socket=new Socket(AddressFamily.InterNetwork,tcp?SocketType.Stream:SocketType.Dgram,tcp?ProtocolType.Tcp:ProtocolType.Udp);
        socket.SetSocketOption(SocketOptionLevel.IP,(SocketOptionName)31 /* IP_UNICAST_IF */,IPAddress.HostToNetworkOrder(target.Index));
        socket.Bind(new IPEndPoint(IPAddress.Parse(target.Local),0));
        await socket.ConnectAsync(new IPEndPoint(IPAddress.Parse(target.Server),53),ct);
        if(!tcp)
        {
            await socket.SendAsync(q,SocketFlags.None,ct);
            byte[] buf=new byte[4096];
            int size=await socket.ReceiveAsync(buf,SocketFlags.None,ct);
            return Parse(buf[..size],q,type);
        }
        using var stream=new NetworkStream(socket);
        byte[] prefix=new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(prefix,(ushort)q.Length);
        await stream.WriteAsync(prefix,ct);
        await stream.WriteAsync(q,ct);
        await stream.ReadExactlyAsync(prefix,ct);
        var answer=new byte[Word(prefix,0)];
        await stream.ReadExactlyAsync(answer,ct);
        return Parse(answer,q,type);
    }

    internal static async Task<DnsSample> Measure(string path,ushort type,string zone,DnsTarget? target,CancellationToken token,
        IEngineSession? core=null,int timeout=16000)
    {
        string id=Guid.NewGuid().ToString("N"),name="oc-"+id+"."+zone;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(timeout);
        var ct=limit.Token;
        int code=0,count=0,v4=0,v6=0;
        var watch=Stopwatch.StartNew();
        try
        {
            if(type==0)
            {
                var ips=await Dns.GetHostAddressesAsync(name+".",ct).WaitAsync(ct);
                count=ips.Length;v4=ips.Count(a=>a.AddressFamily==AddressFamily.InterNetwork);v6=count-v4;
            }
            else if(path=="Mihomo")
            {
                (code,count)=core switch
                {
                    TunSession pipe=>await pipe.QueryStatus(name,type==28,ct),
                    CoreSession engine=>await engine.QueryStatus(name,type==28,ct),
                    _=>(50,0)
                };
            }
            else if(path is "UDP" or "TCP")(code,count)=await Direct(name,type,target!,path=="TCP",ct);
            else (code,count)=await Task.Run(()=>Query(name,type,path=="TUN"?target!.Index:0),ct).WaitAsync(ct);
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested){code=1460;}
        catch(SocketException ex){code=ex.NativeErrorCode;}
        catch(UnauthorizedAccessException){code=5;}
        catch(Exception ex) when(ex is not OperationCanceledException){code=-1;}
        return new(id,path,type,watch.Elapsed.TotalMilliseconds,code,count,type==1?count:v4,type==28?count:v6);
    }
    internal static async Task<DnsSample[]> Run(string zone,DnsTarget? target,CancellationToken ct,IEngineSession? core=null)
    {
        var tasks=new List<Task<DnsSample>>{Measure("Windows",0,zone,null,ct)};
        foreach(ushort t in new ushort[]{1,28,64,65})
        {
            tasks.Add(Measure("Windows",t,zone,null,ct));
            if(target!=null)foreach(var path in new[]{"TUN","UDP","TCP"})tasks.Add(Measure(path,t,zone,target,ct));
            if(core!=null&&t is 1 or 28)tasks.Add(Measure("Mihomo",t,zone,null,ct,core));
        }
        return await Task.WhenAll(tasks);
    }
}
