package app.oneclash;

import java.io.*;
import java.net.HttpURLConnection;
import java.util.function.IntConsumer;
import javax.net.ssl.SSLHandshakeException;
import javax.net.ssl.SSLPeerUnverifiedException;
import static app.oneclash.Util.*;

final class UpdateTransfer {
    interface Source {HttpURLConnection open(long offset)throws IOException;}

    static void receive(Source source,File temp,long expected,Request call,IntConsumer progress)throws Exception{
        if(expected<1||expected>200L*1024*1024)throw new Problem("文件大小异常");
        try(RandomAccessFile output=new RandomAccessFile(temp,"rw")){
            output.setLength(0);
            byte[] buffer=new byte[65536];
            int last=-1;
            for(int attempt=0;;attempt++){
                call.check();
                long offset=output.length();
                HttpURLConnection c=null;
                try{
                    c=source.open(offset);
                    int code=c.getResponseCode();
                    String range=c.getHeaderField("Content-Range");
                    if(code==200&&range==null){
                        output.setLength(0);offset=0;
                    }else if(code!=206||offset==0||!("bytes "+offset+"-"+(expected-1)+"/"+expected).equalsIgnoreCase(range)){
                        throw new Problem("更新服务器返回的续传范围不符");
                    }
                    long length=c.getContentLengthLong();
                    if(length>=0&&length!=expected-offset)throw new Problem("更新包长度不符");
                    output.seek(offset);
                    try(InputStream input=c.getInputStream()){
                        for(int n;(n=input.read(buffer))!=-1;){
                            call.check();
                            if(offset+n>expected)throw new Problem("更新包超出预期大小");
                            try{output.write(buffer,0,n);}
                            catch(IOException e){throw new Problem("无法保存更新，请检查可用空间");}
                            offset+=n;
                            int pct=(int)Math.min(99,offset*100/expected);
                            if(pct!=last){last=pct;progress.accept(pct);}
                        }
                    }
                    if(offset!=expected)throw new EOFException();
                    call.check();return;
                }catch(Problem|SSLHandshakeException|SSLPeerUnverifiedException e){throw e;}
                catch(IOException e){
                    call.check();
                    if(attempt>=3||output.length()>=expected)throw new Problem("下载中断，请检查网络后重试");
                }finally{if(c!=null)c.disconnect();}
                for(int i=0;i<(5<<attempt);i++){call.check();Thread.sleep(100);}
            }
        }
    }
    private UpdateTransfer(){}
}
