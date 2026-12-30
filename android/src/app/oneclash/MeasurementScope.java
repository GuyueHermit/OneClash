package app.oneclash;

import java.util.*;

// A source version is local to one engine. Capture only the targets and their
// identities, never endpoint credentials or the original subscription text.
final class MeasurementScope {
    final String owner;
    final long revision;
    final Object session;
    final Map<String,String> kinds=new HashMap<>(),sources=new HashMap<>();
    final Map<String,Long> versions;
    MeasurementScope(OneClash app,Collection<String> names){
        Config.Index index=app.index();Engine child=app.connected;
        owner=app.state.activeId;revision=app.measurementRevision;
        session=child==null&&index!=null?index.versions:child==null?null:child.meter;
        versions=index==null?Collections.emptyMap():index.versions;
        if(index!=null)for(String name:names){
            Config.Node n=index.nodes.get(name);
            if(n!=null&&!n.group){kinds.put(name,n.type);sources.put(name,n.provider);}
        }
    }
    boolean current(OneClash app){
        return revision==app.measurementRevision&&owner.equals(app.state.activeId);
    }
    boolean matches(OneClash app,String key){
        if(!current(app))return false;
        Config.Index index=app.index();Config.Node n=index==null?null:index.nodes.get(key);
        if(n==null||n.group||!n.type.equalsIgnoreCase(kinds.get(key))||!Objects.equals(n.provider,sources.get(key)))return false;
        if(n.provider==null)return true;
        Engine child=app.connected;
        return (child==null?index.versions:child.meter)==session&&versions.containsKey(n.provider)&&
            versions.get(n.provider).equals(index.versions.get(n.provider));
    }
    boolean matchesAll(OneClash app){
        if(!current(app))return false;
        for(String name:kinds.keySet())if(!matches(app,name))return false;
        return true;
    }
}
