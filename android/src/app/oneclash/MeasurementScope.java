package app.oneclash;

import java.util.*;

// A provider revision belongs to ONE core. An ephemeral proof binds a row
// across two cores without disclosing a provider address or proxy credential.
final class MeasurementScope {
    final String owner,runtime;
    private String binary="",identity="尚未核验测速内核";
    String identity(){return identity;}
    boolean measuredBy(Engine sample){
        return sample!=null&&owner.equals(sample.profileId)&&runtime.equals(sample.runtime)&&binary.equals(sample.binary());
    }
    void bind(Engine probe,Engine live)throws java.io.InterruptedIOException{
        if(!binary.isEmpty()||!owner.equals(probe.profileId)||!runtime.equals(probe.runtime)||
           probe.binary()==null||!probe.binary().matches("[a-f0-9]{64}")||live!=null&&
           (!owner.equals(live.profileId)||!runtime.equals(live.runtime)||!probe.version.equals(live.version)||
            !probe.binary().equals(live.binary())))throw new java.io.InterruptedIOException();
        binary=probe.binary();identity=probe.identity();
    }
    final long revision,started=System.currentTimeMillis(),path;
    final Object session;
    final Map<String,String> kinds=new HashMap<>(),sources=new HashMap<>(),proofs=new HashMap<>();
    private final Map<String,String> targets=new HashMap<>(),groups=new HashMap<>(),choices=new HashMap<>();
    private final Map<String,List<String>> members=new HashMap<>();
    private final Map<String,byte[]> definitions=new HashMap<>();
    final Map<String,Long> versions;
    MeasurementScope(OneClash app,Collection<String> names){
        Config.Index index=app.index();Engine child=app.connected;
        owner=app.state.activeId;revision=app.measurementRevision;path=app.pathRevision;
        session=child==null&&index!=null?index.versions:child==null?null:child.meter;
        versions=index==null?Collections.emptyMap():index.versions;
        Profile profile=app.state.active();
        runtime=profile==null?"":profile.runtime;
        if(index!=null)for(String name:names){
            String target=index.probeTarget(name,profile,child!=null);
            if(target==null)continue;
            targets.put(name,target);
            if(!name.equals(target)){
                Config.Node group=index.nodes.get(name);
                groups.put(name,Config.Node.kind(group.type));
                members.put(name,new ArrayList<>(group.members));
                choices.put(name,group.now);
            }
            Config.Node n=index.nodes.get(target);
            kinds.put(name,Config.Node.kind(n.type));sources.put(name,n.provider);
            if(n.proof!=null)proofs.put(name,n.proof);
            else if(n.provider==null)definitions.put(name,definition(profile,target));
        }
    }
    boolean current(OneClash app){
        return revision==app.measurementRevision&&owner.equals(app.state.activeId)&&path==app.pathRevision;
    }
    boolean sameMember(Config.Index index,String key){
        String target=targets.get(key);
        if(index==null||target==null||!index.probeLeaf(target))return false;
        if(groups.containsKey(key)){
            Config.Node group=index.nodes.get(key);
            if(group==null||!group.automatic||group.restriction!=null||!groups.get(key).equals(Config.Node.kind(group.type))||
                !members.get(key).equals(group.members))return false;
        }
        Config.Node n=index.nodes.get(target);
        if(!Config.Node.kind(n.type).equals(kinds.get(key))||!Objects.equals(n.provider,sources.get(key)))return false;
        return n.provider==null||n.proof!=null&&n.proof.equals(proofs.get(key));
    }
    private boolean selected(OneClash app,Config.Index index,String key){
        return sameMember(index,key)&&(!groups.containsKey(key)||choices.get(key).equals(index.nodes.get(key).now)&&
            targets.get(key).equals(index.probeTarget(key,app.state.active(),app.connected!=null)));
    }
    private static byte[] definition(Profile profile,String key){
        Config.Node source=profile==null||profile.index==null?null:profile.index.nodes.get(key);
        return source==null?null:source.definition;
    }
    // History can survive a network change or an edit to an unrelated node.
    // Across revisions a bare static name and protocol never authorize a retry.
    boolean canRetry(OneClash app,String key){
        if(!owner.equals(app.state.activeId)||!selected(app,app.index(),key))return false;
        if(sources.get(key)!=null||revision==app.measurementRevision)return true;
        byte[] prior=definitions.get(key);
        return prior!=null&&Arrays.equals(prior,definition(app.state.active(),targets.get(key)));
    }
    boolean matches(OneClash app,String key){
        return path==app.pathRevision&&belongs(app,key);
    }
    boolean belongs(OneClash app,String key){
        if(revision!=app.measurementRevision||!owner.equals(app.state.activeId))return false;
        Config.Index index=app.index();
        if(!selected(app,index,key))return false;
        Config.Node n=index.nodes.get(targets.get(key));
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
    String target(OneClash app,Config.Index probe,String key){
        // The isolated probe has no automatic health checks. Validate its directory
        // against the live selection and address the captured proxy directly.
        synchronized(app){
            return matches(app,key)&&sameMember(probe,key)?targets.get(key):null;
        }
    }
}
