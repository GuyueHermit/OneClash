using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    // Contract fixtures only. Live version, graph and packet checks run separately.
    static void CheckControlResponses()
    {
        static JsonElement Read(string json)
        {
            using var value=EngineWorker.DecodeControl(HttpMethod.Get,Encoding.UTF8.GetBytes(json))!;
            return value.RootElement.Clone();
        }
        static void Invalid(Action action,string name)
        {
            try{action();}
            catch(UserError){Expect(true,name);return;}
            throw new Exception("Accepted invalid response: "+name);
        }
        foreach(var data in new[]{""," ","null","[]","1","{","{\"key\":1,\"k\\u0065y\":2}","{\"a\":{\"id\":1,\"id\":1}}"})
            Invalid(()=>Read(data),"T03 malformed, ambiguous or missing object "+data.Length);
        foreach(var code in new[]{HttpStatusCode.NoContent,HttpStatusCode.PartialContent,HttpStatusCode.Found,
                HttpStatusCode.Unauthorized,HttpStatusCode.NotFound,HttpStatusCode.TooManyRequests})
            Invalid(()=>EngineWorker.CheckStatus(HttpMethod.Get,code),"T03 read rejects "+(int)code);
        foreach(var code in new[]{HttpStatusCode.GatewayTimeout,HttpStatusCode.RequestTimeout})
        {
            try{EngineWorker.CheckStatus(HttpMethod.Get,code);throw new Exception("timeout accepted");}
            catch(TimeoutException){Expect(true,"T03 timeout "+(int)code);}
        }
        foreach(var verb in new[]{HttpMethod.Patch,HttpMethod.Put,HttpMethod.Post,HttpMethod.Delete})
        {
            EngineWorker.CheckStatus(verb,HttpStatusCode.NoContent);
            Expect(EngineWorker.DecodeControl(verb,ReadOnlyMemory<byte>.Empty)==null,"T03 empty action response "+verb);
        }
        EngineWorker.CheckSelection(Read("""{"now":"123","all":["123"],"future":true}"""),"123");
        Expect(true,"T03 textual proxy names can consist entirely of digits");
        Invalid(()=>EngineWorker.CheckSelection(Read("""{"now":123,"all":["123"]}"""),"123"),"T03 numeric winner");
        Invalid(()=>EngineWorker.CheckSelection(Read("""{"now":"123","all":[123]}"""),"123"),"T03 numeric member");
        Invalid(()=>EngineWorker.CheckSelection(Read("""{"now":"123","all":["other","123"]}"""),"123"),"T03 extra member");
        const string config="""{"mixed-port":0,"allow-lan":false,"mode":"Rule","tun":{"enable":false},"future":42}""";
        EngineWorker.CheckSettings(Read(config),0,false,false,"rule");
        Expect(true,"T03 optional config additions accepted");
        foreach(var number in new[]{"null","false","\"0\"","-1","0.1","0e0","9223372036854775808"})
        {
            Invalid(()=>EngineWorker.CheckSettings(Read(config.Replace(":0,",":"+number+",")),0,false,false,"rule"),"T03 port "+number);
            Invalid(()=>EngineWorker.ReadRate(Read("{\"down\":"+number+",\"up\":0}")),"T03 rate "+number);
            Invalid(()=>EngineWorker.ReadTotals(Read("{\"connections\":[],\"downloadTotal\":1,\"uploadTotal\":"+number+"}")),"T03 total "+number);
            Invalid(()=>CoreSession.Addresses(Read("{\"Status\":"+number+"}"),false),"T03 DNS "+number);
        }
        foreach(var field in new[]{"mode","mixed-port","allow-lan","tun","enable"})
            Invalid(()=>EngineWorker.CheckSettings(Read(config.Replace(field,"unknown")),0,false,false,"rule"),"T03 missing "+field);
        Invalid(()=>EngineWorker.CheckSettings(Read(config),0,false,true,"rule"),"T03 TUN mismatch");
        Invalid(()=>EngineWorker.CheckSettings(Read(config),0,true,false,"rule"),"T03 LAN mismatch");
        Invalid(()=>EngineWorker.CheckSettings(Read(config),0,false,false,"global"),"T03 mode mismatch");
        Invalid(()=>EngineWorker.ReadTotals(Read("""{"downloadTotal":2,"uploadTotal":1}""")),"T03 missing connections");
        Invalid(()=>EngineWorker.ReadTotals(Read("""{"downloadTotal":2,"uploadTotal":1,"connections":{}}""")),"T03 malformed connections");
        Invalid(()=>EngineWorker.ReadRate(Read("""{"up":0}""")),"T03 missing speed");
        Invalid(()=>CoreSession.Addresses(Read("""{"Answer":[]}"""),false),"T03 missing DNS status");
        Invalid(()=>CoreSession.Addresses(Read("""{"Status":0,"Answer":{}}"""),true),"T03 invalid DNS list");
        Expect(CoreSession.Addresses(Read("""{"Status":3,"Answer":[{"type":1,"data":"192.0.2.1"}]}"""),false).Length==0&&
            CoreSession.Addresses(Read("""{"Status":0}"""),true).Length==0,"T03 NXDOMAIN and no data stay empty");
        Expect(EngineWorker.ReadTotals(Read("""{"downloadTotal":9223372036854775807,"uploadTotal":1,"connections":null,"new":[] }"""))==(long.MaxValue,1),
            "T03 exact large counters, optional totals fields and empty connections");
        Expect(EngineWorker.ReadRate(Read("""{"down":1,"up":0,"downTotal":0,"extra":"ok"}"""))==(1,0),"T03 valid speed and unknown fields");
    }
}
