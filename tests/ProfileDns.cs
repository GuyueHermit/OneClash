using System.IO;
using System.Net;
using OneClash.Engine;
using static OneClash.Engine.YamlTools;

namespace OneClash.Tests;

internal static partial class Program
{
    sealed partial class ProfileUnit
    {
        internal Task Dns()=>Run("dns/"+Id,async (flags,events)=>{
            bool v4=true,v6=true,questions=true,answers=true;
            async Task<bool> Question(string suffix,bool proxied,int[] allowed)
            {
                string host="probe-"+MihomoEvidence.Ticket()+"."+suffix;
                bool result=true;
                foreach(bool ipv6 in new[]{false,true})
                {
                    int type=ipv6?28:1;
                    string expected=ipv6?"::1":"127.0.0.1";
                    var response=await Live.Get("dns/query?type="+(ipv6?"AAAA":"A")+"&name="+host,ct);
                    var addresses=CoreSession.Addresses(response,ipv6);
                    var matches=lab.Dns.Concat(lab.Via).SelectMany((server,index)=>server.Questions
                        .Where(q=>q.Name==host&&q.Type==type).Select(q=>(index,q.Answer))).ToArray();
                    bool right=matches.Length>0&&matches.All(m=>allowed.Contains(m.index-(proxied?lab.Dns.Length:0)));
                    bool value=addresses.Contains(expected)&&matches.All(m=>m.Answer==expected);
                    if(!right||!value)Console.WriteLine($"DNS {suffix} type={type} indexes="+string.Join(',',matches.Select(m=>m.index))+
                        $" expected-answer={value} status={response.Num("Status")}");
                    questions&=right;answers&=value;
                    if(ipv6)v6&=value;else v4&=value;
                    result&=right&&value;
                }
                return result;
            }
            flags["domestic"]=await Question("qq.com",false,[0,2])&&await Question("inside.test",false,[0,2]);
            flags["steam-download"]=await Question("steamcontent.com",false,[0,2]);
            flags["steam-rest"]=await Question("steamcommunity.com",true,[3,4,5,6]);
            flags["default"]=await Question("unlisted.invalid",true,[3,4,5,6]);
            flags["a"]=v4;flags["aaaa"]=v6;flags["ipv6"]=v6&&Read(Profile.Body).Map("dns")!.Text("ipv6")=="true";
            flags["question"]=questions;flags["answer"]=answers;
            var local=await Live.Get("dns/query?type=A&name=localhost",ct);
            flags["lan"]=CoreSession.Addresses(local,false).Contains("127.0.0.1")&&
                !lab.Dns.Concat(lab.Via).Any(d=>d.Questions.Any(q=>q.Name=="localhost"));
            events.Add(await Packet("proxy","steamcommunity.com",rule:"onevpn-steam"));
            events.Add(await Packet("direct","cdn.steamcontent.com",rule:"onevpn-steam-download"));
            var direct=lab.Dns.SelectMany((d,i)=>d.Questions.Skip(BeforeDns[i]).Select(q=>(i,q.Name,q.Type,q.Answer))).ToArray();
            bool Expected(string host,int[] indexes)
            {
                var captured=direct.Where(q=>q.Name==host).ToArray();
                return captured.Any(q=>q.Type==1&&q.Answer=="127.0.0.1")&&captured.All(q=>indexes.Contains(q.i))&&
                    !lab.Via.Any(d=>d.Questions.Any(q=>q.Name==host));
            }
            flags["bootstrap"]=Expected("resolver.test",[0,1]);
            flags["proxy-node"]=Expected("nodes.test",[0,2]);
            flags["fake-ip"]=await FakeAddress();
        });
        // Local mode never opens an OS resolver port. Check the same parser,
        // snapshot and DNS graph with a loopback-only receiver in a second job.
        async Task<bool> FakeAddress()
        {
            await using var check=await EngineWorker.Prepare(store,kit,Profile,prefs,ct);
            var config=Read(check.Plan.Text);
            var dns=config.Map("dns")!;
            if(dns.Text("enhanced-mode")!="fake-ip"||config.Map("tun")!.Text("enable")!="false"||
                config.Text("mixed-port")!="0")return false;
            int port=lab.Port();
            dns.Set("listen",S("127.0.0.1:"+port));
            using var held=await store.Lock(kit,ct);
            using var job=new ChildJob();
            using var child=PacketProcess(held.Exe,check.Arguments(false)[1],false);
            child.Start();
            try
            {
                job.Assign(child);child.BeginOutputReadLine();child.BeginErrorReadLine();
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(8000);
                await child.StandardInput.WriteAsync(config.ToYaml().AsMemory(),limit.Token);
                child.StandardInput.Close();
                while(!WindowsIntegration.OwnsMixedPort(port,child.Id))
                {
                    if(child.HasExited)return false;
                    await Task.Delay(30,limit.Token);
                }
                var ip=await LookupFake(port,"fake",limit.Token);
                return !IPAddress.IsLoopback(ip);
            }
            finally
            {
                if(!child.HasExited)child.Kill(true);
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
    }
}
