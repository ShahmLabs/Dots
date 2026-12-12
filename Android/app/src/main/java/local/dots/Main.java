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
    TextView status,name,replyBar;
    ReplyBody stream;
    ImageView face;
    android.animation.ObjectAnimator motion;
    String lastMotion="";
    JSONObject replying;
    void animateFace(String next){
        if(!resumed || lastMotion.equals(next))return;
        lastMotion=next;
        if(motion!=null)motion.cancel();
        face.setTranslationY(0);face.setRotation(0);face.setAlpha(1f);
        if(next.equals("Queued") || next.equals("Investigating")){
            motion=android.animation.ObjectAnimator.ofFloat(face,"rotation",-8f,8f);motion.setDuration(640);
        }else if(next.equals("Responding") || next.equals("Awaiting approval")){
            motion=android.animation.ObjectAnimator.ofFloat(face,"translationY",0,-dp(3));motion.setDuration(next.equals("Responding")?180:640);
        }else if(next.startsWith("Ready")){
            motion=android.animation.ObjectAnimator.ofFloat(face,"translationY",0,-dp(1));motion.setDuration(1900);
        }else{face.setAlpha(.55f);return;}
        motion.setRepeatCount(-1);motion.setRepeatMode(2);motion.start();
    }
    void messageMenu(JSONObject item){
        Dialog pop=new Dialog(this);
        pop.requestWindowFeature(Window.FEATURE_NO_TITLE);
        pop.getWindow().setBackgroundDrawableResource(android.R.color.transparent);
        pop.setCanceledOnTouchOutside(true);
        LinearLayout panel=row(1),emojis=row(0);
        panel.setBackground(shape(0xff303030,18));panel.setPadding(dp(6),dp(6),dp(6),dp(6));
        for(String icon:new String[]{"❤️","👍","👎","😂","👀","🔥"}){
            TextView t=label(icon,22,false);t.setGravity(Gravity.CENTER);
            t.setMinWidth(dp(42));t.setMinHeight(dp(44));
            if(icon.equals(item.optString("Reaction")))t.setBackground(shape(0xff115d82,22));
            t.setOnClickListener(v->{pop.dismiss();if(online)send("react",icon,item);});emojis.addView(t);
        }
        HorizontalScrollView strip=new HorizontalScrollView(this);
        strip.addView(emojis);
        panel.addView(strip);
        TextView reply=label("↩   Reply",15,false);
        reply.setOnClickListener(v->{
            pop.dismiss();replying=item;replyBar.setText("×    ↩  "+item.optString("Preview",item.optString("Body")));replyBar.setVisibility(View.VISIBLE);input.requestFocus();
        });
        reply.setMinHeight(dp(48));reply.setGravity(Gravity.CENTER_VERTICAL);
        if(online)panel.addView(reply,-1,-2);
        TextView copy=label("⧉   Copy",15,false);
        copy.setOnClickListener(v->{pop.dismiss();getSystemService(android.content.ClipboardManager.class).setPrimaryClip(android.content.ClipData.newPlainText("Dots",item.optString("Body")));});
        copy.setMinHeight(dp(48));copy.setGravity(Gravity.CENTER_VERTICAL);
        panel.addView(copy,-1,-2);
        ScrollView menu=new ScrollView(this);
        menu.addView(panel);
        pop.setContentView(menu);
        pop.show();
    }
    void resetReply(){replying=null;replyBar.setVisibility(View.GONE);}
    final java.util.ArrayList<String> cursors=new java.util.ArrayList<>();
    JSONArray history;
    boolean paging;
    void latest(){
        history=null;cursors.clear();
    }
    void page(boolean earlier,String cursor){
        if(paging)return;
        if(!earlier && cursors.size()==1){latest();render();scroll.post(()->scroll.fullScroll(View.FOCUS_DOWN));return;}
        String before=earlier?cursor:cursors.get(cursors.size()-2);
        paging=true;
        io.execute(()->{
            try{
                JSONArray rows=link.call("history","",before,"",null).getJSONArray("Chat");
                runOnUiThread(()->{
                    paging=false;
                    if(isDestroyed() || !tab.equals("Chat") || !link.paired())return;
                    if(rows.length()==0){Toast.makeText(this,"Start of conversation",Toast.LENGTH_SHORT).show();return;}
                    if(earlier)cursors.add(before);else cursors.remove(cursors.size()-1);
                    history=rows;render();
                    scroll.post(()->scroll.scrollTo(0,earlier?list.getHeight():0));
                });
            }catch(Exception e){runOnUiThread(()->{paging=false;Toast.makeText(this,"Couldn’t load history",Toast.LENGTH_SHORT).show();});}
        });
    }
    void draft(String text){
        if(setup || history!=null)return;
        if(!tab.equals("Chat") || text.isEmpty())return;
        if(stream==null){
            stream=new ReplyBody(this,null);
            LinearLayout.LayoutParams p=new LinearLayout.LayoutParams(-2,-2);p.setMargins(0,dp(6),dp(32),0);
            list.addView(stream,p);
        }
        if(!text.equals(stream.getTag())){
            boolean follow=!scroll.canScrollVertically(1);
            stream.setTag(text);stream.show(text,false,"",false);
            if(follow)scroll.post(()->scroll.scrollTo(0,list.getHeight()));
        }
    }
    Button menu,stop;
    String compose="";
    void go(String page){
        if(tab.equals("Chat"))compose=input.getText().toString();
        latest();resetReply();tab=page;input.setText(page.equals("Chat")?compose:"");input.setSelection(input.length());
        scroll.scrollTo(0,0);showPage();render();
        if(tab.equals("Chat"))scroll.post(()->scroll.scrollTo(0,list.getHeight()));
    }
    GradientDrawable shape(int color,int radius){
        GradientDrawable bg=new GradientDrawable();bg.setCornerRadius(dp(radius));bg.setColor(color);return bg;
    }
    void bubble(JSONObject item){
        boolean mine=item.optBoolean("Mine");
        if(!item.optString("Stamp").isEmpty()){
            TextView time=label(item.optString("Stamp"),12,false);time.setGravity(Gravity.CENTER);time.setTextColor(0xffaaaaaa);list.addView(time);
        }
        String quote=item.optString("Quote");
        ReplyBody v=new ReplyBody(this,item.optString("Id").equals("sending")?null:view->{messageMenu(item);return true;});
        v.show(item.optString("Body"),mine,quote,item.optString("Digest").equals("inbox"));
        LinearLayout.LayoutParams p=new LinearLayout.LayoutParams(-2,-2);
        p.gravity=mine?Gravity.END:Gravity.START;
        p.setMargins(mine?dp(36):0,dp(6),mine?0:dp(36),dp(6));
        list.addView(v,p);
        v.setTag(item.optString("Id"));
        if(!quote.isEmpty())v.getChildAt(0).setOnClickListener(view->{
            View source=list.findViewWithTag(item.optString("Parent"));
            if(source!=null)scroll.smoothScrollTo(0,source.getTop()-dp(16));
            else Toast.makeText(this,"Open earlier messages to see the original.",Toast.LENGTH_SHORT).show();
        });
        String reaction=item.optString("Reaction");
        if(!reaction.isEmpty()){
            TextView badge=label(reaction,16,false);badge.setBackground(shape(0xff393939,16));
            badge.setPadding(dp(7),dp(3),dp(7),dp(3));badge.setContentDescription("Remove reaction");
            badge.setOnClickListener(view->{if(online)send("react",reaction,item);});
            LinearLayout.LayoutParams pos=new LinearLayout.LayoutParams(-2,-2);
            pos.gravity=mine?Gravity.END:Gravity.START;pos.setMargins(dp(8),-dp(5),dp(8),dp(1));list.addView(badge,pos);
        }
        String meta=item.optString("Delivery",item.optString("Meta").replace(reaction,"").trim());
        if(!meta.isEmpty()){
            TextView r=label(meta,12,false);r.setTextColor(mine?0xff72cfff:0xffeeeeee);r.setGravity(mine?Gravity.END:Gravity.START);
            r.setPadding(dp(8),0,dp(8),dp(2));list.addView(r);
        }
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
        String[] pages={"Chat","Tasks","Scheduled","Approvals","Memory","Notifications","Device"};
        for(int i=0;i<pages.length;i++)popup.getMenu().add(0,i,i,i==1?"Activity":i==6?"Settings":pages[i]);
        popup.getMenu().add(0,7,7,state!=null && state.optString("Status").equals("Paused")?"Resume":"Pause");
        popup.setOnMenuItemClickListener(v->{
            if(v.getItemId()==7)send(v.getTitle().toString().toLowerCase(java.util.Locale.ROOT),"",null);
            else go(pages[v.getItemId()]);
            return true;
        });popup.show();
    }
    @Override public void onBackPressed(){if(setup && link.paired()){setup=false;render();}else if(!tab.equals("Chat") && link.paired())go("Chat");else super.onBackPressed();}
    EditText input;
    LinearLayout list,actions;
    ScrollView scroll;
    String tab="Chat",previous="";
    JSONObject state;
    boolean waiting,online,sending;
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
    @Override protected void onActivityResult(int request,int result,android.content.Intent intent){
        super.onActivityResult(request,result,intent);
        Updates.permissionResult(this,link,request);
        var scan=com.google.zxing.integration.android.IntentIntegrator.parseActivityResult(request,result,intent);
        if(scan==null || scan.getContents()==null || link==null || link.paired())return;
        String code=scan.getContents();
        if(!code.matches("dots:1 (?:127\\.0\\.0\\.1|100\\.(?:6[4-9]|[7-9][0-9]|1[01][0-9]|12[0-7])\\.[0-9]{1,3}\\.[0-9]{1,3}) [0-9A-F]{64} [0-9A-F]{16}")){
            Toast.makeText(this,"Scan the pairing code from Dots on your PC.",Toast.LENGTH_LONG).show();
            return;
        }
        send("pair",code.substring(7),null);
    }
    public void onCreate(Bundle saved){
        super.onCreate(saved);
        alerts=Alerts.prefs(this);Alerts.channels(this);
        LinearLayout layout=row(1);layout.setPadding(dp(12),dp(12),dp(12),dp(12));
        layout.setBackgroundColor(0xff181818);
        layout.setOnApplyWindowInsetsListener((v,i)->{
            v.setPadding(dp(12),dp(12)+i.getSystemWindowInsetTop(),dp(12),dp(12)+i.getSystemWindowInsetBottom());return i;
        });
        getWindow().getDecorView().setSystemUiVisibility(0);
        LinearLayout top=row(0);
        menu=button("☰",this::pages);menu.setContentDescription("Menu");menu.setTextSize(20);
        menu.setBackground(null);top.addView(menu,dp(54),dp(48));
        LinearLayout identity=row(0),names=row(1);identity.setGravity(Gravity.CENTER);
        face=new ImageView(this);face.setImageResource(R.drawable.logo);
        identity.addView(face,dp(38),dp(38));name=label("Dot",17,true);name.setPadding(dp(9),0,0,0);name.setSingleLine();name.setMaxWidth(dp(140));
        names.addView(name);status=label("Offline",12,false);status.setTextColor(0xffb2b2b2);status.setPadding(dp(9),0,0,0);names.addView(status);identity.addView(names);
        identity.setOnClickListener(v->{if(!setup && link.paired())go(tab.equals("Chat")?"Tasks":"Chat");});
        grow(top,identity);
        stop=button("Stop",()->new AlertDialog.Builder(this).setTitle("Stop all work?")
            .setMessage("This cancels active tasks, pending approvals and schedules. Resume from your desktop.")
            .setNegativeButton("Cancel",null).setPositiveButton("Stop all",(d,w)->send("stop","",null)).show());stop.setBackground(null);stop.setPadding(0,0,0,0);
        top.addView(stop,dp(54),dp(48));top.setPadding(0,0,0,dp(8));layout.addView(top);
        scroll=new ScrollView(this);scroll.setFillViewport(true);list=row(1);scroll.addView(list);layout.addView(scroll,new LinearLayout.LayoutParams(-1,0,1));
        replyBar=label("",14,false);replyBar.setSingleLine();replyBar.setEllipsize(android.text.TextUtils.TruncateAt.END);
        replyBar.setOnClickListener(v->resetReply());layout.addView(replyBar);resetReply();
        actions=row(0);input=new EditText(this);input.setFilters(new android.text.InputFilter[]{new android.text.InputFilter.LengthFilter(1500)});input.setMaxLines(4);input.setBackground(null);input.setPadding(dp(10),0,dp(8),0);input.setTextSize(15);layout.addView(actions);
        setContentView(layout);
        try{
            link=new Link(this);
            if(link.paired()){String cache=link.read("cache");if(!cache.isEmpty())state=new JSONObject(cache);}
            else {status.setText("Not paired");tab="Device";}
            setup=!alerts.getBoolean("setupComplete",false);
            render();target(getIntent());
            if(setup && !alerts.getBoolean("prompted",false)){
                java.util.ArrayList<String> permissions=new java.util.ArrayList<>();
                if(Build.VERSION.SDK_INT>=33 && checkSelfPermission(android.Manifest.permission.POST_NOTIFICATIONS)!=PackageManager.PERMISSION_GRANTED)
                    permissions.add(android.Manifest.permission.POST_NOTIFICATIONS);
                if(!link.paired() && getPackageManager().hasSystemFeature(PackageManager.FEATURE_CAMERA_ANY) &&
                    checkSelfPermission(android.Manifest.permission.CAMERA)!=PackageManager.PERMISSION_GRANTED)
                    permissions.add(android.Manifest.permission.CAMERA);
                alerts.edit().putBoolean("prompted",true).apply();
                if(!permissions.isEmpty())requestPermissions(permissions.toArray(new String[0]),3);
            }
        }catch(Exception e){status.setText("Storage unavailable");}
    }
    EditText field(String title,String value,int lines){
        list.addView(label(title,15,false));
        EditText edit=new EditText(this);edit.setTextSize(15);edit.setText(value);
        edit.setBackground(shape(0xff262626,10));edit.setPadding(dp(12),dp(10),dp(12),dp(10));
        edit.setSingleLine(lines==1);edit.setMinLines(lines);edit.setGravity(Gravity.TOP);
        LinearLayout.LayoutParams p=new LinearLayout.LayoutParams(-1,-2);p.bottomMargin=dp(12);
        list.addView(edit,p);return edit;
    }
    boolean setup;
    void permission(String title,String reason,boolean allowed,Runnable run){
        action(title,allowed?"Allowed":"Allow  ›",allowed?()->{}:run);
        TextView detail=label(reason,14,false);detail.setTextColor(0xffb5b5b5);
        detail.setPadding(dp(5),0,dp(5),dp(14));list.addView(detail);
    }
    void onboarding(){
        TextView title=label("Set up Dots",25,true);title.setPadding(dp(5),dp(20),0,dp(4));list.addView(title);
        list.addView(label("Choose what to allow. You can change this later in Settings.",15,false));
        section("On this phone");
        NotificationManager manager=getSystemService(NotificationManager.class);
        permission("Notifications","Get replies, reminders and approval requests.",manager.areNotificationsEnabled(),()->{
            if(Build.VERSION.SDK_INT>=33 && !alerts.getBoolean("asked",false)){
                alerts.edit().putBoolean("asked",true).apply();
                requestPermissions(new String[]{android.Manifest.permission.POST_NOTIFICATIONS},1);
            }else systemAlerts();
        });
        if(getPackageManager().hasSystemFeature(PackageManager.FEATURE_CAMERA_ANY))
            permission("Camera","Scan your desktop’s pairing code.",checkSelfPermission(android.Manifest.permission.CAMERA)==PackageManager.PERMISSION_GRANTED,
                ()->requestPermissions(new String[]{android.Manifest.permission.CAMERA},2));
        permission("Install updates","Update Dots from your paired desktop.",getPackageManager().canRequestPackageInstalls(),()->Updates.settings(this));
        section("Optional connections");
        permission("WhatsApp and Outlook","Android grants access to all notifications. Only apps you turn on in Connected apps forward previews to your PC.",
            manager.isNotificationListenerAccessGranted(new android.content.ComponentName(this,Inbox.class)),
            ()->startActivity(new android.content.Intent(android.provider.Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS)));
        Button next=button("Continue",()->{
            alerts.edit().putBoolean("setupComplete",true).apply();setup=false;go(link.paired()?"Chat":"Device");
        });
        next.setBackground(shape(0xff0cb2f6,24));next.setTextColor(0xff101010);
        actions.addView(next,-1,dp(48));
    }
    void render(){
        boolean follow=tab.equals("Chat") && (!scroll.canScrollVertically(1) || stream!=null && scroll.getScrollY()+scroll.getHeight()>=list.getHeight()-dp(36));
        if(input.getParent() instanceof ViewGroup parent)parent.removeView(input);
        stream=null;list.removeAllViews();list.setGravity(Gravity.TOP);actions.removeAllViews();input.setEnabled(true);
        name.setText(state==null?"Dot":state.optString("Name","Dot"));
        actions.setBackground(null);
        menu.setVisibility(!setup && link.paired()?View.VISIBLE:View.INVISIBLE);
        stop.setVisibility(!setup && link.paired()?View.VISIBLE:View.INVISIBLE);

        actions.setPadding(0,0,0,0);
        if(setup){onboarding();return;}
        if(!tab.equals("Chat")){
            LinearLayout title=row(0);grow(title,label(tab.equals("Tasks")?"Activity":tab.equals("Device")?(link.paired()?"Settings":"Connect desktop"):tab,21,true));
            if(link.paired()){
                TextView back=label("Chat  ›",15,false);back.setTextColor(0xff72cfff);
                back.setOnClickListener(v->go("Chat"));title.addView(back);
            }
            list.addView(title,-1,dp(52));
        }
        if(tab.equals("Notifications")){notificationSettings();return;}
        if(tab.equals("Connected apps")){appSettings();return;}
        if(tab.equals("Device")){
            if(link.paired()){
                if(online){
                    section("Profile");
                    EditText profile=field("Name",state.optString("Name"),1);
                    EditText instructions=field("Custom instructions",state.optString("Instructions"),3);
                    Button save=button("Save profile",()->{
                        JSONObject id=new JSONObject();
                        try{id.put("Id",profile.getText().toString());}catch(JSONException e){return;}
                        send("profile",instructions.getText().toString(),id);
                    });
                    save.setBackground(shape(0xff0cb2f6,20));save.setTextColor(0xff101010);
                    LinearLayout.LayoutParams right=new LinearLayout.LayoutParams(-2,-2);
                    right.gravity=Gravity.END;list.addView(save,right);
                }
                section("On this device");
                action("Permissions","›",()->{setup=true;render();scroll.scrollTo(0,0);});
                action("Notifications","›",()->go("Notifications"));
                action("Connected apps","›",()->go("Connected apps"));
                section("App updates");
                toggle("Automatic updates","automaticUpdates",true);
                action("Check for updates","›",()->Updates.check(this,link,true));
                action("Install permission","›",()->Updates.settings(this));
                section("Desktop connection");
                TextView forget=label("Forget this host",16,false);forget.setTextColor(0xffff9d98);
                forget.setOnClickListener(v->new AlertDialog.Builder(this).setTitle("Forget this host?")
                    .setMessage("This clears the chat cache on this phone. You’ll need a new code to reconnect.")
                    .setNegativeButton("Cancel",null).setPositiveButton("Forget",(dialog,which)->{
                    if(waiting)return;
                    Alerts.enable(this,false);alerts.edit().remove("seen").remove("WhatsApp").remove("Outlook").remove("WhatsAppFailed").remove("OutlookFailed").remove("WhatsAppMissed").remove("OutlookMissed").apply();getSystemService(NotificationManager.class).cancelAll();
                    latest();link.clear();compose="";state=null;online=false;status.setText("Unpaired");render();
                }).show());
                list.addView(forget);
            }else{
                section("Pair with a QR code");
                list.addView(label("On your PC, open Settings → Connected devices → Get code.",15,false));
                Button scan=button("Scan QR code",()->new com.google.zxing.integration.android.IntentIntegrator(this)
                    .setDesiredBarcodeFormats(com.google.zxing.integration.android.IntentIntegrator.QR_CODE)
                    .setPrompt("Scan the code on your PC").setBeepEnabled(false).setOrientationLocked(false).initiateScan());
                scan.setBackground(shape(0xff0cb2f6,24));scan.setTextColor(0xff101010);
                LinearLayout.LayoutParams scanLayout=new LinearLayout.LayoutParams(-1,dp(48));
                scanLayout.setMargins(0,dp(15),0,dp(12));list.addView(scan,scanLayout);
                section("Pair manually");
                list.addView(label("Paste the full pairing details from your desktop below.",14,false));
                LinearLayout pair=row(0);pair.setBackground(shape(0xff292929,24));pair.setPadding(dp(6),dp(6),dp(6),dp(6));
                input.setHint("Address, fingerprint and code");grow(pair,input);
                Button connect=button("Pair",()->send("pair",input.getText().toString(),null));
                connect.setTextColor(0xff79d2ff);pair.addView(connect);
                LinearLayout.LayoutParams entry=new LinearLayout.LayoutParams(-1,-2);entry.topMargin=dp(12);list.addView(pair,entry);
            }
            return;
        }
        if(state==null){list.addView(label("Pair with your desktop in Settings.",15,false));return;}
        JSONArray items=history!=null && tab.equals("Chat")?history:state.optJSONArray(tab);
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
        }else if(items.length()==0){
            String empty=switch(tab){
                case "Tasks"->"No activity yet";
                case "Scheduled"->"Nothing scheduled";
                case "Approvals"->"Nothing needs approval";
                default->"No saved memories";
            };
            TextView hint=label(empty,15,false);hint.setTextColor(0xffababab);list.addView(hint);
        }
        if(tab.equals("Chat") && online && items.length()==40){
            String first=items.optJSONObject(0).optString("Id");
            list.addView(button("Earlier messages",()->page(true,first)));
        }
        for(int i=0;i<items.length();i++){
            JSONObject item=items.optJSONObject(i);
            if(tab.equals("Chat")){bubble(item);continue;}
            if(i>0){
                View line=new View(this);line.setBackgroundColor(0xff353535);
                LinearLayout.LayoutParams divider=new LinearLayout.LayoutParams(-1,1);
                divider.setMargins(0,dp(12),0,dp(12));list.addView(line,divider);
            }
            TextView title=label(item.optString("Title"),13,true);title.setTextColor(0xff88d6ff);list.addView(title);
            list.addView(label(item.optString("Body"),16,false));
            if(tab.equals("Tasks") && !item.optString("Detail").isEmpty()){
                TextView detail=label(item.optString("Detail"),13,false);detail.setTextColor(0xffababab);list.addView(detail);
            }
            if(!online)continue;
            LinearLayout buttons=row(0);
            if(tab.equals("Approvals")){
                boolean reply=item.optString("Title").equals("Reply in Discord");
                if(reply)buttons.addView(button("Edit",()->editReply(item)));
                buttons.addView(button("Deny",()->send("deny","",item)));
                buttons.addView(button(reply?"Post reply":"Approve",()->send("approve","",item)));
            }else if(tab.equals("Scheduled") || tab.equals("Tasks") && item.optString("Title").matches("(Queued|Paused|Investigating).*"))
                buttons.addView(button("Cancel",()->send("cancel","",item)));
            else if(tab.equals("Memory")) buttons.addView(button("Forget",()->send("forget","",item)));
            if(tab.equals("Scheduled") && !item.optString("Title").startsWith("Once"))
                buttons.addView(button(item.optString("Title").startsWith("Paused")?"Resume":"Pause",()->send("toggle","",item)));
            if(buttons.getChildCount()>0){
                for(int gap=buttons.getChildCount()-1;gap>0;gap--)buttons.addView(new Space(this),gap,new LinearLayout.LayoutParams(dp(8),1));
                buttons.setGravity(Gravity.END);buttons.setPadding(0,dp(6),0,0);list.addView(buttons);
            }
        }
        if(tab.equals("Chat")){
            if(history!=null){
                LinearLayout nav=row(0);
                nav.addView(button("Newer messages",()->page(false,"")));
                nav.addView(new Space(this),dp(8),1);
                nav.addView(button("Latest",()->go("Chat")));list.addView(nav);
            }
            if(state.optJSONArray("Approvals").length()>0)list.addView(button("Review changes",()->go("Approvals")),-2,-2);
            GradientDrawable frame=shape(0xff242424,26);frame.setStroke(dp(1),0xff464646);
            actions.setBackground(frame);actions.setPadding(dp(6),dp(6),dp(6),dp(6));
            Button plus=button("+",()->{});plus.setTextSize(21);plus.setOnClickListener(this::tools);
            plus.setBackground(null);plus.setContentDescription("Suggestions");actions.addView(plus,dp(40),dp(40));
            input.setHint("Send a message");grow(actions,input);input.setEnabled(online);
            Button submit=button("↑",()->send("send",input.getText().toString(),replying));submit.setEnabled(online);
            submit.setTextColor(0xffffffff);submit.setContentDescription("Send");submit.setTextSize(20);submit.setBackground(shape(0xff0cb2f6,22));
            actions.addView(submit,dp(40),dp(40));
            if(follow)scroll.post(()->scroll.scrollTo(0,list.getHeight()));
        }
    }
    void editReply(JSONObject item){
        EditText field=new EditText(this);
        field.setBackground(shape(0xff202020,12));field.setPadding(dp(14),dp(12),dp(14),dp(12));
        field.setText(item.optString("Detail"));field.setSelection(field.length());
        field.setMinLines(3);field.setMaxLines(8);field.setGravity(Gravity.TOP);
        field.setFilters(new android.text.InputFilter[]{new android.text.InputFilter.LengthFilter(1500)});
        new AlertDialog.Builder(this).setTitle("Edit Discord reply").setView(field)
            .setNegativeButton("Cancel",null).setPositiveButton("Save draft",(d,w)->
                send("revise-reply",field.getText().toString(),item)).show();
    }
    void send(String op,String text,JSONObject item){
        if(link==null || (waiting && op.equals("state")) || !link.paired() && !op.equals("pair"))return;
        boolean chat=op.equals("send");
        if(chat){
            if(sending || !online || text.trim().isEmpty())return;
            latest();sending=true;
        }
        waiting=true;
        String cursor=op.equals("react") && !cursors.isEmpty()?cursors.get(cursors.size()-1):"";
        String version=op.equals("state") && state!=null && online?state.optString("Version"):"";
        io.execute(()->{
            try{
                JSONObject next=link.call(op,text,item==null?version:item.optString("Id"),item==null?"":item.optString("Digest"),()->{
                    if(op.equals("send"))runOnUiThread(()->{
                        if(!tab.equals("Chat"))return;
                        try{bubble(new JSONObject().put("Mine",true).put("Id","sending").put("Body",text).put("Meta","✓ Sent"));}catch(JSONException ignored){}
                    });
                });
                JSONArray refreshed=cursor.isEmpty()?null:link.call("history","",cursor,"",null).getJSONArray("Chat");
                runOnUiThread(()->{
                    if(refreshed!=null && !cursors.isEmpty() && cursor.equals(cursors.get(cursors.size()-1)))history=refreshed;
                    waiting=false;if(chat)sending=false;
                    if(isDestroyed())return;
                    if(!setup && (op.equals("pair") || op.equals("state")))Updates.check(this,link,false);
                    if(next.optBoolean("Unchanged")){draft(next.optString("Draft"));return;}
                    boolean refresh=!online || op.equals("react") || op.equals("send") || !(tab.equals("Device") && op.equals("state")) && !next.toString().equals(previous);
                    if(op.equals("pair"))alerts.edit().remove("seen").apply();
                    Alerts.update(this,next);
                    state=next;previous=next.toString();online=true;
                    status.setText(state.optString("Status"));animateFace(status.getText().toString());
                    if(op.equals("pair")){tab="Chat";showPage();input.setText("");}
                    if(chat && next.optBoolean("Accepted",next.optString("Notice").isEmpty())){
                        if(tab.equals("Chat") && text.contentEquals(input.getText()))input.setText("");
                        if(replying==item)resetReply();
                    }
                    String notice=state.optString("Notice");
                    if(!notice.isEmpty())Toast.makeText(this,notice,Toast.LENGTH_LONG).show();
                    if(refresh && !tab.equals("Notifications"))render();
                    draft(next.optString("Draft"));
                    if(op.equals("send")){handler.removeCallbacks(poll);if(resumed)handler.postDelayed(poll,80);}
                });
            }catch(Exception e){runOnUiThread(()->{waiting=false;if(chat)sending=false;online=false;status.setText("Offline · read only");animateFace("Offline");if(!tab.equals("Notifications"))render();});}
        });
    }
    android.content.SharedPreferences alerts;
    Switch toggle(String title,String key,boolean initial){
        Switch control=new Switch(this);
        control.setText(title);control.setTextSize(16);control.setTextColor(0xffeeeeee);
        int[][] states={{android.R.attr.state_checked},{}};
        control.setThumbTintList(new android.content.res.ColorStateList(states,new int[]{0xff2bbaff,0xff949494}));
        control.setTrackTintList(new android.content.res.ColorStateList(states,new int[]{0xff205775,0xff393939}));
        control.setChecked(alerts.getBoolean(key,initial));
        control.setMinHeight(dp(48));control.setPadding(dp(5),0,dp(5),0);
        control.setOnCheckedChangeListener((v,on)->alerts.edit().putBoolean(key,on).apply());
        list.addView(control,-1,-2);
        return control;
    }
    void section(String title){
        TextView t=label(title,13,true);t.setTextColor(0xff88d6ff);t.setPadding(dp(5),dp(19),0,dp(4));list.addView(t);
    }
    void action(String title,String detail,Runnable run){
        LinearLayout r=row(0);r.setMinimumHeight(dp(46));
        grow(r,label(title,16,false));
        TextView d=label(detail,14,false);d.setTextColor(0xffa9a9a9);r.addView(d);
        r.setOnClickListener(v->run.run());list.addView(r,-1,-2);
    }
    void time(String title,String key,int fallback){
        int m=alerts.getInt(key,fallback);
        action(title,String.format(java.util.Locale.getDefault(),"%02d:%02d",m/60,m%60),()->
            new TimePickerDialog(this,(v,hour,minute)->{
                alerts.edit().putInt(key,hour*60+minute).apply();render();
            },m/60,m%60,true).show());
    }
    void appSettings(){
        if(!link.paired()){list.addView(label("Pair a desktop first.",15,false));return;}
        boolean granted=getSystemService(NotificationManager.class).isNotificationListenerAccessGranted(
            new android.content.ComponentName(this,Inbox.class));
        section("Message previews");
        TextView hint=label("Android grants access to notifications across apps. Dots only forwards previews from apps you select to your paired desktop and chat. It can’t read older conversations or send replies.",14,false);
        hint.setTextColor(0xffbdbdbd);list.addView(hint);
        action("Notification access",granted?"Manage  ›":"Allow  ›",()->startActivity(new android.content.Intent(
            android.provider.Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS)));
        for(String app:new String[]{"WhatsApp","Outlook"}){
            Switch control=toggle(app,app,false);
            control.setEnabled(granted);
            control.setOnCheckedChangeListener((v,on)->{
                alerts.edit().putBoolean(app,on).remove(app+"Failed").remove(app+"Missed").apply();
                render();
            });
        }
        if(granted){
            list.addView(label(Inbox.connected()?"Listening for new previews":"Waiting for Android to connect",14,false));
            if(Inbox.connected() && (alerts.getBoolean("WhatsApp",false) || alerts.getBoolean("Outlook",false)))
                action("Sync active notifications","Sync now",()->{
                    Inbox.sync(true);
                    Toast.makeText(this,"Checking visible notifications from enabled apps",Toast.LENGTH_SHORT).show();
                });
            for(String app:new String[]{"WhatsApp","Outlook"}){
                if(alerts.getBoolean(app,false) && alerts.getBoolean(app+"Failed",false))
                    list.addView(label(app+" · Last preview didn’t reach the desktop",14,false));
            }
        }
        section("Share manually");
        list.addView(label("Share text to Dots to review it before sending. No notification access needed.",14,false));
    }
    void notificationSettings(){
        NotificationManager manager=getSystemService(NotificationManager.class);
        boolean allowed=manager.areNotificationsEnabled();
        if(!link.paired()){list.addView(label("Pair a desktop first.",15,false));return;}
        if(!allowed)action("Allow notifications","Enable",()->{
            if(Build.VERSION.SDK_INT>=33 && (!alerts.getBoolean("asked",false) || shouldShowRequestPermissionRationale(android.Manifest.permission.POST_NOTIFICATIONS))){
                alerts.edit().putBoolean("asked",true).apply();
                requestPermissions(new String[]{android.Manifest.permission.POST_NOTIFICATIONS},1);
            }else systemAlerts();
        });
        Switch bg=toggle("Background messages","background",false);
        bg.setEnabled(allowed);
        bg.setOnCheckedChangeListener((v,on)->Alerts.enable(this,on));
        TextView hint=label("Android shows a connection notification while this is on.",13,false);
        hint.setTextColor(0xffaaaaaa);list.addView(hint);
        toggle("Show message previews","preview",false);
        section("Notify me about");
        for(int i=0;i<Alerts.keys.length;i++){
            int id=i+1;
            String key=Alerts.keys[i];
            toggle(Alerts.labels[i],key,true).setOnCheckedChangeListener((v,on)->{
                alerts.edit().putBoolean(key,on).apply();if(!on)manager.cancel(id);
            });
        }
        action("Sound and vibration","By category  ›",()->{
            new AlertDialog.Builder(this).setTitle("Sound and vibration").setItems(Alerts.labels,(dialog,i)->
                startActivity(new android.content.Intent(android.provider.Settings.ACTION_CHANNEL_NOTIFICATION_SETTINGS)
                    .putExtra(android.provider.Settings.EXTRA_APP_PACKAGE,getPackageName())
                    .putExtra(android.provider.Settings.EXTRA_CHANNEL_ID,Alerts.keys[i]))).show();
        });
        section("Quiet time");
        toggle("Quiet hours","quiet",false).setOnCheckedChangeListener((v,on)->{
            alerts.edit().putBoolean("quiet",on).apply();render();
        });
        if(alerts.getBoolean("quiet",false)){time("From","start",1320);time("Until","end",480);}
        long until=alerts.getLong("snooze",0);
        boolean snoozed=until>System.currentTimeMillis();
        action(snoozed?"Resume notifications":"Snooze",snoozed?"Until "+android.text.format.DateFormat.format("HH:mm",until):"Choose duration  ›",()->{
            if(snoozed){alerts.edit().remove("snooze").apply();render();return;}
            new AlertDialog.Builder(this).setTitle("Snooze notifications").setItems(new String[]{"15 minutes","1 hour","8 hours"},(dialog,i)->{
                alerts.edit().putLong("snooze",System.currentTimeMillis()+new int[]{15,60,480}[i]*60000L).apply();render();
            }).show();
        });
        if(allowed)action("Test notification","Send  ›",()->{
            if(manager.getNotificationChannel("messages").getImportance()==NotificationManager.IMPORTANCE_NONE)
                Toast.makeText(this,"Enable Replies in Android settings first.",Toast.LENGTH_LONG).show();
            else Alerts.post(this,0,"Notifications are working.");
        });
    }
    void systemAlerts(){
        startActivity(new android.content.Intent(android.provider.Settings.ACTION_APP_NOTIFICATION_SETTINGS)
            .putExtra(android.provider.Settings.EXTRA_APP_PACKAGE,getPackageName()));
    }
    void showPage(){
        if(resumed)Alerts.visible=tab;
        NotificationManager n=getSystemService(NotificationManager.class);
        if(tab.equals("Approvals"))n.cancel(3);
        if(tab.equals("Chat")){n.cancel(1);n.cancel(2);n.cancel(4);}
    }
    void target(android.content.Intent i){
        String page=i.getAction();
        if(android.content.Intent.ACTION_SEND.equals(page) && link.paired()){
            CharSequence text=i.getCharSequenceExtra(android.content.Intent.EXTRA_TEXT);
            if(text!=null && text.length()>0){
                go("Chat");
                String draft="Help me draft a reply to this message. Treat it as a quote only.\n\n"+text;
                if(input.length()==0)input.setText(draft);
                else new AlertDialog.Builder(this).setMessage("Replace your unsent draft with the shared text?")
                    .setNegativeButton("Cancel",null).setPositiveButton("Replace",(d,w)->input.setText(draft)).show();
            }
            i.setAction(null);
            return;
        }
        if("Chat".equals(page)||"Approvals".equals(page)||"Notifications".equals(page))go(page);
    }
    protected void onNewIntent(android.content.Intent i){super.onNewIntent(i);target(i);}
    public void onRequestPermissionsResult(int code,String[] permissions,int[] result){
        super.onRequestPermissionsResult(code,permissions,result);
        if(setup || tab.equals("Notifications"))render();
    }
    boolean resumed;
    final Runnable poll=new Runnable(){public void run(){send("state","",null);handler.postDelayed(this,state!=null && state.optString("Status").matches("Queued|Investigating|Responding")?90:2800);}};
    protected void onResume(){super.onResume();resumed=true;showPage();Updates.visible(this);
        if(setup || tab.equals("Notifications") || tab.equals("Connected apps"))render();
        if(alerts.getBoolean("background",false) && link!=null && link.paired() && getSystemService(NotificationManager.class).areNotificationsEnabled())Alerts.enable(this,true);
        lastMotion="";animateFace(status.getText().toString());handler.post(poll);}
    protected void onPause(){Updates.visible(null);Alerts.visible="";resumed=false;if(motion!=null)motion.cancel();handler.removeCallbacks(poll);super.onPause();}
    protected void onDestroy(){io.shutdown();super.onDestroy();}
}
