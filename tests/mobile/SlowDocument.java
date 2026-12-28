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
        reading=true;
        try{SystemClock.sleep(3200);throw new FileNotFoundException("delayed test document");}
        finally{reading=false;}
    }
}
