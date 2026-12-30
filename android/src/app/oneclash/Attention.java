package app.oneclash;

import android.view.*;
import android.widget.*;
import java.text.SimpleDateFormat;
import java.util.*;
import static app.oneclash.Design.WRAP;

// A short, process-local list of problems. No references to Activities, editors,
// downloads or profiles. A delayed click can dismiss only the issue it showed.
final class Attention {
    enum Source { CONFIG, VPN, CHECK, DOWNLOAD, INSTALL, MEASURE, OPERATION }
    static final class Issue {
        final Source source;
        final String text;
        final long at=System.currentTimeMillis();
        Issue(Source source,String message){
            this.source=source;
            text=message.replaceAll("(?i)[a-z][a-z0-9+.-]*://\\S+","[地址已隐藏]")
                .replaceAll("(?i)\\b(authorization|token|password|secret|private-key|api[_-]?key)\\s*[:=]\\s*.*","$1=•••");
        }
    }
    private final ArrayList<Issue> issues=new ArrayList<>();
    private final OneClash app;
    Attention(OneClash app){this.app=app;}
    synchronized Issue latest(){return issues.isEmpty()?null:issues.get(issues.size()-1);}
    synchronized void show(Source source,String message){
        Issue issue=new Issue(source,message);
        issues.removeIf(row->row.source==source&&(source!=Source.OPERATION||row.text.equals(issue.text)));
        issues.add(issue);
        app.record(issue.text);publish();
    }
    synchronized void resolve(Source source){
        if(issues.removeIf(row->row.source==source))publish();
    }
    synchronized void dismiss(Issue current){
        if(current.source!=Source.CONFIG&&issues.remove(current))publish();
    }
    private void publish(){
        Issue latest=latest();
        app.error=latest==null?"":latest.text;
        app.change();
    }
    void add(MainActivity a,LinearLayout parent){
        Issue current=latest();if(current==null)return;
        Design d=a.ui;
        LinearLayout card=d.panel();
        String time=new SimpleDateFormat("HH:mm",Locale.ROOT).format(new Date(current.at));
        TextView text=d.body(time+"   "+current.text,d.bad);
        text.setTag("issue.text");text.setAccessibilityHeading(true);
        d.put(card,text,0);
        LinearLayout actions=d.row();
        boolean retry=current.source==Source.CHECK&&app.download==null&&!app.installing;
        TextView help=d.button(retry?"重试检查":"运行诊断",false,retry?app::checkUpdate:a.dialogs::diagnostics);
        help.setTag("issue.action");
        d.stretch(actions,help,WRAP);
        if(current.source!=Source.CONFIG){
            d.gap(actions,8);
            TextView close=d.button("关闭提示",false,()->dismiss(current));close.setTag("issue.dismiss");
            d.stretch(actions,close,WRAP);
        }
        d.put(card,actions,8);d.put(parent,card,0);d.space(parent,12);
    }
}
