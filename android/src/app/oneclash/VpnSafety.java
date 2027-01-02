package app.oneclash;

import android.content.pm.ApplicationInfo;
import android.os.Build;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.util.regex.Pattern;
import org.json.*;
import org.yaml.snakeyaml.*;
import org.yaml.snakeyaml.constructor.SafeConstructor;
import org.yaml.snakeyaml.events.*;
import static app.oneclash.Util.Problem;

// Isolate UDP in the adapter. Keep unresolved process policies fail-closed.
final class VpnSafety {
    static final String REVIEW="这份配置原来使用其他内核。请在「内核更新」中确认使用 Mihomo。";
    static final String PROCESS="无法核实来源应用的进程或 UID，已暂停 VPN 规则模式。";
    static final String GUARDED="Android 不能可靠识别进程。进程规则与后续规则出口不一致时会拒绝该请求，避免误直连。";
    private VpnSafety(){}
    // Detect dependencies only. Never translate a process name into an app
    // UID or evaluate the rule here: two processes can share the same UID.
    private static final Pattern IDENTITY=Pattern.compile("(?i)(?:^|\\()[\\s\\uFEFF]*(?:UID|PROCESS-(?:NAME|PATH)(?:-REGEX|-WILDCARD)?)\\s*,");
    private static final Pattern LOGICAL=Pattern.compile("(?i)^[\\s\\uFEFF]*(?:AND|OR|NOT|SUB-RULE)\\s*,");
    static boolean process(String rule){
        java.util.regex.Matcher match=IDENTITY.matcher(rule);
        return match.find()&&(match.start()==0||LOGICAL.matcher(rule).find());
    }
    private static final String[] STEAM={"steam.exe","steamwebhelper.exe","steam","steamwebhelper","steam_osx"};
    // Only the two exact, ordered subscription blocks qualify. The grant
    // identifies a specific layout, never arbitrary process names or a title.
    static int desktopSteam(JSONObject plan,int grant)throws JSONException{
        JSONArray rows=plan.getJSONArray("rules");
        int start=-1,length=0;
        for(int i=0;i<rows.length();i++){
            if(!"PROCESS-NAME,steam.exe,OneVPN".equals(rows.opt(i)))continue;
            if(start>=0)return 0;
            boolean paired="PROCESS-NAME,steam.exe,REJECT".equals(rows.opt(i+1));
            int anchor=i-(paired?3:2);
            if(!"RULE-SET,onevpn-steam-download,DIRECT".equals(rows.opt(anchor))||
                !"RULE-SET,onevpn-steam,OneVPN".equals(rows.opt(anchor+1))||
                paired&&!"RULE-SET,onevpn-steam,REJECT".equals(rows.opt(anchor+2)))return 0;
            int next=i;
            for(String name:STEAM){
                String prefix="PROCESS-NAME,"+name+",";
                if(!(prefix+"OneVPN").equals(rows.opt(next++))||paired&&!(prefix+"REJECT").equals(rows.opt(next++)))return 0;
            }
            start=i;length=next-i;
        }
        if(length!=0&&grant==length){
            JSONArray kept=new JSONArray();
            for(int i=0;i<rows.length();i++)if(i<start||i>=start+length)kept.put(rows.get(i));
            plan.put("rules",kept);
        }
        return length;
    }
    private static boolean process(JSONArray rows){
        if(rows!=null)for(int i=0;i<rows.length();i++)if(process(rows.optString(i)))return true;
        return false;
    }
    static boolean processRules(JSONObject data){
        if(process(data.optJSONArray("rules")))return true;
        JSONObject sub=data.optJSONObject("sub-rules"),sets=data.optJSONObject("rule-providers");
        for(String name:Util.names(sub))if(process(sub.optJSONArray(name)))return true;
        for(String name:Util.names(sets)){
            JSONObject entry=sets.optJSONObject(name);
            if(entry!=null&&"classical".equalsIgnoreCase(entry.optString("behavior"))&&
                process(entry.optJSONArray("payload")))return true;
        }
        return false;
    }
    // Inspect only classical text and YAML rule sets. Leave MRS, domain and
    // CIDR inputs as opaque bytes for the selected Mihomo.
    static boolean processFile(String format,byte[] raw)throws IOException{
        if("mrs".equalsIgnoreCase(format))return false;
        try(BufferedReader input=new BufferedReader(new InputStreamReader(new ByteArrayInputStream(raw),StandardCharsets.UTF_8))){
            if("text".equalsIgnoreCase(format)){
                for(String line;(line=input.readLine())!=null;)if(process(line))return true;
            }else{
                LoaderOptions options=new LoaderOptions();
                options.setCodePointLimit(raw.length+1);
                for(Event item:new Yaml(new SafeConstructor(options)).parse(input))
                    if(item instanceof ScalarEvent&&process(((ScalarEvent)item).getValue()))return true;
            }
        }catch(org.yaml.snakeyaml.error.YAMLException invalid){
            // Keep the native preflight authoritative for malformed data.
            return true;
        }
        return false;
    }
    static void checkMode(String mode,boolean processRules,boolean experiment)throws Problem{
        if(!experiment&&processRules&&"rule".equalsIgnoreCase(mode))throw new Problem(PROCESS);
    }
    static boolean affected(JSONObject dns){
        return dns==null||"fake-ip".equalsIgnoreCase(dns.optString("enhanced-mode","fake-ip").trim());
    }
    // Only a testOnly APK on the named emulator family may collect a failure
    // trace. This compile-time flag is false for dev and distribution builds.
    static boolean laboratory(OneClash app){
        return FactoryBuild.EMULATOR_TEST&&"ranchu".equals(Build.HARDWARE)&&
            "app.oneclash.sandbox".equals(app.getPackageName())&&
            (app.getApplicationInfo().flags&ApplicationInfo.FLAG_TEST_ONLY)!=0;
    }
    // An unknown process match is a possible outcome, never a negative
    // match. Keep earlier decisions. After a process test, permit only a
    // result that agrees with every possible process match; reject conflicts.
    // Logical, nested and provider-based process rules require a real identity.
    static JSONArray guarded(JSONObject cfg)throws JSONException{
        if(processRules(new JSONObject().put("sub-rules",cfg.opt("sub-rules")).put("rule-providers",cfg.opt("rule-providers"))))return null;
        JSONArray rows=cfg.optJSONArray("rules"),out=new JSONArray();
        String possible=null;
        if(rows==null)return null;
        boolean complete=false;
        for(int i=0;i<rows.length();i++){
            String row=rows.getString(i);
            if(process(row)){
                String[] fields=row.split(",",-1);
                if(fields.length!=3||!fields[0].trim().matches("(?i)PROCESS-(NAME|PATH)")||
                    fields[1].trim().isEmpty()||fields[2].trim().isEmpty())return null;
                String policy=fields[2].trim();
                if(possible!=null&&!possible.equals(policy))return null;
                possible=policy;continue;
            }
            if(possible==null){out.put(row);continue;}
            String[] pieces=row.split(",",-1);
            String kind=pieces[0].trim().toUpperCase(java.util.Locale.ROOT);
            int action="MATCH".equals(kind)?1:2;
            if(action==2&&!kind.matches("DOMAIN(-SUFFIX|-KEYWORD|-WILDCARD)?|IP-CIDR6?|GEOIP|GEOSITE|RULE-SET|DST-PORT|NETWORK"))return null;
            if(pieces.length<action+1||pieces.length>action+2||
                pieces.length==action+2&&!"no-resolve".equalsIgnoreCase(pieces[action+1].trim()))return null;
            if(action==1)complete=true;
            if(!possible.equals(pieces[action].trim()))pieces[action]="REJECT";
            out.put(String.join(",",pieces));
        }
        return possible!=null&&complete?out:null;
    }
    static String warning(OneClash app,Profile profile){
        if(profile==null)return "";
        if(profile.review)return REVIEW;
        if(profile.index==null)return "";
        return profile.index.processRules&&!profile.index.guarded&&"rule".equals(app.state.mode)?PROCESS:"";
    }
    static void check(JSONObject plan,boolean experiment)throws Problem{
        boolean unresolved=processRules(plan);
        if(unresolved)try{unresolved=guarded(plan)==null;}catch(JSONException invalid){throw new Problem(PROCESS);}
        checkMode(plan.optString("mode","rule"),unresolved,experiment);
    }
}
