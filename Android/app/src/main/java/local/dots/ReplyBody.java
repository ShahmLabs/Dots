package local.dots;

import android.content.ClipData;
import android.content.ClipboardManager;
import android.graphics.Typeface;
import android.text.SpannableStringBuilder;
import android.text.method.LinkMovementMethod;
import android.text.style.*;
import android.view.*;
import android.widget.*;
import org.commonmark.ext.gfm.strikethrough.*;
import org.commonmark.ext.gfm.tables.*;
import org.commonmark.node.*;
import org.commonmark.parser.Parser;
import org.commonmark.renderer.text.TextContentRenderer;
import java.util.Arrays;

final class ReplyBody extends LinearLayout {
    private static final java.util.List<org.commonmark.Extension> extensions=Arrays.asList(
        TablesExtension.create(),StrikethroughExtension.create());
    private static final Parser markdown=Parser.builder().extensions(extensions).build();
    static String preview(String body){
        try{return TextContentRenderer.builder().extensions(extensions).build().render(markdown.parse(body)).trim();}
        catch(RuntimeException | StackOverflowError error){return body;}
    }
    private final Main app;
    private final OnLongClickListener menu;
    private static final int BLUE=0xff8bd6ff, DARK=0xff1e1e1f, LINE=0xff464648;

