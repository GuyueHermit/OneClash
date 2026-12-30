package app.oneclash;

import java.util.*;

// A provider revision belongs to ONE core. An ephemeral proof binds a row
// across two cores without disclosing a provider address or proxy credential.
final class MeasurementScope {
    final String owner;
    final long revision,started=System.currentTimeMillis(),path;
    final Object session;
    final Map<String,String> kinds=new HashMap<>(),sources=new HashMap<>(),proofs=new HashMap<>();
    final Map<String,Long> versions;
    MeasurementScope(OneClash app,Collection<String> names){
        Config.Index index=app.index();Engine child=app.connected;
        owner=app.state.activeId;revision=app.measurementRevision;path=app.pathRevision;
        session=child==null&&index!=null?index.versions:child==null?null:child.meter;
        versions=index==null?Collections.emptyMap():index.versions;
        if(index!=null)for(String name:names){
            Config.Node n=index.nodes.get(name);
            if(n!=null&&!n.group){kinds.put(name,Config.Node.kind(n.type));sources.put(name,n.provider);
                if(n.proof!=null)proofs.put(name,n.proof);}
        }
    }
    boolean current(OneClash app){
        return revision==app.measurementRevision&&owner.equals(app.state.activeId)&&path==app.pathRevision;
    }
    boolean sameMember(Config.Index index,String key){
        Config.Node n=index==null?null:index.nodes.get(key);
        if(n==null||n.group||!Config.Node.kind(n.type).equals(kinds.get(key))||!Objects.equals(n.provider,sources.get(key)))return false;
        return n.provider==null||n.proof!=null&&n.proof.equals(proofs.get(key));
    }
    boolean matches(OneClash app,String key){
        return path==app.pathRevision&&belongs(app,key);
    }
    boolean belongs(OneClash app,String key){
        if(revision!=app.measurementRevision||!owner.equals(app.state.activeId))return false;
        Config.Index index=app.index();
        if(!sameMember(index,key))return false;
        Config.Node n=index.nodes.get(key);
        if(n.provider==null)return true;
        Engine child=app.connected;
        if(!versions.containsKey(n.provider)||!index.versions.containsKey(n.provider))return false;
        // Within the original controller reject even an identical member after
        // a provider revision changed. Across sessions only proofs are comparable.
        return (child==null?index.versions:child.meter)!=session||
            versions.get(n.provider).equals(index.versions.get(n.provider));
    }
    boolean matchesAll(OneClash app){
        if(!current(app))return false;
        for(String name:kinds.keySet())if(!matches(app,name))return false;
        return true;
    }
    Map<String,String> guards(OneClash app,Config.Index probe,List<String> names){
        Map<String,String> result=new HashMap<>();
        for(String name:names){
            if(!matches(app,name)||!sameMember(probe,name))result.put(name,""); // core skips without sending traffic
            else if(sources.get(name)!=null)result.put(name,proofs.get(name));
        }
        return result;
    }
}
