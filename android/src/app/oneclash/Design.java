package app.oneclash;

import android.content.Context;
import android.content.res.ColorStateList;
import android.content.res.Configuration;
import android.graphics.*;
import android.graphics.drawable.*;
import android.graphics.drawable.shapes.*;
import android.os.Build;
import android.text.*;
import android.util.TypedValue;
import android.view.*;
import android.widget.*;
import java.util.*;
import java.util.List;

// Small native view toolkit shared between handset and wide layouts.
final class Design {
    final MainActivity c;
    final boolean dark;
    final int bg,card,ink,sub,muted,accent,mint,line,well,solid,pink,bad;
    final static int MATCH=-1,WRAP=-2;
    final int white=Color.WHITE;
    final float density;
    Design(MainActivity owner,String theme){
        c=owner;density=owner.getResources().getDisplayMetrics().density;
        dark="dark".equals(theme)||("system".equals(theme)&&
            (c.getResources().getConfiguration().uiMode&Configuration.UI_MODE_NIGHT_MASK)==Configuration.UI_MODE_NIGHT_YES);
        bg=color(0xf4f9fa,0x0e1b20);card=color(0xffffff,0x172a30);ink=color(0x143f47,0xe5f6f6);
        sub=color(0x496e76,0xb0cbcf);muted=color(0x698790,0x91afb7);accent=color(0x008f87,0x53e5d5);
        mint=color(0xdef7f2,0x15433f);line=color(0xddebed,0x294248);well=color(0xeff5f6,0x102126);
        solid=color(0x00aea2,0x009e94);pink=color(0xee718f,0xff92a8);bad=color(0xc45262,0xff9ba7);
    }
    int color(int light,int night){return 0xff000000|(dark?night:light);}
    int dp(float n){return Math.round(n*density);}
    int px(int n){return n<0?n:dp(n);}
    void pad(View v,int l,int t,int r,int bottom){v.setPadding(dp(l),dp(t),dp(r),dp(bottom));}
    GradientDrawable shape(int fill,int radius,int edge){
        GradientDrawable g=new GradientDrawable();g.setColor(fill);g.setCornerRadius(dp(radius));
        if(edge!=0)g.setStroke(Math.max(1,Math.round(density*.75f)),edge);
        return g;
    }
    <V extends View> V round(V v,int fill,int radius,int edge){v.setBackground(shape(fill,radius,edge));return v;}
    <V extends View> V click(V v,Runnable r,String label){
        Drawable base=v.getBackground();
        if(base==null)base=shape(Color.TRANSPARENT,12,0);
        v.setBackground(new RippleDrawable(ColorStateList.valueOf(dark?0x35ffffff:0x260eada6),base,shape(white,13,0)));
        v.setClickable(true);v.setFocusable(true);
        if(label!=null)v.setContentDescription(label);
        v.setOnClickListener(x->r.run());return v;
    }
    LinearLayout box(boolean horizontal){
        LinearLayout v=new LinearLayout(c);
        v.setOrientation(horizontal?LinearLayout.HORIZONTAL:LinearLayout.VERTICAL);
        if(horizontal)v.setGravity(Gravity.CENTER_VERTICAL);
        v.setBaselineAligned(false);return v;
    }
    LinearLayout row(){return box(true);}
    LinearLayout col(){return box(false);}
    LinearLayout panel(){LinearLayout v=round(col(),card,18,line);pad(v,16,16,16,16);return v;}
    <V extends View> V add(LinearLayout p,V v,int w,int h,float weight,int top){
        LinearLayout.LayoutParams params=new LinearLayout.LayoutParams(px(w),px(h),weight);params.topMargin=dp(top);
        p.addView(v,params);return v;
    }
    <V extends View> V add(LinearLayout p,V v,int w,int h){return add(p,v,w,h,0,0);}
    <V extends View> V put(LinearLayout p,V v,int top){return add(p,v,MATCH,WRAP,0,top);}
    <V extends View> V stretch(LinearLayout p,V v,int h){return add(p,v,0,h,1,0);}
    void gap(LinearLayout row,int width){add(row,new Space(c),width,1);}
    void space(LinearLayout col,int height){add(col,new Space(c),1,height);}
    void divider(LinearLayout v){View s=new View(c);s.setBackgroundColor(line);v.addView(s,new LinearLayout.LayoutParams(MATCH,1));}
    TextView label(String text,float size,int color,boolean bold){
        TextView v=new TextView(c);v.setText(text);v.setTextSize(TypedValue.COMPLEX_UNIT_SP,size);v.setTextColor(color);
        v.setGravity(Gravity.CENTER_VERTICAL);v.setIncludeFontPadding(false);
        if(bold)v.setTypeface(Typeface.create("sans-serif-medium",Typeface.NORMAL),Typeface.BOLD);
        v.setMaxLines(1);v.setEllipsize(TextUtils.TruncateAt.END);v.setMinHeight(dp((float)Math.ceil(size*1.45)));return v;
    }
    TextView body(String text,int color){
        TextView v=label(text,13,color,false);v.setSingleLine(false);v.setMaxLines(Integer.MAX_VALUE);
        v.setLineSpacing(dp(2),1.08f);return v;
    }
    TextView header(String title){return label(title,17,ink,true);}
    TextView chip(String text,int fg,int fill){
        TextView l=round(label(text,12,fg,true),fill,9,0);l.setGravity(Gravity.CENTER);pad(l,9,4,9,4);return l;
    }
    Drawable drawing(String name,int size){
        int id=Ink.get(name,dark);
        if(id==0)return null;
        Drawable drawable=c.getDrawable(id).mutate();
        drawable.setBounds(0,0,dp(size),dp(size));return drawable;
    }
    TextView caption(String text,String art){
        TextView label=header(text);label.setCompoundDrawablePadding(dp(7));
        label.setCompoundDrawables(drawing(art,21),null,null,null);return label;
    }
    TextView button(String text,boolean primary,Runnable go){
        String icon=null;
        switch(text){
            case "＋ 添加订阅":case "添加订阅":icon="bow";break;
            case "＋ 添加规则":icon="score";break;
            case "导入文件":case "从文件导入":icon="folder";break;
            case "批量测速":icon="gauge";break;
        }
        String label=text.replace("＋ ","");
        TextView v=label(label,14,primary?white:accent,true);
        v.setBackground(new InkPaper(this,primary?InkPaper.PRIMARY:icon!=null?InkPaper.PAPER:InkPaper.TINT));
        v.setGravity(Gravity.CENTER);pad(v,icon!=null?14:12,0,icon!=null?10:12,primary?1:0);v.setMinHeight(dp(44));
        if(icon!=null){
            v.setCompoundDrawablePadding(dp(5));v.setCompoundDrawables(drawing(icon,18),null,null,null);
            v.setAutoSizeTextTypeUniformWithConfiguration(10,14,1,TypedValue.COMPLEX_UNIT_SP);
            v.setMinWidth(dp(112));
        }
        return click(v,go,label);
    }
    EditText input(String hint,String text,boolean multi){
        EditText e=new EditText(c);
        e.setHint(hint);e.setHintTextColor(muted);e.setTextColor(ink);e.setTextSize(14);
        e.setSingleLine(!multi);e.setMinHeight(dp(46));e.setGravity((multi?Gravity.TOP:Gravity.CENTER_VERTICAL)|Gravity.START);
        e.setInputType(InputType.TYPE_CLASS_TEXT|InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS|(multi?InputType.TYPE_TEXT_FLAG_MULTI_LINE:0));
        e.setSaveEnabled(false);
        e.setImeOptions(android.view.inputmethod.EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING);
        e.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO_EXCLUDE_DESCENDANTS);
        if(multi){e.setMinLines(4);e.setMaxLines(8);}e.setText(text);
        round(e,well,11,0);pad(e,13,11,13,11);return e;
    }
    ImageView mark(){
        ImageView v=new ImageView(c);v.setImageResource(c.app.statusMark());v.setScaleType(ImageView.ScaleType.FIT_CENTER);return v;
    }
    LinearLayout segment(String[] names,int selected,java.util.function.IntConsumer action){
        LinearLayout strip=round(row(),well,12,0);pad(strip,4,4,4,4);
        for(int i=0;i<names.length;i++){
            boolean yes=i==selected;int pos=i;
            TextView v=round(label(names[i],13.5f,yes?accent:sub,yes),yes?card:Color.TRANSPARENT,9,0);
            v.setGravity(Gravity.CENTER);v.setSelected(yes);
            if(yes){v.setBackground(new InkPaper(this,InkPaper.TAB));pad(v,0,0,0,2);}
            stretch(strip,click(v,()->action.accept(pos),names[i]),37);
        }
        return strip;
    }
    LinearLayout action(String title,String detail,String end,Runnable run){
        return action(title,detail,end,run,null);
    }
    LinearLayout action(String title,String detail,String end,Runnable run,String art){
        LinearLayout line=row();
        if(art!=null&&c.bodyWidth>=312){
            add(line,symbol(art,sub),22,22);gap(line,10);
        }
        LinearLayout left=stretch(line,col(),WRAP);
        put(left,label(title,14.5f,ink,true),0);
        if(detail!=null&&!detail.isEmpty())put(left,body(detail,muted),3);
        if(end!=null){gap(line,10);add(line,label(end,13,accent,true),WRAP,WRAP);}
        if(run!=null){gap(line,7);add(line,symbol("next",sub),17,18);click(line,run,title);}
        pad(line,1,13,1,13);line.setMinimumHeight(dp(50));return line;
    }
    Symbol symbol(String name,int color){return new Symbol(name,color);}
    class Symbol extends View {
        final String name;final Paint p=new Paint(Paint.ANTI_ALIAS_FLAG);
        final Drawable stamp;
        Symbol(String key,int value){
            super(c);name=key;p.setColor(value);p.setStyle(Paint.Style.STROKE);p.setStrokeWidth(1.7f);
            p.setStrokeCap(Paint.Cap.ROUND);p.setStrokeJoin(Paint.Join.ROUND);
            stamp=drawing(key,24);setImportantForAccessibility(IMPORTANT_FOR_ACCESSIBILITY_NO);
        }
        void path(Canvas x,float... xy){Path path=new Path();path.moveTo(xy[0],xy[1]);for(int i=2;i<xy.length;i+=2)path.lineTo(xy[i],xy[i+1]);x.drawPath(path,p);}
        protected void onDraw(Canvas x){
            int size=Math.min(getWidth(),getHeight());x.translate((getWidth()-size)/2f,(getHeight()-size)/2f);
            if(stamp!=null){stamp.setBounds(0,0,size,size);stamp.draw(x);return;}
            x.scale(size/24f,size/24f);
            switch(name){
                case "sort":path(x,4,6,20,6);path(x,4,12,15,12);path(x,4,18,10,18);break;
                case "back":path(x,15,5,8,12,15,19);break;
                case "more":p.setStyle(Paint.Style.FILL);for(int i=5;i<=19;i+=7)x.drawCircle(i,12,1.6f,p);break;
                case "next":path(x,9,5,16,12,9,19);break;
                case "add":path(x,12,4,12,20);path(x,4,12,20,12);break;
                case "power":p.setStrokeWidth(2.15f);x.drawArc(3,3.5f,21,21.5f,-48,276,false,p);path(x,12,2.2f,11.9f,11);break;
                case "check":path(x,4,12,10,18,20,6);break;
                case "refresh":x.drawArc(3,3,21,21,-165,139,false,p);x.drawArc(3,3,21,21,15,139,false,p);path(x,20,3,20,9,14,9);path(x,4,21,4,15,10,15);break;
                case "down":case "up":
                    if(name.equals("up"))x.rotate(180,12,12);path(x,12,3,12,21);path(x,5,14,12,21,19,14);break;
                case "star":path(x,12,2,15,8.5f,22,9.3f,16.8f,14.4f,18,21.5f,12,18,6,21.5f,7.2f,14.4f,2,9.3f,9,8.5f,12,2);break;
            }
        }
    }
    class Banner extends View {
        final Paint paint=new Paint(Paint.FILTER_BITMAP_FLAG|Paint.ANTI_ALIAS_FLAG);
        final Drawable note=drawing("note",23),spark=drawing("spark",15);
        Banner(){super(c);}
        protected void onDraw(Canvas canvas){
            int w=getWidth(),h=getHeight();
            int left=color(0xdff9f4,0x123c40),right=color(0xbdeeea,0x19555b);
            paint.setShader(new LinearGradient(0,0,w,h,new int[]{left,color(0xf5fffc,0x18363d),right},null,Shader.TileMode.CLAMP));
            canvas.drawRect(0,0,w,h,paint);paint.setShader(null);
            paint.setStyle(Paint.Style.STROKE);paint.setStrokeWidth(Math.max(1,density*.8f));paint.setColor(dark?0x25ffffff:0xb0ffffff);
            for(int i=0;i<9;i++){float r=w*(.18f+i*.11f);canvas.drawOval(w*.75f-r,h*.84f-r*.56f,w*.75f+r,h*.84f+r*.56f,paint);}
            paint.setStyle(Paint.Style.FILL);paint.setAlpha(255);
            Bitmap art=c.art;
            float height=Math.min(h*1.16f,w*.60f),width=height*art.getWidth()/art.getHeight();
            float x=w*.79f-width*.604f,y=Math.max(dp(9),h-height);
            canvas.drawBitmap(art,null,new RectF(x,y,x+width,y+height),paint);
            paint.setShader(new LinearGradient(0,0,w*.67f,0,new int[]{left,left,(left&0xffffff)},new float[]{0,.42f,1},Shader.TileMode.CLAMP));
            canvas.drawRect(0,0,w*.67f,h,paint);paint.setShader(null);
            if(w>=dp(530)){
                int saved=canvas.save();canvas.translate(w*.46f,h*.14f);
                canvas.rotate(-12);note.draw(canvas);canvas.translate(-dp(23),dp(26));spark.draw(canvas);
                canvas.restoreToCount(saved);
            }
        }
    }
    class Plot extends View {
        final Paint p=new Paint(Paint.ANTI_ALIAS_FLAG);
        Plot(){super(c);setContentDescription("最近 60 秒下载和上传曲线");}
        protected void onDraw(Canvas x){
            List<long[]> samples=c.app.samples();
            int h=getHeight()-dp(2),w=getWidth();
            p.setColor(line);p.setStyle(Paint.Style.STROKE);p.setStrokeWidth(Math.max(1,density*.65f));
            p.setPathEffect(new DashPathEffect(new float[]{dp(3),dp(3)},0));
            for(int i=0;i<=3;i++)x.drawLine(0,dp(1)+h*i/3f,w,dp(1)+h*i/3f,p);
            p.setPathEffect(null);
            double max=1024;for(long[] sample:samples)max=Math.max(max,Math.max(sample[0],sample[1]));
            for(int j=0;j<2;j++){
                int tint=j==0?solid:pink;
                Path path=new Path();float last=h;path.moveTo(0,h);
                for(int i=0;i<60;i++){
                    int k=i+samples.size()-60;
                    float y=k<0?h:(float)(h-(h*.91*samples.get(k)[j]/max));
                    float at=w*(i+1)/60f,mid=at-w/120f;
                    path.cubicTo(mid,last,mid,y,at,y);last=y;
                }
                p.setStyle(Paint.Style.STROKE);p.setStrokeWidth(dp(2));p.setColor(tint);x.drawPath(path,p);
                path.lineTo(w,h);path.lineTo(0,h);path.close();p.setStyle(Paint.Style.FILL);
                p.setShader(new LinearGradient(0,0,0,h,tint&0x2fffffff,tint&0x0affffff,Shader.TileMode.CLAMP));
                x.drawPath(path,p);p.setShader(null);
            }
        }
    }
}
