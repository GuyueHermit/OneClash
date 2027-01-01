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
    static final AtomicInteger redFeed=new AtomicInteger(),blueFeed=new AtomicInteger(),missingHeader=new AtomicInteger();
    static volatile String feedMode="good";
    static byte[] feed(String uri,String auth)throws Exception{
        if(uri.equals("/feed/reset")){
            redFeed.set(0);blueFeed.set(0);missingHeader.set(0);feedMode="good";
        }else if(uri.equals("/feed/files")){
            if(auth.equals("blue"))blueFeed.incrementAndGet();
            else if(auth.equals("red"))redFeed.incrementAndGet();
            else{missingHeader.incrementAndGet();throw new IOException();}
            String selected=feedMode;
            if(selected.equals("delay"))Thread.sleep(5200);
            if(selected.equals("damaged")&&auth.equals("red"))return new byte[]{1,2,3};
            return android.util.Base64.decode(auth.equals("blue")?"KLUv/QQAjQEA8oEGDuAJgFUVwLmYPNMI+v8+/4sZQOF522pEhYwIAGCAzwEg2EwChto0zYkqmDE4OGbujDw=":
                selected.equals("change")?"KLUv/QQAdQIAtANNUlMBAAMBAAAABcMAAuqqqqpVVVVUGgAiZHRpc2xlYXR2Lm5kaWUuaWVzbmxkZWJhZHUuLm8rK2QuKwcAOocAeaAvWFXzAcu7uE4LflX4zg==":"KLUv/QQA7QEAtAJNUlMBAAIBEQABAAGrVVVVUqoYdHNldC5lbGRhaWNzb25saS4udCtjYXhlBgAzM9JJuHKjJgEWcsmcFu/WXic=",android.util.Base64.DEFAULT);
        }else if(!uri.equals("/feed/count"))feedMode=uri.substring("/feed/".length());
        return (redFeed+","+blueFeed+","+missingHeader).getBytes(StandardCharsets.US_ASCII);
    }
    static final AtomicInteger sourceReads=new AtomicInteger();
    static volatile String lastError="";
    // Record arrivals on the two actual proxy listeners. Keep the three
    // request types separate so a retry cannot erase a failed first attempt.
    static final char[][] arrivals=new char[3][86400];
    static synchronized void arrived(int port,String path){
        numbered(port,path);
        if(path.startsWith("/vpn/first-")){
            String id=path.substring("/vpn/first-".length());
            if(firstRoutes.computeIfPresent(id,(k,old)->!".".equals(old)?"X":port==18902?"B":port==18901?"A":"OTHER")==null)
                unknownFirst=true;
        }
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
        if(path.startsWith("/vpn/local-active-"))client.shutdownOutput();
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
        int good=0,timeouts=0,bindErrors=0,other=0,repeated=0,skipped=0;
        Set<Integer> used=new HashSet<>();
        InetSocketAddress previous=null;
        try{
            Network network=manager.getActiveNetwork();
            NetworkCapabilities caps=network==null?null:manager.getNetworkCapabilities(network);
            if(caps==null||!caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN))throw new IOException("no VPN");
            for(int j=0;j<(reuse?6:900);j++){
                boolean rebind=reuse&&j%3==1;
                if(reuse&&j%3==0)previous=null;
                if(rebind&&previous==null){
                    skipped++;Log.i(LABEL,"PORT "+id+" index="+j+" skipped=no-source");continue;
                }
                String path="/vpn/local-"+id+"-"+j;
                int local=0;
                long t=SystemClock.elapsedRealtime();
                String phase="bind",result="";
                portReceipts.put(path,0);
                try(Socket s=network.getSocketFactory().createSocket()){
                    if(reuse)s.setReuseAddress(true);
                    if(rebind){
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
                if(!reuse&&(other>0||bindErrors>0||timeouts>8))break;
                if(reuse)SystemClock.sleep(30);
            }
            String totals="DONE viaB="+good+" repeated="+repeated+" timeout="+timeouts+" bind="+bindErrors+" other="+other+(skipped==0?"":" skipped="+skipped);
            Log.i(LABEL,"PORT "+id+" "+totals);
            return totals;
        }catch(Exception failure){
            String message="ERROR "+failure.getClass().getSimpleName();
            Log.e(LABEL,"PORT "+id+" "+message);
            return message;
        }
    }
    // A single invocation uses one fixed source in a reserved test range.
    // The caller schedules retries, so long waits do not hold an HTTP socket.
    static byte[] interval(String token)throws Exception{
        if(!"ranchu".equals(Build.HARDWARE)||hostPort<=1024||hostPort>65535||
           !token.matches("[a-f0-9]{12}-(?:[0-9]|1[0-9]|2[0-3])-[abc]"))throw new IOException();
        String[] parts=token.split("-");
        int row=Integer.parseInt(parts[1]);
        boolean control="c".equals(parts[2]),active=(row&1)!=0&&!control;
        int source=(control?25100:25000)+row;
        String path="/vpn/local-"+(active?"active-":"passive-")+token;
        Network network=manager.getActiveNetwork();
        NetworkCapabilities caps=network==null?null:manager.getNetworkCapabilities(network);
        if(caps==null||!caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN))throw new IOException("no VPN");
        String status,phase="bind";
        long start=SystemClock.elapsedRealtime();
        if(portReceipts.putIfAbsent(path,0)!=null)throw new IOException("duplicate interval");
        try(Socket socket=network.getSocketFactory().createSocket()){
            socket.setReuseAddress(true);socket.setSoTimeout(3000);
            socket.bind(new InetSocketAddress(source));
            if(socket.getLocalPort()!=source)throw new BindException();
            phase="connect";start=SystemClock.elapsedRealtime();
            socket.connect(new InetSocketAddress("10.0.2.2",hostPort),2500);
            phase="read";status=probeReply(socket,path,hostPort);
            if(!"B".equals(status)||portReceipts.get(path)!=18902)status="wrong-reply";
        }catch(SocketTimeoutException e){status="timeout-"+phase;}
        catch(BindException e){status="bind-rejected";}
        catch(IOException e){status="error-"+phase;}
        finally{portReceipts.remove(path);}
        return (status+" "+source+" "+start+" "+SystemClock.elapsedRealtime()).getBytes(StandardCharsets.US_ASCII);
    }
    static volatile ConnectivityManager manager;
    static volatile ContentResolver resolver;
    // A genuinely separate Linux process in the external test UID. Only the
    // fixture may ask it to send one ticket to the fixed process-rule target.
    public static class NamedSender extends ContentProvider {
        @Override public boolean onCreate(){return true;}
        @Override public Bundle call(String method,String arg,Bundle data){
            if(!"observe".equals(method)||data==null||Binder.getCallingUid()!=android.os.Process.myUid()||
                arg==null||!arg.matches("[0-9a-f]{24}/process/[0-9]{5}")||
                !"steam.exe".equals(android.app.Application.getProcessName()))throw new SecurityException();
            manager=getContext().getSystemService(ConnectivityManager.class);
            hostPort=data.getInt("port");
            try{
                Bundle response=new Bundle();
                response.putString("receipt",senderReceipt(arg));
                return response;
            }catch(Exception error){throw new IllegalStateException("process sender unavailable",error);}
        }
        @Override public android.database.Cursor query(Uri u,String[] p,String s,String[] a,String o){throw new UnsupportedOperationException();}
        @Override public Uri insert(Uri u,ContentValues values){throw new UnsupportedOperationException();}
        @Override public int update(Uri u,ContentValues v,String s,String[] a){throw new UnsupportedOperationException();}
        @Override public int delete(Uri u,String s,String[] a){throw new UnsupportedOperationException();}
        @Override public String getType(Uri u){return null;}
    }
    static String senderReceipt(String request)throws Exception{
        String reply=new String(profileSocket(request),StandardCharsets.US_ASCII);
        return new org.json.JSONObject().put("reply",reply).put("name",android.app.Application.getProcessName())
            .put("pid",android.os.Process.myPid()).put("uid",android.os.Process.myUid()).toString();
    }
    static byte[] processSender(String request)throws Exception{
        if(!request.matches("[0-9a-f]{24}/(named|control)/[0-9]{5}")||!"ranchu".equals(Build.HARDWARE))throw new IOException();
        if(request.contains("/control/"))return senderReceipt(request.replace("/control/","/process/")).getBytes(StandardCharsets.UTF_8);
        Bundle args=new Bundle();args.putInt("port",hostPort);
        Bundle result=resolver.call(Uri.parse("content://app.oneclash.fixture.sender"),"observe",request.replace("/named/","/process/"),args);
        return result.getString("receipt").getBytes(StandardCharsets.UTF_8);
    }
    static InetAddress lookup(Network vpn,String label)throws Exception{
        return vpnName(vpn,label+".oneclash.invalid");
    }
    static InetAddress vpnName(Network vpn,String domain)throws Exception{return vpnName(vpn,domain,true);}
    static InetAddress vpnName(Network vpn,String domain,boolean fake)throws Exception{
        try(DatagramSocket dns=new DatagramSocket()){
            vpn.bindSocket(dns);dns.setSoTimeout(1500);
            ByteArrayOutputStream bytes=new ByteArrayOutputStream();
            DataOutputStream packet=new DataOutputStream(bytes);
            int transaction=new Random().nextInt(65536);
            packet.writeShort(transaction);packet.writeShort(256);packet.writeShort(1);packet.write(new byte[6]);
            for(String s:domain.split("[.]")){packet.writeByte(s.length());packet.writeBytes(s);}
            packet.writeByte(0);packet.writeShort(1);packet.writeShort(1);
            byte[] question=bytes.toByteArray();
            dns.send(new DatagramPacket(question,question.length,InetAddress.getByName("198.18.0.2"),53));
            byte[] buf=new byte[2048];
            DatagramPacket answer=new DatagramPacket(buf,buf.length);dns.receive(answer);
            int first=question.length,end=answer.getLength();
            if(end<first+16||buf[0]!=question[0]||buf[1]!=question[1]||(buf[3]&15)!=0||buf[7]!=1)throw new IOException("DNS response");
            if((buf[first]&192)==192)first+=2;
            else{while(first<end&&buf[first]>0)first+=1+buf[first];first++;}
            if(first+14>end||buf[first+1]!=1||buf[first+9]!=4)throw new IOException("not IPv4");
            if(fake&&(buf[first+10]!=(byte)198||(buf[first+11]&254)!=18))throw new IOException("not a fake address");
            if(!fake&&(!Arrays.equals(Arrays.copyOfRange(question,12,question.length),Arrays.copyOfRange(buf,12,question.length))||
                !Arrays.equals(Arrays.copyOfRange(buf,first+10,first+14),new byte[]{(byte)192,0,2,34})))
                throw new IOException("wrong redir-host answer");
            return InetAddress.getByAddress(Arrays.copyOfRange(buf,first+10,first+14));
        }
    }
    // No user-supplied host or port. The DNS answer is documentation-only
    // and is never dialed. Traffic goes to the AVD's host loopback peer.
    static byte[] redirPackets(String id)throws Exception{
        if(!id.matches("[a-f0-9]{12}r([01][0-9]|2[0-2])")||!"ranchu".equals(Build.HARDWARE))throw new IOException();
        Network vpn=manager.getActiveNetwork();
        NetworkCapabilities caps=vpn==null?null:manager.getNetworkCapabilities(vpn);
        if(caps==null||!caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN))throw new IOException("no VPN");
        vpnName(vpn,id+".oneclash.invalid",false);
        InetAddress gate=InetAddress.getByName("10.0.2.2");
        int local=23800+Integer.parseInt(id.substring(13));
        try(DatagramSocket socket=new DatagramSocket(local)){
            vpn.bindSocket(socket);socket.setSoTimeout(1500);
            for(int i=0;i<10;i++){
                byte[] data=(id+i).getBytes(StandardCharsets.US_ASCII);
                socket.send(new DatagramPacket(data,data.length,gate,3478));
                DatagramPacket reply=new DatagramPacket(new byte[64],64);socket.receive(reply);
                if(!reply.getAddress().equals(gate)||reply.getPort()!=3478||reply.getLength()!=data.length||
                    !Arrays.equals(data,Arrays.copyOf(reply.getData(),data.length)))throw new IOException("unexpected UDP reply");
            }
        }
        return (id+" 10 "+local).getBytes(StandardCharsets.US_ASCII);
    }
    // The active VPN is required and bound explicitly. Addresses and port
    // are fixed, the VPN routes them only to the two loopback test receivers.
    static byte[] policyPackets(Network vpn,String ticket)throws Exception{
        StringBuilder replies=new StringBuilder();
        int sequence=0,group=0;
        for(String destinations:new String[]{"33","44","3434","4343"}){
            try(DatagramSocket sender=new DatagramSocket(24910+group++)){
                vpn.bindSocket(sender);sender.setSoTimeout(900);
                for(char address:destinations.toCharArray()){
                    InetAddress target=InetAddress.getByName("192.0.2."+address);
                    byte[] data=(ticket+(char)('A'+sequence++)+"0").getBytes(StandardCharsets.US_ASCII);
                    data[13]=0;
                    sender.send(new DatagramPacket(data,data.length,target,443));
                    DatagramPacket packet=new DatagramPacket(new byte[64],64);
                    try{sender.receive(packet);}catch(SocketTimeoutException missed){replies.append("---");continue;}
                    byte[] received=packet.getData();
                    if(packet.getLength()!=14||!packet.getAddress().equals(target)||packet.getPort()!=443||
                        !Arrays.equals(Arrays.copyOf(data,13),Arrays.copyOf(received,13))||
                        received[13]<'3'||received[13]>'4')throw new IOException("invalid policy response");
                    replies.append((char)received[12]).append(address).append((char)received[13]);
                }
            }
        }
        return replies.toString().getBytes(StandardCharsets.US_ASCII);
    }
    static byte[] datagrams(String id)throws Exception{
        if(id.length()==15)return redirPackets(id);
        Network vpn=manager.getActiveNetwork();
        NetworkCapabilities caps=vpn==null?null:manager.getNetworkCapabilities(vpn);
        if(caps==null||!caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN)||!"ranchu".equals(Build.HARDWARE)||
            !id.matches("[0-9a-f]{12}[abcdefg]"))throw new IOException("no test VPN");
        if(id.endsWith("g"))return policyPackets(vpn,id.substring(0,12));
        char mode=id.charAt(12);
        boolean held=mode=='a',literal=mode=='d';
        InetAddress gate=InetAddress.getByName("10.0.2.2");
        InetAddress first=literal?gate:lookup(vpn,held?"fast":mode=='b'?"plain":mode=='e'?"primary":mode=='f'?"before":"left");
        InetAddress second=literal?gate:lookup(vpn,held?"slow":mode=='b'?"other":mode=='e'?"secondary":mode=='f'?"after":"right");
        if(!literal&&first.equals(second))throw new IOException("fake aliases");
        try(DatagramSocket socket=new DatagramSocket()){
            vpn.bindSocket(socket);
            int local=socket.getLocalPort();
            StringBuilder returns=new StringBuilder(),wrong=new StringBuilder();
            int invalid=0;
            String during="";
            for(int pass=0;pass<4;pass++){
                int start=pass==0?0:pass==1?1:pass==2?2:7;
                int limit=pass==0?1:pass==1?2:pass==2?7:10;
                for(int i=start;i<limit;i++){
                    boolean alternate=i==1||i==8||i==9;
                    byte[] data=(id+i).getBytes(StandardCharsets.US_ASCII);
                    socket.send(new DatagramPacket(data,data.length,alternate?second:first,
                        mode=='c'||mode=='e'||(literal||mode=='f')&&alternate?3478:443));
                }
                if(pass==1){if(held)Thread.sleep(80);continue;}
                if(pass==3)Thread.sleep(10);
                long until=SystemClock.elapsedRealtime()+(pass==2&&held?500:pass==3?2200:900);
                while(returns.length()<limit&&SystemClock.elapsedRealtime()<until){
                    socket.setSoTimeout((int)Math.max(1,until-SystemClock.elapsedRealtime()));
                    DatagramPacket reply=new DatagramPacket(new byte[64],64);
                    try{socket.receive(reply);}catch(SocketTimeoutException e){break;}
                    String body=new String(reply.getData(),0,reply.getLength(),StandardCharsets.US_ASCII);
                    if(body.length()!=14||!body.startsWith(id)||!Character.isDigit(body.charAt(13))){invalid++;continue;}
                    char n=body.charAt(13);returns.append(n);
                    boolean alt=n=='1'||n=='8'||n=='9';
                    if(!reply.getAddress().equals(alt?second:first)||reply.getPort()!=(mode=='c'||mode=='e'||(literal||mode=='f')&&alt?3478:443))wrong.append(n);
                }
                if(pass==2){during=returns.toString();if(held)Thread.sleep(500);}
            }
            return (local+";"+first.getHostAddress()+";"+second.getHostAddress()+";"+returns+";"+wrong+";"+during+";"+invalid).getBytes(StandardCharsets.US_ASCII);
        }
    }
    // Compare an OS-selected local port with a known fresh one on the
    // same VPN Network and destination. Record the port before connecting.
    // Exactly one controlled connection per label, through this independent
    // UID's VPN Network. The sender cannot provide a destination or payload.
    static byte[] profileSocket(String request)throws Exception{
        if(!request.matches("[0-9a-f]{24}/(tcp|ovpn|wg|steam|cdn|ads|both|allow|cn|process|udp-direct|udp-deny)/[0-9]{5}")||!"ranchu".equals(Build.HARDWARE)||
           hostPort<1024||hostPort>65535)throw new IOException("invalid case");
        String[] fields=request.split("/");
        int src=Integer.parseInt(fields[2]);
        if(src<22000||src>=31000)throw new IOException("invalid source");
        Network network=manager.getActiveNetwork();
        NetworkCapabilities caps=network==null?null:manager.getNetworkCapabilities(network);
        if(caps==null||!caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN))return "NO-VPN".getBytes(StandardCharsets.US_ASCII);
        String host=fields[1].equals("wg")?"10.72.0.1":fields[1].equals("ovpn")?"10.73.0.1":"10.0.2.2";
        String domain=null;
        switch(fields[1]){
            case "steam":domain="steamcommunity.com";break;
            case "cdn":domain="cdn.steamcontent.com";break;
            case "ads":domain="blocked.ads.invalid";break;
            case "both":domain="both.double.invalid";break;
            case "allow":case "udp-deny":domain="allowed.ads.invalid";break;
            case "cn":domain="exact.local.test";break;
            case "process":domain="process.inside.test";break;
        }
        InetAddress target=domain==null?InetAddress.getByName(host):vpnName(network,domain);
        if(fields[1].startsWith("udp-")){
            try(DatagramSocket datagram=new DatagramSocket(src)){
                network.bindSocket(datagram);
                byte[] bytes=fields[0].getBytes(StandardCharsets.US_ASCII);
                datagram.send(new DatagramPacket(bytes,bytes.length,target,hostPort));
                return ("SENT-"+src).getBytes(StandardCharsets.US_ASCII);
            }
        }
        String stage="bind";
        try(Socket socket=network.getSocketFactory().createSocket()){
            socket.bind(new InetSocketAddress(src));
            stage="connect";socket.setSoTimeout(9000);
            socket.connect(new InetSocketAddress(target,hostPort),4000);
            stage="reply";
            String header="GET /route/"+fields[0]+"/chunk/4096 HTTP/1.1\r\nHost: "+(domain==null?host:domain)+":"+hostPort+"\r\nConnection: close\r\n\r\n";
            socket.getOutputStream().write(header.getBytes(StandardCharsets.US_ASCII));
            BufferedInputStream response=new BufferedInputStream(socket.getInputStream());
            ByteArrayOutputStream buffer=new ByteArrayOutputStream();
            for(int b;(b=response.read())!=-1&&buffer.size()<8192;)buffer.write(b);
            String raw=buffer.toString("US-ASCII");
            int pos=raw.indexOf("\r\n\r\n");
            if(pos<0||!raw.startsWith("HTTP/1.1 200 ")||!raw.substring(pos+4).matches("a{4096}"))throw new IOException("body");
            return ("OK-"+src).getBytes(StandardCharsets.US_ASCII);
        }catch(SocketTimeoutException timeout){return ("TIMEOUT-"+stage).getBytes(StandardCharsets.US_ASCII);}
        catch(IOException failed){return ("ERROR-"+stage).getBytes(StandardCharsets.US_ASCII);}
    }
    // Only the separate fixture UID. Each request gets a unique path. Hold
    // the HTTP response after arrival just long enough for the host to read
    // the source port from the authenticated, standard /connections endpoint.
    static volatile String series="",inFlight="",failure="";
    static volatile CountDownLatch reached,release;
    static volatile Future<byte[]> outcome;
    static final char[][] observed=new char[4][600];
    static final java.util.regex.Pattern seriesPath=java.util.regex.Pattern.compile(
        "^/vpn/(?:local-|component-steady-)([0-9a-f]{12})-([0-9]{1,3})-([fnhp])(?:/payload)?$");
    static synchronized void numbered(int port,String path){
        if(series.isEmpty())return;
        java.util.regex.Matcher match=seriesPath.matcher(path);
        if(!match.matches()||!match.group(1).equals(series))return;
        int i=Integer.parseInt(match.group(2));
        if(i>=600)return;
        char[] row=observed["fnhp".indexOf(match.group(3))];
        row[i]=row[i]!=0?'X':port==18902?'B':'A';
    }
    static synchronized String sample(String name,int cycle)throws IOException{
        if(!name.equals(series)||cycle<0||cycle>=20)throw new IOException();
        StringBuilder out=new StringBuilder();
        for(char[] row:observed){
            if(out.length()!=0)out.append('/');
            for(int i=cycle*30;i<cycle*30+30;i++)out.append(row[i]==0?'.':row[i]);
        }
        return out.toString();
    }
    static String portTrial(String arguments)throws Exception{
        if(!"ranchu".equals(Build.HARDWARE)||hostPort<1024||hostPort>65535||
           !arguments.matches("[0-9a-f]{12}/(begin|read/[0-9]{1,2}|[0-9]{1,3}/[hp]/(start|finish))"))throw new IOException();
        String[] pieces=arguments.split("/");
        if(pieces[1].equals("begin")){
            synchronized(Fixture.class){
                if(!inFlight.isEmpty())throw new IOException();
                for(char[] row:observed)Arrays.fill(row,(char)0);
                series=pieces[0];
            }
            return "ready";
        }
        if("read".equals(pieces[1]))return sample(pieces[0],Integer.parseInt(pieces[2]));
        if(!pieces[0].equals(series)||Integer.parseInt(pieces[1])>=600)throw new IOException();
        String path="/vpn/component-steady-"+series+"-"+pieces[1]+"-"+pieces[2]+("p".equals(pieces[2])?"/payload":"");
        if("start".equals(pieces[3])){
            CountDownLatch arrived=new CountDownLatch(1);
            synchronized(Fixture.class){
                if(!inFlight.isEmpty())throw new IOException();
                reached=arrived;release=new CountDownLatch(1);failure="";inFlight=path;
                outcome=jobs.submit(()->{
                    try{return dynamic(path);}
                    finally{arrived.countDown();}
                });
            }
            if(!arrived.await(6,TimeUnit.SECONDS))throw new IOException();
            return outcome.isDone()||!failure.isEmpty()?"closed":Integer.toString(hostPort);
        }
        if(!path.equals(inFlight))throw new IOException();
        release.countDown();
        try{
            String reply=new String(outcome.get(6,TimeUnit.SECONDS),StandardCharsets.US_ASCII);
            if(!failure.isEmpty())return failure;
            if("verified 18902".equals(reply)&&pieces[2].equals("h")||"1048576".equals(reply)&&pieces[2].equals("p"))return "B";
            return "wrong-reply";
        }finally{inFlight="";outcome=null;}
    }
    static String errorKind(IOException problem){
        String name=problem.getClass().getSimpleName();
        if(!name.matches("[A-Za-z]{1,50}"))name="Error";
        // No exception text is returned. Some platform releases include the
        // assigned local port in a connect timeout, others do not.
        java.util.regex.Matcher port=java.util.regex.Pattern.compile(
            "\\bfrom\\s+[^\\s]{1,100}\\s+\\(port ([0-9]{1,5})\\)").matcher(String.valueOf(problem.getMessage()));
        return name+"-"+(port.find()?port.group(1):"0");
    }
    static byte[] componentSocket(String request)throws Exception{
        if(!request.matches("[0-9a-f]{12}-[0-9]{1,3}-[fn]")||!"ranchu".equals(Build.HARDWARE)||
            hostPort<1024||hostPort>65535)throw new IOException("invalid test case");
        int n=Integer.parseInt(request.split("-")[1]);
        Network network=manager.getActiveNetwork();
        NetworkCapabilities caps=network==null?null:manager.getNetworkCapabilities(network);
        if(n>=600||caps==null||!caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN))throw new IOException("no VPN");
        String path="/vpn/local-"+request;
        int local=0;
        String phase="bind",result;
        portReceipts.put(path,0);
        try(Socket socket=network.getSocketFactory().createSocket()){
            socket.bind(new InetSocketAddress(request.endsWith("-f")?21000+n:0));
            local=socket.getLocalPort();
            phase="connect";socket.setSoTimeout(3000);
            socket.connect(new InetSocketAddress("10.0.2.2",hostPort),2500);
            phase="read";result=probeReply(socket,path,hostPort);
            if(!"B".equals(result)||portReceipts.get(path)!=18902)result="bad-endpoint";
        }catch(SocketTimeoutException timeout){result="timeout-"+phase;}
        catch(IOException problem){result="error-"+phase;}
        finally{portReceipts.remove(path);}
        return (local+" "+result).getBytes(StandardCharsets.US_ASCII);
    }
    // A real query to the VPN's DNS address. Never use the OS resolver or
    // accept a response from an alternate network. Timings include TCP connect.
    private static int word(byte[] data,int pos)throws IOException{
        if(pos<0||pos+2>data.length)throw new IOException();
        return (data[pos]&255)*256+(data[pos+1]&255);
    }
    private static byte[] dnsRoundTrip(Network network,boolean tcp,byte[] message)throws IOException{
        InetAddress host=InetAddress.getByName("198.18.0.2");
        if(tcp)try(Socket client=new Socket()){
            network.bindSocket(client);client.setSoTimeout(12500);
            client.connect(new InetSocketAddress(host,53),12500);
            DataOutputStream out=new DataOutputStream(client.getOutputStream());
            out.writeShort(message.length);out.write(message);out.flush();
            DataInputStream in=new DataInputStream(client.getInputStream());
            int size=in.readUnsignedShort();
            if(size<12||size>2048)throw new IOException();
            byte[] answer=new byte[size];in.readFully(answer);return answer;
        }
        try(DatagramSocket client=new DatagramSocket()){
            network.bindSocket(client);client.setSoTimeout(12500);client.connect(host,53);
            client.send(new DatagramPacket(message,message.length,host,53));
            DatagramPacket reply=new DatagramPacket(new byte[2048],2048);client.receive(reply);
            if(!host.equals(reply.getAddress())||reply.getPort()!=53)throw new IOException();
            return Arrays.copyOf(reply.getData(),reply.getLength());
        }
    }
    private static int parseAnswer(byte[] query,byte[] data,int type)throws IOException{
        int pos=query.length;
        if(data.length<pos||word(data,0)!=word(query,0)||(word(data,2)&0xfa0f)!=0x8000||word(data,4)!=1||
            !Arrays.equals(Arrays.copyOfRange(query,12,pos),Arrays.copyOfRange(data,12,pos)))throw new IOException();
        int n=word(data,6);
        if(n==0)return 0;
        if(n!=1)throw new IOException();
        if(word(data,pos)==0xc00c)pos+=2;
        else{
            int end=pos+query.length-16;
            if(end>data.length||!Arrays.equals(Arrays.copyOfRange(query,12,query.length-4),Arrays.copyOfRange(data,pos,end)))
                throw new IOException();
            pos=end;
        }
        byte[] expected=type==1?new byte[]{(byte)192,0,2,34}:
            type==28?InetAddress.getByName("2001:db8::34").getAddress():new byte[]{0,1,0};
        if(word(data,pos)!=type||word(data,pos+2)!=1||word(data,pos+8)!=expected.length||
           pos+10+expected.length>data.length||!Arrays.equals(expected,Arrays.copyOfRange(data,pos+10,pos+10+expected.length)))
            throw new IOException();
        return 1;
    }
    static byte[] dnsFlight(String id)throws Exception{
        if(!id.matches("[a-f0-9]{12}d[0-5][0-7]")||!"ranchu".equals(Build.HARDWARE)||Build.VERSION.SDK_INT!=36)
            throw new IOException();
        Network vpn=manager.getActiveNetwork();
        NetworkCapabilities caps=vpn==null?null:manager.getNetworkCapabilities(vpn);
        if(caps==null||!caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN))throw new IOException();
        int slot=id.charAt(14)-'0',type=new int[]{1,28,64,65}[slot%4];
        Random random=new Random();
        StringBuilder trace=new StringBuilder(id);
        for(int i=0;i<40;i++){
            String label=id+"-"+Math.min(i,19);
            ByteArrayOutputStream buffer=new ByteArrayOutputStream();
            DataOutputStream packet=new DataOutputStream(buffer);
            packet.writeShort(random.nextInt(65536));packet.writeShort(256);packet.writeShort(1);packet.write(new byte[6]);
            for(String part:new String[]{label,"oneclash","invalid"}){packet.writeByte(part.length());packet.writeBytes(part);}
            packet.writeByte(0);packet.writeShort(type);packet.writeShort(1);
            byte[] query=buffer.toByteArray();
            long start=SystemClock.elapsedRealtimeNanos();
            String result;
            try{
                byte[] data=dnsRoundTrip(vpn,slot>=4,query);
                result=parseAnswer(query,data,type)==1?"Y":"N";
            }catch(SocketTimeoutException timeout){result="T";}
            catch(IOException failure){result="E";}
            trace.append(' ').append(result).append((SystemClock.elapsedRealtimeNanos()-start)/1000);
            if(result.equals("T")||result.equals("E"))break;
        }
        if(!vpn.equals(manager.getActiveNetwork()))throw new IOException();
        return trace.toString().getBytes(StandardCharsets.US_ASCII);
    }
    // Arm the separate UID before the app requests a new VpnService. A
    // packet sent on any other Network would invalidate the experiment.
    static volatile Future<String> firstResult;
    static volatile String firstId="";
    static volatile boolean unknownFirst;
    static final ConcurrentHashMap<String,String> firstRoutes=new ConcurrentHashMap<>();
    static Network currentVpn(){
        Network current=manager.getActiveNetwork();
        NetworkCapabilities caps=current==null?null:manager.getNetworkCapabilities(current);
        return caps!=null&&caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN)?current:null;
    }
    static String firstSocket(String id,CountDownLatch armed)throws Exception{
        long before=SystemClock.elapsedRealtime();
        armed.countDown();
        Network vpn;
        while((vpn=currentVpn())==null){
            if(SystemClock.elapsedRealtime()-before>16000)throw new SocketTimeoutException();
            Thread.sleep(4);
        }
        String result="ERROR";
        long sent=0;
        int source=0;
        try(Socket client=new Socket()){
            vpn.bindSocket(client);client.setSoTimeout(5000);
            sent=SystemClock.elapsedRealtime();
            client.connect(new InetSocketAddress("10.0.2.2",hostPort),5000);
            source=client.getLocalPort();
            result=probeReply(client,"/vpn/first-"+id,hostPort);
            if(!vpn.equals(currentVpn()))result="NETWORK";
        }catch(IOException error){result=error.getClass().getSimpleName();}
        return id+" "+result+" "+before+" "+sent+" "+SystemClock.elapsedRealtime()+" "+source;
    }
    static byte[] firstRequest(String command)throws Exception{
        if(!"ranchu".equals(Build.HARDWARE)||Build.VERSION.SDK_INT!=36||hostPort<=1024||hostPort>65535||
            !command.matches("(arm|get|verify)/[0-9a-f]{12}-[0-9]{1,3}"))throw new IOException();
        String id=command.split("/")[1];
        if(command.startsWith("verify/")){
            int count=Integer.parseInt(id.substring(13));
            if(unknownFirst||count<1||count>500||firstRoutes.size()!=count||firstResult!=null)throw new IOException();
            for(int i=0;i<count;i++)if(!"B".equals(firstRoutes.get(id.substring(0,13)+i)))throw new IOException();
            return ("verified "+count).getBytes(StandardCharsets.US_ASCII);
        }
        if(command.startsWith("arm/")){
            long start=SystemClock.elapsedRealtime();
            while(currentVpn()!=null&&SystemClock.elapsedRealtime()-start<3000)Thread.sleep(10);
            if(currentVpn()!=null||firstResult!=null||firstRoutes.size()>=500||firstRoutes.putIfAbsent(id,".")!=null)
                throw new IOException();
            CountDownLatch armed=new CountDownLatch(1);
            firstId=id;
            firstResult=jobs.submit(()->firstSocket(id,armed));
            if(!armed.await(2,TimeUnit.SECONDS))throw new IOException();
            return id.getBytes(StandardCharsets.US_ASCII);
        }
        if(!id.equals(firstId)||firstResult==null)throw new IOException();
        String row=firstResult.get(12,TimeUnit.SECONDS);
        firstResult=null;
        return (row+" "+firstRoutes.get(id)).getBytes(StandardCharsets.US_ASCII);
    }
    static byte[] dynamic(String uri)throws Exception{
        if(uri.matches("/audit/default/[0-9a-f]{12}[0-3]")&&"ranchu".equals(Build.HARDWARE)&&
            Build.VERSION.SDK_INT==36&&hostPort>1024&&hostPort<65536)
            return unbound(uri.substring("/audit/default/".length()),hostPort).getBytes(StandardCharsets.US_ASCII);
        if(uri.startsWith("/audit/first/"))return firstRequest(uri.substring("/audit/first/".length()));
        if(uri.startsWith("/audit/dns/"))return dnsFlight(uri.substring("/audit/dns/".length()));
        if(uri.startsWith("/audit/interval/"))return interval(uri.substring(16));
        if(uri.startsWith("/profile-process/"))return processSender(uri.substring("/profile-process/".length()));
        if(uri.startsWith("/profile-wire/"))return profileSocket(uri.substring("/profile-wire/".length()));
        if(uri.startsWith("/component-socket/"))return componentSocket(uri.substring(18));
        if(uri.startsWith("/datagrams/"))return datagrams(uri.substring(11));
        if(uri.startsWith("/audit/ports/"))return portTrial(uri.substring(13)).getBytes(StandardCharsets.US_ASCII);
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
        if(uri.equals("/port-reuse")||uri.equals("/port-active")){
            if(hostPort<=1024||hostPort>65535||!"ranchu".equals(Build.HARDWARE))throw new IOException("no emulator host");
            String cycle=UUID.randomUUID().toString().replace("-","").substring(0,12);
            if(uri.endsWith("active"))cycle="active-"+cycle;
            return sourcePorts(cycle,hostPort,true).getBytes(StandardCharsets.US_ASCII);
        }
        if(uri.equals("/reads"))return sourceReads.toString().getBytes(StandardCharsets.US_ASCII);
        if(uri.equals("/dynamic"))sourceReads.incrementAndGet();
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
                if(uri.equals(inFlight))failure=errorKind(blocked);
                lastError=blocked.getClass().getSimpleName()+" "+blocked.getMessage();
                return "BLOCKED".getBytes();
            }
            finally{con.disconnect();}
        }
        if(uri.startsWith("/big/")){
            bigReads.incrementAndGet();
            StringBuilder s=new StringBuilder("proxies:\n");
            String pad=new String(new char[240]).replace('\0','x');
            if(!uri.equals("/big/a")&&!uri.equals("/big/b"))throw new IOException();
            for(int i=0;i<10500;i++){
                int endpoint=uri.endsWith("a")&&i==0?18901:uri.endsWith("b")&&i==10499?18902:18903;
                s.append(" - {name: '").append(uri.substring(5)).append(i).append(pad)
                    .append("', type: http, server: 127.0.0.1, port: ").append(endpoint).append("}\n");
            }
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
                        String line,auth="";boolean cached=false,range=false;
                        while((line=reader.readLine())!=null&&!line.isEmpty()){
                            if(line.regionMatches(true,0,"X-Fixture-ID:",0,13))auth=line.substring(13).trim();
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
                        if(port>=18901&&uri.equals(inFlight)){
                            CountDownLatch gate=release;
                            reached.countDown();
                            if(!gate.await(2200,TimeUnit.MILLISECONDS))return;
                        }
                        if(port==18902&&uri.contains("/matrix/")){
                            if(uri.endsWith("/payload"))matrixBodies.incrementAndGet();
                            if(uri.endsWith("/"+matrixHold)){
                                CountDownLatch gate=matrixGate;
                                matrixReached.incrementAndGet();
                                if(!gate.await(12,TimeUnit.SECONDS))return;
                            }
                        }
                        boolean paced=port>=18901&&uri.endsWith("/paced-payload");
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
                        if(port==18899&&(uri.startsWith("/profile-process/")||uri.startsWith("/profile-wire/")||uri.startsWith("/component-socket/")||uri.startsWith("/datagrams/")||uri.equals("/port-reuse")||uri.equals("/port-active")||uri.startsWith("/vpn/")||uri.startsWith("/set/")||uri.startsWith("/big/")||
                            uri.startsWith("/fail-port/")||uri.startsWith("/audit/")||uri.equals("/counts")||uri.equals("/last-issue")||uri.equals("/slow-next")||
                            uri.equals("/late-rules")||uri.equals("/late-count")||uri.equals("/slow-active")||uri.startsWith("/slow-port/")||uri.equals("/reads")||uri.equals("/dynamic")||uri.equals("/slow-feed"))){
                            cached=false;data=dynamic(uri);
                        }
                        if(port==18899&&uri.startsWith("/feed/")){cached=false;data=feed(uri,auth);}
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
        manager=getSystemService(ConnectivityManager.class);resolver=getContentResolver();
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
