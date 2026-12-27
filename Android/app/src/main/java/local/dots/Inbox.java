package local.dots;

import android.app.Notification;
import android.content.SharedPreferences;
import android.service.notification.NotificationListenerService;
import android.service.notification.StatusBarNotification;
import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.ThreadPoolExecutor;
import java.util.concurrent.TimeUnit;
import java.util.regex.Pattern;

public final class Inbox extends NotificationListenerService {
    private final ThreadPoolExecutor worker=new ThreadPoolExecutor(0,1,15,TimeUnit.SECONDS,
        new ArrayBlockingQueue<>(12),new ThreadPoolExecutor.DiscardPolicy());
    private static final Pattern privateText=Pattern.compile(
        "(?iu)\\b(otp|passcode|password|verification|authenticator|security code|sign.in code|one.time|2fa|token|رمز|كود)\\b|\\b\\p{Nd}{4,8}\\b");
    private SharedPreferences prefs;
    private static volatile Inbox listener;
    private long nextRetry;
    static boolean connected(){return listener!=null;}
    @Override public void onListenerConnected(){listener=this;}
    static void sync(boolean manual){
        Inbox service=listener;
        if(service==null)return;
        synchronized(service){
            long now=android.os.SystemClock.elapsedRealtime();
            if(!manual && (now<service.nextRetry || !(service.prefs.getBoolean("WhatsAppFailed",false) ||
                    service.prefs.getBoolean("OutlookFailed",false))))return;
            service.nextRetry=now+60000;
            service.worker.execute(()->service.refresh(manual));
        }
    }
    private void refresh(boolean manual){
        if(listener!=this)return;
        StatusBarNotification[] active;
        try{active=getActiveNotifications();}catch(SecurityException e){return;}
        if(active==null)return;
        java.util.Arrays.sort(active,java.util.Comparator.comparingLong(StatusBarNotification::getPostTime));
        boolean failed=false;
        int checked=0;
        for(String app:new String[]{"WhatsApp","Outlook"}){
            if(!prefs.getBoolean(app,false) || !manual && !prefs.getBoolean(app+"Failed",false))continue;
            long since=manual?0:prefs.getLong(app+"Missed",Long.MAX_VALUE);
            boolean success=true;
            for(StatusBarNotification item:active){
                if(item.getPostTime()<since || !app.equals(source(item)))continue;
                if(!forward(item,app)){failed=true;success=false;break;}
                checked++;
            }
            if(success)prefs.edit().remove(app+"Failed").remove(app+"Missed").apply();
        }
        if(manual){
            String result=failed?"Couldn’t finish syncing. I’ll retry when connected.":
                checked==0?"No active notifications from enabled apps":"Checked active notifications. Hidden or sensitive previews are skipped.";
            getMainExecutor().execute(()->android.widget.Toast.makeText(this,result,android.widget.Toast.LENGTH_SHORT).show());
        }
    }
    @Override public void onListenerDisconnected(){
        if(listener==this)listener=null;
        android.content.ComponentName listener=new android.content.ComponentName(this,Inbox.class);
        if(getSystemService(android.app.NotificationManager.class).isNotificationListenerAccessGranted(listener))
            requestRebind(listener);
    }
    static String status(SharedPreferences prefs){
        return "previews:"+(connected()?"on":"waiting")+":"+
            (prefs.getBoolean("WhatsApp",false)?"W":"-")+(prefs.getBoolean("Outlook",false)?"O":"-");
    }
    public void onCreate(){
        super.onCreate();
        prefs=Alerts.prefs(this);
    }
    @Override public void onNotificationPosted(StatusBarNotification item){
        String app=source(item);
        if(app!=null && prefs.getBoolean(app,false))worker.execute(()->forward(item,app));
    }
    private static String source(StatusBarNotification item){
        return switch(item.getPackageName()){
            case "com.whatsapp","com.whatsapp.w4b"->"WhatsApp";
            case "com.microsoft.office.outlook"->"Outlook";
            default->null;
        };
    }
    private boolean forward(StatusBarNotification item,String app){
        if(listener!=this || !prefs.getBoolean(app,false) || item.isOngoing() ||
           !android.os.Process.myUserHandle().equals(item.getUser()))return true;
        Notification n=item.getNotification();
        if((n.flags&Notification.FLAG_GROUP_SUMMARY)!=0 || n.visibility==Notification.VISIBILITY_SECRET)return true;
        if(n.category!=null && !Notification.CATEGORY_MESSAGE.equals(n.category) && !Notification.CATEGORY_EMAIL.equals(n.category))return true;
        String title=n.extras.getCharSequence(Notification.EXTRA_TITLE,"").toString().trim();
        String body=n.extras.getCharSequence(Notification.EXTRA_TEXT,"").toString().trim();
        if(body.isEmpty())body=n.extras.getCharSequence(Notification.EXTRA_BIG_TEXT,"").toString().trim();
        if(body.isEmpty() || privateText.matcher(title+" "+body).find())return true;
        String preview=(title.isEmpty()?"":title+" · ")+body;
        try{
            Link link=new Link(this);
            if(!link.paired())return true;
            if(link.call("inbox",preview.substring(0,Math.min(480,preview.length())),app,
                Long.toString(item.getPostTime()),null).optBoolean("Unchanged"))return true;
        }catch(Exception ignored){}
        long oldest=Math.min(item.getPostTime(),prefs.getLong(app+"Missed",Long.MAX_VALUE));
        prefs.edit().putBoolean(app+"Failed",true).putLong(app+"Missed",oldest).apply();
        return false;
    }
    @Override public void onDestroy(){if(listener==this)listener=null;worker.shutdownNow();super.onDestroy();}
}
