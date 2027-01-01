package app.oneclash;

import android.os.SystemClock;
import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicInteger;

// Only the test APK and the desktop loopback can answer these packets. The
// sending UID is the separate fixture, using Android's actual VPN Network.
final class MobileDatagrams implements AutoCloseable {
    final MobileRegression lab;
    final DatagramSocket resolver,second;
    final ExecutorService work=Executors.newFixedThreadPool(4);
    final AtomicInteger held=new AtomicInteger(),flightCount=new AtomicInteger();
    final StringBuffer received=new StringBuffer();
    volatile boolean failed;
    final String ticket;
    final Set<String> questions=Collections.synchronizedSet(new HashSet<>());
    MobileDatagrams(MobileRegression lab,String ticket)throws Exception{this(lab,ticket,0);}
    MobileDatagrams(MobileRegression lab,String ticket,int port)throws Exception{
        this.lab=lab;this.ticket=ticket;
        if(!ticket.matches("[0-9a-f]{12}"))throw new IOException();
        resolver=new DatagramSocket(port,InetAddress.getByName("127.0.0.1"));
        try{second=new DatagramSocket(3478,InetAddress.getByName("127.0.0.2"));}
        catch(Throwable bad){resolver.close();throw bad;}
        work.execute(this::dns);work.execute(this::echo);
    }
    void echo(){
        try{
            for(;;){
                DatagramPacket p=new DatagramPacket(new byte[64],64);second.receive(p);
                if(!p.getAddress().isLoopbackAddress()||p.getLength()!=14)continue;
                String id=new String(p.getData(),0,14,StandardCharsets.US_ASCII);
                if(!id.startsWith(ticket+"c"))continue;
                received.append(id.charAt(13));second.send(p);
            }
        }catch(Exception e){if(!second.isClosed())failed=true;}
    }
    void dns(){
        try{
            for(;;){
                byte[] raw=new byte[2048];
                DatagramPacket query=new DatagramPacket(raw,raw.length);
                resolver.receive(query);
                if(!query.getAddress().isLoopbackAddress()||query.getLength()<17||raw[4]!=0||raw[5]!=1)continue;
                int pos=12;
                ArrayList<String> labels=new ArrayList<>();
                while(pos<query.getLength()&&raw[pos]>0&&raw[pos]<64&&pos+raw[pos]<query.getLength()){
                    int len=raw[pos++];
                    labels.add(new String(raw,pos,len,StandardCharsets.US_ASCII));pos+=len;
                }
                if(pos+5>query.getLength()||raw[pos]!=0)continue;
                String host=String.join(".",labels).toLowerCase(Locale.ROOT);
                boolean redir=host.matches(ticket+"r([01][0-9]|2[0-2])\\.oneclash\\.invalid");
                boolean ipv4=raw[pos+1]==0&&raw[pos+2]==1&&raw[pos+3]==0&&raw[pos+4]==1&&
                    (redir||host.matches("(fast|slow|plain|other|left|right|primary|secondary|before|after)\\.oneclash\\.invalid"));
                byte[] bytes=Arrays.copyOf(raw,pos+5);bytes[2]=(byte)129;bytes[3]=(byte)128;
                Arrays.fill(bytes,6,12,(byte)0);
                ByteArrayOutputStream out=new ByteArrayOutputStream();
                if(host.matches(ticket+"d[0-5][0-7]-([0-9]|1[0-9])\\.oneclash\\.invalid")){
                    int type=new int[]{1,28,64,65}[(host.charAt(14)-'0')%4];
                    if(raw[pos+1]!=0||raw[pos+2]!=type||raw[pos+3]!=0||raw[pos+4]!=1){failed=true;continue;}
                    questions.add(host);flightCount.incrementAndGet();
                    bytes[7]=1;
                    out.write(bytes);
                    byte[] value=type==1?new byte[]{(byte)192,0,2,34}:
                        type==28?new byte[]{32,1,13,(byte)184,0,0,0,0,0,0,0,0,0,0,0,52}:new byte[]{0,1,0};
                    out.write(new byte[]{(byte)192,12,0,(byte)type,0,1,0,0,0,60,0,(byte)value.length});
                    out.write(value);
                    byte[] data=out.toByteArray();
                    resolver.send(new DatagramPacket(data,data.length,query.getSocketAddress()));
                    continue;
                }
                if(ipv4){bytes[7]=1;questions.add(host);}
                out.write(bytes);
                if(ipv4){
                    out.write(new byte[]{(byte)192,12,0,1,0,1,0,0,0,60,0,4});
                    out.write(redir?new byte[]{(byte)192,0,2,34}:host.startsWith("right.")?new byte[]{127,0,0,2}:new byte[]{10,0,2,2});
                }
                byte[] answer=out.toByteArray();
                DatagramPacket reply=new DatagramPacket(answer,answer.length,query.getSocketAddress());
                if(ipv4&&host.startsWith("slow.")){
                    held.incrementAndGet();
                    work.execute(()->{
                        try{Thread.sleep(900);resolver.send(reply);}
                        catch(Exception e){if(!resolver.isClosed())failed=true;}
                    });
                }else resolver.send(reply);
            }
        }catch(Exception e){if(!resolver.isClosed())failed=true;}
    }
    String flight(int cycle,int slot)throws Exception{
        String id=ticket+"d"+cycle+slot;
        int before=flightCount.get();
        String response=lab.call("audit/dns/"+id);
        if(failed||!response.startsWith(id+" "))throw new IOException("DNS observer");
        int distinct=0;
        for(int i=0;i<20;i++)if(questions.contains(id+"-"+i+".oneclash.invalid"))distinct++;
        return distinct+" "+(flightCount.get()-before)+" "+response.substring(id.length()+1);
    }
    private long redirHits(Engine active)throws Exception{
        org.json.JSONArray rules=active.get("/rules",5000).getJSONArray("rules");
        long total=-1;
        for(int i=0;i<rules.length();i++){
            org.json.JSONObject row=rules.getJSONObject(i);
            if("3478".equals(row.optString("payload"))&&"DIRECT".equals(row.optString("proxy"))){
                if(total!=-1)throw new IOException("ambiguous rule");
                total=row.getJSONObject("extra").getLong("hitCount");
            }
        }
        if(total<0)throw new IOException("missing rule");
        return total;
    }
    boolean redir(int cycle)throws Exception{
        String id=ticket+String.format(Locale.ROOT,"r%02d",cycle);
        Engine active=lab.app.connected;
        if(active==null||!lab.app.online()||lab.app.index().fakeIp||questions.contains(id+".oneclash.invalid"))return false;
        long before=redirHits(active);
        String receipt=lab.call("datagrams/"+id);
        return receipt.equals(id+" 10 "+(23800+cycle))&&questions.contains(id+".oneclash.invalid")&&
            !failed&&lab.app.connected==active&&lab.app.online()&&redirHits(active)==before+1;
    }
    boolean external()throws Exception{
        String[] fields=lab.call("datagrams/"+ticket+"c").split(";",-1);
        return !failed&&fields.length==7&&fields[3].replaceAll("[189]","").equals("0234567")&&
            fields[3].replaceAll("[0234567]","").equals("189")&&fields[4].isEmpty()&&fields[6].equals("0")&&
            received.toString().equals("189")&&questions.contains("left.oneclash.invalid")&&questions.contains("right.oneclash.invalid");
    }
    void run()throws Exception{run("");}
    void run(String runtime)throws Exception{
        lab.stop();
        OneClash app=lab.app;Store.State before=app.state;
        StringBuffer trace=new StringBuffer();
        try(PolicyEcho east=new PolicyEcho(ticket,'3',trace);PolicyEcho west=new PolicyEcho(ticket,'4',trace)){
            Profile p=lab.profile("UDP laboratory",
                "proxies:\n  - {name: Unused, type: http, server: 127.0.0.1, port: 18901}\n"+east.node("East")+west.node("West")+
                "proxy-groups: [{name: Manual, type: select, proxies: [Unused]}]\n"+
                "dns: {enable: true, enhanced-mode: fake-ip, use-hosts: false, use-system-hosts: false, nameserver: ['127.0.0.1:"+resolver.getLocalPort()+"']}\n"+
                "rules: ['IP-CIDR,192.0.2.3/32,East,no-resolve','IP-CIDR,192.0.2.4/32,West,no-resolve',"+
                "'DOMAIN-SUFFIX,oneclash.invalid,DIRECT', 'IP-CIDR,10.0.2.2/32,DIRECT,no-resolve', 'MATCH,REJECT']\n");
            p.runtime=runtime;
            lab.install(p);lab.start();
            MobileTransport.verify(lab,"udp",runtime);
            try{
                String expected="A33B33C44D44E33F44G33H44I44J33K44L33";
                String replies=lab.call("datagrams/"+ticket+"g");
                lab.check(east.intact()&&west.intact()&&expected.contentEquals(trace)&&expected.equals(replies),
                    "UDP policy ports=24910-24913 sent=334434344343 received="+trace+" replied="+replies);
            }catch(Exception e){lab.check(false,"UDP policy incomplete "+e.getClass().getSimpleName());}
            for(char mode:new char[]{'a','b','c','d','e','f'}){
                try{
                    long start=SystemClock.elapsedRealtime();
                    String row=lab.call("datagrams/"+ticket+mode);
                    String[] fields=row.split(";",-1);
                    if(fields.length!=7)throw new IOException();
                    String returns=fields[3];
                    boolean ok=!failed&&returns.replaceAll("[189]","").equals("0234567")&&
                        returns.replaceAll("[0234567]","").equals("189")&&fields[4].isEmpty()&&fields[6].equals("0")&&
                        (mode!='a'||held.get()>0&&fields[5].equals("023456"))&&(mode!='c'||received.toString().equals("189"));
                    lab.check(ok,"UDP "+mode+" source="+fields[0]+" ip1="+fields[1]+" ip2="+fields[2]+" returned="+returns+
                        " wrong="+fields[4]+" early="+fields[5]+" invalid="+fields[6]+" secondary="+received+" holds="+held+
                        " ms="+(SystemClock.elapsedRealtime()-start));
                }catch(Exception e){lab.check(false,"UDP "+mode+" incomplete "+e.getClass().getSimpleName());}
            }
        }finally{
            lab.stop();
            lab.serial(()->{app.save(before);lab.releaseFixtures(before);});
        }
        lab.log("UDP DONE "+ticket);
    }
    public void close(){resolver.close();second.close();work.shutdownNow();}
}
