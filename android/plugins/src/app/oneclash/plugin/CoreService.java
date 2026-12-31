package app.oneclash.plugin;

import android.app.Service;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.os.*;
import java.lang.Process;
import app.oneclash.ipc.ICore;
import java.io.*;
import java.net.*;
import java.util.*;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicBoolean;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import org.json.JSONObject;

// This is the plugin's own UID, only for as long as the verified host binds it.
public final class CoreService extends Service {
    private IBinder lease;
    private String nonce;
    private Process child;
    private final AtomicBoolean busy=new AtomicBoolean();
    private final IBinder.DeathRecipient lost=this::end;
    private String host(){return getPackageName().endsWith(".dev")?"app.oneclash.dev":"app.oneclash";}
    private void check(){
        int uid=Binder.getCallingUid();
        PackageManager pm=getPackageManager();
        String[] packages=pm.getPackagesForUid(uid);
        if(packages==null||packages.length!=1||!packages[0].equals(host())||
           pm.checkSignatures(uid,android.os.Process.myUid())!=PackageManager.SIGNATURE_MATCH)
            throw new SecurityException();
    }
    private synchronized void require(String key){
        if(lease==null||!lease.isBinderAlive()||!nonce.equals(key))throw new SecurityException();
    }
    private synchronized void end(){
        if(child!=null){child.destroyForcibly();child=null;}
        if(lease!=null)try{lease.unlinkToDeath(lost,0);}catch(NoSuchElementException ignored){}
        lease=null;nonce=null;
    }
    private final ICore.Stub binder=new ICore.Stub(){
        public String hello(int version,String key,IBinder lifetime)throws RemoteException {
            check();
            if(version!=1||key==null||!key.matches("[0-9a-f]{48}")||lifetime==null)throw new SecurityException();
            synchronized(CoreService.this){
                if(lease!=null)throw new IllegalStateException();
                lifetime.linkToDeath(lost,0);lease=lifetime;nonce=key;
            }
            try{
                JSONObject meta=metadata();
                return new JSONObject().put("protocol",1).put("nonce",key).put("id",meta.getString("id"))
                    .put("version",meta.getString("tag")).put("probe",true).put("vpn",false).toString();
            }catch(Exception e){end();throw new IllegalStateException();}
        }
        public boolean probe(String key){
            check();require(key);
            if(!busy.compareAndSet(false,true))return false;
            try{return local(key);}catch(Exception e){return false;}
            finally{busy.set(false);}
        }
        public void close(String key){check();require(key);end();}
    };
    private JSONObject metadata()throws Exception{
        try(InputStream in=getAssets().open("plugin.json")){
            byte[] buffer=new byte[8192];int n=0;
            while(n<buffer.length){
                int count=in.read(buffer,n,buffer.length-n);if(count<0)break;n+=count;
            }
            if(n==buffer.length)throw new IOException();
            return new JSONObject(new String(buffer,0,n,StandardCharsets.UTF_8));
        }
    }
    private File executable()throws Exception{
        File dir=new File(getApplicationInfo().nativeLibraryDir).getCanonicalFile();
        File file=new File(dir,"libxray.so");
        if(!file.canExecute()||!file.equals(file.getCanonicalFile()))throw new IOException();
        MessageDigest md=MessageDigest.getInstance("SHA-256");
        try(InputStream in=new FileInputStream(file)){
            byte[] data=new byte[131072];for(int n;(n=in.read(data))>=0;)md.update(data,0,n);
        }
        StringBuilder digest=new StringBuilder();
        for(byte b:md.digest())digest.append(String.format(Locale.ROOT,"%02x",b&255));
        JSONObject abis=metadata().getJSONObject("abis");
        for(String abi:Build.SUPPORTED_ABIS)if(digest.toString().equals(abis.optString(abi)))return file;
        throw new IOException();
    }
    private synchronized Process launch(String key,File exe,File input,boolean test)throws Exception{
        require(key);
        if(child!=null&&child.isAlive())throw new IOException();
        List<String> args=new ArrayList<>(Arrays.asList(exe.getPath(),"run"));
        if(test)args.add("-test");
        args.add("-c");args.add(input.getPath());
        ProcessBuilder pb=new ProcessBuilder(args);
        pb.directory(getCacheDir());pb.environment().clear();
        pb.environment().put("TMPDIR",getCacheDir().getPath());
        pb.redirectErrorStream(true).redirectOutput(new File("/dev/null"));
        child=pb.start();child.getOutputStream().close();
        return child;
    }
    // No subscription data is needed for this test. The only outbound rejects.
    private boolean local(String key)throws Exception{
        File exe=executable();int port;
        try(ServerSocket s=new ServerSocket(0,1,InetAddress.getByName("127.0.0.1"))){port=s.getLocalPort();}
        File file=File.createTempFile("probe-",".json",getCacheDir());
        try{
            String input="{\"inbounds\":[{\"listen\":\"127.0.0.1\",\"port\":"+port+
                ",\"protocol\":\"socks\",\"settings\":{\"auth\":\"noauth\",\"udp\":false}}],\"outbounds\":[{\"protocol\":\"blackhole\"}]}";
            try(FileOutputStream out=new FileOutputStream(file)){out.write(input.getBytes(StandardCharsets.UTF_8));}
            Process test=launch(key,exe,file,true);
            if(!test.waitFor(8,TimeUnit.SECONDS)||test.exitValue()!=0)return false;
            Process running=launch(key,exe,file,false);
            for(int i=0;i<60&&running.isAlive();i++){
                require(key);
                try(Socket s=new Socket()){
                    s.connect(new InetSocketAddress("127.0.0.1",port),200);
                    s.setSoTimeout(1000);
                    s.getOutputStream().write(new byte[]{5,1,0});
                    InputStream stream=s.getInputStream();
                    return stream.read()==5&&stream.read()==0&&running.isAlive();
                }catch(ConnectException e){Thread.sleep(50);}
            }
            return false;
        }finally{
            synchronized(this){if(key.equals(nonce)&&child!=null){child.destroyForcibly();child.waitFor(2,TimeUnit.SECONDS);child=null;}}
            file.delete();
        }
    }
    public IBinder onBind(Intent intent){return binder;}
    public boolean onUnbind(Intent intent){end();return false;}
    public void onDestroy(){end();super.onDestroy();}
}
