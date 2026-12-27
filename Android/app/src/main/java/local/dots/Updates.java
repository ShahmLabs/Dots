package local.dots;

import android.app.*;
import android.content.*;
import android.content.pm.*;
import android.net.Uri;
import android.os.*;
import android.widget.Toast;
import java.io.*;
import java.util.Arrays;
import org.json.JSONObject;

public final class Updates extends BroadcastReceiver {
    private static final int NOTICE=41;
    private static final Handler ui=new Handler(Looper.getMainLooper());
    private static long next;
    private static boolean busy;
    private static Main screen;
    private static Intent pending;

    static void visible(Main activity){
        screen=activity;
        if(activity!=null && pending!=null){
            if(activity.link!=null && activity.link.paired())showPending();
            else pending=null;
        }
    }

    static synchronized void check(Context context,Link link,boolean manual){
        Context app=context.getApplicationContext();
        if(busy || pending!=null)return;
        if(!manual && (SystemClock.elapsedRealtime()<next || !Alerts.prefs(app).getBoolean("automaticUpdates",true)))return;
        busy=true;
        new Thread(()->{
            File apk=new File(app.getCacheDir(),"update.apk");
            long delay=3600000;
            try{
                PackageManager pm=app.getPackageManager();
                String name=app.getPackageName();
                PackageInfo installed=pm.getPackageInfo(name,PackageManager.GET_SIGNING_CERTIFICATES);
                long code=installed.getLongVersionCode();
                JSONObject header=link.call("android-update","",Long.toString(code),"",null,apk);
                if(header.getLong("Size")==0){
                    if(manual)message(app,"Dots is up to date.");
                    return;
                }
                PackageInfo update=pm.getPackageArchiveInfo(apk.getPath(),PackageManager.GET_SIGNING_CERTIFICATES);
                if(update==null || !name.equals(update.packageName) || update.getLongVersionCode()<=code ||
                    update.getLongVersionCode()!=header.getLong("Code") || update.signingInfo==null ||
                    !Arrays.equals(installed.signingInfo.getApkContentsSigners(),update.signingInfo.getApkContentsSigners()))
                    throw new IOException();
                if(!link.paired() || !manual && !Alerts.prefs(app).getBoolean("automaticUpdates",true))return;
                if(!pm.canRequestPackageInstalls()){
                    delay=86400000;
                    ui.post(()->prompt(app,permissionIntent(app)));
                    return;
                }
                install(app,apk);
                delay=86400000;
            }catch(Exception ex){
                delay=300000;
                if(manual)message(app,"Couldn’t verify the update. Check your desktop connection and try again.");
            }finally{
                apk.delete();
                synchronized(Updates.class){busy=false;next=SystemClock.elapsedRealtime()+delay;}
            }
        },"Dots update").start();
    }

    private static void install(Context app,File apk) throws IOException {
        PackageInstaller installer=app.getPackageManager().getPackageInstaller();
        PackageInstaller.SessionParams params=new PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL);
        params.setAppPackageName(app.getPackageName());
        params.setSize(apk.length());
        if(Build.VERSION.SDK_INT>=31)
            params.setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_NOT_REQUIRED);
        int id=installer.createSession(params);
        try(PackageInstaller.Session session=installer.openSession(id)){
            try(InputStream in=new FileInputStream(apk);OutputStream out=session.openWrite("base.apk",0,apk.length())){
                byte[] buffer=new byte[32768];
                for(int n;(n=in.read(buffer))!=-1;)out.write(buffer,0,n);
                session.fsync(out);
            }
            PendingIntent result=PendingIntent.getBroadcast(app,id,new Intent(app,Updates.class),
                Build.VERSION.SDK_INT>=31?PendingIntent.FLAG_MUTABLE:0);
            session.commit(result.getIntentSender());
        }catch(IOException|RuntimeException e){
            installer.abandonSession(id);
            throw e;
        }
    }

    public void onReceive(Context app,Intent result){
        if(Intent.ACTION_MY_PACKAGE_REPLACED.equals(result.getAction())){
            app.getSystemService(NotificationManager.class).cancel(NOTICE);
            if(Alerts.prefs(app).getBoolean("background",false) && app.getSystemService(NotificationManager.class).areNotificationsEnabled()){
                try{Alerts.enable(app,true);}catch(IllegalStateException|SecurityException ignored){}
            }
            return;
        }
        int status=result.getIntExtra(PackageInstaller.EXTRA_STATUS,PackageInstaller.STATUS_FAILURE);
        if(status==PackageInstaller.STATUS_PENDING_USER_ACTION){
            Intent confirmation=result.getParcelableExtra(Intent.EXTRA_INTENT);
            if(confirmation!=null)prompt(app,confirmation);
        }else{
            app.getSystemService(NotificationManager.class).cancel(NOTICE);
            if(status!=PackageInstaller.STATUS_SUCCESS && screen!=null)
                message(app,"Update skipped. Try again in Settings.");
        }
    }

    private static void prompt(Context app,Intent intent){
        pending=intent;
        if(screen!=null){showPending();return;}
        NotificationManager manager=app.getSystemService(NotificationManager.class);
        manager.createNotificationChannel(new NotificationChannel("updates","App updates",NotificationManager.IMPORTANCE_DEFAULT));
        if(manager.areNotificationsEnabled())manager.notify(NOTICE,Alerts.base(app,"updates","Chat")
            .setContentTitle("Dots update ready").setContentText("Open Dots to finish updating.").setAutoCancel(true).build());
    }

    private static void showPending(){
        Intent intent=pending;
        pending=null;
        screen.getSystemService(NotificationManager.class).cancel(NOTICE);
        if(android.provider.Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES.equals(intent.getAction())){
            Main activity=screen;
            new AlertDialog.Builder(activity).setTitle("Update Dots")
                .setMessage("A new version is ready. Allow Dots to install updates from your paired PC.")
                .setNegativeButton("Later",null).setPositiveButton("Open settings",(d,w)->{
                    activity.startActivityForResult(intent,NOTICE);
                }).show();
        }else screen.startActivity(intent);
    }

    private static Intent permissionIntent(Context app){
        return new Intent(android.provider.Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,Uri.parse("package:"+app.getPackageName()));
    }

    static void settings(Main activity){
        activity.startActivityForResult(permissionIntent(activity),NOTICE);
    }

    static void permissionResult(Main activity,Link link,int request){
        if(request==NOTICE && link!=null && link.paired() && activity.getPackageManager().canRequestPackageInstalls())
            check(activity,link,true);
    }

    private static void message(Context app,String text){
        ui.post(()->Toast.makeText(app,text,Toast.LENGTH_LONG).show());
    }
}
