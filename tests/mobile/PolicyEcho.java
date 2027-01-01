package app.oneclash;

import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import java.util.concurrent.*;

// A pair of test-only SOCKS5 receivers. No CONNECT or forwarding. Only the
// tagged 12-packet series to two documentation addresses is acknowledged.
final class PolicyEcho implements AutoCloseable {
    final ServerSocket server;
    private final DatagramSocket echo;
    private final List<Socket> controls=new ArrayList<>();
    private final ExecutorService work=Executors.newFixedThreadPool(2);
    private volatile boolean failed;
    PolicyEcho(String ticket,char id,StringBuffer arrivals)throws Exception{
        InetAddress local=InetAddress.getByName("127.0.0.1");
        server=new ServerSocket(0,8,local);
        try{echo=new DatagramSocket(0,local);}
        catch(Throwable failure){server.close();throw failure;}
        work.execute(this::accept);
        work.execute(()->receive(ticket,id,arrivals));
    }
    private void accept(){
        try{
            while(!server.isClosed()){
                Socket peer=server.accept();
                controls.add(peer);
                if(controls.size()>32)throw new IOException();
                peer.setSoTimeout(2000);
                DataInputStream in=new DataInputStream(peer.getInputStream());
                OutputStream out=peer.getOutputStream();
                byte[] hello=new byte[3],associate=new byte[10];
                in.readFully(hello);
                if(!Arrays.equals(hello,new byte[]{5,1,0}))throw new IOException();
                out.write(new byte[]{5,0});in.readFully(associate);
                if(associate[0]!=5||associate[1]!=3||associate[2]!=0||associate[3]!=1)throw new IOException();
                int port=echo.getLocalPort();
                out.write(new byte[]{5,0,0,1,127,0,0,1,(byte)(port>>8),(byte)port});
            }
        }catch(IOException failure){if(!server.isClosed())failed=true;}
        finally{for(Socket peer:controls)try{peer.close();}catch(IOException ignored){}}
    }
    private void receive(String ticket,char id,StringBuffer arrivals){
        try{
            while(!echo.isClosed()){
                byte[] data=new byte[64];
                DatagramPacket packet=new DatagramPacket(data,data.length);
                echo.receive(packet);
                if(!packet.getAddress().isLoopbackAddress()||packet.getLength()!=24||
                    !ticket.equals(new String(data,10,12,StandardCharsets.US_ASCII)))continue;
                if(data[0]!=0||data[1]!=0||data[2]!=0||data[3]!=1||data[4]!=(byte)192||data[5]!=0||data[6]!=2||
                    data[7]<3||data[7]>4||data[8]!=1||data[9]!=(byte)187||data[22]<'A'||data[22]>'L'||data[23]!=0)throw new IOException();
                arrivals.append(""+(char)data[22]+data[7]+id);
                data[23]=(byte)id;
                echo.send(packet);
            }
        }catch(IOException failure){if(!echo.isClosed())failed=true;}
    }
    String node(String name){
        return "  - {name: "+name+", type: socks5, server: 127.0.0.1, port: "+server.getLocalPort()+", udp: true}\n";
    }
    boolean intact(){return !failed;}
    public void close()throws IOException{
        try{server.close();}
        finally{echo.close();work.shutdownNow();}
    }
}
