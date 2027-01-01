using System.Diagnostics;
using System.IO;
using System.Text.Json;
using OneClash.Engine;
using static OneClash.Engine.YamlTools;
using static OneClash.Tests.MihomoEvidence;

namespace OneClash.Tests;

internal static partial class Program
{
    sealed partial class ProfileUnit
    {
        const string Fallback="稳定优先",Fast="自动优选",Explicit="anytls,hy2,https";
        static string[] Members(JsonElement proxies,string group)=>proxies.Get(group).Get("all").Items().Select(v=>v.ToString()).ToArray();
        string[] Usable(string policy,Catalog catalog)=>ProfileOracle.Keys(name).Where(k=>k!="https"&&
            (policy=="all"||policy=="default"&&ProfileOracle.Recommended.Contains(k)||policy.Split(',').Contains(k))&&
            catalog.Nodes[ProfileOracle.Label(k)].Restriction==null).ToArray();
        static bool Groups(JsonElement proxies,string[] allowed)
        {
            if(allowed.Length==0)return proxies.Get(Fast).ValueKind==JsonValueKind.Undefined&&
                proxies.Get(Fallback).ValueKind==JsonValueKind.Undefined;
            return Members(proxies,Fast).SequenceEqual(allowed.Select(ProfileOracle.Label))&&
                Members(proxies,Fallback).SequenceEqual(ProfileOracle.Fallback.Where(allowed.Contains).Select(ProfileOracle.Label));
        }
        Dictionary<string,int> Counts()=>ProfileOracle.Full.ToDictionary(k=>k,lab.Checks);
        async Task<bool> Variant(Profile sample,string policy)
        {
            bool fixedPort=policy==Explicit;
            ProfileOracle.Verify(Read(sample.Body),name,!fixedPort,policy);
            var input=sample with{Selection=new(){{"GLOBAL","OneVPN"},{"OneVPN",ProfileOracle.Label("hy2")}}};
            var before=Counts();
            var settings=prefs with{Port=lab.Port()};
            await using var isolated=await EngineWorker.Prepare(store,kit,input,settings,ct);
            await isolated.Start(ct);
            var proxies=(await isolated.Get("proxies",ct)).Get("proxies");
            var members=Usable(policy,isolated.Plan.Catalog);
            bool groups=Groups(proxies,members);
            bool status=true;
            if(members.Length>0)
            {
                var delays=await isolated.Get(HealthPath(Fast,policy=="all"?"https://10.73.0.1:"+lab.Health.Port:lab.Health.Url),ct);
                status=members.All(k=>delays.Num(ProfileOracle.Label(k))>0);
            }
            await isolated.Expose(settings,ct);
            string ticket=MihomoEvidence.Ticket();
            bool routed=await RouteRequest(settings.Port,lab.Direct,ticket,"/chunk/4096",host:"allowed.ads.invalid")&&
                await lab.Received("hy2",ticket+"/chunk/4096",ct)&&lab.Receivers.Values.All(p=>p.Seen.IsEmpty)&&lab.Direct.Seen.IsEmpty;
            await isolated.Expose(null,ct);
            string[] observed=ProfileOracle.Full.Where(k=>lab.Checks(k)>before[k]).ToArray();
            bool evidence=groups&&status&&routed&&observed.ToHashSet(StringComparer.Ordinal).SetEquals(members);
            Console.WriteLine($"health {Id} {policy} groups={groups} response={status} business={routed} missing="+
                string.Join(',',members.Except(observed))+" extra="+string.Join(',',observed.Except(members)));
            return evidence;
        }
        static string HealthPath(string group,string origin)=>"group/"+Uri.EscapeDataString(group)+"/delay?timeout=4000&expected=204&url="+
            Uri.EscapeDataString(origin+"/generate_204");
        async Task<JsonElement> CheckHealth(string group)=>await Live.Get(HealthPath(group,lab.Health.Url),ct);
        async Task<string> Winner(string group)=>(await Live.Get("proxies",ct)).Get("proxies").Get(group).Str("now");
        async Task<HealthWindow> CheckTolerance()
        {
            const string first="anytls",other="reality";
            var attempts=new List<DelayPair>();
            int delay=64;
            for(int i=0;i<12;i++)
            {
                if(i!=0)
                {
                    lab.Probes[first].Delay=20;
                    lab.Probes[other].Delay=175;
                    var reset=await CheckHealth(Fast);
                    if(reset.Num(ProfileOracle.Label(first))+15>=reset.Num(ProfileOracle.Label(other)))
                        throw new InvalidDataException("Could not restore the initial comparison.");
                }
                if(await Winner(Fast)!=ProfileOracle.Label(first))throw new InvalidDataException("Initial winner changed.");
                lab.Probes[first].Delay=72;
                lab.Probes[other].Delay=delay;
                var pair=await CheckHealth(Fast);
                long a=pair.Num(ProfileOracle.Label(first)),b=pair.Num(ProfileOracle.Label(other));
                if(a is <1 or >65535||b is <1 or >65535)throw new InvalidDataException("Missing delay.");
                int difference=(int)(a-b);
                bool held=await Winner(Fast)==ProfileOracle.Label(first);
                attempts.Add(new(delay,a,b,held));
                Console.WriteLine($"health {Id} sample {i+1} {a}/{b} ms held={held}");
                if(difference is >0 and <=15)break;
                delay=Math.Clamp(delay+Math.Clamp(difference-8,-10,10),12,100);
            }
            // The first in-range measurement is final. Follow it beyond
            // Mihomo's cached winner, without triggering another health check.
            int left=lab.Checks(first),right=lab.Checks(other),checks=0;
            bool retained=false;
            var clock=Stopwatch.StartNew();
            while(true)
            {
                if(await Winner(Fast)!=ProfileOracle.Label(first))break;
                checks++;
                if(clock.ElapsedMilliseconds>=10200){retained=true;break;}
                await Task.Delay(250,ct);
            }
            return new([..attempts],clock.ElapsedMilliseconds,retained,checks,left,lab.Checks(first),right,lab.Checks(other));
        }
        public Task Health(Dictionary<string,Profile> variants)=>Run("health/"+Id,async (flags,packets)=>{
            int forbidden=lab.Checks("https");
            try
            {
                var profile=Profile;
                await client.Disconnect();
                foreach(var (policy,input) in variants)
                {
                    string scope=policy==Explicit?"explicit":policy;
                    flags[scope]=await Variant(input,policy);
                }
                await client.Connect(ct);
                flags["manual"]=client.Catalog.Nodes["OneVPN"].Now==ProfileOracle.Label("anytls");
                var enabled=Usable("default",client.Catalog);
                var order=ProfileOracle.Fallback.Where(enabled.Contains).ToArray();
                var first=order[0];var second=order[1];
                var start=Counts();
                var stamp=Stopwatch.StartNew();
                await client.Choose("OneVPN",Fallback,ct);
                var initial=await CheckHealth(Fallback);
                var proxies=(await Live.Get("proxies",ct)).Get("proxies");
                flags["default"]=Groups(proxies,enabled)&&enabled.All(k=>initial.Num(ProfileOracle.Label(k))>0);
                flags["endpoint"]=enabled.All(k=>lab.Checks(k)>start[k]&&lab.Probes[k].Paths.All(path=>path=="/generate_204"))&&
                    proxies.Get(Fallback).Str("testUrl")==lab.Health.Url+"/generate_204"&&proxies.Get(Fast).Str("expectedStatus")=="204";
                flags["order"]=await Winner(Fallback)==ProfileOracle.Label(first);
                packets.Add(await Packet("proxy","allowed.ads.invalid",first,"allowed.ads.invalid"));
                lab.Probes[first].Status=503;
                await CheckHealth(Fallback);
                flags["failure"]=await Winner(Fallback)==ProfileOracle.Label(second);
                packets.Add(await Packet("proxy","allowed.ads.invalid",second,"allowed.ads.invalid"));
                lab.Probes[first].Delay=5300;
                var timeout=Stopwatch.StartNew();
                var expired=await CheckHealth(Fallback);
                flags["timeout"]=expired.Num(ProfileOracle.Label(first))==0&&timeout.ElapsedMilliseconds is >=3600 and <6500;
                lab.Probes[first].Delay=0;
                lab.Probes[first].Status=204;
                int prior=lab.Checks(first);
                while(lab.Checks(first)==prior&&stamp.Elapsed.TotalSeconds<37)await Task.Delay(150,ct);
                double delay=stamp.Elapsed.TotalSeconds;
                while(stamp.Elapsed.TotalSeconds<38&&await Winner(Fallback)!=ProfileOracle.Label(first))await Task.Delay(150,ct);
                flags["recovery"]=await Winner(Fallback)==ProfileOracle.Label(first);
                flags["interval"]=lab.Checks(first)>prior&&delay is >26 and <37;
                packets.Add(await Packet("proxy","allowed.ads.invalid",first,"allowed.ads.invalid"));
                Console.WriteLine($"health {Id} fallback {delay:F1}s "+string.Join(' ',flags.Where(v=>!v.Value).Select(v=>v.Key)));

                foreach(var node in enabled)lab.Probes[node].Delay=node=="anytls"?20:175;
                stamp.Restart();
                await client.Choose("OneVPN",Fast,ct);
                await CheckHealth(Fast);
                bool selected=await Winner(Fast)==ProfileOracle.Label("anytls");
                packets.Add(await Packet("proxy","allowed.ads.invalid","anytls","allowed.ads.invalid"));
                var window=await CheckTolerance();
                flags["tolerance"]=selected&&window.Verified();
                var confirmed=await Packet("proxy","allowed.ads.invalid","anytls","allowed.ads.invalid");
                packets.Add(confirmed with{Health=window});
                lab.Probes["reality"].Delay=5;
                lab.Probes["anytls"].Delay=130;
                int earlier=lab.Checks("reality");
                while(lab.Checks("reality")==earlier&&stamp.Elapsed.TotalSeconds<67)await Task.Delay(150,ct);
                double interval=stamp.Elapsed.TotalSeconds;
                flags["interval"]&=lab.Checks("reality")>earlier&&interval is >56 and <67;
                while(stamp.Elapsed.TotalSeconds<74&&await Winner(Fast)!=ProfileOracle.Label("reality"))await Task.Delay(220,ct);
                packets.Add(await Packet("proxy","allowed.ads.invalid","reality","allowed.ads.invalid"));
                flags["recovery"]&=await Winner(Fast)==ProfileOracle.Label("reality")&&packets.All(p=>p.Owner);
                Console.WriteLine($"health {Id} url-test {interval:F1}s");
                flags["excluded-silent"]=lab.Checks("https")==forbidden&&
                    ProfileOracle.Full.Except(enabled).All(k=>lab.Checks(k)==start[k]);
                flags["manual"]&=profile.Id==Profile.Id&&profile.Body==Profile.Body&&client.Catalog.Nodes["OneVPN"].Now==Fast;
            }
            finally
            {
                foreach(var server in lab.Probes.Values){server.Delay=0;server.Status=204;}
                if(!client.Connected)await client.Connect(ct);
                await client.Choose("OneVPN",ProfileOracle.Label("anytls"),ct);
            }
        });
    }
}
