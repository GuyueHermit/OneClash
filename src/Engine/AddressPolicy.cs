using System.Net.NetworkInformation;
using System.Net.Sockets;
using static OneClash.Engine.YamlTools;
using Mapping=YamlDotNet.RepresentationModel.YamlMappingNode;

namespace OneClash.Engine;

// A route is a hint, not proof that a particular server will answer.
// Skip our own capture routes. Never use a request to a public test site
// as the gate for reaching an unrelated destination.
internal readonly record struct AddressPolicy(bool V4,bool V6)
{
    // Windows may mark a physical IPv4 gateway as local-only once a TUN
    // takes the default route. This is different from not having IPv4.
    internal bool LocalV4 {get;init;}
    internal bool Source6 {get;init;}
    internal string? Links {get;init;}
    internal bool OnlyV6=>V6&&!V4&&!LocalV4;
    internal bool Known=>V4||V6;
    internal bool AllowV6=>V6||!Known;
    internal string Description=>(V4,V6) switch {
        (true,true)=>"自动 · IPv4 和 IPv6 均可用",
        (true,false)=>"自动 · 当前可用 IPv4",
        (false,true)=>"自动 · 当前可用 IPv6",
        _=>"自动 · 暂未识别到默认路由"
    };

    internal static AddressPolicy Inspect()
    {
        try
        {
            bool v4=false,v6=false;
            List<Guid> adapters=[];
            var links=new List<(Guid Id,AddressPolicy Source,AddressPolicy Gateway)>();
            foreach(var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if(nic.OperationalStatus!=OperationalStatus.Up||nic.NetworkInterfaceType==NetworkInterfaceType.Loopback||
                    TunHealth.Candidate(nic.Name))continue;
                var props=nic.GetIPProperties();
                var sources=props.UnicastAddresses.Where(TunView.Usable).Select(a=>a.Address).ToArray();
                var gateways=props.GatewayAddresses.Select(g=>g.Address).ToArray();
                var families=OnLink(sources,gateways);
                Guid.TryParse(nic.Id,out var id);
                links.Add((id,OnLink(sources,sources),new(gateways.Any(a=>a.AddressFamily==AddressFamily.InterNetwork),
                    gateways.Any(a=>a.AddressFamily==AddressFamily.InterNetworkV6))));
                v4|=families.V4;
                v6|=families.V6;
                if(families.Known)adapters.Add(id);
            }
            var hints=InternetHint.Snapshot();
            return InternetHint.Apply(new(v4,v6),adapters,hints) with
            {
                Source6=links.Any(l=>l.Source.V6),
                Links=DescribeLinks(links,hints)
            };
        }
        catch(Exception e) when(e is NetworkInformationException or InvalidOperationException or
            NotSupportedException or System.Security.SecurityException or SocketException){return default;}
    }

    // Keep route selection per adapter. Collapse identical, anonymous rows only
    // for display so virtual miniports cannot bury the link in use.
    internal static string DescribeLinks(List<(Guid Id,AddressPolicy Source,AddressPolicy Gateway)> links,
        Dictionary<Guid,int> hints)
    {
        static string Families(AddressPolicy p)=>p.V4?p.V6?"双栈":"IPv4":p.V6?"IPv6":"无";
        return string.Join(" / ",links.Where(l=>l.Gateway.Known||l.Source.V6)
            .Select(l=>$"源 {Families(l.Source)} · 网关 {Families(l.Gateway)} · NLM "+
                (hints.TryGetValue(l.Id,out int mask)?$"0x{mask:X}":"未知")).Distinct().Order());
    }

    internal static AddressPolicy OnLink(IEnumerable<IPAddress> sources,IEnumerable<IPAddress> gateways)
    {
        static bool Valid(IPAddress addr)=>!IPAddress.IsLoopback(addr)&&!addr.Equals(IPAddress.Any)&&
            !addr.Equals(IPAddress.IPv6Any)&&!addr.IsIPv4MappedToIPv6&&!addr.IsIPv6Multicast;
        bool v4=false,v6=false;
        foreach(var ip in sources)
        {
            if(!Valid(ip))continue;
            if(ip.AddressFamily==AddressFamily.InterNetwork)
            {
                var octets=ip.GetAddressBytes();
                if(!(octets[0]==169&&octets[1]==254))v4=true;
            }
            else if(!ip.IsIPv6LinkLocal)v6=true;
        }
        // An IPv6 next hop is commonly link-local. The source must not be.
        return new(v4&&gateways.Any(ip=>Valid(ip)&&ip.AddressFamily==AddressFamily.InterNetwork),
            v6&&gateways.Any(ip=>Valid(ip)&&ip.AddressFamily==AddressFamily.InterNetworkV6));
    }

    internal (string Body,bool Ipv6) ForOlderService(string body)
    {
        // v1 hosts generate their own config from the original subscription.
        // Change only the in-memory input and keep the existing pipe schema.
        var source=ShareLinks.Parse(body);
        var plan=AddressRules.Read(source).Plan(this,true);
        if(!plan.Apply(source))return (body,plan.Dns);
        var adapted=source.ToYaml();
        return (Encoding.UTF8.GetByteCount(adapted)<=SubscriptionSource.Limit?adapted:body,plan.Dns);
    }
}

