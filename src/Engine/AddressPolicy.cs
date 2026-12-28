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
            foreach(var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if(nic.OperationalStatus!=OperationalStatus.Up||nic.NetworkInterfaceType==NetworkInterfaceType.Loopback||
                    TunHealth.Candidate(nic.Name))continue;
                var props=nic.GetIPProperties();
                var families=OnLink(props.UnicastAddresses.Select(a=>a.Address),props.GatewayAddresses.Select(g=>g.Address));
                v4|=families.V4;
                v6|=families.V6;
                if(families.Known)adapters.Add(Guid.TryParse(nic.Id,out var id)?id:Guid.Empty);
            }
            return InternetHint.Apply(new(v4,v6),adapters);
        }
        catch(Exception e) when(e is NetworkInformationException or InvalidOperationException or
            NotSupportedException or System.Security.SecurityException or SocketException){return default;}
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
    static bool Disabled(Mapping? map)=>map?.Children.Any(kv=>
        kv.Key.Str().Equals("ipv6",StringComparison.OrdinalIgnoreCase)&&
        kv.Value.Str().Trim().ToLowerInvariant() is "false" or "no" or "off" or "0")==true;

    internal static AddressRules Read(Mapping source)
    {
        var dns=source.Map("dns");
        return new(!Disabled(source),!Disabled(dns),
            (dns?.Text("enhanced-mode") is null or "" or "fake-ip")&&dns?.Get("fake-ip-range6")==null,
            dns?.Get("default-nameserver")==null);
    }
    internal AddressPlan Plan(AddressPolicy network,bool tun)
    {
        bool outbound=network.OnlyV6||network.AllowV6&&Allow6;
        bool dns=outbound&&(network.OnlyV6||AllowDns6);
        return new(outbound,dns,dns&&tun&&network.V6&&NeedsPool,network.OnlyV6&&NeedsBootstrap);
    }
}

internal readonly record struct AddressPlan(bool Outbound,bool Dns,bool AddPool,bool SystemBootstrap)
{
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
            dns.Set("fake-ip-range6",S("fdfe:dcba:9876::1/64"));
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
