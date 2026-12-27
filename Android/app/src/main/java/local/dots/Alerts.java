package local.dots;

import android.app.*;
import android.content.*;
import android.os.*;
import org.json.*;
import java.util.*;
import java.util.concurrent.*;

public final class Alerts extends Service {
    static final String[] keys={"messages","reminders","review","monitor"};
    static final String[] labels={"Replies","Reminders","Approvals","Monitoring alerts"};
    static final String[] titles={"New message","Reminder","Review a request","New finding"};
    static final int ACTIVE=10;
    static volatile String visible="";
    static SharedPreferences prefs(Context c){return c.getSharedPreferences("alerts",MODE_PRIVATE);}
    static void channels(Context c){
        NotificationManager n=c.getSystemService(NotificationManager.class);
        for(int i=0;i<keys.length;i++)
            n.createNotificationChannel(new NotificationChannel(keys[i],labels[i],
                i==1 || i==2 ? NotificationManager.IMPORTANCE_HIGH : NotificationManager.IMPORTANCE_DEFAULT));
        NotificationChannel sync=new NotificationChannel("sync","Background connection",NotificationManager.IMPORTANCE_LOW);
        sync.setShowBadge(false);
        n.createNotificationChannel(sync);
    }
    static boolean quiet(SharedPreferences p){
        if(p.getLong("snooze",0)>System.currentTimeMillis())return true;
        if(!p.getBoolean("quiet",false))return false;
        Calendar now=Calendar.getInstance();
        int m=now.get(Calendar.HOUR_OF_DAY)*60+now.get(Calendar.MINUTE);
        int start=p.getInt("start",1320),end=p.getInt("end",480);
        return start<end ? m>=start && m<end : m>=start || m<end;
    }
    static PendingIntent open(Context c,String page){
        Intent i=new Intent(c,Main.class).setAction(page).addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP|Intent.FLAG_ACTIVITY_SINGLE_TOP);
        return PendingIntent.getActivity(c,0,i,PendingIntent.FLAG_IMMUTABLE);
    }
    static Notification.Builder base(Context c,String key,String page){
        return new Notification.Builder(c,key).setSmallIcon(R.drawable.notification)
            .setColor(0xff09b5f9).setVisibility(Notification.VISIBILITY_PRIVATE).setContentIntent(open(c,page));
    }
    static void post(Context c,int category,String message){
        String key=keys[category];
        String page=category==2?"Approvals":"Chat";
        String text=prefs(c).getBoolean("preview",false)?ReplyBody.preview(message):"Tap to open Dots";
        Notification n=base(c,key,page).setContentTitle(titles[category]).setContentText(text)
            .setStyle(new Notification.BigTextStyle().bigText(text)).setAutoCancel(true)
            .setCategory(category==1?Notification.CATEGORY_REMINDER:Notification.CATEGORY_MESSAGE).build();
        c.getSystemService(NotificationManager.class).notify(category+1,n);
    }
    static void update(Context c,JSONObject state){
        SharedPreferences p=prefs(c);
        JSONArray chat=state.optJSONArray("Chat"),review=state.optJSONArray("Approvals");
        if(chat==null || review==null || state.optBoolean("Unchanged"))return;
        NotificationManager n=c.getSystemService(NotificationManager.class);
        if(review.length()==0)n.cancel(3);
        Set<String> before=p.getStringSet("seen",null),seen=new HashSet<>();
        String[] pending=new String[keys.length];
        for(int i=0;i<chat.length()+review.length();i++){
            boolean request=i>=chat.length();
            JSONObject item=request?review.optJSONObject(i-chat.length()):chat.optJSONObject(i);
            String id=item.optString("Id");
            seen.add(id);
            String kind=item.optString("Digest");
            if(before==null || before.contains(id) || item.optBoolean("Mine") || kind.equals("inbox") || kind.equals("ack") || kind.equals("review"))continue;
            int category=request?2:kind.equals("reminder")?1:kind.equals("alert") || item.optString("Title").startsWith("Alert   ")?3:0;
            pending[category]=request?item.optString("Title"):item.optString("Body");
        }
        if(!seen.equals(before))p.edit().putStringSet("seen",seen).apply();
        if(!n.areNotificationsEnabled() || quiet(p) || state.optBoolean("Quiet"))return;
        for(int i=0;i<keys.length;i++){
            if(pending[i]==null || !p.getBoolean(keys[i],true))continue;
            if(visible.equals(i==2?"Approvals":"Chat"))continue;
            post(c,i,pending[i]);
        }
    }
    static void enable(Context c,boolean enabled){
        prefs(c).edit().putBoolean("background",enabled).apply();
        Intent i=new Intent(c,Alerts.class);
        if(enabled)c.startForegroundService(i);
        else c.stopService(i);
    }
    final ScheduledExecutorService worker=Executors.newSingleThreadScheduledExecutor();
    final Handler main=new Handler(Looper.getMainLooper());
    Link link;
    volatile String version="";
    String last="";
    volatile boolean closed;
    void connection(String text){
        if(last.equals(text))return;
        last=text;
        Notification n=base(this,"sync","Notifications").setContentTitle("Dots").setContentText(text)
            .setShowWhen(false).setOnlyAlertOnce(true).setOngoing(true).build();
        startForeground(ACTIVE,n);
    }
    public void onCreate(){
        super.onCreate();
        channels(this);
        connection("Background messages on");
        worker.execute(this::poll);
    }
    void poll(){
        if(!prefs(this).getBoolean("background",false) || !getSystemService(NotificationManager.class).areNotificationsEnabled()){
            stopSelf();return;
        }
        int delay=15;
        if(visible.isEmpty()){
            try{
                if(link==null)link=new Link(this);
                if(!link.paired()){stopSelf();return;}
                JSONObject data=link.call("state","",version,"",null);
                Updates.check(this,link,false);
                version=data.optString("Version");
                main.post(()->{
                    if(closed)return;
                    connection("Background messages on");
                    if(visible.isEmpty())update(this,data);
                    else version="";
                });
            }catch(Exception e){
                delay=60;
                main.post(()->{if(!closed)connection("Desktop unavailable · retrying");});
            }
        }else version="";
        int nextDelay=delay;
        main.post(()->{if(!closed)worker.schedule(this::poll,nextDelay,TimeUnit.SECONDS);});
    }
    public int onStartCommand(Intent i,int flags,int id){return START_STICKY;}
    public IBinder onBind(Intent i){return null;}
    public void onDestroy(){closed=true;worker.shutdownNow();super.onDestroy();}
}