    ReplyBody(Main app,OnLongClickListener menu){
        super(app);
        this.app=app;
        this.menu=menu;
        setOrientation(VERTICAL);
        setPadding(dp(14),dp(10),dp(14),dp(10));
        setOnLongClickListener(menu);
    }
    int dp(int n){return app.dp(n);}
    TextView text(CharSequence value,int size){
        TextView t=new TextView(app);
        t.setText(value);t.setTextSize(size);t.setTextColor(0xfff6f6f6);
        t.setIncludeFontPadding(false);t.setLineSpacing(dp(2),1);
        t.setOnLongClickListener(menu);
        return t;
    }
    void show(String body,boolean mine,String quote,boolean plain){
        removeAllViews();
        setBackground(app.shape(mine?0xff00a8f2:0xff2b2b2b,19));
        if(!quote.isEmpty()){
            TextView original=text("↩  "+quote,12);
            original.setTextColor(0xe2ffffff);original.setSingleLine();original.setMaxWidth(dp(240));
            original.setEllipsize(android.text.TextUtils.TruncateAt.END);original.setPadding(0,0,0,dp(5));
            addView(original);
        }
        int initial=getChildCount();
        if(!mine && !plain){
            try{blocks(this,markdown.parse(body),0);}
            catch(RuntimeException | StackOverflowError error){removeViews(initial,getChildCount()-initial);}
        }
        if(getChildCount()==initial)add(this,text(body,15));
    }
    void add(LinearLayout group,View v){
        LayoutParams p=new LayoutParams(-2,-2);
        if(group.getChildCount()>0)p.topMargin=dp(8);
        group.addView(v,p);
    }
    void inline(Node parent,SpannableStringBuilder s){
        for(Node n=parent.getFirstChild();n!=null;n=n.getNext()){
            int start=s.length();
            if(n instanceof Text t)s.append(t.getLiteral());
            else if(n instanceof HtmlInline h)s.append(h.getLiteral());
            else if(n instanceof Code c)s.append(c.getLiteral());
            else if(n instanceof SoftLineBreak || n instanceof HardLineBreak)s.append('\n');
            else inline(n,s);
            if(start==s.length())continue;
            Object style=null;
            if(n instanceof StrongEmphasis)style=new StyleSpan(Typeface.BOLD);
            if(n instanceof Emphasis)style=new StyleSpan(Typeface.ITALIC);
            if(n instanceof Strikethrough)style=new StrikethroughSpan();
            if(n instanceof Code){
                style=new TypefaceSpan("monospace");
                s.setSpan(new ForegroundColorSpan(BLUE),start,s.length(),33);
                s.setSpan(new BackgroundColorSpan(DARK),start,s.length(),33);
            }
            if(n instanceof org.commonmark.node.Link link){
                android.net.Uri url=android.net.Uri.parse(link.getDestination());
                if(("https".equals(url.getScheme())||"http".equals(url.getScheme())) && url.getHost()!=null && url.getUserInfo()==null)
                    style=new URLSpan(url.toString());
            }
            if(style!=null)s.setSpan(style,start,s.length(),33);
        }
    }
    TextView rich(Node n,int size){
        SpannableStringBuilder s=new SpannableStringBuilder();
        inline(n,s);
        TextView t=text(s,size);
        if(s.getSpans(0,s.length(),URLSpan.class).length>0){
            t.setLinkTextColor(BLUE);
            t.setMovementMethod(LinkMovementMethod.getInstance());
        }
        return t;
    }
    void blocks(LinearLayout group,Node root,int depth){
        if(depth>12)throw new IllegalArgumentException();
        for(Node n=root.getFirstChild();n!=null;n=n.getNext()){
            if(n instanceof TableBlock)add(group,table(n));
            else if(n instanceof FencedCodeBlock f)add(group,code(f.getInfo(),f.getLiteral()));
            else if(n instanceof IndentedCodeBlock b)add(group,code("",b.getLiteral()));
            else if(n instanceof HtmlBlock b)add(group,text(b.getLiteral(),15));
            else if(n instanceof Heading h){
                TextView label=rich(h,h.getLevel()==1?20:h.getLevel()==2?18:16);
                label.setTypeface(Typeface.DEFAULT_BOLD);add(group,label);
            }else if(n instanceof ListBlock){
                int number=n instanceof OrderedList o && o.getMarkerStartNumber()!=null?o.getMarkerStartNumber():1;
                LinearLayout list=app.row(1);
                for(Node item=n.getFirstChild();item!=null;item=item.getNext()){
                    LinearLayout row=app.row(0);row.setGravity(Gravity.TOP);
                    TextView marker=text(n instanceof OrderedList?(number++)+".  ":"•  ",15);
                    marker.setTextColor(BLUE);row.addView(marker);
                    LinearLayout value=app.row(1);blocks(value,item,depth+1);
                    row.addView(value);row.setPadding(0,dp(1),0,dp(2));list.addView(row);
                }
                add(group,list);
            }else if(n instanceof BlockQuote){
                LinearLayout quote=app.row(1);quote.setPadding(dp(10),dp(6),dp(10),dp(6));
                quote.setBackground(app.shape(0x16000000,6));blocks(quote,n,depth+1);add(group,quote);
            }else if(n instanceof ThematicBreak){
                View line=new View(app);line.setBackgroundColor(LINE);group.addView(line,-1,dp(1));
            }else add(group,rich(n,15));
        }
    }
    HorizontalScrollView across(View child){
        HorizontalScrollView frame=new HorizontalScrollView(app);
        frame.addView(child);frame.setOverScrollMode(OVER_SCROLL_IF_CONTENT_SCROLLS);
        return frame;
    }
    View code(String lang,String literal){
        LinearLayout panel=app.row(1),top=app.row(0);
        panel.setBackground(app.shape(DARK,10));panel.setPadding(dp(10),dp(6),dp(10),dp(10));
        TextView name=text(lang==null?"":lang,12);name.setSingleLine();name.setTextColor(0xffbbbbbb);
        app.grow(top,name);
        TextView copy=text("Copy code",13);copy.setPadding(dp(8),dp(7),0,dp(7));copy.setTextColor(BLUE);
        copy.setOnClickListener(v->{
            app.getSystemService(ClipboardManager.class).setPrimaryClip(ClipData.newPlainText("Code",literal));
            copy.setText("Copied");
        });
        top.addView(copy);panel.addView(top,-1,-2);
        TextView value=text(literal.endsWith("\n")?literal.substring(0,literal.length()-1):literal,13);
        value.setTypeface(Typeface.MONOSPACE);
        panel.addView(across(value));return panel;
    }
    View table(Node table){
        TableLayout grid=new TableLayout(app);
        grid.setBackgroundColor(LINE);grid.setPadding(1,1,1,0);
        int cells=0;
        for(Node section=table.getFirstChild();section!=null;section=section.getNext()){
            for(Node row=section.getFirstChild();row!=null;row=row.getNext()){
                android.widget.TableRow tr=new android.widget.TableRow(app);
                for(Node node=row.getFirstChild();node!=null;node=node.getNext()){
                    if(++cells>500)throw new IllegalArgumentException();
                    TableCell cell=(TableCell)node;
                    TextView t=rich(cell,14);
                    if(cell.isHeader())t.setTypeface(Typeface.DEFAULT_BOLD);
                    t.setMaxWidth(dp(200));t.setPadding(dp(10),dp(8),dp(10),dp(8));
                    if(cell.getAlignment()==TableCell.Alignment.RIGHT)t.setGravity(Gravity.END);
                    if(cell.getAlignment()==TableCell.Alignment.CENTER)t.setGravity(Gravity.CENTER_HORIZONTAL);
                    tr.addView(t);
                }
                tr.setBackgroundColor(((TableCell)row.getFirstChild()).isHeader()?LINE:DARK);
                TableLayout.LayoutParams p=new TableLayout.LayoutParams();p.bottomMargin=1;
                grid.addView(tr,p);
            }
        }
        return across(grid);
    }
}
