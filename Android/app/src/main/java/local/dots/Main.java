package local.dots;

import android.app.*;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.os.*;
import android.view.*;
import android.widget.*;
import android.content.pm.PackageManager;
import java.util.concurrent.Executors;
import java.util.concurrent.ExecutorService;
import org.json.*;

public class Main extends Activity {
    final ExecutorService io=Executors.newSingleThreadExecutor();
    final Handler handler=new Handler(Looper.getMainLooper());
    Link link;
    TextView status,name;
    Button menu;
    void go(String page){tab=page;input.setText("");scroll.scrollTo(0,0);render();}
    GradientDrawable shape(int color,int radius){
        GradientDrawable bg=new GradientDrawable();bg.setCornerRadius(dp(radius));bg.setColor(color);return bg;
    }
    void bubble(JSONObject item){
        boolean mine=item.optBoolean("Mine");
        TextView v=label(item.optString("Body"),16,false);
        v.setTextIsSelectable(true);if(mine)v.setTextColor(0xff201b12);
        v.setBackground(shape(mine?0xfff8d46a:0xff303030,20));
        v.setPadding(dp(14),dp(10),dp(14),dp(10));
        LinearLayout.LayoutParams p=new LinearLayout.LayoutParams(-2,-2);
        p.gravity=mine?Gravity.END:Gravity.START;
        p.setMargins(mine?dp(36):0,dp(6),mine?0:dp(36),dp(6));
        list.addView(v,p);
    }
    void tools(View anchor){
        PopupMenu popup=new PopupMenu(this,anchor);
        String[] suggestions={"How is my computer running?","Is anything in my homelab unhealthy?","Look up ","Remember that ","Make a note about ","Remind me in 15 minutes to ","Keep an eye on "};
        String[] titles={"Check my computer","Review my homelab","Research a topic","Remember","Create a note","Set a reminder","Keep an eye on something"};
        for(int i=0;i<titles.length;i++)popup.getMenu().add(0,i,i,titles[i]);
        popup.setOnMenuItemClickListener(v->{input.setText(suggestions[v.getItemId()]);input.setSelection(input.length());input.requestFocus();return true;});
        popup.show();
    }
    void pages(){
        PopupMenu popup=new PopupMenu(this,menu);
        String[] pages={"Chat","Tasks","Scheduled","Approvals","Memory","Device"};
        for(int i=0;i<pages.length;i++)popup.getMenu().add(0,i,i,i==1?"Activity":pages[i]);
        popup.getMenu().add(0,6,6,state!=null && state.optString("Status").equals("Paused")?"Resume":"Pause");
        popup.setOnMenuItemClickListener(v->{
            if(v.getItemId()==6)send(v.getTitle().toString().toLowerCase(java.util.Locale.ROOT),"",null);
            else go(pages[v.getItemId()]);
            return true;
        });popup.show();
    }
    @Override public void onBackPressed(){if(!tab.equals("Chat") && link.paired())go("Chat");else super.onBackPressed();}
    EditText input;
    LinearLayout list,actions;
    ScrollView scroll;
    String tab="Chat",previous="";
    JSONObject state;
    boolean waiting,online;
    int dp(int n){return Math.round(n*getResources().getDisplayMetrics().density);}
    LinearLayout row(int orientation){
        LinearLayout l=new LinearLayout(this);l.setOrientation(orientation);l.setGravity(Gravity.CENTER_VERTICAL);return l;
    }
    TextView label(String text,int size,boolean bold){
        TextView v=new TextView(this);v.setText(text);v.setTextSize(size);
        v.setTextColor(0xfff3f3f3);
        if(bold)v.setTypeface(Typeface.DEFAULT_BOLD);
        v.setPadding(dp(5),dp(5),dp(5),dp(5));return v;
    }
    Button button(String name,Runnable task){
        Button b=new Button(this);b.setText(name);b.setAllCaps(false);b.setTextSize(14);
        b.setMinWidth(0);b.setMinimumWidth(0);b.setStateListAnimator(null);b.setElevation(0);b.setTextColor(0xffeeeeee);b.setBackground(shape(0xff303030,20));b.setPadding(dp(13),0,dp(13),0);b.setMinHeight(dp(40));b.setMinimumHeight(dp(40));b.setOnClickListener(v->task.run());return b;
    }
    void grow(LinearLayout parent,View child){parent.addView(child,new LinearLayout.LayoutParams(0,-2,1));}
    public void onCreate(Bundle saved){
        super.onCreate(saved);
        LinearLayout layout=row(1);layout.setPadding(dp(12),dp(12),dp(12),dp(12));
        layout.setBackgroundColor(0xff181818);
        layout.setOnApplyWindowInsetsListener((v,i)->{
            v.setPadding(dp(12),dp(12)+i.getSystemWindowInsetTop(),dp(12),dp(12)+i.getSystemWindowInsetBottom());return i;
        });
        getWindow().getDecorView().setSystemUiVisibility(0);
        LinearLayout top=row(0);
        menu=button("☰",this::pages);menu.setContentDescription("Menu");menu.setTextSize(20);
        top.addView(menu,dp(58),dp(44));
        LinearLayout identity=row(1);identity.setGravity(Gravity.CENTER);
        ImageView face=new ImageView(this);face.setImageResource(R.drawable.dot);
        identity.addView(face,dp(58),dp(52));name=label("Dot",16,true);name.setPadding(0,0,0,0);
        name.setGravity(Gravity.CENTER);identity.addView(name);status=label("Offline",12,false);status.setTextColor(0xffaaaaaa);status.setGravity(Gravity.CENTER);identity.addView(status);
        identity.setOnClickListener(v->go(tab.equals("Chat")?"Tasks":"Chat"));
        grow(top,identity);top.addView(button("Stop",()->send("stop","",null)),dp(58),dp(44));layout.addView(top);
        scroll=new ScrollView(this);scroll.setFillViewport(true);list=row(1);scroll.addView(list);layout.addView(scroll,new LinearLayout.LayoutParams(-1,0,1));
        actions=row(0);input=new EditText(this);input.setMaxLines(4);input.setBackground(null);input.setPadding(dp(10),0,dp(8),0);input.setTextSize(15);layout.addView(actions);
        setContentView(layout);
        try{
            link=new Link(this);
            if(link.paired()) state=new JSONObject(link.read("cache"));
            else tab="Device";
            render();
        }catch(Exception e){status.setText("Storage unavailable");}
    }
    void render(){
        list.removeAllViews();list.setGravity(Gravity.TOP);actions.removeAllViews();input.setEnabled(true);
        name.setText(state==null?"Dot":state.optString("Name","Dot"));
        actions.setBackground(null);
        if(!tab.equals("Chat")){
            Button back=button("‹  Chat",()->go("Chat"));
            if(link.paired())list.addView(back);
            list.addView(label(tab.equals("Tasks")?"Activity":tab,18,true));
        }
        if(tab.equals("Device")){
            if(link.paired()){
                if(online){
                    EditText profile=new EditText(this);profile.setText(state.optString("Name"));profile.setHint("Name");list.addView(profile);
                    EditText instructions=new EditText(this);instructions.setText(state.optString("Instructions"));instructions.setHint("Custom instructions");list.addView(instructions);
                    list.addView(button("Save profile",()->{
                        JSONObject id=new JSONObject();
                        try{id.put("Id",profile.getText().toString());}catch(JSONException e){return;}
                        send("profile",instructions.getText().toString(),id);
                    }));
                }
                list.addView(button("Forget this host",()->{
                    if(waiting)return;
                    link.clear();state=null;online=false;status.setText("Unpaired");render();
                }));
                if(Build.VERSION.SDK_INT>=33) list.addView(button("Allow alerts",()->requestPermissions(new String[]{"android.permission.POST_NOTIFICATIONS"},1)));
            }else{
                list.addView(label("On the desktop, open Customize and choose Get code. Paste the full line below.",15,false));
                input.setHint("Address, fingerprint and code");grow(actions,input);
                actions.addView(button("Pair",()->send("pair",input.getText().toString(),null)));
            }
            return;
        }
        if(state==null){list.addView(label("Pair with your desktop in Device.",15,false));return;}
        JSONArray items=state.optJSONArray(tab);
        if(items==null)return;
        if(items.length()==0 && tab.equals("Chat")){
            list.setGravity(Gravity.CENTER);
            list.addView(label("What can I take care of?",20,true),-2,-2);
            if(online){
                LinearLayout suggestions=row(0);
                suggestions.setPadding(0,dp(12),0,0);
                suggestions.addView(button("Check my PC",()->send("send","How is my computer running?",null)));
                suggestions.addView(new Space(this),dp(8),1);
                suggestions.addView(button("Set a reminder",()->{
                    input.setText("Remind me in 15 minutes to ");
                    input.setSelection(input.length());
                    input.requestFocus();
                }));
                list.addView(suggestions,-2,-2);
            }
        }else if(items.length()==0) list.addView(label("No entries",15,false));
        for(int i=0;i<items.length();i++){
            JSONObject item=items.optJSONObject(i);
            if(tab.equals("Chat")){bubble(item);continue;}
            list.addView(label(item.optString("Title"),13,true));list.addView(label(item.optString("Body"),16,false));
            if(tab.equals("Tasks"))list.addView(label(item.optString("Detail"),13,false));
            if(!online)continue;
            LinearLayout buttons=row(0);
            if(tab.equals("Approvals")){
                buttons.addView(button("Deny",()->send("deny","",item)));
                buttons.addView(button("Approve",()->send("approve","",item)));
            }else if(tab.equals("Scheduled") || tab.equals("Tasks") && item.optString("Title").matches("(Queued|Paused|Investigating).*"))
                buttons.addView(button("Cancel",()->send("cancel","",item)));
            else if(tab.equals("Memory")) buttons.addView(button("Forget",()->send("forget","",item)));
            if(tab.equals("Scheduled") && !item.optString("Title").startsWith("Once"))
                buttons.addView(button(item.optString("Title").startsWith("Paused")?"Resume":"Pause",()->send("toggle","",item)));
            list.addView(buttons);
        }
        if(tab.equals("Chat")){
            if(state.optJSONArray("Approvals").length()>0)list.addView(button("Review changes",()->go("Approvals")),-2,-2);
            GradientDrawable frame=shape(0xff242424,26);frame.setStroke(dp(1),0xff464646);
            actions.setBackground(frame);actions.setPadding(dp(6),dp(6),dp(6),dp(6));
            Button plus=button("+",()->{});plus.setTextSize(21);plus.setOnClickListener(this::tools);
            plus.setContentDescription("Suggestions");actions.addView(plus,dp(40),dp(40));
            input.setHint("Send a message");grow(actions,input);input.setEnabled(online);
            Button submit=button("↑",()->send("send",input.getText().toString(),null));
            submit.setTextColor(0xff161616);submit.setContentDescription("Send");submit.setTextSize(20);submit.setBackground(shape(0xfff8d46a,22));
            actions.addView(submit,dp(40),dp(40));
            scroll.post(()->scroll.fullScroll(View.FOCUS_DOWN));
        }
    }
    void send(String op,String text,JSONObject item){
        if(link==null || (waiting && op.equals("state")) || !link.paired() && !op.equals("pair"))return;
        waiting=true;
        io.execute(()->{
            try{
                JSONObject next=link.call(op,text,item==null?"":item.optString("Id"),item==null?"":item.optString("Digest"));
                runOnUiThread(()->{
                    waiting=false;
                    if(isDestroyed())return;
                    boolean refresh=!online || !next.toString().equals(previous);
                    if(online && !next.optBoolean("Quiet") && state!=null &&
                        next.optJSONArray("Approvals").length()>state.optJSONArray("Approvals").length()) notifyUser();
                    state=next;previous=next.toString();online=true;
                    status.setText(state.optString("Status"));
                    if(op.equals("pair"))tab="Chat";
                    if(op.equals("send") || op.equals("pair"))input.setText("");
                    String notice=state.optString("Notice");
                    if(!notice.isEmpty())Toast.makeText(this,notice,Toast.LENGTH_LONG).show();
                    if(refresh)render();
                });
            }catch(Exception e){runOnUiThread(()->{waiting=false;online=false;status.setText("Offline · read only");render();});}
        });
    }
    void notifyUser(){
        NotificationManager n=getSystemService(NotificationManager.class);
        if(!n.areNotificationsEnabled())return;
        n.createNotificationChannel(new NotificationChannel("review","Approvals",NotificationManager.IMPORTANCE_DEFAULT));
        n.notify(1,new Notification.Builder(this,"review").setSmallIcon(android.R.drawable.ic_dialog_info)
            .setContentTitle("Dots").setContentText("Review pending changes").setAutoCancel(true).build());
    }
    final Runnable poll=new Runnable(){public void run(){send("state","",null);handler.postDelayed(this,5000);}};
    protected void onResume(){super.onResume();handler.post(poll);}
    protected void onPause(){handler.removeCallbacks(poll);super.onPause();}
    protected void onDestroy(){io.shutdown();super.onDestroy();}
}
