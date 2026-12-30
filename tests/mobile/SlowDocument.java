package app.oneclash;

import android.content.*;
import android.net.Uri;
import android.os.*;
import java.io.*;

public final class SlowDocument extends ContentProvider {
    static volatile boolean reading;
    @Override public boolean onCreate(){return true;}
    @Override public String getType(Uri uri){return "application/yaml";}
    @Override public android.database.Cursor query(Uri uri,String[] p,String s,String[] a,String order){return null;}
    @Override public int delete(Uri uri,String s,String[] a){return 0;}
    @Override public Uri insert(Uri uri,ContentValues v){return null;}
    @Override public int update(Uri uri,ContentValues v,String s,String[] a){return 0;}
    @Override public ParcelFileDescriptor openFile(Uri uri,String mode)throws FileNotFoundException{
        if("/example".equals(uri.getPath())){
            try{
                ParcelFileDescriptor[] ends=ParcelFileDescriptor.createPipe();
                try(OutputStream out=new ParcelFileDescriptor.AutoCloseOutputStream(ends[1])){
                    out.write(ImportChecks.FILE.getBytes(java.nio.charset.StandardCharsets.UTF_8));
                }
                return ends[0];
            }catch(IOException e){throw new FileNotFoundException("fixture");}
        }
        reading=true;
        try{SystemClock.sleep(3200);throw new FileNotFoundException("delayed test document");}
        finally{reading=false;}
    }
}
