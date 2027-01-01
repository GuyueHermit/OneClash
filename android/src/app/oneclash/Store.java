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
            return object("format",2,"profiles",list,"active",activeId,"mode",mode,"test",test,"theme",theme,"reconnect",reconnect,"illustration",illustration,"systemHeadings",systemHeadings);
        }
    }
    private final Context context;
    private final AtomicFile file,usage,reports;
    private byte[] previousReports;
    private static final String KEY="OneClash.vault.v1";
    Store(Context c){
        context=c;file=new AtomicFile(new File(c.getNoBackupFilesDir(),"profiles.dat"));
        usage=new AtomicFile(new File(c.getNoBackupFilesDir(),"usage.dat"));
        reports=new AtomicFile(new File(c.getNoBackupFilesDir(),"measurements.dat"));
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
    private static void checkTarget(AtomicFile target)throws IOException{
        for(String suffix:Arrays.asList("",".bak",".new")){
            File path=new File(target.getBaseFile()+suffix);
            if(java.nio.file.Files.isSymbolicLink(path.toPath())||path.exists()&&!path.isFile())throw new IOException();
        }
    }
    private byte[] encrypted(AtomicFile target)throws Exception{
        checkTarget(target);
        if(!target.getBaseFile().exists()&&!new File(target.getBaseFile()+".bak").exists())return null;
        return readRecord(target,target==reports?MeasurementHistory.LIMIT+65536:32*1024*1024);
    }
    private static byte[] readRecord(AtomicFile target,int limit)throws IOException{
        try(FileInputStream stream=target.openRead()){
            long length=stream.getChannel().size();
            if(length<=0||length>limit)throw new IOException("本机存储记录大小无效");
            byte[] data=new byte[(int)length];
            new DataInputStream(stream).readFully(data);
            if(stream.read()!=-1)throw new IOException("读取时记录已变化");
            return data;
        }
    }
    private static final int CHUNK=64*1024;
    private static byte[] authenticated(Cipher cipher,DataInputStream source,int length)throws Exception{
        // Stream ciphertext. Keep output private until the entire record
        // authenticates. AndroidKeyStore normally returns it all in doFinal.
        int expected=length-16,written=0;
        byte[] block=new byte[Math.min(length,CHUNK)],pending=null;
        try{
            while(length>CHUNK){
                source.readFully(block);
                byte[] part=cipher.update(block);
                if(part!=null&&part.length!=0){
                    if(pending==null)pending=new byte[expected];
                    System.arraycopy(part,0,pending,written,part.length);
                    written+=part.length;
                    Arrays.fill(part,(byte)0);
                }
                length-=CHUNK;
            }
            source.readFully(block,0,length);
            if(source.read()!=-1)throw new IOException("读取时记录已变化");
            byte[] last=cipher.doFinal(block,0,length);
            if(written+last.length!=expected)throw new IOException("解密记录长度不符");
            if(pending==null)return last;
            System.arraycopy(last,0,pending,written,last.length);
            byte[] result=pending;pending=null;return result;
        }finally{if(pending!=null)Arrays.fill(pending,(byte)0);}
    }
    private JSONObject open(AtomicFile target)throws Exception{return decode(target,encrypted(target));}
    private JSONObject decode(AtomicFile target,byte[] raw)throws Exception{
        if(raw==null)return null;
        if(raw.length<28)throw new Problem("本机配置不完整，已保留原始数据");
        Cipher cipher=Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.DECRYPT_MODE,key(false),new GCMParameterSpec(128,raw,0,12));
        if(target==usage)cipher.updateAAD(bytes("OneClash.usage.v1"));
        if(target==reports)cipher.updateAAD(bytes("OneClash.measurements.v1"));
        DataInputStream input=new DataInputStream(new ByteArrayInputStream(raw,12,raw.length-12));
        byte[] packed=authenticated(cipher,input,raw.length-12);
        return new JSONObject(text(read(new GZIPInputStream(new ByteArrayInputStream(packed)),target==reports?MeasurementHistory.LIMIT:Capacity.LIMIT)));
    }
    // Separate authenticated resources keep large binary MRS data out of
    // the profile JSON and its capacity budget. Names and AAD are bound to
    // this profile and the exact remote request, including private headers.
    private File sealed(Profile p,boolean create)throws IOException{
        File parent=context.getNoBackupFilesDir().getCanonicalFile();
        for(String level:Arrays.asList("engine",UUID.fromString(p.id).toString(),"sealed")){
            File folder=new File(parent,level);
            if(java.nio.file.Files.isSymbolicLink(folder.toPath())||!folder.getCanonicalFile().equals(folder))
                throw new IOException("快照目录无效");
            if(!folder.exists()&&!create)return null;
            if(!folder.isDirectory()&&(!create||!folder.mkdir()))throw new IOException("快照目录无效");
            parent=folder;
        }
        return parent;
    }
    private AtomicFile resource(Profile p,String key)throws Exception{
        if(!key.matches("[0-9a-f]{64}"))throw new Problem("快照标识无效");
        File root=sealed(p,true),target=new File(root,key);
        AtomicFile file=new AtomicFile(target);
        checkTarget(file);
        return file;
    }
    // Only prune under this profile's writer lease. An unreadable receipt or
    // legacy backup stops collection. Unknown, linked and partial files stay.
    private Set<String> backupOwners;
    private synchronized boolean ownsBackup(Profile p)throws Exception{
        if(backupOwners==null){
            Set<String> owned=new HashSet<>();
            File folder=context.getNoBackupFilesDir();
            String[] files=folder.list();
            if(files==null)throw new IOException();
            for(String name:files){
                if(!name.matches("profiles-before-v2(-[0-9a-f]{64})?[.]dat([.]bak)?"))continue;
                JSONObject data=open(new AtomicFile(new File(folder,name.replaceFirst("[.]bak$",""))));
                if(data==null)continue;
                JSONArray list=data.getJSONArray("profiles");
                for(int n=0;n<list.length();n++){
                    JSONObject row=list.getJSONObject(n);
                    if(!row.optString("snapshot").isEmpty()||!row.optString("alternateSnapshot").isEmpty())
                        owned.add(row.getString("id"));
                }
            }
            backupOwners=owned;
        }
        return backupOwners.contains(p.id);
    }
    void prune(Profile p)throws Exception{
        File folder=sealed(p,false);
        if(folder==null||ownsBackup(p))return;
        Set<String> keep=ProviderFiles.references(this,p);
        File[] files=folder.listFiles();
        if(files==null)throw new IOException();
        for(File file:files){
            String key=file.getName();
            if(!key.matches("[0-9a-f]{64}")||keep.contains(key)||!java.nio.file.Files.isRegularFile(file.toPath(),
                java.nio.file.LinkOption.NOFOLLOW_LINKS)||new File(folder,key+".bak").exists()||new File(folder,key+".new").exists())continue;
            synchronized(this){
                // Authenticate the profile/key AAD before deleting. No recursive
                // traversal and no reliance on a plausible-looking filename.
                try{captured(p,key);}catch(Exception unrelated){continue;}
                if(!file.equals(resource(p,key).getBaseFile())||!file.delete())throw new IOException();
            }
        }
    }
    synchronized void capture(Profile p,String key,byte[] data)throws Exception{
        if(data.length==0||data.length>32*1024*1024)throw new Problem("快照大小无效");
        AtomicFile target=resource(p,key);
        Cipher cipher=Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.ENCRYPT_MODE,key(true));
        cipher.updateAAD(bytes("mihomo-v1/"+p.id+"/"+key));
        publish(target,cipher,data);
    }
    synchronized byte[] captured(Profile p,String key)throws Exception{
        AtomicFile target=resource(p,key);
        try(FileInputStream stream=target.openRead()){
            long size=stream.getChannel().size();
            if(size<29||size>32*1024*1024+28)throw new IOException();
            DataInputStream source=new DataInputStream(stream);
            byte[] iv=new byte[12];source.readFully(iv);
            Cipher cipher=Cipher.getInstance("AES/GCM/NoPadding");
            cipher.init(Cipher.DECRYPT_MODE,key(false),new GCMParameterSpec(128,iv));
            cipher.updateAAD(bytes("mihomo-v1/"+p.id+"/"+key));
            return authenticated(cipher,source,(int)size-12);
        }catch(Exception invalid){throw new Problem("本地节点或规则快照缺失或损坏，请手动刷新后重试");}
    }
    synchronized JSONObject openUsage()throws Exception{return open(usage);}
    synchronized void saveUsage(JSONObject data)throws Exception{seal(usage,bytes(data.toString()));}
    synchronized JSONObject openReports()throws Exception{
        byte[] raw=encrypted(reports);
        JSONObject book=decode(reports,raw);
        previousReports=raw==null?new byte[0]:MessageDigest.getInstance("SHA-256").digest(raw);
        return book;
    }
    synchronized void saveReports(byte[] data)throws Exception{
        if(previousReports==null||data.length>MeasurementHistory.LIMIT)throw new IOException();
        byte[] old=encrypted(reports);
        MessageDigest digest=MessageDigest.getInstance("SHA-256");
        if(!Arrays.equals(previousReports,old==null?new byte[0]:digest.digest(old)))throw new IOException();
        seal(reports,data);
        previousReports=digest.digest(encrypted(reports));
    }
    private void backup(byte[] original)throws Exception{
        backupOwners=null;
        File folder=context.getNoBackupFilesDir();
        AtomicFile copy=new AtomicFile(new File(folder,"profiles-before-v2.dat"));
        byte[] existing=encrypted(copy);
        if(Arrays.equals(original,existing))return;
        if(existing!=null){
            // An older client may have edited the vault after a downgrade.
            // Preserve both protected originals, even if one cannot be opened.
            String digest=hex(MessageDigest.getInstance("SHA-256").digest(original));
            copy=new AtomicFile(new File(folder,"profiles-before-v2-"+digest+".dat"));
            existing=encrypted(copy);
            if(Arrays.equals(original,existing))return;
            if(existing!=null)throw new Problem("旧配置备份冲突，已保留原文件");
        }
        FileOutputStream out=copy.startWrite();
        try{out.write(original);out.flush();out.getFD().sync();copy.finishWrite(out);}
        catch(Exception error){copy.failWrite(out);throw error;}
        if(!Arrays.equals(original,encrypted(copy)))throw new Problem("旧配置备份校验失败，已保留原文件");
    }
    synchronized State load()throws Exception{
        State state=new State();
        byte[] original=encrypted(file);
        JSONObject data=decode(file,original);if(data==null)return state;
        Object format=data.opt("format");
        if(data.has("format")&&(!Integer.valueOf(1).equals(format)&&!Integer.valueOf(2).equals(format)))
            throw new Problem("无法识别本机数据版本，已保留原文件");
        if(!Integer.valueOf(2).equals(format))backup(original);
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
            try{
                p.index=Config.index(p);
                p.index.restored=!p.review&&p.index.providers.isEmpty();
            }catch(Exception ignored){}
            state.profiles.add(p);
        }
        state.capacity=Capacity.measure(state);
        return state;
    }
    synchronized void save(State s)throws Exception{saveTo(s,file);}
    synchronized void stage(State s)throws Exception{
        AtomicFile staged=new AtomicFile(new File(context.getNoBackupFilesDir(),"pending-profiles.dat"));
        try{saveTo(s,staged);if(open(staged)==null)throw new IOException();}
        finally{staged.delete();}
    }
    private void saveTo(State s,AtomicFile destination)throws Exception{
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
        write(destination,buf);
        s.capacity=space;
    }
    private void seal(AtomicFile target,byte[] plain)throws Exception{
        if(plain.length>Capacity.LIMIT)throw new Problem("统计记录过大，请检查本机存储");
        ByteArrayOutputStream buf=new ByteArrayOutputStream();
        try(GZIPOutputStream zip=new GZIPOutputStream(buf)){zip.write(plain);}
        write(target,buf);
    }
    private void write(AtomicFile target,ByteArrayOutputStream buf)throws Exception{
        checkTarget(target);
        Cipher cipher=Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.ENCRYPT_MODE,key(true));
        if(target==usage)cipher.updateAAD(bytes("OneClash.usage.v1"));
        if(target==reports)cipher.updateAAD(bytes("OneClash.measurements.v1"));
        publish(target,cipher,buf.toByteArray());
    }
    // AndroidKeyStore can allocate many copies of a multi-MiB input in
    // doFinal. Bound each update while keeping one IV, one tag and one
    // atomic publication. Readers still authenticate the entire record.
    private static void publish(AtomicFile target,Cipher cipher,byte[] input)throws Exception{
        byte[] iv=cipher.getIV();
        if(iv.length!=12)throw new IOException();
        FileOutputStream out=target.startWrite();
        try{
            out.write(iv);
            int offset=0;
            while(input.length-offset>CHUNK){
                byte[] block=cipher.update(input,offset,CHUNK);
                if(block!=null)out.write(block);
                offset+=CHUNK;
            }
            out.write(cipher.doFinal(input,offset,input.length-offset));
            out.flush();
            if(out.getChannel().size()!=iv.length+input.length+16L)throw new IOException("加密记录长度不符");
            out.getFD().sync();
            target.finishWrite(out);
        }
        catch(Exception e){target.failWrite(out);throw e;}
        // AtomicFile.finishWrite returns void. Confirm it published this record,
        // not a previous revision restored by the platform after a rename failed.
        try(FileInputStream committed=target.openRead()){
            byte[] start=new byte[iv.length];
            new DataInputStream(committed).readFully(start);
            if(!Arrays.equals(iv,start)||committed.getChannel().size()!=iv.length+input.length+16L)
                throw new Problem("配置未能写入，请检查存储空间后重试");
        }
    }
}
