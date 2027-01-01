package app.oneclash;

import android.content.Context;
import android.os.Build;
import java.io.*;
import java.security.MessageDigest;
import org.json.JSONObject;
import static app.oneclash.CoreFiles.*;

// Only load OS-installed binaries from this signed APK. No executable
// extraction, writable runtime directory or downloaded library is involved.
final class EngineInstall {
    final File file;
    final String abi,sha,build;
    EngineInstall(File file,String abi,String sha,String build){
        this.file=file;this.abi=abi;this.sha=sha;this.build=build;
    }
    static String digest(File file)throws Exception{
        MessageDigest hash=MessageDigest.getInstance("SHA-256");
        try(InputStream input=new FileInputStream(file)){
            byte[] buf=new byte[131072];
            for(int n;(n=input.read(buf))!=-1;)hash.update(buf,0,n);
        }
        return hex(hash.digest());
    }
    static EngineInstall resolve(Context c,String pin)throws Exception{
        if(pin.isEmpty())return verify(c);
        return CoreLink.verified(c,pin);
    }
    static EngineInstall verify(Context c)throws Exception{
        File dir=new File(c.getApplicationInfo().nativeLibraryDir).getCanonicalFile();
        File exe=new File(dir,"libmihomo.so"),bridge=new File(dir,"libbridge.so"),adapter=new File(dir,"libvpn.so");
        if(!adapter.canExecute()||!adapter.equals(adapter.getCanonicalFile())||!exe.canExecute()||!bridge.isFile()||!exe.equals(exe.getCanonicalFile())||!bridge.equals(bridge.getCanonicalFile()))
            throw new IOException("系统未正确安装内核，请安装通用版 APK");
        JSONObject info=new JSONObject(asset(c,"engine.json"));
        String build=info.getString("version")+" · "+info.getString("build");
        if(info.getInt("format")!=1||!"mihomo".equals(info.getString("id"))||!(FactoryBuild.TAG+" · "+FactoryBuild.FLAVOR).equals(build))
            throw new IOException("内核版本与应用不匹配");
        String hash=digest(exe),jni=digest(bridge),vpn=digest(adapter);
        JSONObject entries=info.getJSONObject("variants");
        for(String abi:Build.SUPPORTED_ABIS){
            JSONObject entry=entries.optJSONObject(abi);
            if(entry!=null&&vpn.equals(entry.getString(adapter.getName()))&&hash.equals(entry.getString(exe.getName()))&&jni.equals(entry.getString(bridge.getName())))
                return new EngineInstall(exe,abi,hash,build);
        }
        throw new IOException("内核校验失败，请重新安装");
    }
}
