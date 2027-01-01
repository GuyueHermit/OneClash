using System.IO;
using System.Security.Cryptography;
using System.Text;
using OneClash.Engine;
using static OneClash.Engine.YamlTools;
using Map=YamlDotNet.RepresentationModel.YamlMappingNode;

namespace OneClash.Tests;

internal static class ProfileOracle
{
    internal static readonly Dictionary<string,string> Hashes=new()
    {
        ["recommended"]="a53a7495d7f1f6149b79132a179dd229dbe2dde41f998e02081a21421ccea45c",
        ["full"]="ec3ce49b89954f196a0b0c81aab23a66cc060826fc4914257ec9e917bb61ba3b"
    };
    internal static readonly string[] Full=["reality","hy2","tuic","trojan","ss","anytls","vmess","vless","snell",
        "https","wg","ovpn","naive-https","naive-quic"];
    internal static readonly string[] Recommended=["reality","anytls","hy2","naive-https","naive-quic"];
    internal static readonly string[] Fallback=["naive-https","naive-quic","reality","trojan","anytls","hy2",
        "tuic","snell","ss","vless","vmess","wg","ovpn","https"];
    internal static readonly string[] Labels=["VLESS REALITY Vision","Hysteria 2","TUIC v5","Trojan TLS","Shadowsocks 2022",
        "AnyTLS","VMess WS TLS","VLESS WS TLS","Snell v6","HTTPS CONNECT","WireGuard","OpenVPN","Naive HTTPS","Naive QUIC"];
    internal static string Label(string id)=>Labels[Array.IndexOf(Full,id)];
    internal static string Key(string label)=>Full[Array.IndexOf(Labels,label)];
    internal static string[] Keys(string sample)=>sample switch{
        "recommended"=>Recommended,"full"=>Full,_=>throw new ArgumentException("Unknown sample")};
    internal static string Hash(string value)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    internal static Map Load(string sample)
    {
        var path=Path.Combine(AppContext.BaseDirectory,"fixtures","onevpn",sample+".yaml");
        string yaml=File.ReadAllText(path).ReplaceLineEndings("\n");
        if(Hash(yaml)!=Hashes[sample])throw new InvalidDataException("Unexpected OneVPN template");
        return Read(yaml);
    }
    internal static void Verify(Map doc,string sample,bool hopping=true,string policy="default")
    {
        void Check(bool pass,string item){if(!pass)throw new InvalidDataException("Oracle mismatch "+item);}
        var keys=Keys(sample);
        var nodes=doc.Seq("proxies")!.Children.Cast<Map>().ToArray();
        Check(nodes.Select(n=>n.Text("name")).SequenceEqual(keys.Select(Label)),"original inventory and order");
        var hy2=nodes.Single(n=>n.Text("type")=="hysteria2");
        Check(hopping?hy2.Text("ports").StartsWith(hy2.Text("port")+",")&&hy2.Text("hop-interval")=="30":
            hy2.Get("ports")==null&&hy2.Get("hop-interval")==null,"hopping");
        var naive=nodes.Where(n=>n.Text("type")=="naive").ToArray();
        Check(naive.Length==2&&naive[0].Text("protocol")=="https"&&naive[1].Text("protocol")=="quic"&&
            naive[0].Text("port")==naive[1].Text("port")&&naive.All(n=>n.Text("udp-over-tcp-version")=="2"),"two transports");
        var groups=doc.Seq("proxy-groups")!.Children.Cast<Map>().ToArray();
        var selected=keys.Where(k=>k!="https"&&(policy=="all"||policy=="default"&&Recommended.Contains(k)||
            policy.Split(',').Contains(k))).ToArray();
        Check(groups.Length==(selected.Length==0?1:3),"group count");
        string[] Members(Map g)=>g.Seq("proxies")!.Children.Select(n=>n.Str()).ToArray();
        Check(groups[0].Text("name")=="OneVPN"&&Members(groups[0]).SequenceEqual(
            (selected.Length==0?Array.Empty<string>():["稳定优先","自动优选"]).Concat(keys.Select(Label)).Append("DIRECT")),"manual order");
        if(selected.Length!=0)
        {
            Check(Members(groups[1]).SequenceEqual(Fallback.Where(selected.Contains).Select(Label))&&
                Members(groups[2]).SequenceEqual(selected.Select(Label)),"automatic scope and order");
            Check(groups[1].Text("interval")=="30"&&groups[2].Text("interval")=="60"&&groups[2].Text("tolerance")=="15"&&
                groups.Skip(1).All(g=>g.Text("expected-status")=="204"&&g.Text("lazy")=="true"&&
                    g.Text("timeout")=="4000"&&g.Text("max-failed-times")=="2"&&g.Text("url").StartsWith("https://")),"health");
        }
        var sets=doc.Map("rule-providers")!;
        Check(sets.Children.Count==7,"all providers");
        foreach(var (key,provider) in sets.Children)
        {
            var set=(Map)provider;
            Check(key.Str() is "onevpn-steam-download" or "onevpn-steam" or "onevpn-domestic"?
                set.Text("type")=="inline"&&set.Seq("payload")!.Children.Count!=0:
                set.Text("type")=="http"&&set.Text("format")=="mrs"&&set.Text("proxy")=="DIRECT"&&
                set.Text("interval")=="86400"&&set.Text("url").StartsWith("https://")&&
                set.Text("behavior")==(key.Str()=="onevpn-geoip-cn"?"ipcidr":"domain"),"provider");
        }
        var dns=doc.Map("dns")!;
        Check(doc.Text("ipv6")=="true"&&dns.Text("ipv6")=="true"&&dns.Text("enhanced-mode")=="fake-ip"&&
            dns.Map("nameserver-policy")!.Children.Count==9&&dns.Seq("nameserver")!.Children.Count==4&&
            dns.Seq("proxy-server-nameserver")!.Children.All(n=>n.Str().EndsWith("#DIRECT")),"DNS");
        var rules=doc.Seq("rules")!.Children.Select(n=>n.Str()).ToArray();
        Check(rules.SequenceEqual(Load(sample).Seq("rules")!.Children.Select(n=>n.Str())),"rule precedence");
        Check(rules.All(r=>!r.StartsWith("DST-PORT,"))&&rules.Count(r=>r.StartsWith("PROCESS-NAME,")&&
            r.EndsWith(",OneVPN"))==5&&rules.Contains("RULE-SET,onevpn-proxy-web,OneVPN"),"no port override");
        if(sample=="full")
            for(int i=0;i<rules.Length;i++)
                if(rules[i].EndsWith(",OneVPN",StringComparison.Ordinal))
                    Check(i+1<rules.Length&&rules[i+1]==rules[i][..^6]+"REJECT","UDP reject priority");
    }
}