// Compare the values actually sent to Mihomo, not the raw NCSI flags.
// Reapplying an identical config suspends new flows and reopens providers.
internal readonly record struct AddressRules(bool Allow6,bool AllowDns6,bool NeedsPool,bool NeedsBootstrap)
{
    internal bool? GlobalIntent {get;init;}
    internal bool? DnsIntent {get;init;}
    internal bool Fake {get;init;}
    internal string? Pool {get;init;}
    static bool? Intent(Mapping? map)=>map?.Children.FirstOrDefault(kv=>
        kv.Key.Str().Equals("ipv6",StringComparison.OrdinalIgnoreCase)).Value?.Str().Trim().ToLowerInvariant() switch
        {"false" or "no" or "off" or "0"=>false,"true" or "yes" or "on" or "1"=>true,_=>null};

    internal static AddressRules Read(Mapping source)
    {
        var dns=source.Map("dns");
        bool? global=Intent(source),lookup=Intent(dns);
        bool fake=dns?.Text("enhanced-mode") is null or "" or "fake-ip";
        return new(global!=false,lookup!=false,fake&&dns?.Get("fake-ip-range6")==null,
            dns?.Get("default-nameserver")==null)
        {
            GlobalIntent=global,DnsIntent=lookup,Fake=fake,Pool=dns?.Get("fake-ip-range6")?.Str()
        };
    }

    internal AddressRules Effective(bool realDns)=>realDns?this with{Fake=false,NeedsPool=false,Pool=null}:this;

    internal AddressPlan Plan(AddressPolicy network,bool tun,TunFamily family=TunFamily.Auto)
    {
        // Preserve 1.8.1 for unknown connectivity and for every non-TUN operation.
        if(tun&&family==TunFamily.V4)return new(false,false,false,false){Family=family};
        if(tun&&family==TunFamily.Dual)
            return new(true,true,NeedsPool,network.OnlyV6&&NeedsBootstrap){Family=family,
                Prefer4=network.V4||network.LocalV4,Pool=Fake?Pool??AddressPlan.DefaultPool:null};
        bool outbound=network.OnlyV6||network.AllowV6&&Allow6;
        bool dns=outbound&&(network.OnlyV6||AllowDns6);
        return new(outbound,dns,dns&&tun&&network.V6&&NeedsPool,network.OnlyV6&&NeedsBootstrap)
            {Pool=tun&&dns&&Fake?Pool??(network.V6?AddressPlan.DefaultPool:null):null};
    }
}

