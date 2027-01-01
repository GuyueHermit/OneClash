package app.oneclash;

import android.content.ContextWrapper;
import android.util.AtomicFile;
import java.io.*;
import java.lang.reflect.Method;
import java.nio.file.Files;
import java.security.MessageDigest;
import java.util.Arrays;
import org.json.*;
import static app.oneclash.Util.*;

// Only linked into the test APK. The worker uses the same authenticated
// vault implementation in a new private directory, never the app's data.
final class MobileMigration {
    private static void require(boolean value,String item){
        if(!value)throw new AssertionError("U2 "+item);
    }
    private static void refused(Store store,String item)throws Exception{
        try{store.load();throw new AssertionError("U2 accepted "+item);}
        catch(IOException expected){}
    }
    static void exercise(OneClash app)throws Exception{
        if(!VpnSafety.laboratory(app)||app.connected!=null||app.service!=null)throw new SecurityException();
        File root=Files.createTempDirectory(app.getCacheDir().toPath(),"migration-").toFile();
        try{
            Store store=new Store(new ContextWrapper(app){
                @Override public File getNoBackupFilesDir(){return root;}
            });
            File file=new File(root,"profiles.dat"),first=new File(root,"profiles-before-v2.dat");
            Method seal=Store.class.getDeclaredMethod("seal",AtomicFile.class,byte[].class);
            seal.setAccessible(true);
            Profile raw=MobileSelection.profile("","future-unknown");
            raw.url="https://subscription.invalid/old";raw.hours=1;raw.refreshed=1;
            JSONObject item=raw.encode().put("engine","retired").put("runtime","old-format")
                .put("engineSelections",object("mihomo",object("Main","East")));
            JSONObject old=object("profiles",new JSONArray().put(item),"active",raw.id);
            AtomicFile target=new AtomicFile(file);
            seal.invoke(store,target,bytes(old.toString()));
            byte[] one=Files.readAllBytes(file.toPath());
            Store.State migrated=store.load();
            Profile p=migrated.active();
            require(p.review&&p.runtime.isEmpty()&&!p.due()&&p.next()==0&&p.favorites.equals(raw.favorites)&&
                p.selected.equals(raw.selected)&&Arrays.equals(one,Files.readAllBytes(first.toPath())),"retired choice");
            require(!p.sameSource(raw)&&raw.due(),"no stale automatic refresh");
            try{Engine.validate(app,p,migrated);throw new AssertionError("launched unconfirmed legacy choice");}
            catch(Problem expected){require(expected.getMessage().contains("内核"),"review before launch");}
            store.save(migrated);
            require(store.load().active().review&&Arrays.equals(one,Files.readAllBytes(first.toPath())),"review on restart");

            old.put("theme","dark");
            seal.invoke(store,target,bytes(old.toString()));
            byte[] two=Files.readAllBytes(file.toPath());
            File second=new File(root,"profiles-before-v2-"+hex(MessageDigest.getInstance("SHA-256").digest(two))+".dat");
            Files.write(second.toPath(),new byte[]{1});
            refused(store,"backup conflict");
            require(second.length()==1&&Arrays.equals(two,Files.readAllBytes(file.toPath())),"untouched conflict");
            Files.delete(second.toPath());
            Files.createSymbolicLink(second.toPath(),first.toPath());
            refused(store,"backup link");
            Files.delete(second.toPath());
            require(store.load().theme.equals("dark")&&store.load().active().review&&
                Arrays.equals(one,Files.readAllBytes(first.toPath()))&&Arrays.equals(two,Files.readAllBytes(second.toPath())),
                "new encrypted original after downgrade");
            old.put("format",3);
            seal.invoke(store,target,bytes(old.toString()));
            byte[] future=Files.readAllBytes(file.toPath());
            refused(store,"future schema");
            require(Arrays.equals(future,Files.readAllBytes(file.toPath()))&&Arrays.equals(one,Files.readAllBytes(first.toPath()))&&
                Arrays.equals(two,Files.readAllBytes(second.toPath())),"future primary and both backups preserved");
        }finally{deletePrivate(root);}
    }
}
