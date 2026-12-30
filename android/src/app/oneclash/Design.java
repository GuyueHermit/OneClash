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
    final int onSolid,solidEnd,downLine,upLine,focus,warn,edge;
    final static int MATCH=-1,WRAP=-2;
    final int white=Color.WHITE;
    final float density;
    Design(MainActivity owner,String theme){
        c=owner;density=owner.getResources().getDisplayMetrics().density;
        dark="dark".equals(theme)||("system".equals(theme)&&
            (c.getResources().getConfiguration().uiMode&Configuration.UI_MODE_NIGHT_MASK)==Configuration.UI_MODE_NIGHT_YES);
        bg=tone("Canvas");card=tone("Card");ink=tone("Ink");sub=tone("Sub");muted=tone("Muted");
        accent=tone("Accent");mint=tone("Selected");line=tone("Line");well=tone("Well");solid=tone("Solid");
        pink=tone("Up");bad=tone("Bad");onSolid=tone("OnSolid");solidEnd=tone("SolidEnd");
        upLine=tone("UpLine");downLine=tone("DownLine");focus=tone("Focus");warn=tone("Warn");edge=tone("Border");
    }
    int tone(String key){return Ink.tone(key,dark);}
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
        v.setClickable(true);v.setFocusable(true);v.setMinimumHeight(Math.max(v.getMinimumHeight(),dp(48)));
        v.setAccessibilityDelegate(new View.AccessibilityDelegate(){
            @Override public void sendAccessibilityEvent(View host,int event){
                if(event==android.view.accessibility.AccessibilityEvent.TYPE_VIEW_ACCESSIBILITY_FOCUSED)
                    c.spokenControl=new java.lang.ref.WeakReference<>(host);
                else if(event==android.view.accessibility.AccessibilityEvent.TYPE_VIEW_ACCESSIBILITY_FOCUS_CLEARED&&
                        c.spokenControl!=null&&c.spokenControl.get()==host)c.spokenControl=null;
                super.sendAccessibilityEvent(host,event);
            }
            @Override public void onInitializeAccessibilityNodeInfo(View host,android.view.accessibility.AccessibilityNodeInfo info){
                super.onInitializeAccessibilityNodeInfo(host,info);
                info.setClassName(Button.class.getName());
                if(Build.VERSION.SDK_INT<30&&!host.isEnabled()&&host.getTooltipText()!=null){
                    info.setHintText(host.getTooltipText());
                    info.setContentDescription(host.getContentDescription()+" · "+host.getTooltipText());
                }
            }
        });
        v.setOnFocusChangeListener((control,active)->keyboardFocus(control,active&&!control.isInTouchMode()));
        if(label!=null)v.setContentDescription(label);
        v.setOnClickListener(x->r.run());return v;
    }
    void keyboardFocus(View control,boolean active){
        control.setForeground(active?shape(Color.TRANSPARENT,10,focus):null);
    }
    void available(View v,boolean enabled,String reason){
        if(v.isEnabled()==enabled&&(enabled||TextUtils.equals(reason,
            Build.VERSION.SDK_INT>=30?v.getStateDescription():v.getTooltipText())))return;
        v.setEnabled(enabled);
        if(Build.VERSION.SDK_INT>=30)v.setStateDescription(enabled?null:reason);
        else v.setTooltipText(enabled?null:reason);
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
        if(v.isClickable()){
            if(h>0)h=v instanceof TextView?WRAP:Math.max(48,h);
            if(w>0)w=Math.max(48,w);
            v.setMinimumWidth(Math.max(dp(48),v.getMinimumWidth()));
        }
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
        if(bold)v.setTypeface(Typeface.create("sans-serif-medium",Typeface.NORMAL));
        v.setFontFeatureSettings("tnum");
        v.setMaxLines(1);v.setEllipsize(TextUtils.TruncateAt.END);v.setMinHeight(dp((float)Math.ceil(size*1.45)));return v;
    }
    TextView body(String text,int color){
        TextView v=label(text,13,color,false);v.setSingleLine(false);v.setMaxLines(Integer.MAX_VALUE);
        v.setLineSpacing(dp(2),1.08f);return v;
    }
    TextView controlText(String text,float size,int color,boolean strong){
        TextView v=label(text,size,color,strong);
        if(!c.app.state.systemHeadings&&Ink.hasLabel(text))
            useFont(v,strong?R.font.title:R.font.controls);
        return v;
    }
    TextView header(String title){return controlText(title,17,ink,true);}
    TextView heading(String text,float size,int color){
        TextView v=label(text,size,color,true);
        if(!c.app.state.systemHeadings)useFont(v,text.equals("OneClash")?R.font.brand:R.font.title);
        return v;
    }
    private void useFont(TextView v,int resource){
        try{
            Typeface face=c.getResources().getFont(resource);
            if(face!=null)v.setTypeface(face);
        }catch(RuntimeException absent){/* keep the normal system typeface */}
    }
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
    TextView button(String text,boolean primary,Runnable go){return button(text,primary,null,go);}
    TextView button(String text,boolean primary,String icon,Runnable go){
        int fg=primary?onSolid:accent;
        TextView v=label(text,15,fg,true);
        if(!c.app.state.systemHeadings&&Ink.hasLabel(text))useFont(v,primary?R.font.title:R.font.controls);
        v.setBackground(new InkPaper(this,primary?InkPaper.PRIMARY:icon!=null?InkPaper.PAPER:InkPaper.TINT));
        v.setGravity(Gravity.CENTER);pad(v,12,6,12,6);v.setMinHeight(dp(48));v.setMaxLines(3);
        if(icon!=null){
            v.setCompoundDrawablePadding(dp(6));v.setCompoundDrawables(actionIcon(icon,18,fg),null,null,null);
        }
        v.setTextColor(new ColorStateList(new int[][]{{-android.R.attr.state_enabled},{}},new int[]{primary?onSolid:muted,fg}));
        return click(v,go,text);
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
        android.graphics.drawable.StateListDrawable states=new android.graphics.drawable.StateListDrawable();
        states.addState(new int[]{android.R.attr.state_focused},shape(card,10,focus));
        states.addState(new int[]{},shape(card,10,edge));
        e.setBackground(states);pad(e,12,10,12,10);e.setMinHeight(dp(48));return e;
    }
    ImageView mark(){
        ImageView v=new ImageView(c);v.setImageResource(c.app.statusMark());v.setScaleType(ImageView.ScaleType.FIT_CENTER);return v;
    }
    LinearLayout segment(String[] names,int selected,java.util.function.IntConsumer action){
        LinearLayout strip=new LinearLayout(c){
            @Override protected void onMeasure(int width,int height){
                int available=MeasureSpec.getSize(width)-getPaddingLeft()-getPaddingRight();
                float widest=0;
                for(int i=0;i<getChildCount();i++)
                    widest=Math.max(widest,((TextView)getChildAt(i)).getPaint().measureText(names[i]));
                int each=available/names.length-dp(4);
                boolean stack=MeasureSpec.getMode(width)!=MeasureSpec.UNSPECIFIED&&widest>each*1.96f;
                int orientation=stack?VERTICAL:HORIZONTAL;
                if(getOrientation()!=orientation)setOrientation(orientation);
                for(int i=0;i<getChildCount();i++){
                    LayoutParams cell=(LayoutParams)getChildAt(i).getLayoutParams();
                    cell.width=stack?MATCH:0;cell.weight=stack?0:1;
                }
                super.onMeasure(width,height);
            }
        };
        strip.setBaselineAligned(false);strip.setGravity(Gravity.CENTER_VERTICAL);
        round(strip,well,12,0);pad(strip,4,4,4,4);
        for(int i=0;i<names.length;i++){
            boolean yes=i==selected;int pos=i;
            TextView v=round(controlText(names[i],14,yes?accent:sub,yes),yes?card:Color.TRANSPARENT,9,0);
            v.setGravity(Gravity.CENTER);v.setSelected(yes);
            if(yes){v.setBackground(new InkPaper(this,InkPaper.TAB));pad(v,0,0,0,2);}
            v.setMaxLines(3);v.setMinHeight(dp(48));
            v.setBreakStrategy(Layout.BREAK_STRATEGY_BALANCED);
            pad(v,2,6,2,6);
            stretch(strip,click(v,()->action.accept(pos),names[i]),WRAP);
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
        TextView heading=label(title,15,ink,true);heading.setMaxLines(4);put(left,heading,0);
        if(detail!=null&&!detail.isEmpty())put(left,body(detail,muted),3);
        if(end!=null){
            gap(line,8);TextView value=label(end,13,accent,true);
            value.setMaxWidth(dp(Math.max(80,c.bodyWidth/3)));value.setMaxLines(3);add(line,value,WRAP,WRAP);
        }
        if(run!=null){
            gap(line,7);add(line,symbol("chevron",sub),17,18);
            click(line,run,title+(detail==null?"":" · "+detail)+(end==null?"":" · "+end));
        }
        pad(line,1,13,1,13);line.setMinimumHeight(dp(50));return line;
    }
    Drawable actionIcon(String key,int size,int color){
        boolean colorArt=color==sub||color==muted||color==accent||color==ink||
            "starred".equals(key)&&color==warn;
        int art=colorArt?Ink.actionArt(key,dark):0;
        int id=art!=0?art:Ink.action(key);
        if(id==0)throw new IllegalArgumentException("Unknown control icon "+key);
        Drawable drawing=c.getDrawable(id).mutate();
        if(art==0)drawing.setTint(color);
        drawing.setBounds(0,0,dp(size),dp(size));return drawing;
    }
    ImageView symbol(String key,int color){
        ImageView v=new ImageView(c);
        v.setImageDrawable(actionIcon(key,24,color));v.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        return v;
    }
    ImageView sticker(String key){
        ImageView v=new ImageView(c);v.setImageDrawable(drawing(key,24));
        v.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);return v;
    }
    class Banner extends View {
        final Paint paint=new Paint(Paint.FILTER_BITMAP_FLAG|Paint.ANTI_ALIAS_FLAG);
        final Drawable note=drawing("note",23),spark=drawing("spark",15);
        final int artWidth;
        Banner(int area){super(c);artWidth=dp(area);setImportantForAccessibility(IMPORTANT_FOR_ACCESSIBILITY_NO);}
        @Override protected void onMeasure(int width,int height){
            // The illustration follows the measured content. During the first
            // wrap-content pass AT_MOST can be the entire tablet viewport.
            setMeasuredDimension(MeasureSpec.getSize(width),resolveSize(0,height));
        }
        protected void onDraw(Canvas canvas){
            int w=getWidth(),h=getHeight();
            int left=color(0xdff9f4,0x123c40),right=color(0xbdeeea,0x19555b);
            paint.setShader(new LinearGradient(0,0,w,h,new int[]{left,color(0xf5fffc,0x18363d),right},null,Shader.TileMode.CLAMP));
            canvas.drawRect(0,0,w,h,paint);paint.setShader(null);
            paint.setStyle(Paint.Style.STROKE);paint.setStrokeWidth(Math.max(1,density*.8f));paint.setColor(dark?0x25ffffff:0xb0ffffff);
            for(int i=0;i<9;i++){float r=w*(.18f+i*.11f);canvas.drawOval(w*.75f-r,h*.84f-r*.56f,w*.75f+r,h*.84f+r*.56f,paint);}
            paint.setStyle(Paint.Style.FILL);paint.setAlpha(255);
            if(artWidth<=0||c.app.loading||!c.app.state.illustration||!isAttachedToWindow())return;
            // Shoulder crop for phones. Keep eyes and raised hand entirely
            // inside the opaque part of the image, even at the narrow limit.
            float height=Math.min(h*(c.split?1.08f:1.28f),artWidth*1.03f);
            Bitmap art=c.app.artwork.request(this,dark,Math.round(height));
            if(art==null)return;
            float width=height*art.getWidth()/art.getHeight();
            float x=w-artWidth*.53f-width*.54f,y=Math.max(dp(3),h-height);
            int clip=canvas.saveLayer(w-artWidth,0,w,h,null);
            canvas.clipRect(w-artWidth,0,w,h);
            canvas.drawBitmap(art,null,new RectF(x,y,x+width,y+height),paint);
            paint.setAlpha(255);
            paint.setXfermode(new PorterDuffXfermode(PorterDuff.Mode.DST_IN));
            paint.setShader(new LinearGradient(w-artWidth,0,w-artWidth*.75f,0,Color.TRANSPARENT,Color.WHITE,Shader.TileMode.CLAMP));
            canvas.drawRect(w-artWidth,0,w,h,paint);paint.setShader(null);paint.setXfermode(null);
            canvas.restoreToCount(clip);
            if(w-artWidth>=dp(370)){
                int saved=canvas.save();canvas.translate(w-artWidth-dp(36),h*.14f);
                canvas.rotate(-12);note.draw(canvas);canvas.translate(-dp(23),dp(26));spark.draw(canvas);
                canvas.restoreToCount(saved);
            }
        }
    }
    class Plot extends View {
        final Paint p=new Paint(Paint.ANTI_ALIAS_FLAG);
        Plot(){super(c);setContentDescription("最近 60 秒下载和上传曲线");}
        protected void onDraw(Canvas x){
            long now=android.os.SystemClock.elapsedRealtime();
            List<TrafficWindow.Point> samples=c.app.samples(now);
            int h=getHeight()-dp(2),w=getWidth();
            p.setColor(line);p.setStyle(Paint.Style.STROKE);p.setStrokeWidth(Math.max(1,density*.65f));
            p.setPathEffect(new DashPathEffect(new float[]{dp(3),dp(3)},0));
            for(int i=0;i<=3;i++)x.drawLine(0,dp(1)+h*i/3f,w,dp(1)+h*i/3f,p);
            p.setPathEffect(null);
            double max=1024;
            for(TrafficWindow.Point sample:samples)max=Math.max(max,Math.max(sample.down,sample.up));
            if(samples.isEmpty()||h<=0||w<=0)return;
            for(int j=0;j<2;j++){
                int tint=j==0?downLine:upLine;
                Path stroke=new Path(),fill=new Path();
                TrafficWindow.Point prior=null;
                float prevX=0,prevY=0,first=0;
                int segment=0;
                p.setColor(tint);p.setStyle(Paint.Style.FILL);
                for(int k=0;k<samples.size();k++){
                    TrafficWindow.Point value=samples.get(k);
                    float y=(float)(h-h*.91*(j==0?value.down:value.up)/max);
                    float at=w*value.fraction(now),mid=(prevX+at)*.5f;
                    if(!value.follows(prior)){
                        segment=1;first=at;stroke.moveTo(at,y);fill.moveTo(at,y);
                    }else{
                        segment++;stroke.cubicTo(mid,prevY,mid,y,at,y);fill.cubicTo(mid,prevY,mid,y,at,y);
                    }
                    if(k+1==samples.size()||!samples.get(k+1).follows(value)){
                        if(segment==1)x.drawCircle(at,y,dp(1.5f),p);
                        fill.lineTo(at,h);fill.lineTo(first,h);fill.close();
                    }
                    prevY=y;prevX=at;prior=value;
                }
                p.setShader(new LinearGradient(0,0,0,h,tint&0x2fffffff,tint&0x0affffff,Shader.TileMode.CLAMP));
                x.drawPath(fill,p);p.setShader(null);
                p.setPathEffect(j==1?new DashPathEffect(new float[]{dp(6),dp(4)},0):null);
                p.setStyle(Paint.Style.STROKE);p.setStrokeWidth(dp(2));x.drawPath(stroke,p);p.setPathEffect(null);
            }
        }
    }
}