internal readonly record struct AddressPlan(bool Outbound,bool Dns,bool AddPool,bool SystemBootstrap)
{
    internal const string DefaultPool="fdfe:dcba:9876::1/64";
    internal TunFamily Family {get;init;}
    internal bool Prefer4 {get;init;}
    internal string? Pool {get;init;}
    internal const string Needs4="无法确认 IPv4 承载，已拒绝切换到仅 IPv4。";
    internal const string Needs6="没有可用的底层 IPv6 源地址，无法建立双栈网卡。";
    internal const string Conflict="虚拟 IPv6 范围无效或与网络冲突，未应用双栈设置。";

    internal void Validate(AddressPolicy network,bool live)
    {
        if(Family==TunFamily.V4&&!network.V4)throw new UserError(Needs4);
        if(Family!=TunFamily.Dual)return;
        if(!network.Source6&&!network.V6)throw new UserError(Needs6);
        var pool=Range(Pool??DefaultPool);
        if(live)CheckLinks(pool);
    }

    // Reserve the network's first /126 for Wintun. Mihomo starts assigning
    // fake addresses at offset four in the masked pool, regardless of host bits.
    internal static IPNetwork Range(string value)
    {
        var parts=value.Split('/');
        if(parts.Length!=2||!IPAddress.TryParse(parts[0],out var ip)||parts[0].Contains('%')||
           ip.AddressFamily!=AddressFamily.InterNetworkV6||(ip.GetAddressBytes()[0]&0xfe)!=0xfc||
           !int.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out int bits)||bits is <48 or >125)
            throw new UserError(Conflict);
        var bytes=ip.GetAddressBytes();
        for(int i=bits;i<128;i++)bytes[i/8]&=(byte)~(128>>(i%8));
        return new(new IPAddress(bytes),bits);
    }
    internal static IPAddress Offset(IPNetwork pool,int offset)
    {
        var bytes=pool.BaseAddress.GetAddressBytes();
        bytes[^1]|=(byte)offset;
        return new(bytes);
    }
    internal static bool Overlap(IPNetwork pool,IPNetwork other)=>other.PrefixLength>0&&
        (pool.Contains(other.BaseAddress)||other.Contains(pool.BaseAddress));
    static void CheckLinks(IPNetwork pool)
    {
        try
        {
            int own=-1;
            foreach(var n in NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up))
            {
                var p=n.GetIPProperties();
                if(Guid.TryParse(n.Id,out var id)&&id==DnsTarget.AdapterId&&TunHealth.Candidate(n.Name))
                {if(n.Supports(NetworkInterfaceComponent.IPv6))own=p.GetIPv6Properties()?.Index??-1;continue;}
                if(p.DnsAddresses.Concat(p.UnicastAddresses.Select(a=>a.Address)).Any(pool.Contains))throw new UserError(Conflict);
            }
            if(Routes.V6().Any(r=>r.Index!=own&&Overlap(pool,r.Net)))throw new UserError(Conflict);
        }
        catch(Exception e) when(e is not UserError and not OutOfMemoryException){throw new UserError(TunHealth.Unavailable);}
    }
    // Without a v6 pool Mihomo's Fake-IP middleware gives an empty answer
    // to every AAAA query, even if the DNS and egress switches are enabled.
    internal bool Apply(Mapping source)
    {
        var dns=source.Map("dns")??new Mapping();
        bool changed=false;
        if(!Dns)
        {
            foreach(var k in dns.Children.Keys.Where(k=>k.Str().Equals("fake-ip-range6",StringComparison.OrdinalIgnoreCase)).ToList())
                changed|=dns.Children.Remove(k);
        }
        else if(AddPool)
        {
            dns.Set("fake-ip-range6",S(DefaultPool));
            changed=true;
        }
        if(Family==TunFamily.Dual&&source.Map("tun") is {} tun)
        {
            var prefix=Range(Pool??DefaultPool);
            tun.Set("inet6-address",Strings([Offset(prefix,1)+"/126"]));
            changed=true;
        }
        if(SystemBootstrap)
        {
            // The core's built-in bootstrap list consists entirely of v4
            // literals. Use the link's resolver for bootstrap on a v6-only link.
            dns.Set("default-nameserver",Strings(["system"]));
            changed=true;
        }
        if(changed)source.Set("dns",dns);
        return changed;
    }
}
