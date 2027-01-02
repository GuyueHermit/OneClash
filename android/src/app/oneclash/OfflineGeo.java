package app.oneclash;

import android.content.Context;
import java.io.*;
import java.nio.file.*;
import java.security.MessageDigest;
import java.util.*;
import java.util.regex.Pattern;
import org.json.JSONObject;
import static app.oneclash.CoreFiles.*;

// Only bundled, read-only public data may be shared. Each profile keeps its
// private rules, cache and check/probe/main work directories as before.
final class OfflineGeo {
    // Match GEO rules and DNS fallback, not provider names or fallback selectors.
    private static final Pattern USES=Pattern.compile("(?<![a-z0-9_.-])(?:src-)?(?:geoip|geosite|ip-asn)"+
        "|(?:^|[\\s{,])['\"]?fallback(?:-filter)?['\"]?\\s*:",Pattern.CASE_INSENSITIVE);
    private static final Pattern SETS=Pattern.compile("rule-providers",Pattern.CASE_INSENSITIVE);
    private static final Pattern CLASSICAL=Pattern.compile("classical",Pattern.CASE_INSENSITIVE);
    static boolean required(String config){
        return USES.matcher(config).find()||SETS.matcher(config).find()&&CLASSICAL.matcher(config).find();
    }
    private static final String[] NAMES={"geoip.metadb","GeoIP.dat","GeoSite.dat","ASN.mmdb"};
    private static final Map<String,String> verified=new HashMap<>();

    private static String stamp(File f,String digest){
        return digest+":"+f.length()+":"+f.lastModified();
    }
    private static boolean matches(File f,String digest)throws Exception{
        if(!f.isFile()||Files.isSymbolicLink(f.toPath()))return false;
        String value=stamp(f,digest);
        if(value.equals(verified.get(f.getAbsolutePath())))return true;
        MessageDigest hash=MessageDigest.getInstance("SHA-256");
        try(InputStream in=new BufferedInputStream(new FileInputStream(f))){
            byte[] buffer=new byte[65536];
            for(int n;(n=in.read(buffer))!=-1;)hash.update(buffer,0,n);
        }
        if(!hex(hash.digest()).equals(digest))return false;
        if(verified.size()>=64)verified.clear();
        verified.put(f.getAbsolutePath(),value);
        return true;
    }
    private static void copyAsset(Context app,String name,File target,String expected)throws Exception{
        File temp=File.createTempFile("geo-", ".part",target.getParentFile());
        try{
            MessageDigest hash=MessageDigest.getInstance("SHA-256");
            try(InputStream in=app.getAssets().open(name);FileOutputStream out=new FileOutputStream(temp)){
                byte[] buffer=new byte[65536];
                for(int n;(n=in.read(buffer))!=-1;){
                    out.write(buffer,0,n);hash.update(buffer,0,n);
                }
                out.getFD().sync();
            }
            if(!hex(hash.digest()).equals(expected))throw new IOException("内置规则库校验失败，请重新安装 OneClash");
            if(!temp.setReadOnly())throw new IOException("read-only GEO asset");
            Files.move(temp.toPath(),target.toPath(),StandardCopyOption.ATOMIC_MOVE,StandardCopyOption.REPLACE_EXISTING);
            verified.put(target.getAbsolutePath(),stamp(target,expected));
        }finally{Files.deleteIfExists(temp.toPath());}
    }

    static synchronized void ensure(Context app,File home,String config)throws Exception{
        ensure(app,app,home,config);
    }
    static synchronized void ensure(Context app,Context assets,File home,String config)throws Exception{
        if(!required(config))return;
        try{
            File root=new File(app.getNoBackupFilesDir(),"geo");
            if(!root.isDirectory()&&!root.mkdirs())throw new IOException();
            JSONObject files=new JSONObject(asset(assets,"geodata.json")).getJSONObject("files");
            for(String name:NAMES){
                String digest=files.getString(name);
                File master=new File(root,name),target=new File(home,name);
                if(!matches(master,digest))copyAsset(assets,name,master,digest);
                if(!Files.isSymbolicLink(target.toPath())&&target.isFile()&&
                   (Files.isSameFile(master.toPath(),target.toPath())||matches(target,digest)))continue;
                // Android filesystems which restrict app hard links still get
                // an atomic, independently verified copy in the engine home.
                Path temp=new File(home,"geo-"+UUID.randomUUID()+".part").toPath();
                try{
                    try{Files.createLink(temp,master.toPath());}
                    catch(IOException|UnsupportedOperationException ex){
                        copyAsset(assets,name,target,digest);continue;
                    }
                    Files.move(temp,target.toPath(),StandardCopyOption.ATOMIC_MOVE,StandardCopyOption.REPLACE_EXISTING);
                }finally{Files.deleteIfExists(temp);}
            }
        }catch(IOException e){throw new IOException("无法准备离线规则库，请检查设备可用空间后重试");}
    }
    private OfflineGeo(){}
}
