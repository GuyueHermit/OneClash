package app.oneclash;

import android.content.Context;
import android.security.keystore.*;
import java.io.*;
import java.nio.*;
import java.nio.charset.StandardCharsets;
import java.security.*;
import java.security.cert.Certificate;
import java.util.zip.*;
import static app.oneclash.Util.*;

// APK Signature Scheme v2, single local signer. The two entries below are
// fixed by the app. No dex, services, permissions or supplied APKs are allowed.
// A device-local key identifies the installation wrapper only. Trust in the
// executable comes separately from the official GitHub archive digest.
final class KernelPackage {
    private static final String ALIAS="oneclash.mihomo.wrapper.v1";
    private static final int RSA_SHA256=0x0103;
    private static final int CHUNK=1024*1024;
    private static KeyStore keys(boolean create)throws Exception{
        KeyStore store=KeyStore.getInstance("AndroidKeyStore");store.load(null);
        if(create&&!store.containsAlias(ALIAS)){
            KeyPairGenerator generator=KeyPairGenerator.getInstance("RSA","AndroidKeyStore");
            generator.initialize(new KeyGenParameterSpec.Builder(ALIAS,KeyProperties.PURPOSE_SIGN|KeyProperties.PURPOSE_VERIFY)
                .setKeySize(2048).setDigests(KeyProperties.DIGEST_SHA256)
                .setSignaturePaddings(KeyProperties.SIGNATURE_PADDING_RSA_PKCS1).build());
            generator.generateKeyPair();
        }
        return store;
    }
    static String certificate()throws Exception{
        Certificate c=keys(false).getCertificate(ALIAS);
        if(c==null)throw new Problem("缺少本机安装凭据，请重新下载官方版本");
        return CoreFiles.hash(c.getEncoded());
    }
    static String create(Context c,String slot,String abi,File archive,File apk,Request request)throws Exception{
        if(!CoreLink.slot(slot)||!CoreInstall.preferredAbi().equals(abi))throw new Problem("安装目标无效");
        MessageDigest hash=MessageDigest.getInstance("SHA-256");
        try(ZipOutputStream out=new ZipOutputStream(new BufferedOutputStream(new FileOutputStream(apk)));
            InputStream xml=c.getAssets().open("kernel-"+slot+".bin");
            GZIPInputStream image=new GZIPInputStream(new FileInputStream(archive),65536)){
            out.setLevel(1);
            out.putNextEntry(new ZipEntry("AndroidManifest.xml"));out.write(read(xml,65536));out.closeEntry();
            out.putNextEntry(new ZipEntry("lib/"+abi+"/libmihomo.so"));
            byte[] data=new byte[128*1024];int total=0;
            DataInputStream in=new DataInputStream(image);
            in.readFully(data,0,20);
            int machine=abi.equals("x86_64")?62:abi.equals("arm64-v8a")?183:40;
            if(data[0]!=127||data[1]!='E'||data[2]!='L'||data[3]!='F'||data[4]!=(machine==40?1:2)
                ||data[5]!=1||data[16]!=3||data[17]!=0||(data[18]&255)!=machine||data[19]!=0)
                throw new Problem("官方可执行文件架构不符");
            for(int n=20;n!=-1;n=in.read(data)){
                request.check();
                total+=n;if(total>192*1024*1024)throw new Problem("内核文件过大");
                hash.update(data,0,n);out.write(data,0,n);
            }
            out.closeEntry();
        }
        request.check();
        sign(apk,request);
        return CoreFiles.hex(hash.digest());
    }

    private static byte[] join(byte[]...fields)throws IOException{
        ByteArrayOutputStream out=new ByteArrayOutputStream();
        for(byte[] value:fields)out.write(value);
        return out.toByteArray();
    }
    private static byte[] u32(int v){return ByteBuffer.allocate(4).order(ByteOrder.LITTLE_ENDIAN).putInt(v).array();}
    private static byte[] u64(long v){return ByteBuffer.allocate(8).order(ByteOrder.LITTLE_ENDIAN).putLong(v).array();}
    private static byte[] field(byte[] value)throws IOException{return join(u32(value.length),value);}
    private static byte[] record(byte[] value)throws IOException{return field(field(join(u32(RSA_SHA256),field(value))));}
    private static void sign(File file,Request request)throws Exception{
        KeyStore store=keys(true);
        Certificate cert=store.getCertificate(ALIAS);
        try(RandomAccessFile io=new RandomAccessFile(file,"rw")){
            int size=Math.toIntExact(io.length()),end=size-22;
            byte[] footer=new byte[22];io.seek(end);io.readFully(footer);
            ByteBuffer zip=ByteBuffer.wrap(footer).order(ByteOrder.LITTLE_ENDIAN);
            int directory=zip.getInt(16);
            if(zip.getInt(0)!=0x06054b50||zip.getShort(10)!=2||zip.getShort(20)!=0||directory<0||directory>=end||
                    end-directory>65536||zip.getInt(12)!=end-directory)throw new IOException();
            byte[] tail=new byte[end-directory];
            io.seek(directory);io.readFully(tail);
            MessageDigest sha=MessageDigest.getInstance("SHA-256");
            ByteArrayOutputStream hashes=new ByteArrayOutputStream();
            byte[] part=new byte[CHUNK];io.seek(0);int position=0;
            for(int limit:new int[]{directory,end,size}){
                while(position<limit){
                    request.check();
                    int n=Math.min(limit-position,CHUNK);io.readFully(part,0,n);
                    sha.update((byte)0xa5);sha.update(u32(n));sha.update(part,0,n);hashes.write(sha.digest());position+=n;
                }
            }
            sha.update((byte)0x5a);sha.update(u32(hashes.size()/32));
            byte[] digest=sha.digest(hashes.toByteArray());
            byte[] data=join(record(digest),field(field(cert.getEncoded())),u32(0));
            Signature signer=Signature.getInstance("SHA256withRSA");
            signer.initSign((PrivateKey)store.getKey(ALIAS,null));signer.update(data);
            byte[] signature=signer.sign();
            Signature verify=Signature.getInstance("SHA256withRSA");
            verify.initVerify(cert.getPublicKey());verify.update(data);
            if(!verify.verify(signature))throw new Problem("本机签名校验失败");
            byte[] v2=field(field(join(field(data),record(signature),field(cert.getPublicKey().getEncoded()))));
            byte[] pair=join(u64(4+v2.length),u32(0x7109871a),v2);
            byte[] length=u64(pair.length+24);
            byte[] block=join(length,pair,length,"APK Sig Block 42".getBytes(StandardCharsets.US_ASCII));
            zip.putInt(16,directory+block.length);
            io.seek(directory);io.write(block);io.write(tail);io.write(footer);io.getFD().sync();
        }
    }
    private KernelPackage(){}
}
