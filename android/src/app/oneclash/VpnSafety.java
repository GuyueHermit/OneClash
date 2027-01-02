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

// Isolate UDP in the adapter. Skip simple desktop process rules on Android;
// keep unresolved process policies fail-closed.
final class VpnSafety {
    static final String REVIEW="这份配置原来使用其他内核。请在「内核更新」中确认使用 Mihomo。";
    static final String PROCESS="无法核实来源应用的进程或 UID，已暂停 VPN 规则模式。";
    static final String GUARDED="Android 无法识别进程，已跳过桌面进程规则；其他规则保持不变。";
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
    // Android has no reliable process identity. Simple top-level
    // PROCESS-NAME/PROCESS-PATH rules can never match with process lookup
    // disabled, so omit only those rules and preserve every other rule
    // (including later DIRECT rules) unchanged. UID, logical, nested and
    // provider-based process dependencies remain fail-closed.
    static JSONArray guarded(JSONObject cfg)throws JSONException{
        if(processRules(new JSONObject().put("sub-rules",cfg.opt("sub-rules")).put("rule-providers",cfg.opt("rule-providers"))))return null;
        JSONArray rows=cfg.optJSONArray("rules"),out=new JSONArray();
        if(rows==null)return null;
        boolean skipped=false,complete=false;
        for(int i=0;i<rows.length();i++){
            String row=rows.getString(i);
            if(process(row)){
                String[] fields=row.split(",",-1);
                if(fields.length!=3||!fields[0].trim().matches("(?i)PROCESS-(NAME|PATH)")||
                    fields[1].trim().isEmpty()||fields[2].trim().isEmpty())return null;
                skipped=true;continue;
            }
            out.put(row);
            if(skipped&&"MATCH".equalsIgnoreCase(row.split(",",2)[0].trim()))complete=true;
        }
        return skipped&&complete?out:null;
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
