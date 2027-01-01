package app.oneclash;

import android.util.JsonReader;
import android.util.JsonToken;
import java.io.*;
import java.net.SocketTimeoutException;
import java.nio.charset.StandardCharsets;
import org.json.*;
import static app.oneclash.Util.Problem;

// JSONObject(String) accepts duplicate keys and typed getters coerce strings
// and fractions. Do not use those conversions for listeners or release pins.
// The source must already be bounded by its API-specific transfer limit.
final class ExactJson {
    static JSONObject read(byte[] input)throws Exception{return read(new ByteArrayInputStream(input));}
    static JSONObject read(InputStream input)throws Exception{
        try(JsonReader reader=new JsonReader(new InputStreamReader(input,StandardCharsets.UTF_8.newDecoder()))){
            Object data=value(reader,0);
            if(data instanceof JSONObject&&reader.peek()==JsonToken.END_DOCUMENT)return (JSONObject)data;
        }catch(SocketTimeoutException error){throw error;}
        catch(IOException|JSONException|IllegalArgumentException|IllegalStateException invalid){
            // Do not include response excerpts (node names, addresses, etc.) in diagnostics.
        }
        throw new Problem("数据格式无效或存在重复字段");
    }
    private static Object value(JsonReader reader,int depth)throws IOException,JSONException{
        if(depth>64)throw new IOException();
        switch(reader.peek()){
        case BEGIN_OBJECT:
            reader.beginObject();JSONObject data=new JSONObject();
            while(reader.hasNext()){
                String name=reader.nextName();
                if(data.has(name))throw new IOException();
                data.put(name,value(reader,depth+1));
            }
            reader.endObject();return data;
        case BEGIN_ARRAY:
            reader.beginArray();JSONArray rows=new JSONArray();
            while(reader.hasNext())rows.put(value(reader,depth+1));
            reader.endArray();return rows;
        case STRING:return reader.nextString();
        case NUMBER:
            String raw=reader.nextString();
            try{return Long.valueOf(raw);}
            catch(NumberFormatException other){return Double.valueOf(raw);}
        case BOOLEAN:return reader.nextBoolean();
        case NULL:reader.nextNull();return JSONObject.NULL;
        default:throw new IOException();
        }
    }
    static long count(JSONObject data,String key){
        Object value=data.opt(key);
        if(!(value instanceof Integer||value instanceof Long))return -1;
        long n=((Number)value).longValue();
        return n>=0?n:-1;
    }
    static String string(JSONObject object,String key)throws Problem{
        Object value=object.opt(key);
        if(!(value instanceof String))throw new Problem("数据字段类型不符");
        return (String)value;
    }
}
