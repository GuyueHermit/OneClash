package app.oneclash;

import android.os.ParcelFileDescriptor;
import android.os.SystemClock;
import java.io.*;
import java.util.*;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicReference;

// Identical launch, ownership and reaping for the embedded runtime and
// the optional APK. The caller can supply data, never the executable path.
final class CoreProcess implements AutoCloseable {
    // Never forward parser output. A refusal is useful only when it names a
    // bounded index and protocol, both of which the host checks independently.
    static final class Unsupported extends IOException {
        final int index;
        final String protocol;
        Unsupported(int index,String protocol){
            super("此版本的 Mihomo 无法解析部分节点");
            this.index=index;this.protocol=protocol;
        }
    }
    private static final java.util.regex.Pattern DENIED=java.util.regex.Pattern.compile(
        "\\bproxy ([0-9]{1,6}): unsupport proxy type: ([a-zA-Z][a-zA-Z0-9_-]{0,47})(?:[\"\\s]|$)");
    private volatile Unsupported refusal;
    final int pid;
    final String binary;
    private int status=-2;
    private volatile String detail="";
    private volatile boolean tunFailure;
    private volatile int failedProviders;
    private final CountDownLatch outputDone=new CountDownLatch(1);
    private final AtomicReference<IOException> writeError=new AtomicReference<>();

    private final CountDownLatch ready=new CountDownLatch(1);
    private volatile boolean adapterReady;
    CoreProcess(File bin,String sha,File dir,byte[] data,ParcelFileDescriptor tunnel,boolean check)throws Exception{
        binary=sha;
        final ParcelFileDescriptor[] config,logs;
        // Serialize pipe creation and fork, including concurrent probes.
        synchronized(Native.class){
            config=ParcelFileDescriptor.createPipe();
            try{logs=ParcelFileDescriptor.createPipe();}
            catch(Throwable e){config[0].close();config[1].close();throw e;}
            try {
                pid=Native.start(bin.getAbsolutePath(),dir.getAbsolutePath(),config[0].getFd(),config[1].getFd(),
                    logs[0].getFd(),logs[1].getFd(),tunnel==null?-1:tunnel.getFd(),check);
                if(pid<=1)throw new IOException("设备无法启动内核");
            }catch(Throwable e){
                config[1].close();logs[0].close();throw e;
            }finally{config[0].close();logs[1].close();}
        }
        new Thread(()->drain(logs[0]),"OneClash-log").start();
        new Thread(()->{
            try(OutputStream writer=new ParcelFileDescriptor.AutoCloseOutputStream(config[1])){writer.write(data);}
            catch(IOException e){writeError.set(e);}
            finally{Arrays.fill(data,(byte)0);}
        },"OneClash-config").start();
    }
    private void drain(ParcelFileDescriptor fd){
        try(BufferedReader reader=new BufferedReader(new InputStreamReader(new ParcelFileDescriptor.AutoCloseInputStream(fd)))){
            String s;
            while((s=reader.readLine())!=null){
                if(s.equals("VPN-READY")){adapterReady=true;ready.countDown();continue;}
                String lower=s.toLowerCase(Locale.ROOT);
                if(lower.contains("initial proxy provider ")&&lower.contains(" error:"))failedProviders++;
                // Do not keep raw logs. They can include URLs, credentials, server names or file paths.
                if(s.contains("unsupport proxy type:")){
                    java.util.regex.Matcher m=DENIED.matcher(s);
                    if(m.find())refusal=new Unsupported(Integer.parseInt(m.group(1)),m.group(2));
                }
                if(lower.contains("not found rule-set"))detail="订阅引用了缺失的规则集";
                else if(lower.contains("unsupported proxy")||lower.contains("unsupport proxy"))detail="订阅含当前内核不支持的节点";
                else if(lower.contains("proxy")&&lower.contains("not found"))detail="规则或分组引用了不存在的节点";
                else if(lower.contains("can't download mmdb")||lower.contains("can't download asn")||lower.contains("can't download geoip.dat")||lower.contains("can't download geosite.dat"))
                    detail="无法加载 IP 或域名规则库，请检查可用空间并更新 OneClash";
                else if(lower.contains("geo")&&(lower.contains("error")||lower.contains("failed")))detail="地理规则校验失败，请检查规则分类与数据库";
                else if(lower.contains("tun")&&(lower.contains("start tun listening error")||lower.contains("start tun listener error")||lower.contains("create tun failed")||
                    lower.contains("start tun listener failed")||lower.contains("start tun error"))){
                    tunFailure=true;detail="VPN 设备初始化失败";
                }
                else if(lower.contains("parse config")&&detail.isEmpty())detail="配置校验失败，请检查节点、DNS 与规则";
                else if(lower.contains("panic:"))detail="内核在此设备上异常退出";
            }
        }catch(IOException ignored){}finally{outputDone.countDown();ready.countDown();}
    }
    private synchronized int reap(int signal){
        if(status==-2)status=Native.reap(pid,signal);
        return status;
    }
    boolean alive(){return reap(0)==-2&&!tunFailure;}
    IOException failure()throws InterruptedException{
        outputDone.await(150,TimeUnit.MILLISECONDS);
        if(status>0&&writeError.get()==null&&refusal!=null)return refusal;
        if(!detail.isEmpty())return new IOException(detail);
        if(status==126)return new IOException("设备未允许执行已安装的内核，请尝试通用版");
        return new IOException("内核未能启动，请检查配置或设备兼容性（"+status+"）");
    }

    void checked()throws Exception{
        long end=SystemClock.elapsedRealtime()+45000;
        while(reap(0)==-2){
            if(SystemClock.elapsedRealtime()>end)throw new IOException("校验配置超时");
            Thread.sleep(35);
        }
        if(status!=0||writeError.get()!=null)throw failure();
    }
    void awaitAdapter()throws Exception{
        if(!ready.await(8,TimeUnit.SECONDS)||!adapterReady||!alive()||badInput())throw new IOException("VPN 转接未就绪，请检查端口和设备兼容性");
    }
    boolean badInput(){return failedProviders!=0||writeError.get()!=null;}
    void abort(){reap(9);}
    @Override public void close(){
        if(reap(15)==-2){
            for(int i=0;i<35;i++){
                SystemClock.sleep(30);
                if(reap(i>22?9:0)!=-2)return;
            }
            if(reap(9)==-2)new Thread(()->{while(reap(9)==-2)SystemClock.sleep(150);},"OneClash-reap").start();
        }
    }
}
