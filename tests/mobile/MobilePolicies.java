package app.oneclash;

import android.net.Uri;
import android.os.SystemClock;
import java.util.*;
import org.json.*;
import static app.oneclash.Util.*;

// Count native decisions separately from protocol packets. Tests are run by
// an independent UID. The two process names come from the sending processes.
final class MobilePolicies {
    final MobileProfiles lab;
    final OneClash app;
    final String sample;
    final boolean older;
    JSONObject report;
    JSONArray packets;
    String step;
    static final String STABLE="稳定优先",FAST="自动优选";
    MobilePolicies(MobileProfiles input,String name){
        lab=input;app=input.app;sample=name;older=lab.tag.equals("v1.19.35");
    }
    String label(String key){return MobileProfiles.LABELS[Arrays.asList(MobileProfiles.ALL).indexOf(key)];}
    interface Task{void check()throws Exception;}
    void check(String name,Task task)throws Exception{
        report=object("case",name,"sample",sample);
        packets=new JSONArray();step="start";
        long begin=SystemClock.elapsedRealtime();
        try{
            task.check();
            report.put("outcome","passed");
        }catch(Exception|AssertionError e){
            report.put("outcome","failed").put("step",step).put("error",e.getClass().getSimpleName());
            lab.bad++;
        }
        report.put("packets",packets).put("ms",SystemClock.elapsedRealtime()-begin);
        lab.event("policy",report);
    }
    void verify(boolean valid){if(!valid)throw new AssertionError(step);}
    void choose(String name)throws Exception{
        step="choose";
        if(!name.equals(app.state.active().selected.get("OneVPN")))lab.test.serial(()->app.choose("OneVPN",name));
        verify(engine().get("/proxies/OneVPN",4000).getString("now").equals(name));
    }
    Engine engine(){
        Engine e=app.connected;
        verify(app.online()&&e!=null&&e.ready()&&lab.pin.equals(e.runtime)&&lab.tag.equals(e.version));
        return e;
    }
    long hits(String payload,String target)throws Exception{
        JSONArray rules=engine().get("/rules",5000).getJSONArray("rules");
        long count=-1;
        for(int i=0;i<rules.length();i++){
            JSONObject row=rules.getJSONObject(i);
            if(payload.equals(row.optString("payload"))&&target.equals(row.optString("proxy"))){
                verify(count<0);count=row.getJSONObject("extra").getLong("hitCount");
            }
        }
        verify(count>=0);
        return count;
    }
    void packet(String kind,String rule,String receiver)throws Exception{
        step="route-"+kind;
        Engine current=engine();
        boolean deny=receiver.equals("deny"),direct=receiver.equals("direct");
        String target=direct?"DIRECT":deny?"REJECT":"OneVPN",ticket=nonce().substring(0,24);
        long before=hits(rule,target);
        int src=lab.number++;
        String reply=lab.readLocal(lab.test.origin+"profile-wire/"+ticket+"/"+kind+"/"+src);
        JSONObject check=lab.info("route/"+receiver+"/"+ticket);
        long after=hits(rule,target);
        boolean response=("OK-"+src).equals(reply);
        boolean exact=check.getBoolean("arrived");
        int wrong=check.getInt("other"),unplanned=check.getInt("bypass");
        packets.put(object("case",kind,"rule",rule,"target",receiver,"number",ticket,"source",src,
            "response",response,"seen",exact,"hits",after-before,"wrong",wrong,"unplanned",unplanned));
        verify(ticket.equals(check.getString("ticket"))&&response!=deny&&exact!=deny&&wrong==0&&unplanned==0&&
            after==before+1&&current==engine()&&(!deny||reply.equals("ERROR-reply")||reply.equals("ERROR-connect")));
    }
    void noProcessRules()throws Exception{
        JSONArray rules=engine().get("/rules",5000).getJSONArray("rules");
        for(int i=0;i<rules.length();i++){
            JSONObject row=rules.getJSONObject(i);
            String type=row.optString("type").toLowerCase(Locale.ROOT);
            if(type.contains("process")||type.equals("uid")||"steam.exe".equals(row.optString("payload")))
                throw new AssertionError("desktop process rule still reaches Mihomo: "+type);
        }
    }
    void directRules()throws Exception{
        noProcessRules();
        hits("cn","DIRECT");
        hits("onevpn-geosite-cn","DIRECT");
        hits("onevpn-geoip-cn","DIRECT");
    }
    void datagram(boolean deny)throws Exception{
        String kind=deny?"deny":"direct";
        step="udp-"+kind;
        String ticket=nonce().substring(0,24);
        int src=lab.number++;
        long before=hits("allowed.ads.invalid","REJECT");
        String reply=lab.readLocal(lab.test.origin+"profile-wire/"+ticket+"/udp-"+kind+"/"+src);
        JSONObject check=lab.info("udp/"+kind+"/"+ticket);
        long after=hits("allowed.ads.invalid","REJECT");
        packets.put(object("case",step,"number",ticket,"source",src,"hits",after-before,"seen",check.getBoolean("echo")));
        verify(("SENT-"+src).equals(reply)&&ticket.equals(check.getString("message"))&&!check.getBoolean("unexpected")&&
            check.getBoolean("echo")!=deny&&after-before==(deny?1:0));
    }
    void dns()throws Exception{
        choose(label("anytls"));
        JSONArray observations=new JSONArray();
        report.put("dns",observations);
        for(String item:new String[]{"cn/qq.com","inside/inside.test","download/steamcontent.com","community/steamcommunity.com","other/unlisted.invalid"}){
            String[] fields=item.split("/");
            boolean proxy=fields[0].equals("community")||fields[0].equals("other");
            String id=nonce().substring(0,24),name="probe-"+id+"."+fields[1];
            for(int type:new int[]{1,28}){
                String q=type==1?"A":"AAAA",wanted=type==1?"10.0.2.2":"::1";
                step=fields[0]+"-"+q;
                JSONObject response=engine().get("/dns/query?type="+q+"&name="+name,12000);
                JSONArray answers=response.optJSONArray("Answer");
                boolean correct=false;
                for(int i=0;answers!=null&&i<answers.length();i++){
                    JSONObject answer=answers.getJSONObject(i);
                    if(answer.getInt("type")==type&&wanted.equals(answer.getString("data").trim()))correct=true;
                }
                JSONArray rows=lab.info("dns/"+fields[0]+"/"+id+"/"+type).getJSONArray("rows");
                int mask=0;
                boolean proper=true;
                for(int i=0;i<rows.length();i++){
                    JSONObject saw=rows.getJSONObject(i);
                    int j=saw.getInt("index");mask|=1<<j;
                    proper&=saw.getBoolean("proxied")==proxy&&(proxy?(j>=3&&j<=6):j==0||j==2)&&wanted.equals(saw.getString("answer"));
                }
                observations.put(object("case",step,"mask",mask,"question",proper,"answer",correct));
                verify(mask!=0&&proper&&correct&&response.getInt("Status")==0);
            }
        }
        packet("steam","onevpn-steam","anytls");
        packet("cdn","onevpn-steam-download","direct");
    }
    void processPacket(boolean named)throws Exception{
        step=named?"process-named":"process-control";
        Engine current=engine();
        noProcessRules();
        String ticket=nonce().substring(0,24);
        int src=lab.number++;
        long local=hits("onevpn-geosite-cn","DIRECT");
        JSONObject sender=new JSONObject(lab.readLocal(lab.test.origin+"profile-process/"+ticket+"/"+(named?"named":"control")+"/"+src));
        long other=hits("onevpn-geosite-cn","DIRECT")-local;
        // Simple desktop process rules are skipped on Android. Both the
        // sender named steam.exe and the control sender must follow the
        // remaining rules and take the direct geosite-cn route.
        String expected="direct";
        JSONObject check=lab.info("route/"+expected+"/"+ticket);
        boolean response=("OK-"+src).equals(sender.getString("reply"));
        boolean diverted=check.getBoolean("directMatch"),arrived=check.getBoolean("arrived");
        packets.put(object("case",step,"rule",other==1?"onevpn-geosite-cn":"unknown",
            "expected",expected,"target",diverted?"direct":arrived?expected:"unknown",
            "number",ticket,"source",src,"response",response,"seen",arrived,"hits",other,
            "directHits",other,"wrong",check.getInt("other"),"unplanned",check.getInt("bypass"),
            "sender",sender.getString("name"),"uid",sender.getInt("uid"),"pid",sender.getInt("pid")));
        verify(ticket.equals(check.getString("ticket"))&&current==engine());
    }
    void process()throws Exception{
        choose(label("anytls"));
        step="direct-rules";
        directRules();
        lab.observe(sample,"process",report);
        processPacket(true);
        processPacket(false);
        JSONObject named=packets.getJSONObject(0),control=packets.getJSONObject(1);
        step="process-identity";
        verify(named.getString("sender").equals("steam.exe")&&control.getString("sender").equals("app.oneclash.fixture")&&
            named.getInt("uid")==control.getInt("uid")&&named.getInt("uid")!=android.os.Process.myUid()&&
            named.getInt("pid")!=control.getInt("pid"));
        step="process-route";
        for(int i=0;i<2;i++){
            JSONObject packet=packets.getJSONObject(i);
            verify(packet.getBoolean("response")&&packet.getBoolean("seen")&&packet.getInt("wrong")==0&&
                packet.getInt("unplanned")==0&&packet.getString("rule").equals("onevpn-geosite-cn")&&
                packet.getLong("directHits")==1);
        }
    }
    void reject()throws Exception{
        choose(label("anytls"));
        long before=hits("onevpn-ads","REJECT");
        packet("ads","onevpn-ads","deny");
        packet("both","onevpn-ads","deny");
        packet("allow","allowed.ads.invalid","anytls");
        packet("cn","onevpn-geosite-cn","direct");
        verify(hits("onevpn-ads","REJECT")==before+2);
        if(sample.equals("full")){
            choose(label("https"));
            packet("allow","allowed.ads.invalid","https");
            datagram(false);datagram(true);
        }
    }
    JSONObject group(String name)throws Exception{
        return engine().get("/proxies/"+Uri.encode(name),6000);
    }
    String winner(String name)throws Exception{return group(name).getString("now");}
    int count(String key)throws Exception{return lab.info("health/"+key).getInt("count");}
    void control(String action,String key)throws Exception{lab.info("control/"+action+"/"+key);}
    JSONObject measureGroup(String name)throws Exception{
        String address=group(name).getString("testUrl");
        verify(address.matches("https://10[.]0[.]2[.]2:[0-9]+/generate_204"));
        return engine().get("/group/"+Uri.encode(name)+"/delay?timeout=4000&expected=204&url="+Uri.encode(address),12000);
    }
    long interval(String group,String key,long start,long period,int before)throws Exception{
        step="interval-"+period;
        while(count(key)==before&&SystemClock.elapsedRealtime()-start<period+8000)Thread.sleep(200);
        long time=SystemClock.elapsedRealtime()-start;
        report.put("interval"+period,time);
        verify(count(key)>before&&time>=period-4500&&time<=period+8000);
        while(!label(key).equals(winner(group))&&SystemClock.elapsedRealtime()-start<period+12000)Thread.sleep(200);
        verify(label(key).equals(winner(group)));
        return time;
    }
    void health()throws Exception{
        String first=older?"reality":"naive-https",second=older?"anytls":"naive-quic";
        int forbidden=count("https");
        try{
            control("reset",first);
            choose(STABLE);
            long start=SystemClock.elapsedRealtime();
            step="membership";
            JSONObject status=measureGroup(STABLE);
            List<String> expected=new ArrayList<>();
            for(String key:new String[]{"naive-https","naive-quic","reality","anytls","hy2"})
                if(!older||!key.startsWith("naive-"))expected.add(label(key));
            List<String> fast=new ArrayList<>();
            for(String key:(sample.equals("full")?MobileProfiles.ALL:MobileProfiles.FEW))
                if(Arrays.asList(MobileProfiles.FEW).contains(key)&&(!older||!key.startsWith("naive-")))fast.add(label(key));
            verify(expected.equals(strings(group(STABLE).getJSONArray("all")))&&fast.equals(strings(group(FAST).getJSONArray("all"))));
            for(String label:expected)verify(status.getInt(label)>0);
            verify(label(first).equals(winner(STABLE)));
            packet("allow","allowed.ads.invalid",first);
            control("fail",first);
            step="failure";measureGroup(STABLE);
            verify(label(second).equals(winner(STABLE)));
            packet("allow","allowed.ads.invalid",second);
            control("timeout",first);
            step="timeout";
            int priorChecks=count(first);
            long timer=SystemClock.elapsedRealtime();
            status=measureGroup(STABLE);
            long duration=SystemClock.elapsedRealtime()-timer;
            report.put("timeout",duration);
            // The native API can omit a timed-out member. Require a
            // new request at its actual health endpoint, a positive
            // control and the unchanged fallback, never infer from absence.
            report.put("omitted",!status.has(label(first)));
            verify((!status.has(label(first))||status.getInt(label(first))==0)&&duration>=3500&&duration<7000&&
                count(first)>priorChecks&&status.getInt(label(second))>0&&label(second).equals(winner(STABLE)));
            control("reset",first);
            interval(STABLE,first,start,30000,count(first));
            packet("allow","allowed.ads.invalid",first);
            control("fast","anytls");
            choose(FAST);start=SystemClock.elapsedRealtime();
            step="url-test";
            measureGroup(FAST);verify(winner(FAST).equals(label("anytls")));
            packet("allow","allowed.ads.invalid","anytls");
            // Only the test server's response delay changes. Stop at the
            // first eligible sample, even if the native winner is wrong.
            step="tolerance";
            JSONArray attempts=new JSONArray();report.put("timings",attempts);
            boolean reached=false;
            int delay=64;
            for(int i=0;!reached&&i<12;i++){
                if(i!=0){
                    control("fast","anytls");
                    JSONObject reset=measureGroup(FAST);
                    verify(reset.getInt(label("anytls"))+15<reset.getInt(label("reality")));
                }
                verify(winner(FAST).equals(label("anytls")));
                lab.info("compare/"+delay);
                status=measureGroup(FAST);
                int incumbent=status.getInt(label("anytls")),candidate=status.getInt(label("reality"));
                verify(incumbent>0&&candidate>0);
                int delta=incumbent-candidate;
                boolean held=winner(FAST).equals(label("anytls"));
                attempts.put(object("incumbent",incumbent,"candidate",candidate,"delay",delay,"held",held));
                reached=delta>0&&delta<=15;
                if(reached){
                    report.put("difference",delta);
                    verify(held);
                }else delay=Math.max(12,Math.min(100,delay+Math.max(-10,Math.min(10,delta-8))));
            }
            verify(reached);
            // Observe beyond the URL-test group's ten-second cached winner.
            // A new background latency sample would invalidate this comparison.
            long window=SystemClock.elapsedRealtime();
            int oldCount=count("anytls"),newCount=count("reality"),checks=0;
            while(true){
                verify(winner(FAST).equals(label("anytls")));
                checks++;
                if(SystemClock.elapsedRealtime()-window>=10200)break;
                Thread.sleep(250);
            }
            report.put("heldMs",SystemClock.elapsedRealtime()-window).put("checks",checks);
            verify(oldCount==count("anytls")&&newCount==count("reality")&&checks>=3);
            packet("allow","allowed.ads.invalid","anytls");
            control("far",first);
            interval(FAST,"reality",start,60000,count("reality"));
            packet("allow","allowed.ads.invalid","reality");
            verify(count("https")==forbidden);
        }finally{control("reset",first);}
    }
    void measure()throws Exception{
        lab.test.serial(()->app.mode("rule"));
        try{
            check("dns",this::dns);
            check("process",this::process);
            check("reject",this::reject);
            check("health",this::health);
        }finally{lab.test.serial(()->app.mode("global"));}
    }
}
