package app.oneclash;

import android.util.JsonReader;
import android.util.JsonToken;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import static app.oneclash.Util.Problem;

// The standard controller includes per-node histories and health statistics.
// Keep only identity fields and leave the rest in the stream. At no time do
// two copies of every node's history have to fit into the app's Java heap.
final class ProviderDirectory {
    static final class Entry {
        final String name,type;
        Entry(String name,String type){this.name=name;this.type=type;}
        @Override public boolean equals(Object o){
            return o instanceof Entry&&name.equals(((Entry)o).name)&&type.equals(((Entry)o).type);
        }
        @Override public int hashCode(){return 31*name.hashCode()+type.hashCode();}
    }
    static final class Limited extends FilterInputStream {
        long remaining;
        Limited(InputStream input,long limit){super(input);remaining=limit;}
        public int read()throws IOException{
            int b=super.read();
            if(b!=-1&&--remaining<0)throw new IOException();
            return b;
        }
        public int read(byte[] b,int off,int len)throws IOException{
            int n=super.read(b,off,(int)Math.min(len,remaining+1));
            if(n>0&&(remaining-=n)<0)throw new IOException();
            return n;
        }
        public long skip(long n)throws IOException{return 0;}
    }
    private static String field(JsonReader reader,String prior,int limit)throws Exception{
        if(prior!=null||reader.peek()!=JsonToken.STRING)throw new Problem("内核集合字段无效或重复");
        String value=reader.nextString();
        if(value.trim().isEmpty()||value.length()>limit)throw new Problem("内核集合字段长度无效");
        for(int i=0;i<value.length();i++)if(Character.isISOControl(value.charAt(i)))throw new Problem("内核集合字段包含控制字符");
        return value;
    }
    static List<Entry> parse(String alias,InputStream stream)throws Exception{
        ArrayList<Entry> result=new ArrayList<>();
        String source=null;
        boolean found=false;
        try(JsonReader reader=new JsonReader(new InputStreamReader(new Limited(stream,48L*1024*1024),StandardCharsets.UTF_8.newDecoder()))){
            reader.beginObject();
            while(reader.hasNext()){
                String key=reader.nextName();
                if(key.equals("name"))source=field(reader,source,128);
                else if(key.equals("proxies")){
                    if(found)throw new Problem("集合成员列表重复");
                    found=true;
                    reader.beginArray();
                    while(reader.hasNext()){
                        if(result.size()>=35000)throw new Problem("集合节点过多");
                        String name=null,type=null;
                        reader.beginObject();
                        while(reader.hasNext()){
                            String member=reader.nextName();
                            if(member.equals("name"))name=field(reader,name,512);
                            else if(member.equals("type"))type=field(reader,type,128);
                            else reader.skipValue();
                        }
                        reader.endObject();
                        if(name==null||type==null)throw new Problem("内核未返回节点名称或类型");
                        result.add(new Entry(name,type));
                    }
                    reader.endArray();
                }else reader.skipValue();
            }
            reader.endObject();
            if(!found||!alias.equals(source)||reader.peek()!=JsonToken.END_DOCUMENT)
                throw new Problem("内核集合来源或数据格式不匹配");
            return result;
        }
    }
}
