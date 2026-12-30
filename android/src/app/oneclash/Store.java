package app.oneclash;

import android.content.Context;
import android.security.keystore.*;
import android.util.AtomicFile;
import java.io.*;
import java.security.*;
import java.util.*;
import java.util.zip.*;
import javax.crypto.*;
import javax.crypto.spec.GCMParameterSpec;
import org.json.*;
import static app.oneclash.Util.*;

// Snapshots are copied on the serial worker. Publish to the UI only after
// Android's atomic write has completed. Key material stays in AndroidKeyStore.
final class Store {
    static final class State {
        final ArrayList<Profile> profiles=new ArrayList<>();
        Capacity capacity;
        String activeId="",mode="rule",test=TEST_URL,theme="system";
        boolean reconnect=true,illustration=true,systemHeadings,invalidTest;
        State(){}
        State(State s){systemHeadings=s.systemHeadings;illustration=s.illustration;reconnect=s.reconnect;profiles.addAll(s.profiles);activeId=s.activeId;mode=s.mode;test=s.test;theme=s.theme;}
        Profile profile(String id){for(Profile p:profiles)if(p.id.equals(id))return p;return null;}
        Profile active(){return profile(activeId);}
        void put(Profile p,boolean use){
            Profile prior=profile(p.id);
            if(prior==null)profiles.add(p);else profiles.set(profiles.indexOf(prior),p);
            if(use||active()==null)activeId=p.id;
        }
        JSONObject json(){
            JSONArray list=new JSONArray();
            for(Profile p:profiles)list.put(p.encode());
            return header(list);
        }
        JSONObject header(JSONArray list){
            return object("profiles",list,"active",activeId,"mode",mode,"test",test,"theme",theme,"reconnect",reconnect,"illustration",illustration,"systemHeadings",systemHeadings);
        }
    }
    private final Context context;
    private final AtomicFile file,usage;
    private static final String KEY="OneClash.vault.v1";
    Store(Context c){
        context=c;file=new AtomicFile(new File(c.getNoBackupFilesDir(),"profiles.dat"));
        usage=new AtomicFile(new File(c.getNoBackupFilesDir(),"usage.dat"));
    }
    File dir(String id,String type){
        return new File(new File(context.getNoBackupFilesDir(),"engine/"+UUID.fromString(id)),type);
    }
    File profileDir(Profile p){return dir(p.id,"main").getParentFile();}
    void clearCache(Profile p)throws IOException{
        // /data/user/0 is an alias on some Android builds. Validate the
        // canonical parent rather than rejecting Android's own alias.
        File base=context.getNoBackupFilesDir().getCanonicalFile();
        File expected=new File(base,"engine");
        File root=profileDir(p);
        if(!expected.equals(root.getParentFile().getCanonicalFile())||!root.getName().equals(UUID.fromString(p.id).toString()))
            throw new Problem("缓存路径异常");
        deletePrivate(root);
    }
    private SecretKey key(boolean create)throws Exception{
        KeyStore ks=KeyStore.getInstance("AndroidKeyStore");
        ks.load(null);
        if(ks.containsAlias(KEY))return (SecretKey)ks.getKey(KEY,null);
        if(!create)throw new Problem("无法解密本机配置，已保留原始数据");
        KeyGenerator kg=KeyGenerator.getInstance("AES","AndroidKeyStore");
        kg.init(new KeyGenParameterSpec.Builder(KEY,KeyProperties.PURPOSE_ENCRYPT|KeyProperties.PURPOSE_DECRYPT)
            .setKeySize(256).setBlockModes(KeyProperties.BLOCK_MODE_GCM)
            .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).build());
        return kg.generateKey();
    }
    private JSONObject open(AtomicFile target)throws Exception{
        if(!target.getBaseFile().exists()&&!new File(target.getBaseFile()+".bak").exists())return null;
        byte[] raw=read(target.openRead(),32*1024*1024);
        if(raw.length<28)throw new Problem("本机配置不完整，已保留原始数据");
        Cipher cipher=Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.DECRYPT_MODE,key(false),new GCMParameterSpec(128,raw,0,12));
        if(target==usage)cipher.updateAAD(bytes("OneClash.usage.v1"));
        byte[] packed=cipher.doFinal(raw,12,raw.length-12);
        return new JSONObject(text(read(new GZIPInputStream(new ByteArrayInputStream(packed)),Capacity.LIMIT)));
    }
    synchronized JSONObject openUsage()throws Exception{return open(usage);}
    synchronized void saveUsage(JSONObject data)throws Exception{seal(usage,bytes(data.toString()));}
    synchronized State load()throws Exception{
        State state=new State();
        JSONObject data=open(file);if(data==null)return state;
        state.reconnect=data.optBoolean("reconnect",true);
        state.mode=data.optString("mode","rule");state.activeId=data.optString("active");
        state.test=data.optString("test",TEST_URL);state.theme=data.optString("theme","system");
        state.illustration=data.optBoolean("illustration",true);
        state.systemHeadings=data.optBoolean("systemHeadings",false);
        try{Benchmark.checkUrl(state.test,"响应地址");}
        catch(Problem ignored){state.test=TEST_URL;state.invalidTest=true;}
        JSONArray list=data.getJSONArray("profiles");
        for(int i=0;i<list.length();i++){
            Profile p=new Profile(list.getJSONObject(i));
            if(state.profile(p.id)!=null)throw new Problem("配置编号重复，已保留原始数据");
            try{p.index=Config.index(p);}catch(Exception ignored){}
            state.profiles.add(p);
        }
        state.capacity=Capacity.measure(state);
        return state;
    }
    synchronized void save(State s)throws Exception{
        Benchmark.checkUrl(s.test,"响应地址");
        Capacity space=Capacity.measure(s);space.check();
        // Never build a second 28 MiB UTF-16 document and UTF-8 copy at once.
        // Keep the existing JSONObject schema and authenticated vault format.
        ByteArrayOutputStream buf=new ByteArrayOutputStream();
        try(GZIPOutputStream zip=new GZIPOutputStream(buf)){
            JSONObject meta=s.header(null);meta.remove("profiles");
            byte[] start=bytes("{\"profiles\":[");
            byte[] end=bytes("],"+meta.toString().substring(1));
            long count=start.length+end.length;
            zip.write(start);
            boolean first=true;
            for(Profile p:s.profiles){
                if(!first){zip.write(',');count++;}
                byte[] row=bytes(p.encode().toString());
                zip.write(row);count+=row.length;first=false;
            }
            zip.write(end);
            if(count!=space.total)throw new Problem("配置容量复核不一致，已保留原配置");
        }
        write(file,buf);
        s.capacity=space;
    }
    private void seal(AtomicFile target,byte[] plain)throws Exception{
        if(plain.length>Capacity.LIMIT)throw new Problem("统计记录过大，请检查本机存储");
        ByteArrayOutputStream buf=new ByteArrayOutputStream();
        try(GZIPOutputStream zip=new GZIPOutputStream(buf)){zip.write(plain);}
        write(target,buf);
    }
    private void write(AtomicFile target,ByteArrayOutputStream buf)throws Exception{
        Cipher cipher=Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.ENCRYPT_MODE,key(true));
        if(target==usage)cipher.updateAAD(bytes("OneClash.usage.v1"));
        byte[] sealed=cipher.doFinal(buf.toByteArray());
        byte[] iv=cipher.getIV();
        if(iv.length!=12)throw new IOException();
        FileOutputStream out=target.startWrite();
        try{
            out.write(iv);out.write(sealed);
            out.flush();out.getFD().sync();
            target.finishWrite(out);
        }
        catch(Exception e){target.failWrite(out);throw e;}
        // AtomicFile.finishWrite returns void. Confirm it published this record,
        // not a previous revision restored by the platform after a rename failed.
        try(FileInputStream committed=target.openRead()){
            byte[] start=new byte[iv.length];
            new DataInputStream(committed).readFully(start);
            if(!Arrays.equals(iv,start)||committed.getChannel().size()!=iv.length+sealed.length)
                throw new Problem("配置未能写入，请检查存储空间后重试");
        }
    }
}