internal static partial class Program
{
    static int FixtureCheck()
    {
        foreach(string sample in ProfileOracle.Hashes.Keys)
        {
            var doc=ProfileOracle.Load(sample);
            ProfileOracle.Verify(doc,sample);
            foreach(string section in new[]{"hy2","dns","mrs","rule","auto"})
            {
                var changed=ProfileOracle.Load(sample);
                switch(section)
                {
                    case "hy2":changed.Seq("proxies")!.Children.Cast<Map>().Single(n=>n.Text("type")=="hysteria2").Children.Remove("ports");break;
                    case "dns":changed.Map("dns")!.Set("enhanced-mode",S("redir-host"));break;
                    case "mrs":changed.Map("rule-providers")!.Map("onevpn-geosite-cn")!.Set("format",S("yaml"));break;
                    case "rule":changed.Seq("rules")!.Children.Insert(0,S("DST-PORT,443,OneVPN"));break;
                    case "auto":((Map)changed.Seq("proxy-groups")!.Children[1]).Set("proxies",Strings(["DIRECT"]));break;
                }
                try{ProfileOracle.Verify(changed,sample);throw new Exception("bad fixture accepted");}
                catch(InvalidDataException){Expect(true,"detect "+sample+" "+section+" deviation");}
            }
            try{ProfileOracle.Verify(Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"OneVPN.example.yaml"))),sample);throw new Exception("Historical substitution accepted");}
            catch(InvalidDataException){Expect(true,"historical sample cannot satisfy "+sample);}
        }
        Console.WriteLine("PASS structural checks "+passed);
        return 0;
    }
}
