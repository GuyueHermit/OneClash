package app.oneclash;

import android.app.Activity;
import android.content.Context;
import android.os.Bundle;
import android.util.Log;
import java.io.*;
import java.lang.reflect.InvocationTargetException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.security.MessageDigest;

// The second dex is the unchanged, signer-verified old release. Read the
// installed application's public APK and assets. No network or installer.
public final class FeedCheck extends Activity implements Runnable {
    private static final String TAG="OneClashFeedQA";
    @Override public void onCreate(Bundle b){
        super.onCreate(b);
        new Thread(this,"feed-check").start();
    }
    private byte[] asset(String name)throws IOException{
        try(InputStream in=getAssets().open(name);ByteArrayOutputStream out=new ByteArrayOutputStream()){
            byte[] buf=new byte[4096];
            for(int n;(n=in.read(buf))!=-1;)out.write(buf,0,n);
            return out.toByteArray();
        }
    }
    private static String digest(File file)throws Exception{
        MessageDigest sha=MessageDigest.getInstance("SHA-256");
        try(InputStream in=new FileInputStream(file)){
            byte[] buf=new byte[65536];
            for(int n;(n=in.read(buf))!=-1;)sha.update(buf,0,n);
        }
        StringBuilder out=new StringBuilder();
        for(byte value:sha.digest())out.append(Integer.toHexString((value&255)+256).substring(1));
        return out.toString();
    }
    @Override public void run(){
        String id=getIntent().getStringExtra("id");
        try{
            if(id==null||!id.matches("[0-9a-f]{32}"))return;
            Context old=createPackageContext("app.oneclash",0);
            String base=new String(asset("baseline.sha256"),StandardCharsets.US_ASCII);
            if(!digest(new File(old.getApplicationInfo().sourceDir)).equals(base))
                throw new AssertionError("installed baseline is different");
            // Resolve the old methods at runtime to avoid linking the new app.
            Class<?> updates=Class.forName("app.oneclash.Updates");
            Object release=updates.getDeclaredMethod("parse",Context.class,byte[].class)
                .invoke(null,old,asset("OneClash-update.json"));
            Class<?> type=release.getClass();
            String name=(String)type.getDeclaredField("name").get(release);
            if(!name.equals(new String(asset("expected.txt"),StandardCharsets.US_ASCII)))
                throw new AssertionError("unexpected selection "+name);
            File apk=File.createTempFile("feed-", ".apk",getCacheDir());
            String result;
            try{
                try(InputStream in=getAssets().open("package.bin");OutputStream out=new FileOutputStream(apk)){
                    updates.getDeclaredMethod("copyForInstall",InputStream.class,OutputStream.class,type)
                        .invoke(null,in,out,release);
                }
                updates.getDeclaredMethod("check",Context.class,type,File.class).invoke(null,old,release,apk);
                result=id+" PASS "+name+" "+apk.length()+" "+digest(apk);
            }finally{Files.deleteIfExists(apk.toPath());}
            Log.i(TAG,result);
        }catch(Throwable e){
            Throwable cause=e instanceof InvocationTargetException?e.getCause():e;
            Log.e(TAG,id+" FAILED "+cause,cause);
        }finally{finish();}
    }
}
