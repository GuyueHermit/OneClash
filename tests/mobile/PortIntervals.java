package app.oneclash;

import java.io.*;
import java.net.*;
import java.util.ArrayList;
import java.util.concurrent.*;
import java.util.function.BooleanSupplier;

// The sandbox and historical APK's instrumentation use the same external
// caller. Neither the endpoint nor socket options come from a subscription.
public final class PortIntervals {
    private PortIntervals(){}
    public static final String PROFILE="proxies: [{name: B, type: http, server: 127.0.0.1, port: 18902}]\n"+
            "dns: {enable: true, enhanced-mode: fake-ip, use-hosts: false, use-system-hosts: false, nameserver: ['127.0.0.1:9']}\n"+
            "rules: ['MATCH,B']\n";
    private static String[] endpoint(String token,String step,int port)throws Exception{
        String address="http://127.0.0.1:18899/audit/interval/"+token+"-"+step;
        HttpURLConnection h=(HttpURLConnection)new URL(address).openConnection(Proxy.NO_PROXY);
        h.setConnectTimeout(2000);h.setReadTimeout(7000);h.setInstanceFollowRedirects(false);
        String[] reply;
        try{
            if(h.getResponseCode()!=200)throw new IOException();
            ByteArrayOutputStream raw=new ByteArrayOutputStream();
            try(InputStream in=h.getInputStream()){
                for(int c;(c=in.read())>=0;){if(raw.size()>=128)throw new IOException();raw.write(c);}
            }
            reply=raw.toString("US-ASCII").split(" ");
        }finally{h.disconnect();}
        if(reply.length!=4||!reply[0].matches("[A-Za-z-]{1,32}")||Integer.parseInt(reply[1])!=port||
           Long.parseLong(reply[2])>Long.parseLong(reply[3]))throw new IOException("port record");
        return reply;
    }
    public static String[] run(String ticket,BooleanSupplier alive)throws Exception{
        if(!"ranchu".equals(android.os.Build.HARDWARE)||!ticket.matches("[a-f0-9]{12}")||!alive.getAsBoolean())
            throw new SecurityException();
        int[] seconds={0,1,5,15,30,43,53,58,60,62,65,75};
        ScheduledExecutorService pool=Executors.newScheduledThreadPool(6);
        ArrayList<Future<String>> samples=new ArrayList<>();
        try{
            for(int i=0;i<seconds.length*2;i++){
                int slot=i,delay=seconds[i/2],source=25000+i;
                String id=ticket+"-"+slot,side=(i&1)==0?"passive":"active";
                String[] first=endpoint(id,"a",source);
                samples.add(pool.schedule(()->{
                    String[] next=endpoint(id,"b",source),control=endpoint(id,"c",source+100);
                    long elapsed=Long.parseLong(next[2])-Long.parseLong(first[3]);
                    long took=Long.parseLong(next[3])-Long.parseLong(next[2]);
                    boolean pass="B".equals(first[0])&&"B".equals(next[0])&&"B".equals(control[0])&&
                        elapsed>=delay*1000L-10&&elapsed<=delay*1000L+1000&&alive.getAsBoolean();
                    return (pass?"PASS ":"REGRESSION MISS ")+"GAP "+side+" wait="+delay+" port="+source+
                        " first="+first[0]+" reuse="+next[0]+" control="+control[0]+" gapMs="+elapsed+" ms="+took;
                },delay,TimeUnit.SECONDS));
            }
            String[] result=new String[samples.size()];
            for(int i=0;i<result.length;i++)result[i]=samples.get(i).get(95,TimeUnit.SECONDS);
            if(!alive.getAsBoolean())throw new IOException();
            return result;
        }finally{pool.shutdownNow();}
    }
}
