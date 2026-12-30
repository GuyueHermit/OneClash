package app.oneclash;

import java.util.*;

// In-memory only. No URLs, filters or credentials are copied into the
// activity's saved instance state or the encrypted subscription model.
final class Navigation {
    static final class Position {
        String filter="",first="",focused="",action="",proof="";
        boolean spoken;
        int offset,scroll,inset,start,end;
        boolean editing,stars;
        int order;
        void top(){offset=scroll=inset=0;first=focused=action=proof="";spoken=false;}
        void reset(){filter="";stars=editing=false;top();}
        int locate(List<String> results,int step){
            if(!first.isEmpty()){
                int slot=results.indexOf(first);
                if(slot<0)top();else offset=slot/step*step;
            }
            if(offset>=results.size())top();
            return offset;
        }
    }
    static final class Visit {
        String group="";
        int source=-1;
        final Deque<String> parents=new ArrayDeque<>();
        final Map<String,Position> byGroup=new HashMap<>();
        Position here(){return byGroup.computeIfAbsent(group,k->new Position());}
        boolean canReturn(){return !parents.isEmpty()||source>=0;}
        boolean open(String target,boolean child){
            if(child){
                if(group.equals(target)||parents.contains(target)||parents.size()>=16)return false;
                parents.push(group);
            }else parents.clear();
            group=target;
            return true;
        }
        void resolve(Config.Index index,String mode){
            if(index==null)return;
            while(!visible(index,group)&&!parents.isEmpty())group=parents.pop();
            if(visible(index,group))return;
            group=index.preferred(mode);
            if(!visible(index,group))group=index.groups.stream().filter(n->visible(index,n)).findFirst().orElse("");
        }
        static boolean visible(Config.Index index,String name){
            Config.Node node=index.nodes.get(name);
            return node!=null&&node.group&&!node.hidden;
        }
    }
    static final class ProfileView {
        final Visit ordinary=new Visit();
        final Position subscriptions=new Position();
        final int[] scroll=new int[5];
        String ruleId="";
        int ruleSource=-1;
    }
    final Position settings=new Position();
    final Map<String,ProfileView> byProfile=new HashMap<>();
    final Map<String,Position> byRule=new HashMap<>();
    ProfileView profile=new ProfileView();
    Visit temporary;
    String active="";
    private final Map<String,Integer> order=new HashMap<>();
    private boolean frozen;
    void bind(OneClash app){
        Store.State state=app.state;
        if(!state.activeId.equals(active)){
            active=state.activeId;temporary=null;frozen=false;order.clear();
            profile=byProfile.computeIfAbsent(active,k->new ProfileView());
        }
        byProfile.keySet().removeIf(id->state.profile(id)==null);
        byRule.keySet().removeIf(id->state.profile(id)==null);
        if(state.profile(profile.ruleId)==null)profile.ruleId=active;
        visit().resolve(app.index(),state.mode);
        if(app.testing)freeze(app);else if(frozen){order.clear();frozen=false;}
    }
    void freeze(OneClash app){
        if(frozen)return;
        Config.Index index=app.index();
        if(index!=null)for(String key:index.nodes.keySet())order.put(key,rank(app.delay(key)));
        frozen=true;
    }
    private static int rank(Integer value){return value==null||value<=0?Integer.MAX_VALUE:value;}
    int rank(OneClash app,String key){return frozen?order.getOrDefault(key,Integer.MAX_VALUE):rank(app.delay(key));}
    Visit visit(){return temporary==null?profile.ordinary:temporary;}
    Position rules(){return byRule.computeIfAbsent(profile.ruleId,k->new Position());}
    void leave(int destination){
        if(destination!=1)temporary=null;
        if(destination!=3)profile.ruleSource=-1;
    }
    void jump(int source,String target,String member){
        temporary=new Visit();
        temporary.source=source==1?0:source;
        temporary.group=target==null?"":target;
        if(member!=null)temporary.here().first=member;
    }
    // The window manager consumes IME and dialog back first. Both platform
    // callbacks then use this exact same transition, never a synthetic key.
    int back(int page){
        if(page==1){
            Visit visit=visit();Position spot=visit.here();
            if(!spot.filter.isEmpty()||spot.stars||spot.editing){spot.reset();return 1;}
            if(!visit.parents.isEmpty()){visit.group=visit.parents.pop();return 1;}
            if(visit.source>=0)return visit.source;
        }
        if(page==3){
            Position spot=rules();
            if(!spot.filter.isEmpty()||spot.editing){spot.reset();return 3;}
            if(profile.ruleSource>=0)return profile.ruleSource;
        }
        return page==0?-1:0;
    }
}
