using System.IO;
using System.Net;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static void CheckAddressPolicy(Vault root)
    {
        var v4=new AddressPolicy(true,false);
        var v6=new AddressPolicy(false,true);
        var dual=new AddressPolicy(true,true);
        IPAddress ip4=IPAddress.Parse("192.0.2.13"),ip6=IPAddress.Parse("2001:db8::10");
        IPAddress hop4=IPAddress.Parse("192.0.2.1"),hop6=IPAddress.Parse("fe80::1");
        Expect(AddressPolicy.OnLink([ip4,ip6],[hop4])==v4&&
            AddressPolicy.OnLink([ip4,ip6],[hop6])==v6&&
            AddressPolicy.OnLink([ip4,ip6],[hop4,hop6])==dual,
            "only count families with both source and gateway, including link-local IPv6 next hops");
        Expect(!AddressPolicy.OnLink([IPAddress.Loopback,IPAddress.IPv6Loopback,
            IPAddress.Parse("169.254.55.11"),IPAddress.Parse("fe80::444")],[hop4,hop6]).Known&&
            TunHealth.Candidate("OneClash")&&TunHealth.Candidate("OneClash #3")&&!TunHealth.Candidate("OneClash Wi-Fi"),
            "ignore capture adapters and link-local source addresses");
        var limited4=InternetHint.WithConnectivity(dual,0x420);
        Expect(InternetHint.WithConnectivity(dual,0x240)==v4&&limited4==(v6 with{LocalV4=true})&&
            InternetHint.WithConnectivity(dual,0x440)==dual&&InternetHint.WithConnectivity(dual,0)==dual&&
            InternetHint.WithConnectivity(dual,3)==dual,
            "consider a confirmed internet connection over a local-only route without relying on failed Windows checks");
        var fixture=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"OneVPN.example.yaml"));
        var prefs=new Preferences{Transport=Transport.Tun,Ipv6=false};
        var p=Single(fixture.Replace("ipv6: true","ipv6: false")) with {Selection=new(){{"OneVPN","Naive HTTPS"}}};
        var only4=YamlTools.Read(Configuration.Build(p,prefs with{Ipv6=true},network:dual).Yaml);
        var restricted=TunnelInput.From(p,prefs with{Ipv6=true},false,dual);
        var restricted6=TunnelInput.From(p,prefs,false,v6);
        Expect(only4.Text("ipv6")=="false"&&only4.Map("dns")!.Text("ipv6")=="false"&&
            !restricted.Settings.Ipv6&&restricted6.Settings.Ipv6&&restricted.Selection["OneVPN"]=="Naive HTTPS",
            "an IPv4-only OneVPN exit overrides a dual LAN, including older services, without pinning a v6-only uplink");
        var dnsOnly=YamlTools.Read(Configuration.Build(Single(fixture.Replace("  ipv6: true","  ipv6: false")),prefs,network:dual).Yaml);
        Expect(dnsOnly.Text("ipv6")=="true"&&dnsOnly.Map("dns")!.Text("ipv6")=="false"&&
            dnsOnly.Map("dns")!.Get("fake-ip-range6")==null,"a DNS-only restriction cannot synthesize IPv6 answers");
        p=p with {Body=fixture};
        foreach(var policy in new[]{v4,v6,dual,default})
        {
            bool allow=policy!=v4;
            var built=Configuration.Build(p,prefs,network:policy);
            var cfg=YamlTools.Read(built.Yaml);
            var dns=cfg.Map("dns")!;
            Expect(cfg.Text("ipv6")==YamlTools.B(allow).Str()&&dns.Text("ipv6")==cfg.Text("ipv6")&&
                cfg.Text("tcp-concurrent")=="true"&&built.Catalog.Addresses==policy&&dns.Map("nameserver-policy")!=null&&
                dns.Seq("default-nameserver")!.Children.Count==2&&
                (dns.Get("fake-ip-range6")!=null)==policy.V6&&p.Selection["OneVPN"]=="Naive HTTPS",
                "derive TUN, DNS and dialing from the network, not a stale toggle · "+policy.Description);
            var legacy=TunnelInput.From(p,prefs,false,policy);
            var native=TunnelInput.From(p,prefs,true,policy);
            Expect(legacy.Settings.Ipv6==allow&&native.Settings.Ipv6==allow&&native.Body==p.Body&&
                (YamlTools.Read(legacy.Body).Map("dns")!.Get("fake-ip-range6")!=null)==policy.V6&&
                legacy.Selection["OneVPN"]=="Naive HTTPS"&&legacy.Addresses==policy,
                "v1 and current service requests agree without mutating the source · "+policy.Description);
            var probe=YamlTools.Read(Configuration.Build(p,prefs,probe:true,measurement:true,network:policy).Yaml);
            Expect(probe.Text("ipv6")==cfg.Text("ipv6")&&probe.Map("tun")!.Text("enable")=="false",
                "measurement uses the same network without a second TUN · "+policy.Description);
        }
        var source=Single("""
            proxies:
              - {name: local, type: http, server: example.invalid, port: 8080}
            dns:
              enhanced-mode: fake-ip
              ipv6: true
              fake-ip-range6: "fd99::1/64"
            """);
        var ipv4=YamlTools.Read(Configuration.Build(source,prefs with{Ipv6=true},network:v4).Yaml);
        var ipv6=YamlTools.Read(Configuration.Build(source,prefs,network:v6).Yaml);
        Expect(ipv4.Text("ipv6")=="false"&&ipv4.Map("dns")!.Get("fake-ip-range6")==null&&
            ipv6.Map("dns")!.Text("fake-ip-range6")=="fd99::1/64"&&
            ipv6.Map("dns")!.Seq("default-nameserver")!.Children[0].Str()=="system",
            "suppress stale AAAA mappings on v4 and retain a custom pool on v6 with usable bootstrap");
        var unknown=YamlTools.Read(Configuration.Build(p,prefs with{Transport=Transport.Local},network:default(AddressPolicy)).Yaml);
        Expect(unknown.Text("ipv6")=="true"&&unknown.Map("dns")!.Get("fake-ip-range6")==null&&
            !p.Body.Contains("fake-ip-range6"),"an incomplete snapshot keeps both candidates without inventing TUN settings");
        var vault=new Vault(Path.Combine(root.Root,"auto-network"));
        vault.Save(new ClientState{Settings=prefs}.Put(p));
        var saved=vault.Load();
        Expect(saved.Settings.Ipv6&&saved.Active!.Body==p.Body&&saved.Active.Selection["OneVPN"]=="Naive HTTPS",
            "a saved manual switch migrates without changing the stored profile or selection");
        var changes=new LinkChanges();
        var pinned=fixture.Replace("ipv6: true","ipv6: false");
        Expect(!changes.NeedsReload(pinned,true,v4,dual)&&!changes.NeedsReload(pinned,true,dual,limited4)&&
            !changes.NeedsReload(pinned,true,limited4,v4)&&changes.NeedsReload(pinned,true,limited4,v6),
            "NCSI changes on a physical dual network do not disrupt an IPv4 subscription, true IPv6 roaming still works");
        Expect(changes.NeedsReload(fixture,true,v4,dual)&&changes.NeedsReload(fixture,true,default,dual)&&
            !changes.NeedsReload(fixture,false,default,dual)&&!changes.NeedsReload(fixture,true,dual,v6)&&
            changes.NeedsReload(source.Body,true,v6,dual)&&!changes.NeedsReload(pinned,true,dual,v4),
            "compare effective DNS, TUN pool and bootstrap across mode and subscription changes");
        Expect(!changes.Observe(0,v4,dual)&&!changes.Due(2000)&&!changes.Observe(3000,v4,default)&&
            !changes.Observe(10000,v4,v6)&&changes.Observe(13000,v4,v6)&&!changes.Due(14000)&&
            changes.Due(19000),"debounce roaming but keep the normal cadence after an equivalent change");
        changes.BackOff(19000);
        Expect(!changes.Due(48000)&&changes.Due(49000)&&!changes.Observe(49000,v6,v6),
            "only a failed reload needs the long retry delay");
    }
}
