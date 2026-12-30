package app.oneclash;

import android.graphics.*;
import android.graphics.drawable.Drawable;

// Small asymmetries are expressed in dp, independent of the button's aspect
// ratio. RippleDrawable handles touch feedback and forwards enabled state.
final class InkPaper extends Drawable {
    static final int PRIMARY=1, PAPER=2, TINT=3, TAB=4, NAV=5, POWER=6, MARK=7;
    final int style;
    final Design d;
    private final Paint ink=new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Path path=new Path();
    private int alpha=255;
    private boolean disabled;
    private static final DashPathEffect DASH=new DashPathEffect(new float[]{4,3},0);
    private Shader wash;

    InkPaper(Design design,int kind){
        d=design;style=kind;
        ink.setStrokeJoin(Paint.Join.ROUND);ink.setStrokeCap(Paint.Cap.ROUND);
    }
    @Override public boolean isStateful(){
        return style==PRIMARY||style==PAPER||style==TINT||style==POWER;
    }
    @Override protected boolean onStateChange(int[] states){
        boolean next=true;
        for(int state:states)if(state==android.R.attr.state_enabled){next=false;break;}
        if(next==disabled)return false;
        disabled=next;invalidateSelf();return true;
    }
    public void setAlpha(int value){alpha=value;invalidateSelf();}
    public void setColorFilter(ColorFilter value){ink.setColorFilter(value);invalidateSelf();}
    public int getOpacity(){return PixelFormat.TRANSLUCENT;}
    @Override protected void onBoundsChange(Rect r){
        if(style==PRIMARY||style==POWER){
            wash=new LinearGradient(0,0,r.width()*.21f/d.density,Math.max(1,r.height())/d.density,
                style==POWER?d.tone("Power"):d.solid,d.solidEnd,Shader.TileMode.CLAMP);
        }
    }
    private void brush(int color,float width){
        ink.setColor(color);ink.setAlpha((color>>>24)*alpha/255);
        ink.setStyle(width>0?Paint.Style.STROKE:Paint.Style.FILL);ink.setStrokeWidth(width);
    }
    private void stroke(Canvas c,int color,float width,float x,float y,float a,float b,float u,float v){
        brush(color,width);path.rewind();path.moveTo(x,y);path.quadTo(a,b,u,v);c.drawPath(path,ink);
    }
    @Override public void draw(Canvas c){
        Rect b=getBounds();float w=b.width()/d.density,h=b.height()/d.density;
        if(w<8||h<8)return;
        int save=c.save();
        c.translate(b.left,b.top);c.scale(d.density,d.density);
        if(style==POWER)power(c,Math.min(w,h));
        else if(style==MARK){
            stroke(c,0x3921bfaa,6,3,h-5,w*.47f,h-7,w-2,h-6);
            stroke(c,0x7221bfaa,1.5f,w*.2f,h-2,w*.6f,h-3,w-4,h-2);
        }else panel(c,w,h);
        c.restoreToCount(save);
    }
    private void power(Canvas c,float s){
        float r=s*.5f;
        brush(d.card,0);c.drawCircle(r,r,s*.448f,ink);
        if(disabled){
            brush(d.muted,0);c.drawCircle(r,r,s*.39f,ink);
            brush(d.muted,1.2f);ink.setPathEffect(DASH);c.drawCircle(r,r,s*.449f,ink);ink.setPathEffect(null);
            return;
        }
        brush(d.color(0x61bdaf,0x72dcd0),1.2f);c.drawCircle(r,r,s*.449f,ink);
        brush(d.solid,0);ink.setShader(wash);c.drawCircle(r,r,s*.39f,ink);ink.setShader(null);
        brush(d.color(0x15736e,0x8ce6da),1.4f);c.drawCircle(r,r,s*.39f,ink);
        stroke(c,0xe0ffffff,s*.026f,s*.22f,s*.32f,s*.28f,s*.21f,s*.39f,s*.19f);
        brush(0xe0ffffff,0);c.drawCircle(s*.445f,s*.175f,s*.014f,ink);
        stroke(c,d.pink,s*.035f,s*.775f,s*.18f,s*.8f,s*.145f,s*.832f,s*.105f);
        stroke(c,d.pink,s*.036f,s*.846f,s*.25f,s*.91f,s*.223f,s*.948f,s*.216f);
        stroke(c,d.solid,s*.032f,s*.145f,s*.74f,s*.1f,s*.78f,s*.074f,s*.784f);
    }
    private void panel(Canvas c,float w,float h){
        boolean primary=style==PRIMARY,tab=style==TAB,nav=style==NAV;
        float r=Math.min(Math.min(h*.38f,w*.24f),nav?15:tab?9:12);
        float l=1.25f,t=1.4f,x=w-1.3f,y=h-(primary?3:1.65f);
        path.rewind();path.moveTo(l+r,t+.45f);
        path.cubicTo(w*.37f,t-.65f,w*.73f,t+.6f,x-r,t);
        path.quadTo(x+.4f,t-.3f,x,t+r);path.lineTo(x-.27f,y-r);
        path.quadTo(x+.1f,y+.8f,x-r,y-.15f);
        path.cubicTo(w*.62f,y-.7f,w*.34f,y+1,l+r,y);
        path.quadTo(l-.5f,y+.4f,l,y-r);path.lineTo(l+.2f,t+r-.5f);
        path.quadTo(l-.4f,t+.4f,l+r,t+.45f);path.close();
        if(disabled&&!nav&&!tab){
            brush(primary?d.muted:d.well,0);c.drawPath(path,ink);
            brush(d.muted,1.2f);ink.setPathEffect(DASH);c.drawPath(path,ink);ink.setPathEffect(null);
            return;
        }
        int edge=primary?d.solidEnd:nav||tab?d.color(0x64c9ba,0x439f92):d.edge;
        if(primary){
            brush(edge,0);c.translate(0,1.85f);c.drawPath(path,ink);c.translate(0,-1.85f);
        }
        brush(primary?d.solid:style==TINT||nav?d.mint:d.card,0);
        ink.setShader(wash);c.drawPath(path,ink);ink.setShader(null);
        brush(edge,primary?1.55f:1.1f);c.drawPath(path,ink);
        if(primary&&w>55&&h>29){
            stroke(c,0xe0ffffff,1.75f,6.2f,12.2f,7.6f,5.9f,14.5f,6);
            brush(0xeeffffff,0);c.drawCircle(18.6f,5.9f,1,ink);
            stroke(c,0x99ffffff,1.35f,x-13,y-4,x-6,y-4,x-5,y-10);
        }
        if(tab){
            float m=Math.min(w*.22f,18);
            stroke(c,0xb022c0ad,1.8f,w*.5f-m,y-3.1f,w*.49f,y-4.9f,w*.5f+m,y-3.5f);
        }
    }
}
