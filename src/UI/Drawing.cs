using static OneClash.UI.Ui;

namespace OneClash.UI;

// Retain the aspect ratio and transparency of the supplied watercolours.
internal sealed class Breeze : FrameworkElement
{
    public bool Mini { get; init; }
    public bool Compact { get; init; }
    public bool Illustration {get;init;}=true;
    public static double ArtWidth(double width,double height)=>Math.Min(width*.5,height*2.1);
    public double Radius { get; init; }=18;
    public Breeze()
    {
        IsHitTestVisible=false;
        RenderOptions.SetBitmapScalingMode(this,BitmapScalingMode.HighQuality);
    }
    protected override void OnRender(DrawingContext d)
    {
        double w=ActualWidth,h=ActualHeight;
        if(w<=2||h<=2)return;
        var clip=new RectangleGeometry(new Rect(.5,.5,w-1,h-1),Radius,Radius);
        d.PushClip(clip);
        var wash=Gradient(Dark?"#163A40":"#E3FAF6",Dark?"#203238":"#FBFCF9",8);
        wash.GradientStops.Insert(1,new(B(Dark?"#183338":"#F5FFFC").Color,.51));
        d.DrawRectangle(wash,null,new(0,0,w,h));
        var haze=new RadialGradientBrush{Center=new(1,1),GradientOrigin=new(1,1),RadiusX=.82,RadiusY=1.32};
        haze.GradientStops.Add(new(B(Dark?"#12565C":"#B2ECE6").Color,0));
        haze.GradientStops.Add(new(B(Dark?"#00245457":"#00E4FCF9").Color,1));
        d.DrawRectangle(haze,null,new(0,0,w,h));
        var wave=new Pen(Tint("White",Dark?.085:.68),Mini?.8:1);
        for(int i=0;i<10;i++)
        {
            d.DrawEllipse(null,wave,new(w*.74,h*.84),w*(.08+i*.082),h*(.127+i*.1));
        }
        if(!Mini&&(!Illustration||w<696)){d.Pop();return;}
        if(!Mini&&h>215&&w>=950)
        {
            d.PushTransform(new TranslateTransform(w-ArtWidth(w,h)-28,h*.14));
            d.PushTransform(new RotateTransform(-12));
            d.PushOpacity(.82);d.DrawDrawing(Stamp("note"));d.Pop();d.Pop();d.Pop();
            d.PushTransform(new TranslateTransform(w-ArtWidth(w,h)-45,h*.25));
            d.PushTransform(new ScaleTransform(.59,.59));d.DrawDrawing(Stamp("spark"));d.Pop();d.Pop();
        }
        var art=Bitmap(Mini?"mascot.png":Dark?"night.png":"morning.png");
        if(Mini)
        {
            double size=Compact?Math.Min(w*.31,h*.94):Math.Min(h*1.22,w*.47);
            d.PushOpacity(Dark?.83:1);
            d.DrawImage(art,new(w-size*.96,h*.07,size,size*art.PixelHeight/art.PixelWidth));d.Pop();
        }
        else
        {
            double reserve=ArtWidth(w,h);
            // Eye centre (55%, 38%), raised hand inside x=75%. Only the
            // outer locks may be clipped by the right half of a narrow card.
            double height=Math.Min(h*1.03,reserve*.69),width=height*art.PixelWidth/art.PixelHeight;
            double left=w-reserve*.46-width*.54,top=Math.Max(4,h-height);
            d.PushClip(new RectangleGeometry(new Rect(w-reserve,0,reserve,h)));
            var fade=new LinearGradientBrush(Colors.Transparent,Colors.White,0d);
            fade.GradientStops.Add(new(Colors.White,.18));
            d.PushOpacityMask(fade);
            d.DrawImage(art,new(left,top,width,height));d.Pop();d.Pop();
        }
        d.Pop();
        d.DrawGeometry(null,new Pen(B("Edge"),1),clip);
    }
}

