package app.oneclash;

import java.util.List;
import java.util.Locale;

// Lazily normalize only the current page's catalogue. Rule strings are
// immutable. Check the source at each index in case an update replaced it.
final class RuleFilter {
    private final String[] source,lower;
    private int available=1<<20;

    RuleFilter(int count){
        source=new String[Math.min(count,16384)];lower=new String[source.length];
    }
    void find(List<String> rules,String key,List<String> output){
        int i=0;
        for(String line:rules){
            String folded;
            if(i<source.length&&source[i]==line)folded=lower[i];
            else{
                folded=line.toLowerCase(Locale.ROOT);
                if(i<source.length){
                    if(lower[i]!=null)available+=lower[i].length();
                    if(folded.length()<=available){
                        source[i]=line;lower[i]=folded;available-=folded.length();
                    }else source[i]=lower[i]=null;
                }
            }
            if(folded.contains(key))output.add(line);
            i++;
        }
    }
}
