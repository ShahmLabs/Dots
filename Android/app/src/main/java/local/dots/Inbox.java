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
    static volatile boolean connected;
    @Override public void onListenerConnected(){connected=true;}
    @Override public void onListenerDisconnected(){
        connected=false;
        android.content.ComponentName listener=new android.content.ComponentName(this,Inbox.class);
        if(getSystemService(android.app.NotificationManager.class).isNotificationListenerAccessGranted(listener))
            requestRebind(listener);
    }
    static String status(SharedPreferences prefs){
        return "previews:"+(connected?"on":"waiting")+":"+
            (prefs.getBoolean("WhatsApp",false)?"W":"-")+(prefs.getBoolean("Outlook",false)?"O":"-");
    }
    public void onCreate(){
        super.onCreate();
        prefs=Alerts.prefs(this);
    }
    @Override public void onNotificationPosted(StatusBarNotification item){
        String app=switch(item.getPackageName()){
            case "com.whatsapp","com.whatsapp.w4b"->"WhatsApp";
            case "com.microsoft.office.outlook"->"Outlook";
            default->null;
        };
        if(app==null || !prefs.getBoolean(app,false) || item.isOngoing() ||
           !android.os.Process.myUserHandle().equals(item.getUser()))return;
        Notification n=item.getNotification();
        if((n.flags&Notification.FLAG_GROUP_SUMMARY)!=0 || n.visibility==Notification.VISIBILITY_SECRET)return;
        if(n.category!=null && !Notification.CATEGORY_MESSAGE.equals(n.category) && !Notification.CATEGORY_EMAIL.equals(n.category))return;
        String title=n.extras.getCharSequence(Notification.EXTRA_TITLE,"").toString().trim();
        String body=n.extras.getCharSequence(Notification.EXTRA_TEXT,"").toString().trim();
        if(body.isEmpty() || privateText.matcher(title+" "+body).find())return;
        String preview=(title.isEmpty()?"":title+" · ")+body;
        worker.execute(()->{
            if(!prefs.getBoolean(app,false))return;
            try{
                Link link=new Link(this);
                if(!link.paired())return;
                boolean delivered=link.call("inbox",preview.substring(0,Math.min(480,preview.length())),app,"",null).optBoolean("Unchanged");
                prefs.edit().putBoolean(app+"Failed",!delivered).apply();
            }catch(Exception e){prefs.edit().putBoolean(app+"Failed",true).apply();}
        });
    }
    @Override public void onDestroy(){connected=false;worker.shutdownNow();super.onDestroy();}
}