internal sealed class TrafficPlot : FrameworkElement
{
    public required IReadOnlyList<Sample> History {get;init;}
    public int Seconds {get;init;}
    Point? _cursor;
    public TrafficPlot()
    {
        SnapsToDevicePixels=false; UseLayoutRounding=false;
        MouseMove+=(_,e)=>{_cursor=e.GetPosition(this); InvalidateVisual();};
        MouseLeave+=(_,_)=>{_cursor=null;InvalidateVisual();};
    }
    protected override void OnRender(DrawingContext d)
    {
        var now=History.Count==0?DateTimeOffset.Now:History[^1].When;
        var data=History.Where(s=>(now-s.When).TotalSeconds<=Seconds).ToArray();
        double peak=data.Length>0?data.Max(s=>Math.Max(s.Up,s.Down)):0;
        double max=peak<=1?1024:Math.Max(12,Math.Pow(2,Math.Ceiling(Math.Log2(peak*1.12))));
        double x0=2,x1=ActualWidth-3,y0=9,y1=ActualHeight-30;
        if(x1<=x0||y1<=y0)return;
        d.DrawRectangle(Brushes.Transparent,null,new(0,0,ActualWidth,ActualHeight));
        var line=new Pen(B("Edge"),1){DashStyle=new DashStyle([4,4],0)};
        FormattedText LabelText(string s,string color="Hint",double size=13)=>new(s,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,
            new Typeface(Ui.Font,FontStyles.Normal,FontWeights.Normal,FontStretches.Normal),size,B(color),VisualTreeHelper.GetDpi(this).PixelsPerDip);
        int divisions=y1-y0<90?2:3;
        for(int i=0;i<=divisions;i++)
        {
            double y=y1-(y1-y0)*i/divisions;
            d.DrawLine(line,new(x0,y),new(x1,y));
        }
        var past=LabelText(Seconds==60?"60 秒前":(Seconds/60)+" 分钟前","Muted",13);
        var nowLabel=LabelText("现在","Muted",13);
        d.DrawText(past,new(x0,y1+9));d.DrawText(nowLabel,new(x1-nowLabel.Width,y1+9));
        if(data.Length==0)return;
        double XP(Sample s)=>x1-(now-s.When).TotalSeconds/Seconds*(x1-x0);
        double YP(double speed)=>y1-(speed/max)*(y1-y0);
        void Series(Func<Sample,double> value,string shade)
        {
            if(data.Length<2||data.All(s=>value(s)<=0))return;
            Point[] pts=data.Select(s=>new Point(XP(s),YP(value(s)))).ToArray();
            var curve=new StreamGeometry();
            using(var g=curve.Open())
            {
                g.BeginFigure(new(pts[0].X,y1),true,false);
                g.LineTo(pts[0],false,false);
                for(int i=1;i<pts.Length;i++)
                {
                    double x=(pts[i-1].X+pts[i].X)/2;
                    g.BezierTo(new(x,pts[i-1].Y),new(x,pts[i].Y),pts[i],true,true);
                }
                g.LineTo(new(pts[^1].X,y1),false,false);
            }
            var fill=new LinearGradientBrush {StartPoint=new(0,0),EndPoint=new(0,1)};
            // Interpolate alpha for each series instead of applying opacity to its outline.
            var c=B(shade).Color;
            fill.GradientStops.Add(new(Color.FromArgb(44,c.R,c.G,c.B),0));
            fill.GradientStops.Add(new(Color.FromArgb(2,c.R,c.G,c.B),1));
            d.DrawGeometry(fill,new Pen(B(shade),2.3){LineJoin=PenLineJoin.Round,DashStyle=shade=="UpLine"?new DashStyle([3,2],0):DashStyles.Solid},curve);

        }
        Series(s=>s.Down,"DownLine");Series(s=>s.Up,"UpLine");
        if(_cursor is not {} cursor||cursor.X<x0||cursor.Y>y1+6)return;
        var hit=data.MinBy(s=>Math.Abs(XP(s)-cursor.X))!;
        if(Math.Abs(XP(hit)-cursor.X)>Math.Max(15,ActualWidth/Seconds*1.8))return;
        double pos=XP(hit);
        d.DrawLine(new Pen(B("Switch"),1),new(pos,y0),new(pos,y1));
        d.DrawEllipse(B("DownLine"),new Pen(B("Card"),1.4),new(pos,YP(hit.Down)),4,4);
        d.DrawEllipse(B("UpLine"),new Pen(B("Card"),1.4),new(pos,YP(hit.Up)),4,4);
        var text=LabelText($"{hit.When:HH:mm:ss}   ↓ {Size(hit.Down,true)}   ↑ {Size(hit.Up,true)}","ToastInk",12);
        double left=Math.Clamp(pos-text.Width/2-12,0,Math.Max(0,ActualWidth-text.Width-24));
        d.DrawRoundedRectangle(B("Toast"),null,new(left,0,text.Width+24,30),8,8);
        d.DrawText(text,new(left+12,6));
    }
}
