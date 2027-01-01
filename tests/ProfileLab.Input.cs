using System.IO;
using System.Net.Http;
using System.Text;
using OneClash.Engine;
using static OneClash.Engine.YamlTools;
using Map=YamlDotNet.RepresentationModel.YamlMappingNode;

namespace OneClash.Tests;

internal sealed partial class ProfileLab
{
    internal string Build(string sample,string policy="default",bool hopping=true)
    {
        var doc=ProfileOracle.Load(sample);
        var keys=ProfileOracle.Keys(sample);
        foreach(var node in doc.Seq("proxies")!.Children.Cast<Map>())
        {
            var key=ProfileOracle.Key(node.Text("name"));
            node.Set("port",N(ports[key]));
            if(node.Get("uuid")!=null)node.Set("uuid",S(uuids[key]));
            if(node.Get("password")!=null)node.Set("password",S(key=="ss"?ss:passwords[key]));
            if(node.Get("psk")!=null)node.Set("psk",S(passwords[key]));
            switch(key)
            {
                case "anytls":
                    node.Set("server",S("nodes.test"));break;
                case "reality":
                    node.Map("reality-opts")!.Set("public-key",S(publicKey));
                    node.Map("reality-opts")!.Set("short-id",S(sid));
                    node.Set("servername",S("local.invalid"));break;
                case "hy2":
                    if(hopping)node.Set("ports",S($"{ports[key]},{hop}-{hop+1}"));
                    else {node.Children.Remove("ports");node.Children.Remove("hop-interval");}
                    break;
                case "wg":
                    node.Set("private-key",S(clientPrivate));node.Set("public-key",S(serverPublic));
                    node.Set("pre-shared-key",S(psk));break;
                case "ovpn":
                    node.Set("ca",S(Authority.Root.ExportCertificatePem()));
                    node.Set("cert",S(Authority.Client.ExportCertificatePem()));
                    node.Set("key",S(LabAuthority.Private(Authority.Client)));
                    node.Set("tls-crypt",S(wrap));break;
            }
        }
        var groups=doc.Seq("proxy-groups")!;
        var eligible=keys.Where(id=>id!="https"&&(policy=="all"||policy=="default"&&ProfileOracle.Recommended.Contains(id)||
            policy.Split(',').Contains(id))).ToArray();
        if(eligible.Length==0)
        {
            groups.Children.RemoveAt(2);groups.Children.RemoveAt(1);
            ((Map)groups.Children[0]).Set("proxies",Strings(keys.Select(ProfileOracle.Label).Append("DIRECT")));
        }
        else
        {
            ((Map)groups.Children[1]).Set("proxies",Strings(ProfileOracle.Fallback.Where(eligible.Contains).Select(ProfileOracle.Label)));
            ((Map)groups.Children[2]).Set("proxies",Strings(eligible.Select(ProfileOracle.Label)));
            foreach(var group in groups.Children.Cast<Map>().Skip(1))group.Set("url",S((policy=="all"?"https://10.73.0.1:"+Health.Port:Health.Url)+"/generate_204"));
        }
        foreach(var (key,row) in doc.Map("rule-providers")!.Children)
            if(row is Map provider&&provider.Text("type")=="http")
                provider.Set("url",S(Mirror.Url+"/samples/"+key.Str()));
        string yaml=doc.ToYaml();
        for(int i=0;i<Dns.Length;i++)yaml=yaml.Replace((i<5?"https://127.0.0.1:":"https://[::1]:")+(32300+i)+"/",Dns[i].Url+"/");
        foreach(var endpoint in new[]{Dns[0],Dns[2]})
            yaml=yaml.Replace(endpoint.Url+"/dns-query#DIRECT","https://resolver.test:"+endpoint.Port+"/dns-query#DIRECT");
        if(yaml.Contains("fixture-"))throw new InvalidDataException("Unfilled placeholder");
        ProfileOracle.Verify(Read(yaml),sample,hopping,policy);
        return yaml;
    }
    internal async Task<Profile> Import(string sample,CancellationToken ct,string policy="default",bool hopping=true)
    {
        string path="/samples/"+sample+(policy=="default"?"":"-"+policy.Replace(',','-'))+".yaml";
        int requests=Source.Requests,fetches=Mirror.Requests;
        Source.Offline=Mirror.Offline=false;
        try
        {
            var yaml=Build(sample,policy,hopping);
            Source.Files[path]=Encoding.UTF8.GetBytes(yaml);
            var blank=new Profile{Title="Local "+sample,Url=Source.Url+path,UserAgent="OneClashFixture/2.0",UpdateMinutes=315};
            var imported=await SubscriptionSource.Download(blank,false,true,ct,Authority.Http);
            var snapshot=await EngineRules.Capture(imported,null,ct,Authority.Http);
            if(!imported.Body.Trim().Equals(yaml.Trim(),StringComparison.Ordinal)||Source.Requests!=requests+1||
               Mirror.Requests!=fetches+4||snapshot.Files?.Count!=4||snapshot.Values.Count!=0||
               Authority.External!=0||snapshot.Files.Any(k=>!k.Value.Bytes.SequenceEqual(Convert.FromBase64String(Program.RuleMirrors[k.Key]))))
                throw new InvalidDataException("Single acquisition failed");
            return imported with{RuleSnapshot=snapshot};
        }
        finally{Source.Offline=Mirror.Offline=true;}
    }
    internal MihomoEvidence.Requests Counts()=>new(Source.Head+Mirror.Head,Source.Get+Mirror.Get,Source.Conditional+Mirror.Conditional,
        Source.Requests+Mirror.Requests-Source.Get-Mirror.Get-Source.Head-Mirror.Head,Authority.External,0,Mirror.Requests);
    internal MihomoEvidence.Requests Delta(MihomoEvidence.Requests before)
    {
        var after=Counts();
        return new(after.Head-before.Head,after.Get-before.Get,after.Conditional-before.Conditional,
            after.Background-before.Background,after.Geo-before.Geo,after.Provider-before.Provider,after.Rule-before.Rule);
    }
}
