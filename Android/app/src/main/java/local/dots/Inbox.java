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
                if(link.paired())link.call("inbox",preview.substring(0,Math.min(480,preview.length())),app,"",null);
            }catch(Exception ignored){}
        });
    }
    @Override public void onDestroy(){worker.shutdownNow();super.onDestroy();}
}
