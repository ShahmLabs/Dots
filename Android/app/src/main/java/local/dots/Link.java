package local.dots;

import android.content.Context;
import android.content.SharedPreferences;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.Base64;
import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.security.*;
import java.security.cert.*;
import java.util.Arrays;
import javax.crypto.*;
import javax.crypto.spec.GCMParameterSpec;
import javax.net.ssl.*;
import org.json.JSONObject;

final class Link {
    private final SharedPreferences prefs;
    private final Key key;
    private final SharedPreferences alerts;
    Link(Context context) throws Exception {
        alerts=Alerts.prefs(context);
        prefs=context.getSharedPreferences("dots",0);
        KeyStore store=KeyStore.getInstance("AndroidKeyStore");
        store.load(null);
        if(!store.containsAlias("dots")){
            KeyGenerator gen=KeyGenerator.getInstance("AES","AndroidKeyStore");
            gen.init(new KeyGenParameterSpec.Builder("dots",KeyProperties.PURPOSE_ENCRYPT|KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes("GCM").setEncryptionPaddings("NoPadding").build());
            gen.generateKey();
        }
        key=store.getKey("dots",null);
    }
    private void save(String name,String value) throws Exception {
        Cipher c=Cipher.getInstance("AES/GCM/NoPadding");
        c.init(Cipher.ENCRYPT_MODE,key);
        c.updateAAD(name.getBytes(StandardCharsets.UTF_8));
        ByteArrayOutputStream data=new ByteArrayOutputStream();
        data.write(c.getIV());
        data.write(c.doFinal(value.getBytes(StandardCharsets.UTF_8)));
        prefs.edit().putString(name,Base64.encodeToString(data.toByteArray(),Base64.NO_WRAP)).apply();
    }
    String read(String name) throws Exception {
        if(!prefs.contains(name)) return "";
        byte[] data=Base64.decode(prefs.getString(name,""),Base64.NO_WRAP);
        Cipher c=Cipher.getInstance("AES/GCM/NoPadding");
        c.init(Cipher.DECRYPT_MODE,key,new GCMParameterSpec(128,data,0,12));
        c.updateAAD(name.getBytes(StandardCharsets.UTF_8));
        return new String(c.doFinal(data,12,data.length-12),StandardCharsets.UTF_8);
    }
    boolean paired(){return prefs.contains("pair");}
    void clear(){prefs.edit().clear().apply();}

    JSONObject call(String op,String text,String id,String digest,Runnable written) throws Exception {
        return call(op,text,id,digest,written,null);
    }
    JSONObject call(String op,String text,String id,String digest,Runnable written,File apk) throws Exception {
        boolean pair=op.equals("pair");
        if(op.equals("state") || op.equals("send"))digest=Inbox.status(alerts);
        String[] v=(pair?text:read("pair")).trim().split("\\s+");
        if(v.length!=3 || !v[0].matches("[0-9.]+") || !v[1].matches("[0-9A-F]{64}")) throw new IOException();
        SSLContext tls=SSLContext.getInstance("TLS");
        tls.init(null,new TrustManager[]{new X509TrustManager(){
            public X509Certificate[] getAcceptedIssuers(){return new X509Certificate[0];}
            public void checkClientTrusted(X509Certificate[] chain,String auth) throws CertificateException {throw new CertificateException();}
            public void checkServerTrusted(X509Certificate[] chain,String auth) throws CertificateException {
                try {
                    chain[0].checkValidity();
                    byte[] expected=new byte[32];
                    for(int i=0;i<32;i++) expected[i]=(byte)Integer.parseInt(v[1].substring(2*i,2*i+2),16);
                    if(!MessageDigest.isEqual(expected,MessageDigest.getInstance("SHA-256").digest(chain[0].getEncoded())))
                        throw new CertificateException();
                } catch(GeneralSecurityException e){throw new CertificateException(e);}
            }
        }},null);
        try(SSLSocket s=(SSLSocket)tls.getSocketFactory().createSocket()){
            s.connect(new InetSocketAddress(v[0],47821),4000);
            s.setSoTimeout(6500);
            s.startHandshake();
            JSONObject q=new JSONObject().put("Op",op).put("Id",pair?"Android":id)
                .put("Text",pair?v[2]:text).put("Token",pair?"":v[2]).put("Digest",digest);
            s.getOutputStream().write((q+"\n").getBytes(StandardCharsets.UTF_8));
            if(written!=null)written.run();
            BufferedInputStream in=new BufferedInputStream(s.getInputStream());
            ByteArrayOutputStream bytes=new ByteArrayOutputStream();
            for(int b;(b=in.read())!='\n';){
                if(b<0 || bytes.size()>4194304) throw new IOException();
                bytes.write(b);
            }
            JSONObject state=new JSONObject(bytes.toString("UTF-8"));
            if(apk!=null){
                long size=state.getLong("Size");
                if(size==0)return state;
                if(size<0 || size>67108864)throw new IOException();
                s.setSoTimeout(30000);
                MessageDigest sha=MessageDigest.getInstance("SHA-256");
                try(OutputStream out=new DigestOutputStream(new FileOutputStream(apk),sha)){
                    byte[] buffer=new byte[32768];
                    while(size>0){
                        int count=in.read(buffer,0,(int)Math.min(buffer.length,size));
                        if(count<0)throw new EOFException();
                        out.write(buffer,0,count);size-=count;
                    }
                }
                if(!String.format(java.util.Locale.ROOT,"%064X",new java.math.BigInteger(1,sha.digest())).equals(state.getString("Sha256")))
                    throw new IOException();
                return state;
            }
            if(pair) save("pair",v[0]+" "+v[1]+" "+state.getString("Secret"));
            state.remove("Secret");
            if(op.equals("state"))Inbox.sync(false);
            if(written!=null && !state.optBoolean("Unchanged") && state.optString("Draft").isEmpty() && !state.toString().equals(read("cache"))) save("cache",state.toString());
            return state;
        }
    }
}
