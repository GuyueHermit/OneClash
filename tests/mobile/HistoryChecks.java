package app.oneclash;

import android.content.ContextWrapper;
import java.io.*;
import java.nio.file.Files;
import java.util.*;
import javax.crypto.Cipher;
import javax.crypto.spec.GCMParameterSpec;
import org.json.*;
import static app.oneclash.Util.*;

// Disposable sandbox-only storage. No writes to the user's archive.
final class HistoryChecks {
    private static void check(boolean yes,String label){
        if(!yes)throw new AssertionError("history "+label);
    }
    private static final String IDENTITY="内置版 v9.90.12 · 0123456789ab";
    // Cross-read the previous single-call writer and the bounded one on a
    // dedicated fixture. Only this emulator's non-exportable sandbox key is used.
    private static void snapshots(Store store,Profile owner)throws Exception{
        String id=CoreFiles.hash(bytes("binary source"));
        byte[] aad=bytes("mihomo-v1/"+owner.id+"/"+id);
        File file=new File(store.dir(owner.id,"sealed"),id);
        java.security.KeyStore vault=java.security.KeyStore.getInstance("AndroidKeyStore");
        store.capture(owner,id,new byte[]{1});
        vault.load(null);
        java.security.Key secret=vault.getKey("OneClash.vault.v1",null);
        Random random=new Random(37);
        for(int size:new int[]{1,65535,65536,65537,131072,1048613}){
            byte[] expected=new byte[size];
            random.nextBytes(expected);
            store.capture(owner,id,expected);
            byte[] record=Files.readAllBytes(file.toPath());
            check(record.length==size+28&&Arrays.equals(store.captured(owner,id),expected),"GCM round trip");
            Cipher old=Cipher.getInstance("AES/GCM/NoPadding");
            old.init(Cipher.DECRYPT_MODE,secret,new GCMParameterSpec(128,record,0,12));
            old.updateAAD(aad);
            check(Arrays.equals(old.doFinal(record,12,record.length-12),expected),"old reader");
            old.init(Cipher.ENCRYPT_MODE,secret);
            old.updateAAD(aad);
            byte[] sealed=old.doFinal(expected);
            try(FileOutputStream output=new FileOutputStream(file)){
                output.write(old.getIV());output.write(sealed);
            }
            check(Arrays.equals(store.captured(owner,id),expected),"old writer");
        }
        byte[] saved=Files.readAllBytes(file.toPath());
        String other=CoreFiles.hash(bytes("other source"));
        Files.write(new File(file.getParentFile(),other).toPath(),saved);
        try{store.captured(owner,other);throw new AssertionError("wrong source accepted");}
        catch(Problem expected){}
        for(int offset:new int[]{0,12,65548,saved.length-1}){
            byte[] altered=saved.clone();altered[offset]^=1;
            Files.write(file.toPath(),altered);
            try{store.captured(owner,id);throw new AssertionError("modified snapshot accepted");}
            catch(Problem expected){}
        }
        for(long size:new long[]{0,28,saved.length-1,32L*1024*1024+29}){
            try(RandomAccessFile broken=new RandomAccessFile(file,"rw")){broken.setLength(size);}
            try{store.captured(owner,id);throw new AssertionError("invalid snapshot size accepted");}
            catch(Problem expected){}
        }
        Files.write(file.toPath(),saved);
        try{store.capture(owner,id,new byte[0]);throw new AssertionError("empty snapshot accepted");}
        catch(Problem expected){}
        check(Arrays.equals(saved,Files.readAllBytes(file.toPath())),"prior snapshot intact");
    }
    // Exercise the storage limits, not the lower remaining budget for a
    // live session after its configuration and file headers are included.
    static void capacity(MobileRegression lab)throws Exception{
        OneClash app=lab.app;
        if(!VpnSafety.laboratory(app)||app.service!=null||app.connected!=null)throw new SecurityException();
        File root=Files.createTempDirectory(app.getCacheDir().toPath(),"capacity-").toFile();
        ContextWrapper sandbox=new ContextWrapper(app){
            @Override public File getNoBackupFilesDir(){return root;}
        };
        try{
            Store store=new Store(sandbox);
            Profile owner=new Profile();
            List<byte[]> pair=new ArrayList<>();
            int index=0;
            for(int mib:new int[]{8,16,32,32}){
                long started=android.os.SystemClock.elapsedRealtime();
                String key=CoreFiles.hash(bytes("capacity-"+index));
                byte[] data=new byte[mib*1024*1024];
                new Random(23+index).nextBytes(data);
                String hash=CoreFiles.hash(data);
                store.capture(owner,key,data);
                data=null;
                byte[] got=store.captured(owner,key);
                check(got.length==mib*1024*1024&&hash.equals(CoreFiles.hash(got)),"large binary");
                if(mib==32)pair.add(got);
                lab.check(true,"T12 snapshot "+index+" MiB="+mib+" peakKiB="+MobileRegression.memory("self")+
                    " heapKiB="+(Runtime.getRuntime().maxMemory()/1024)+" ms="+(android.os.SystemClock.elapsedRealtime()-started));
                index++;
            }
            check(pair.size()==2&&!Arrays.equals(pair.get(0),pair.get(1))&&
                pair.get(0).length+pair.get(1).length==CoreFiles.MAX,"independent sources");
        }finally{deletePrivate(root);}
        lab.check(!root.exists(),"T12 snapshot folder removed");
    }
    static void run(OneClash app)throws Exception{
        if(!VpnSafety.laboratory(app))throw new SecurityException();
        File root=Files.createTempDirectory(app.getCacheDir().toPath(),"history-").toFile();
        ContextWrapper sandbox=new ContextWrapper(app){
            @Override public File getNoBackupFilesDir(){return root;}
        };
        try{
            Store store=new Store(sandbox);
            Store.State state=new Store.State();
            Profile owner=new Profile();owner.url="https://fixture.invalid/subscription?secret";
            state.put(owner,true);
            snapshots(store,owner);
            MeasurementHistory history=new MeasurementHistory();history.open(store,state);
            String name="private-report-node";
            LatencyBatch batch=new LatencyBatch(owner.id,123,IDENTITY,true);
            batch.rows.put(name,LatencyBatch.Status.OK);batch.values.put(name,16);
            batch.rows.put("unsupported",LatencyBatch.Status.RESTRICTED);
            Benchmark plan=new Benchmark(Arrays.asList(name,"held"),"https://fixture.invalid/body?secret",
                "https://fixture.invalid/head?secret",5242880,5242880,5000,true);
            Benchmark.Report report=new Benchmark.Report(owner.id,plan,145,IDENTITY);
            JSONObject row=object("Name",name,"Limit",5242880,"Bytes",4096,"Status","short","Elapsed",26,"Reason","secret");
            report.accept(object("Item",row,"Used",4096,"Reserved",0,"Finished",1,"Skipped",0,"End",false));
            report.accept(object("Used",4096,"Reserved",0,"Finished",1,"Skipped",1,"End",true));
            check(history.update(store,state,owner,report,null)&&history.update(store,state,owner,null,batch),"write both");
            File file=new File(root,"measurements.dat");
            byte[] raw=Files.readAllBytes(file.toPath());
            String json=store.openReports().toString();
            check(!text(raw).contains(name)&&json.contains(name)&&!json.contains("fixture")&&!json.contains("secret"),"privacy");
            Store reopened=new Store(sandbox);
            history=new MeasurementHistory();history.open(reopened,state);
            Benchmark.Report saved=history.last(owner);
            check(saved!=null&&saved.plan.address.isEmpty()&&saved.plan.target.isEmpty()&&saved.scope==null&&saved.skipped==1&&
                saved.used==4096&&saved.started==145&&saved.context().contains(IDENTITY)&&saved.retryable(app).isEmpty()&&
                !saved.same(app,name)&&history.delays(owner).values.get(name)==16&&history.delays(owner).scope==null,"restart");
            Profile replacement=new Profile(owner);replacement.url="https://fixture.invalid/other";
            check(history.last(replacement)==null&&history.delays(replacement)==null,"source separation");
            for(int i=0;i<MeasurementHistory.SOURCES;i++){
                Profile fresh=new Profile();state.put(fresh,false);
                LatencyBatch next=new LatencyBatch(fresh.id,i+1,IDENTITY,false);
                next.rows.put(name,LatencyBatch.Status.OK);next.values.put(name,24);
                check(history.update(reopened,state,fresh,null,next),"append");
            }
            check(history.last(owner)==null&&reopened.openReports().getJSONArray("items").length()==8,"bound");
            check(history.update(reopened,new Store.State(),null,null,null)&&
                reopened.openReports().getJSONArray("items").length()==0,"retire");
            // Change the archive behind a live writer, then exercise cold
            // recovery. The first successful sample must not erase evidence.
            byte[] corrupt=Arrays.copyOf(raw,raw.length/2);
            Files.write(file.toPath(),corrupt);
            check(!history.update(reopened,state,owner,report,null)&&Arrays.equals(corrupt,Files.readAllBytes(file.toPath())),"race");
            history=new MeasurementHistory();history.open(reopened,state);
            check(history.last(owner)==null&&!history.warning.isEmpty()&&!history.update(reopened,state,owner,null,batch)&&
                Arrays.equals(corrupt,Files.readAllBytes(file.toPath())),"unreadable");
            Files.write(file.toPath(),raw);
            Files.copy(file.toPath(),new File(root,"usage.dat").toPath());
            try{reopened.openUsage();throw new AssertionError("cross purpose");}
            catch(java.security.GeneralSecurityException expected){}
        }finally{deletePrivate(root);}
    }
}
