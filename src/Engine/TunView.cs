using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace OneClash.Engine;

// Read-only observation. This must never be used to select an NRPT target.
internal sealed record TunView(DnsTarget Primary,DnsTarget? Secondary,string? V6,bool Strict)
{
    internal bool Agrees(TunFamily family,bool strict,string? pool)
    {
        if(strict!=Strict)return false;
        if(family==TunFamily.V4)return V6==null;
        if(family!=TunFamily.Dual)return true;
        return V6==AddressPlan.Offset(AddressPlan.Range(pool??AddressPlan.DefaultPool),1).ToString();
    }
    internal readonly record struct Endpoint(IPAddress Ip,int Bits,int Index);
    internal static bool Usable(UnicastIPAddressInformation a)=>
        a.DuplicateAddressDetectionState is DuplicateAddressDetectionState.Preferred or DuplicateAddressDetectionState.Deprecated
        &&!a.Address.IsIPv6LinkLocal&&!IPAddress.IsLoopback(a.Address)&&!a.Address.IsIPv6Multicast
        &&!a.Address.Equals(IPAddress.Any)&&!a.Address.Equals(IPAddress.IPv6Any);

    internal static TunView? Find(JsonElement tun)
    {
        if(tun.ValueKind!=JsonValueKind.Object)return null;
        var all=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up).ToArray();
        var links=all.Where(n=>TunHealth.Candidate(n.Name)).ToArray();
        if(links.Length!=1)return null;
        var link=links[0];
        var props=link.GetIPProperties();
        var local=props.UnicastAddresses.Where(Usable).Select(a=>new Endpoint(a.Address,a.PrefixLength,
            (a.Address.AddressFamily==AddressFamily.InterNetwork?props.GetIPv4Properties()?.Index:props.GetIPv6Properties()?.Index)??0)).ToArray();
        var peers=all.Where(n=>n.Id!=link.Id).Select(n=>n.GetIPProperties()).SelectMany(p=>
            p.UnicastAddresses.Select(u=>u.Address).Concat(p.DnsAddresses)).ToHashSet();
        return Match(tun,link.Id,link.Description,local,props.DnsAddresses.ToArray(),peers,Routes.Best);
    }

    internal static TunView? Match(JsonElement tun,string id,string description,Endpoint[] local,IPAddress[] servers,
        HashSet<IPAddress> others,Func<IPAddress,int> route)
    {
        if(!Guid.TryParse(id,out var guid)||guid!=DnsTarget.AdapterId||!description.StartsWith("Meta Tunnel",StringComparison.OrdinalIgnoreCase)||
           !TunHealth.Candidate(tun.Str("device"))||tun.Get("enable").ValueKind!=JsonValueKind.True||
           tun.Get("auto-route").ValueKind!=JsonValueKind.True||servers.Length is <1 or >2)return null;
        var four=tun.Get("inet4-address").Items().ToArray();
        var six=tun.Get("inet6-address").Items().ToArray();
        if(four.Length!=1||six.Length>1||local.Length!=1+six.Length)return null;
        var dns=new List<DnsTarget>();
        string? v6=null;
        foreach(var end in local)
        {
            bool ipv6=end.Ip.AddressFamily==AddressFamily.InterNetworkV6;
            var expected=ipv6?six:four;
            if(end.Index<=0||expected.Length!=1||expected[0].ToString()!=end.Ip+"/"+end.Bits||
               end.Bits!=(ipv6?126:30)||others.Contains(end.Ip)||
               local.Count(e=>e.Ip.AddressFamily==end.Ip.AddressFamily)!=1)return null;
            if(ipv6)v6=end.Ip.ToString();
            // Verify both the peer and a destination outside the connected link.
            var bytes=end.Ip.GetAddressBytes();
            bytes[^1]^=4;
            if(route(new IPAddress(bytes))!=end.Index)return null;
            var same=servers.Where(s=>s.AddressFamily==end.Ip.AddressFamily).ToArray();
            if(same.Length>1)return null;
            if(same.Length==0)continue;
            bytes=end.Ip.GetAddressBytes();
            bytes[^1]++;
            var server=same[0];
            if(!new IPAddress(bytes).Equals(server)||others.Contains(server)||route(server)!=end.Index)return null;
            dns.Add(new(id,end.Index,end.Ip.ToString(),server.ToString()));
        }
        if(dns.Count!=servers.Length)return null;
        var ordered=dns.OrderBy(d=>d.Server.Contains(':')).ToArray();
        return new(ordered[0],ordered.ElementAtOrDefault(1),v6,tun.Get("strict-route").ValueKind==JsonValueKind.True);
    }
}

internal static class Routes
{
    [DllImport("iphlpapi.dll")]
    static extern int GetBestInterfaceEx(byte[] address,out int index);
    [DllImport("iphlpapi.dll")]
    static extern int GetIpForwardTable2(ushort family,out nint table);
    [DllImport("iphlpapi.dll")]
    static extern void FreeMibTable(nint table);

    // SOCKADDR_INET is a 28-byte, DWORD-aligned union. The row also contains an 8-byte LUID.
    [StructLayout(LayoutKind.Sequential,Pack=4)]
    struct SocketAddress { public ushort Family,Port; public uint Flow; public ulong First,Last; public uint Scope; }
    [StructLayout(LayoutKind.Sequential)]
    struct Row
    {
        public ulong Luid;
        public int Index;
        public SocketAddress Destination;
        public byte Bits;
        public SocketAddress NextHop;
        public byte Site;
        public uint Valid,Preferred,Metric,Protocol,Flags,Age,Origin;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Table {public int Count;public Row First;}

    internal static int Best(IPAddress ip)
    {
        var addr=new byte[28];
        addr[0]=(byte)ip.AddressFamily;
        ip.GetAddressBytes().CopyTo(addr,ip.AddressFamily==AddressFamily.InterNetworkV6?8:4);
        return GetBestInterfaceEx(addr,out int index)==0?index:0;
    }
    internal static List<(int Index,IPNetwork Net)> V6()
    {
        if(GetIpForwardTable2((ushort)AddressFamily.InterNetworkV6,out var table)!=0)throw new UserError(TunHealth.Unavailable);
        try
        {
            var result=new List<(int,IPNetwork)>();
            var start=table+Marshal.OffsetOf<Table>(nameof(Table.First));
            for(int i=0,n=Marshal.ReadInt32(table);i<n;i++)
            {
                var r=Marshal.PtrToStructure<Row>(start+i*Marshal.SizeOf<Row>());
                if(r.Destination.Family!=(ushort)AddressFamily.InterNetworkV6||r.Bits>128)throw new UserError(TunHealth.Unavailable);
                var ip=new IPAddress([..BitConverter.GetBytes(r.Destination.First),..BitConverter.GetBytes(r.Destination.Last)]);
                result.Add((r.Index,new(ip,r.Bits)));
            }
            return result;
        }
        finally{FreeMibTable(table);}
    }
}
