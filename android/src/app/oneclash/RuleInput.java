package app.oneclash;

import java.util.*;

// Validate syntax locally. Typing an address must never trigger a DNS lookup.
final class RuleInput {
    static final List<String> TYPES=Arrays.asList("DOMAIN-SUFFIX","DOMAIN","DOMAIN-KEYWORD","IP-CIDR","IP-CIDR6","DST-PORT");
    static final List<String> LABELS=Arrays.asList("域名后缀","完整域名","域名关键词","目标 IPv4 网段","目标 IPv6 网段","目标端口");
    static final String[] EXAMPLES={"example.com","www.example.com","example","192.0.2.0/24","2001:db8::/32","443 或 8000-8100"};
    private static int number(String text,int max){
        if(text.isEmpty()||text.length()>5)return -1;
        int result=0;
        for(int i=0;i<text.length();i++){
            char c=text.charAt(i);if(c<'0'||c>'9')return -1;
            result=result*10+c-'0';
        }
        return result>max?-1:result;
    }
    private static boolean v4(String value){
        String[] parts=value.split("\\.",-1);
        if(parts.length!=4)return false;
        for(String word:parts)
            if(number(word,255)<0||word.length()>1&&word.startsWith("0"))return false;
        return true;
    }
    private static boolean v6(String value){
        int colon=value.lastIndexOf(':');
        if(colon<0)return false;
        if(value.contains(".")){
            if(!v4(value.substring(colon+1)))return false;
            value=value.substring(0,colon+1)+"0:0";
        }
        String[] halves=value.split("::",-1);
        if(halves.length>2)return false;
        int count=0;
        for(String half:halves)if(!half.isEmpty())for(String word:half.split(":",-1)){
            if(!word.matches("[a-fA-F0-9]{1,4}"))return false;
            count++;
        }
        return halves.length==2?count<8:count==8;
    }
    private static boolean network(String value,boolean ipv6){
        String[] pair=value.split("/",-1);
        return pair.length==2&&number(pair[1],ipv6?128:32)>=0&&(ipv6?v6(pair[0]):v4(pair[0]));
    }
    private static boolean ports(String value){
        String[] ranges=value.split("/",-1);
        if(ranges.length>28)return false;
        for(String range:ranges){
            String[] pair=range.split("-",-1);
            int min=number(pair[0],65535);
            if(min<1||pair.length>2||pair.length==2&&number(pair[1],65535)<min)return false;
        }
        return true;
    }
    static String problem(int type,String value){
        if(value.isEmpty())return "请填写匹配内容";
        if(value.length()>240)return "匹配内容不能超过 240 个字";
        if(value.indexOf(',')>=0||value.matches("(?s).*\\p{Cntrl}.*"))return "不能包含逗号或控制符";
        switch(type){
            case 0:case 1:
                if(value.matches(".*[\\s/:?#].*")||value.contains(".."))return "请填写域名，例如 "+EXAMPLES[type];
                break;
            case 2:break;
            case 3:case 4:
                if(!network(value,type==4))return "网段格式有误，例如 "+EXAMPLES[type];
                break;
            case 5:if(!ports(value))return "端口应在 1–65535 之间，例如 443 或 8000-8100";break;
            default:return "请选择规则类型";
        }
        return "";
    }
    static int duplicate(List<String> rules,int editing,int type,String value){
        String prefix=TYPES.get(type)+","+value+",";
        for(int i=0;i<rules.size();i++)
            if(i!=editing&&rules.get(i).regionMatches(true,0,prefix,0,prefix.length()))return i;
        return -1;
    }
    static String description(int position,int duplicate,String chosen,String other){
        String existing="原第 "+(duplicate+1)+" 条";
        return position<0||position<duplicate?"保存后将优先使用 "+chosen+"，"+existing+"为 "+other+"。":
            "保存后仍优先使用第 "+(duplicate+1)+" 条的 "+other+"，本条不会命中。";
    }
}
