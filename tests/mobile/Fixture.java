package app.oneclash.fixture;

import android.app.Activity;
import android.os.*;
import android.content.*;
import android.net.*;
import android.widget.TextView;
import android.widget.Button;
import android.widget.LinearLayout;
import android.util.Log;
import java.io.*;
import java.net.*;
import java.util.*;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicInteger;

// Independent test APK. Never included in the client. Loopback listeners and
// an explicitly VPN-bound, reserved documentation IP test destination only.
public class Fixture extends Activity {
    public static class Work extends android.app.Service {
        @Override public void onCreate(){
            super.onCreate();
            getSystemService(android.app.NotificationManager.class).createNotificationChannel(
                new android.app.NotificationChannel("fixture","Test",android.app.NotificationManager.IMPORTANCE_LOW));
            startForeground(7,new android.app.Notification.Builder(this,"fixture").setSmallIcon(android.R.drawable.ic_menu_info_details)
                .setContentTitle("OneClash emulator traffic fixture").build());
        }
        public IBinder onBind(Intent i){return null;}
    }
    static final String LABEL="OneClashFixture";
    static final ExecutorService jobs=Executors.newCachedThreadPool();
    static final AtomicInteger started=new AtomicInteger(),revision=new AtomicInteger(),slowPort=new AtomicInteger();
    static final AtomicInteger failPort=new AtomicInteger(),bigReads=new AtomicInteger();
    static final AtomicInteger[] probes={new AtomicInteger(),new AtomicInteger(),new AtomicInteger()};
    static final AtomicInteger slowNext=new AtomicInteger(),lateRules=new AtomicInteger();
    static volatile int hostPort;
    static volatile CountDownLatch matrixGate=new CountDownLatch(0);
    static final AtomicInteger matrixBodies=new AtomicInteger(),matrixReached=new AtomicInteger();
    static volatile String matrixHold="";
    static volatile String lastError="";
    // Record arrivals on the two actual proxy listeners. Keep the three
    // request types separate so a retry cannot erase a failed first attempt.
    static final char[][] arrivals=new char[3][86400];
    static synchronized void arrived(int port,String path){
        if(path.startsWith("/vpn/local-"))portReceipts.computeIfPresent(path,(key,prior)->prior==0?port:-1);
        if(!path.startsWith("/vpn/soak-")||port<18901||port>18902)return;
        int kind=path.endsWith("/payload")?1:path.endsWith("-verify")?2:0;
        int index;
        try{index=Integer.parseInt(path.substring(10,path.length()-(kind==1?8:kind==2?7:0)));}
        catch(RuntimeException invalid){return;}
        if(index<0||index>=arrivals[kind].length)return;
        arrivals[kind][index]=arrivals[kind][index]!=0?'X':port==18901?'A':'B';
    }
    static synchronized byte[] receipt(int start){
        StringBuilder out=new StringBuilder();
        for(char[] row:arrivals){
            if(start<0||start>row.length-30)return new byte[0];
            if(out.length()!=0)out.append('/');
            for(int i=start;i<start+30;i++)out.append(row[i]==0?'.':row[i]);
        }
        return out.toString().getBytes(StandardCharsets.US_ASCII);
    }
    // Never bind this control to a VPN Network. A dead VPN must still result
    // in a real connect attempt from this separate application UID.
    static String unbound(String id,int port){
        try(Socket client=new Socket()){
            client.setSoTimeout(2600);
            client.connect(new InetSocketAddress("10.0.2.2",port),1800);
            return probeReply(client,"/vpn/unbound-"+id,port);
        }catch(IOException error){return "BLOCKED-"+error.getClass().getSimpleName();}
    }
    static String probeReply(Socket client,String path,int port)throws IOException{
        client.getOutputStream().write(("GET "+path+" HTTP/1.1\r\nHost: 10.0.2.2:"+port+
            "\r\nConnection: close\r\n\r\n").getBytes(StandardCharsets.US_ASCII));
        BufferedReader in=new BufferedReader(new InputStreamReader(client.getInputStream(),StandardCharsets.US_ASCII));
        String status=in.readLine(),line;
        if(status==null)return "BLOCKED-eof";
        if(!status.startsWith("HTTP/1.1 200"))return "HTTP_ERROR";
        while((line=in.readLine())!=null&&!line.isEmpty()){}
        String data=in.readLine();
        return "verified 18902".equals(data)?"B":"DIRECT".equals(data)?"DIRECT":"INVALID";
    }
    // Separate from the unbound lockdown control. Use fresh sockets on one
    // VPN Network and the same target. Only bind the immediately prior port
    // after the peer sent EOF and the first socket was closed.
    static final ConcurrentMap<String,Integer> portReceipts=new ConcurrentHashMap<>();
    static String sourcePorts(String id,int port,boolean reuse){
        int good=0,timeouts=0,bindErrors=0,other=0,repeated=0;
        Set<Integer> used=new HashSet<>();
        InetSocketAddress previous=null;
        try{
            Network network=manager.getActiveNetwork();
            NetworkCapabilities caps=network==null?null:manager.getNetworkCapabilities(network);
            if(caps==null||!caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN))throw new IOException("no VPN");
            for(int j=0;j<(reuse?6:900);j++){
                boolean rebind=reuse&&j%3==1;
                String path="/vpn/local-"+id+"-"+j;
                int local=0;
                long t=SystemClock.elapsedRealtime();
                String phase="bind",result="";
                portReceipts.put(path,0);
                try(Socket s=network.getSocketFactory().createSocket()){
                    if(reuse)s.setReuseAddress(true);
                    if(rebind){
                        if(previous==null)throw new BindException("missing first socket");
                        s.bind(previous);
                        local=s.getLocalPort();
                        if(local!=previous.getPort())throw new BindException("port changed");
                    }
                    phase="connect";
                    s.setSoTimeout(3000);
                    s.connect(new InetSocketAddress("10.0.2.2",port),2500);
                    local=s.getLocalPort();
                    phase="read";
                    result=probeReply(s,path,port);
                    if("B".equals(result)&&portReceipts.get(path)==18902){
                        good++;
                        if(reuse&&j%3==0)previous=(InetSocketAddress)s.getLocalSocketAddress();
                    }else{other++;result="receipt-mismatch";}
                }catch(SocketTimeoutException timeout){timeouts++;result="timeout-"+phase;}
                catch(BindException busy){bindErrors++;result="bind-rejected";}
                catch(IOException error){other++;result=phase+"-"+error.getClass().getSimpleName();}
                finally{portReceipts.remove(path);}
                if(local>0&&!used.add(local))repeated++;
                if(reuse||!"B".equals(result))
                    Log.i(LABEL,"PORT "+id+" index="+j+" rebind="+rebind+" local="+local+
                        " ms="+(SystemClock.elapsedRealtime()-t)+" "+result);
                if(other>0||bindErrors>0||timeouts>8)break;
                if(reuse)SystemClock.sleep(30);
            }
            String totals="DONE viaB="+good+" repeated="+repeated+" timeout="+timeouts+" bind="+bindErrors+" other="+other;
            Log.i(LABEL,"PORT "+id+" "+totals);
            return totals;
        }catch(Exception failure){
            String message="ERROR "+failure.getClass().getSimpleName();
            Log.e(LABEL,"PORT "+id+" "+message);
            return message;
        }
    }
    static volatile ConnectivityManager manager;
    static byte[] dynamic(String uri)throws Exception{
        if(uri.startsWith("/audit/matrix/")){
            String next=uri.substring("/audit/matrix/".length());
            if(next.equals("release"))matrixGate.countDown();
            else if(!next.equals("read")){
                matrixHold=next;matrixReached.set(0);matrixBodies.set(0);
                matrixGate=new CountDownLatch(next.equals("off")?0:1);
            }
            return (matrixReached+","+matrixBodies).getBytes(StandardCharsets.US_ASCII);
        }
        if(uri.equals("/dynamic")&&revision.get()==4)Thread.sleep(250);
        if(uri.startsWith("/set/"))revision.set(Integer.parseInt(uri.substring(5)));
        if(uri.startsWith("/slow-port/"))slowPort.set(Integer.parseInt(uri.substring(11)));
        if(uri.startsWith("/fail-port/"))failPort.set(Integer.parseInt(uri.substring(11)));
        if(uri.equals("/port-reuse")){
            if(hostPort<=1024||hostPort>65535||!"ranchu".equals(Build.HARDWARE))throw new IOException("no emulator host");
            String cycle=UUID.randomUUID().toString().replace("-","").substring(0,12);
            return sourcePorts(cycle,hostPort,true).getBytes(StandardCharsets.US_ASCII);
        }
        if(uri.equals("/slow-next"))slowNext.set(1);
        if(uri.equals("/late-rules")){
            Thread.sleep(1600);lateRules.incrementAndGet();
            return "payload:\n  - 'late.invalid'\n".getBytes(StandardCharsets.UTF_8);
        }
        if(uri.equals("/late-count"))return lateRules.toString().getBytes();
        if(uri.equals("/slow-active"))return slowNext.toString().getBytes();
        if(uri.equals("/last-issue"))return lastError.getBytes();
        if(uri.startsWith("/audit/"))return receipt(Integer.parseInt(uri.substring(7)));
        if(uri.equals("/counts"))return (probes[0]+","+probes[1]+","+probes[2]+","+bigReads).getBytes();
        if(uri.startsWith("/vpn/")){
            Network vpn=manager.getActiveNetwork();
            if(vpn==null||!manager.getNetworkCapabilities(vpn).hasTransport(NetworkCapabilities.TRANSPORT_VPN))
                return "NO_VPN".getBytes();
            if(hostPort<=0)return "NO_FIXTURE".getBytes();
            HttpURLConnection con=(HttpURLConnection)vpn.openConnection(new URL("http://10.0.2.2:"+hostPort+uri),java.net.Proxy.NO_PROXY);
            con.setConnectTimeout(2500);con.setReadTimeout(3000);con.setInstanceFollowRedirects(false);
            try(InputStream input=con.getInputStream()){
                ByteArrayOutputStream out=new ByteArrayOutputStream();
                byte[] buffer=new byte[16384];
                for(int n;(n=input.read(buffer))!=-1;)out.write(buffer,0,n);
                return out.size()>4096?Integer.toString(out.size()).getBytes():out.toByteArray();
            }catch(IOException blocked){
                lastError=blocked.getClass().getSimpleName()+" "+blocked.getMessage();
                return "BLOCKED".getBytes();
            }
            finally{con.disconnect();}
        }
        if(uri.startsWith("/big/")){
            bigReads.incrementAndGet();
            StringBuilder s=new StringBuilder("proxies:\n");
            String pad=new String(new char[208]).replace('\0','x');
            for(int i=0;i<10500;i++)s.append(" - {name: '").append(uri.substring(5)).append(i).append(pad)
                .append("', type: http, server: 127.0.0.1, port: 18901}\n");
            return s.toString().getBytes(StandardCharsets.UTF_8);
        }
        if(uri.equals("/slow-feed")||(uri.equals("/dynamic")&&slowNext.compareAndSet(1,2)))Thread.sleep(5500);
        if(revision.get()==5)return ("proxies:\n  - {name: A, type: http, server: 127.0.0.1, port: 18901}\n"+
            "  - {name: B, type: direct}\n").getBytes(StandardCharsets.UTF_8);
        return ("proxies:\n  - {name: sentinel, type: http, server: 127.0.0.1, port: 1}\n"+
            (revision.get()<2||revision.get()==4?"  - {name: A, type: http, server: 127.0.0.1, port: 18901}\n":"")+
            (revision.get()==0||revision.get()==4?"  - {name: B, type: http, server: 127.0.0.1, port: 18902}\n":"")).getBytes(StandardCharsets.UTF_8);
    }
    static byte[] profile(boolean other){
        String name=other?"alternate-set":"onevpn-domestic";
        String data="proxies:\n"+
            "  - {name: 回环节点 A, type: http, server: 127.0.0.1, port: 18901}\n"+
            "  - {name: 回环节点 B, type: http, server: 127.0.0.1, port: 18902}\n"+
            "proxy-groups:\n  - {name: 手动选择, type: select, proxies: [回环节点 A, 回环节点 B, DIRECT]}\n"+
            "  - {name: Fast, type: url-test, proxies: [回环节点 A, 回环节点 B], url: 'http://127.0.0.1:18899/delay'}\n"+
            "  - {name: Backup, type: fallback, proxies: [回环节点 A, 回环节点 B], url: 'http://127.0.0.1:18899/delay'}\n"+
            "  - {name: Balance, type: load-balance, proxies: [回环节点 A, 回环节点 B], url: 'http://127.0.0.1:18899/delay'}\n"+
            "rule-providers:\n  "+name+": {type: inline, behavior: domain, payload: [domestic.invalid]}\n"+
            "dns:\n  enable: true\n  nameserver: [1.1.1.1]\n  nameserver-policy:\n    \"rule-set:"+name+"\": [1.1.1.1]\n"+
            "rules:\n  - RULE-SET,"+name+",DIRECT\n  - MATCH,手动选择\n";
        return data.getBytes(StandardCharsets.UTF_8);
    }
    static void serve(int port){
        try(ServerSocket server=new ServerSocket(port,32,InetAddress.getByName("127.0.0.1"))){
            Log.i(LABEL,"ready "+port);
            for(;;){
                Socket s=server.accept();
                jobs.execute(()->{
                    try(Socket client=s){
                        client.setSoTimeout(15000);
                        BufferedReader reader=new BufferedReader(new InputStreamReader(client.getInputStream()));
                        String first=reader.readLine();
                        if(first==null)return;
                        String line;boolean cached=false,range=false;
                        while((line=reader.readLine())!=null&&!line.isEmpty()){
                            if(line.equalsIgnoreCase("Range: bytes=6-"))range=true;
                            if(line.equalsIgnoreCase("If-None-Match: \"fixed\""))cached=true;
                        }
                        // Simulate the tunnel locally. Never dial the actual target.
                        if(first.startsWith("CONNECT ")){
                            if(!first.startsWith("CONNECT 10.0.2.2:"+hostPort+" ")&&!first.startsWith("CONNECT 192.0.2.14:80 ")&&!first.startsWith("CONNECT 127.0.0.1:18899 "))return;
                            client.getOutputStream().write("HTTP/1.1 200 Connection established\r\n\r\n".getBytes());
                            client.getOutputStream().flush();
                            first=reader.readLine();if(first==null)return;
                            while((line=reader.readLine())!=null&&!line.isEmpty()){}
                        }
                        String uri=first.split(" ")[1];
                        if(port>=18901)arrived(port,uri);
                        if(port==18902&&uri.contains("/matrix/")){
                            if(uri.endsWith("/payload"))matrixBodies.incrementAndGet();
                            if(uri.endsWith("/"+matrixHold)){
                                CountDownLatch gate=matrixGate;
                                matrixReached.incrementAndGet();
                                if(!gate.await(12,TimeUnit.SECONDS))return;
                            }
                        }
                        boolean paced=uri.endsWith("/paced-payload");
                        boolean delay=uri.endsWith("/delay"),hold=uri.endsWith("/hold"),payload=uri.endsWith("/payload")||paced;
                        if(uri.startsWith("/download-")){
                            boolean partial=range&&!uri.endsWith("restart");
                            String extra=partial?"Content-Range: bytes "+(uri.endsWith("mismatch")?5:6)+"-15/16\r\n":"";
                            String data=!range?"012345":partial?"6789abcdef":"0123456789abcdef";
                            String headers="HTTP/1.1 "+(partial?"206 Partial Content":"200 OK")+"\r\nContent-Length: "+(partial?10:16)+"\r\n"+extra+"Connection: close\r\n\r\n";
                            client.getOutputStream().write((headers+data).getBytes(StandardCharsets.UTF_8));
                            client.getOutputStream().flush();return;
                        }
                        if(delay||hold||payload||port==18899)
                            Log.i(LABEL,"received "+port+" "+(delay?"delay":hold?"hold":payload?"payload":"subscription"));
                        if(hold)Thread.sleep(35000);
                        if(uri.endsWith("/slow"))Thread.sleep(1100);
                        byte[] data=port==18899?profile(uri.endsWith("/b")):delay?new byte[0]:payload?new byte[1024*1024]:("verified "+port).getBytes();
                        if(port==18899&&(uri.equals("/port-reuse")||uri.startsWith("/vpn/")||uri.startsWith("/set/")||uri.startsWith("/big/")||
                            uri.startsWith("/fail-port/")||uri.startsWith("/audit/")||uri.equals("/counts")||uri.equals("/last-issue")||uri.equals("/slow-next")||
                            uri.equals("/late-rules")||uri.equals("/late-count")||uri.equals("/slow-active")||uri.startsWith("/slow-port/")||uri.equals("/dynamic")||uri.equals("/slow-feed"))){
                            cached=false;data=dynamic(uri);
                        }
                        if(uri.startsWith("/vpn/"))Log.i(LABEL,"route "+port+" "+uri);
                        if(port>=18901){
                            probes[port-18901].incrementAndGet();
                            if(uri.endsWith("/retry/payload")&&port==18902)Thread.sleep(27000);
                            if(uri.endsWith("/partial/payload")&&port>=18902){
                                client.getOutputStream().write("HTTP/1.1 503 Unavailable\r\nContent-Length: 0\r\nConnection: close\r\n\r\n".getBytes());
                                return;
                            }
                            if(delay&&port==failPort.get())return;
                            if(delay)Thread.sleep(port==slowPort.get()?350:20);
                        }
                        if(uri.endsWith("/provider")){
                            Thread.sleep(700);
                            data="proxies:\n  - {name: FirstProvider, type: http, server: 127.0.0.1, port: 18901}\n".getBytes(StandardCharsets.UTF_8);
                        }
                        if(uri.endsWith("/revision"))data=new String(data,StandardCharsets.UTF_8).replace("回环节点 A","回环节点 C").getBytes(StandardCharsets.UTF_8);
                        if(uri.endsWith("/bad-profile"))data="proxies: []".getBytes(StandardCharsets.UTF_8);
                        if(cached)data=new byte[0];
                        if(uri.endsWith("/generic"))data=android.util.Base64.encode(
                            "# nodes\nss://YWVzLTEyOC1nY206dGVzdA==@127.0.0.1:18901#Generic".getBytes(StandardCharsets.UTF_8),android.util.Base64.DEFAULT);
                        if(uri.endsWith("/login"))data="\uFEFF <html><input type=password>never-echo".getBytes(StandardCharsets.UTF_8);
                        if(uri.endsWith("/challenge"))data="<!doctype html><title>Just a moment...</title>".getBytes(StandardCharsets.UTF_8);
                        String mime=uri.endsWith("/generic")||uri.endsWith("/wrong-mime")?"text/html":"text/plain";
                        String extra="ETag: \"fixed\"\r\nsubscription-userinfo: upload=5; download="+(cached?25:23)+"; total=1024; expire=2100000000\r\n";
                        if(uri.endsWith("/redirect")){
                            client.getOutputStream().write("HTTP/1.1 302 Found\r\nLocation: /payload\r\nContent-Length: 0\r\nConnection: close\r\n\r\n".getBytes());
                            client.getOutputStream().flush();return;
                        }
                        String header="HTTP/1.1 "+(cached?"304 Not Modified":(uri.endsWith("/unavailable")||(uri.equals("/dynamic")&&revision.get()==3))?"503 Service Unavailable":delay?"204 No Content":"200 OK")+"\r\n"+extra+"Content-Type: "+mime+"\r\nContent-Length: "+data.length+"\r\nConnection: close\r\n\r\n";
                        client.getOutputStream().write(header.getBytes());
                        if(paced){
                            client.getOutputStream().write(data,0,32768);client.getOutputStream().flush();Thread.sleep(1250);
                            client.getOutputStream().write(data,32768,data.length-32768);
                        }else if(!first.startsWith("HEAD"))client.getOutputStream().write(data);
                        client.getOutputStream().flush();
                    }catch(Exception e){Log.w(LABEL,"response failed "+e.getClass().getSimpleName());}
                });
            }
        }catch(Exception e){Log.e(LABEL,"socket "+port+" failed");}
    }
    @Override public void onCreate(Bundle saved){
        super.onCreate(saved);startForegroundService(new Intent(this,Work.class));
        LinearLayout root=new LinearLayout(this);root.setOrientation(LinearLayout.VERTICAL);
        root.setPadding(42,220,42,40);
        TextView view=new TextView(this);view.setText("OneClash Android loopback integration test");root.addView(view);
        for(String suffix:new String[]{"a","b","invalid"}){
            Button button=new Button(this);button.setText("Import fixture "+suffix);
            button.setOnClickListener(v->{
                String link=suffix.equals("invalid")?"file:///nonexistent":"http://127.0.0.1:18899/"+suffix;
                Uri uri=Uri.parse("oneclash://install-config").buildUpon().appendQueryParameter("url",link)
                    .appendQueryParameter("name",suffix.equals("a")?"OneVPN":"Second").build();
                startActivity(new Intent(Intent.ACTION_VIEW,uri).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK));
            });
            root.addView(button);
        }
        setContentView(root);
        if(started.getAndIncrement()==0)for(int port:new int[]{18899,18901,18902,18903})jobs.execute(()->serve(port));
        onNewIntent(getIntent());
    }
    @Override protected void onNewIntent(Intent i){
        super.onNewIntent(i);
        manager=getSystemService(ConnectivityManager.class);
        hostPort=i.getIntExtra("hostPort",hostPort);
        String id=i.getStringExtra("unbound");
        if(id!=null&&id.matches("[0-9a-f]{12}")&&hostPort>1024&&"ranchu".equals(Build.HARDWARE)){
            int port=hostPort;
            jobs.execute(()->Log.i(LABEL,"DEFAULT "+id+" "+unbound(id,port)));
        }
        String cycle=i.getStringExtra("sourcePorts");
        if(cycle!=null&&cycle.matches("[0-9a-f]{12}")&&hostPort>1024&&hostPort<65536&&
            Build.VERSION.SDK_INT==36&&"ranchu".equals(Build.HARDWARE)){
            int destination=hostPort;
            jobs.execute(()->sourcePorts(cycle,destination,i.getBooleanExtra("reuse",false)));
        }
        String path=i.getStringExtra("path");
        if(path==null||!(path.equals("hold")||path.equals("payload")||path.equals("mixed")))return;
        jobs.execute(()->{
            try{
                ConnectivityManager cm=getSystemService(ConnectivityManager.class);
                Network net=cm.getActiveNetwork();
                if(net==null||!cm.getNetworkCapabilities(net).hasTransport(NetworkCapabilities.TRANSPORT_VPN))throw new IOException("no VPN");
                int beats="mixed".equals(path)?64:1;
                for(int j=0;j<beats;j++){
                    if("mixed".equals(path)&&j%7==0){SystemClock.sleep(1000);continue;}
                    String endpoint="mixed".equals(path)?"payload":path;
                    for(int k=0;k<("mixed".equals(path)?1+(j*7%4):1);k++){
                        HttpURLConnection h=(HttpURLConnection)new URL("http://192.0.2.14/"+endpoint).openConnection(java.net.Proxy.NO_PROXY);
                        h.setConnectTimeout(10000);h.setReadTimeout(45000);h.setInstanceFollowRedirects(false);
                        try(InputStream in=h.getInputStream()){
                            byte[] buf=new byte[16384];int len=0;
                            for(int n;(n=in.read(buf))!=-1;)len+=n;
                            if(beats==1||j%10==1)Log.i(LABEL,"PASS "+endpoint+" length="+len);
                        }finally{h.disconnect();}
                    }
                    if(beats>1)SystemClock.sleep(950);
                }
            }catch(Exception e){Log.e(LABEL,"FAIL "+path+" "+e,e);}
        });
    }
}
