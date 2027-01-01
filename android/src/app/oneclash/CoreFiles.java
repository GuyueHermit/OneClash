package app.oneclash;

import android.content.Context;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.security.MessageDigest;
import java.util.*;
import org.json.*;

// Session files never contain a user-provided executable or path.
final class CoreFiles implements AutoCloseable {
    static final int MAX=64*1024*1024;
    final File home;
    private byte[] config;
    private final Map<String,byte[]> resources=new LinkedHashMap<>();

    static void recover(Context owner,boolean probe){
        File root=new File(owner.getNoBackupFilesDir(),probe?"runtime-probe":"runtime");
        if(!root.isDirectory()||Files.isSymbolicLink(root.toPath()))return;
        File[] objects=root.listFiles();
        if(objects!=null)for(File entry:objects)try{
            if(UUID.fromString(entry.getName()).toString().equals(entry.getName())&&!Files.isSymbolicLink(entry.toPath()))discard(entry);
        }catch(IllegalArgumentException ignored){}
    }
    CoreFiles(Context owner)throws Exception{this(owner,false);}
    CoreFiles(Context owner,boolean probe)throws Exception{
        File root=new File(owner.getNoBackupFilesDir(),probe?"runtime-probe":"runtime");
        if(!root.isDirectory()&&!root.mkdirs()||Files.isSymbolicLink(root.toPath()))throw new IOException();
        home=new File(root,UUID.randomUUID().toString());
        if(!home.mkdir())throw new IOException();
    }
    static String hex(byte[] value){
        final String symbols="0123456789abcdef";
        StringBuilder result=new StringBuilder(value.length*2);
        for(byte b:value)result.append(symbols.charAt((b&255)>>>4)).append(symbols.charAt(b&15));
        return result.toString();
    }
    static String hash(byte[] b)throws Exception{return hex(MessageDigest.getInstance("SHA-256").digest(b));}
    static String asset(Context host,String name)throws IOException{
        try(InputStream in=host.getAssets().open(name);ByteArrayOutputStream buf=new ByteArrayOutputStream()){
            byte[] data=new byte[8192];
            for(int n;(n=in.read(data))!=-1;){
                if(buf.size()+n>200000)throw new IOException();
                buf.write(data,0,n);
            }
            return new String(buf.toByteArray(),StandardCharsets.UTF_8);
        }
    }
    void add(String name,byte[] raw)throws Exception{
        if(!name.matches("(?:p|r)[0-9]{1,5}\\.(?:mrs|yaml|txt)")||resources.size()>=1024||resources.containsKey(name)||
            raw.length==0||raw.length>32*1024*1024)throw new IOException("规则或节点快照无效");
        resources.put(name,raw);
    }
    void set(String text)throws Exception{
        config=text.getBytes(StandardCharsets.UTF_8);
        if(config.length==0||config.length>16*1024*1024)throw new IOException("运行配置超出限制");
        long total=config.length;
        for(byte[] value:resources.values())total+=value.length+128;
        if(total>MAX)throw new IOException("节点和规则快照超出限制");
    }
    void materialize(Context owner,Context assets)throws Exception{
        for(Map.Entry<String,byte[]> item:resources.entrySet()){
            File target=new File(home,item.getKey());
            if(!target.createNewFile())throw new IOException();
            byte[] data=item.getValue();
            try(FileOutputStream file=new FileOutputStream(target)){file.write(data);file.getFD().sync();}
            if(!target.setReadOnly()||!hash(data).equals(EngineInstall.digest(target)))throw new IOException();
        }
        OfflineGeo.ensure(owner,assets,home,new String(config,StandardCharsets.UTF_8));
    }
    CoreProcess launch(EngineInstall image,boolean check)throws Exception{
        CoreProcess child=new CoreProcess(image.file,image.sha,home,config.clone(),null,check);
        if(!check)releaseInput();
        return child;
    }
    private static void discard(File file){
        if(!Files.isSymbolicLink(file.toPath())&&file.isDirectory()){
            File[] entries=file.listFiles();
            if(entries!=null)for(File member:entries)discard(member);
        }
        file.delete();
    }
    // After the last launch the worker owns a private copy on stdin.
    // A verifier must leave the input available to the final launch.
    void releaseInput(){
        if(config!=null){Arrays.fill(config,(byte)0);config=null;}
        resources.clear();
    }
    @Override public void close(){
        releaseInput();discard(home);
    }
}
