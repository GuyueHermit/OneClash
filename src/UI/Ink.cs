using System.Xml.Linq;
using static OneClash.UI.Ui;

namespace OneClash.UI;

internal static partial class Ui
{
    static readonly Dictionary<(string Name,bool Dark),DrawingGroup> Stamps=new();
    static readonly Lazy<XElement> Sheet=new(()=>
    {
        using var stream=typeof(Ui).Assembly.GetManifestResourceStream("OneClash.Sketches")!;
        return XElement.Load(stream);
    });
    internal static DrawingGroup Stamp(string name)
    {
        if(Stamps.TryGetValue((name,Dark),out var stored))return stored;
        var sheet=Sheet.Value;
        var inks=sheet.Elements("color").ToDictionary(c=>(string)c.Attribute("name")!,c=>B((string)c.Attribute(Dark?"night":"day")!));
        var icon=sheet.Elements("icon").Single(g=>(string?)g.Attribute("name")==name);
        var group=new DrawingGroup();
        using(var d=group.Open())
        {
            foreach(var p in icon.Elements("p"))
            {
                var stroke=inks[(string?)p.Attribute("s")??"ink"];
                var fill=p.Attribute("f") is {} tint?inks[tint.Value]:null;
                var pen=Nib(stroke,(double?)p.Attribute("w")??1.65);
                d.DrawGeometry(fill,pen,Geometry.Parse((string)p.Attribute("d")!));
            }
        }
        group.Freeze();return Stamps[(name,Dark)]=group;
    }
    internal static Pen Nib(Brush color,double width)=>new(color,width)
        {StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round,DashCap=PenLineCap.Round};
    internal static Viewbox Sticker(string name,double size=23)
    {
        return DrawingBox(Stamp(name),size);
    }
    static Viewbox DrawingBox(DrawingGroup image,double size)
    {
        var paper=new InkIcon(image){Width=24,Height=24};
        return new Viewbox {Width=size,Height=size,Child=paper,VerticalAlignment=Vertical.Center,
            IsHitTestVisible=false,UseLayoutRounding=false,SnapsToDevicePixels=false};
    }
    sealed class InkIcon(DrawingGroup image):FrameworkElement
    {
        protected override void OnRender(DrawingContext context)=>context.DrawDrawing(image);
    }
    internal static Grid Painted(UIElement child,string kind,Thickness? pad=null)
    {
        var grid=new Grid();
        grid.Children.Add(new BrushPlate(kind));
        grid.Children.Add(pad is { } inset?new Border{Padding=inset,Child=child}:child);
        return grid;
    }
    internal static FrameworkElement Heading(string label,string sticker)
        =>HStack(Sticker(sticker,21).M(right:8),T(label,16.6,"Ink",true));
}

// Small fixed offsets keep each corner round and hand-inked at any width.
// Shapes never resize the hit area or cover the keyboard focus indicator.
internal sealed class BrushPlate : FrameworkElement
{
    readonly string _kind;
    internal BrushPlate(string kind)
    {
        _kind=kind;IsHitTestVisible=false;UseLayoutRounding=false;SnapsToDevicePixels=false;
        IsEnabledChanged+=(_,_)=>InvalidateVisual();
    }
    protected override void OnRender(DrawingContext d)
    {
        double w=ActualWidth,h=ActualHeight;
        if(w<10||h<8)return;
        void Stroke(Brush brush,double width,Point a,Point b,Point c)
        {
            var g=new StreamGeometry();
            using(var p=g.Open()){p.BeginFigure(a,false,false);p.QuadraticBezierTo(b,c,true,true);}
            d.DrawGeometry(null,Nib(brush,width),g);
        }
        if(_kind=="marker")
        {
            Stroke(Tint("Track",Dark?.29:.22),6,new(2,h-4.5),new(w*.45,h-6.5),new(w-2,h-5));
            Stroke(Tint("Track",.4),1.5,new(w*.18,h-.9),new(w*.62,h-2.6),new(w-4,h-1.7));return;
        }
        if(_kind.StartsWith("power"))
        {
            bool on=_kind=="powerOn";
            var center=new Point(w*.5,h*.5);
            d.DrawEllipse(Tint("Power",on?.19:.1),null,center,w*.48,h*.48);
            d.DrawEllipse(B("Card"),Nib(Tint("Accent",.7),1.2),center,w*.45,h*.446);
            d.DrawEllipse(Gradient("Power","SolidEnd",71),Nib(B(Dark?"#8CE6DA":"#15736E"),1.6),center,w*.391,h*.387);
            Stroke(Tint("White",.85),w*.024,new(w*.22,h*.32),new(w*.28,h*.21),new(w*.39,h*.19));
            d.DrawEllipse(Tint("White",.85),null,new(w*.445,h*.175),w*.014,h*.014);
            Stroke(B("Up"),w*.034,new(w*.775,h*.18),new(w*.8,h*.145),new(w*.832,h*.105));
            Stroke(B("Up"),w*.036,new(w*.846,h*.25),new(w*.91,h*.223),new(w*.948,h*.216));
            Stroke(B("Down"),w*.03,new(w*.145,h*.74),new(w*.1,h*.78),new(w*.074,h*.784));
            return;
        }
        bool prime=_kind=="primary",nav=_kind=="nav",tab=_kind=="tab";
        double r=Math.Min(h*.38,nav?15:tab?9:12),l=1.25,t=1.4,x=w-1.3,y=h-(prime?3:1.65);
        var contour=new StreamGeometry();
        using(var p=contour.Open())
        {
            p.BeginFigure(new(l+r,t+.45),true,true);
            p.BezierTo(new(w*.37,t-.65),new(w*.73,t+.6),new(x-r,t),true,true);
            p.QuadraticBezierTo(new(x+.4,t-.3),new(x,t+r),true,true);
            p.LineTo(new(x-.27,y-r),true,true);
            p.QuadraticBezierTo(new(x+.1,y+.8),new(x-r,y-.15),true,true);
            p.BezierTo(new(w*.62,y-.7),new(w*.34,y+1),new(l+r,y),true,true);
            p.QuadraticBezierTo(new(l-.5,y+.4),new(l,y-r),true,true);
            p.LineTo(new(l+.2,t+r-.5),true,true);
            p.QuadraticBezierTo(new(l-.4,t+.4),new(l+r,t+.45),true,true);
        }
        if(!IsEnabled&&!nav&&!tab)
        {
            var stroke=new Pen(B("Muted"),1.2){DashStyle=DashStyles.Dash};
            d.DrawGeometry(B(prime?"Muted":"Well"),stroke,contour);return;
        }
        Brush fill=_kind switch {
            "primary"=>Gradient("Solid","SolidEnd",76),
            "danger"=>B("Rose"),"soft" or "nav"=>B("Selected"),_=>B("Card")
        };
        Brush edge=prime?B("SolidEnd"):_kind switch {
            "nav"=>Tint("Accent",.45),"tab"=>Tint("Track",.6),"danger"=>Tint("Bad",.48),_=>B("Border")
        };
        if(prime)
        {
            d.PushTransform(new TranslateTransform(0,1.85));d.DrawGeometry(edge,null,contour);d.Pop();
        }
        d.DrawGeometry(fill,Nib(edge,prime?1.55:1.15),contour);
        if(prime&&w>55&&h>29)
        {
            Stroke(Tint("White",.88),1.75,new(6.2,12.2),new(7.6,5.9),new(14.5,6));
            d.DrawEllipse(Tint("White",.94),null,new(18.6,5.9),1,1);
            Stroke(Tint("White",.55),1.35,new(x-13,y-4),new(x-6,y-4),new(x-5,y-10));
        }
        if(nav&&w>103)
        {
            d.PushTransform(new TranslateTransform(w-22,h*.5-7));
            d.PushTransform(new ScaleTransform(.57,.57));d.DrawDrawing(Stamp("spark"));d.Pop();d.Pop();
        }
        if(tab)
        {
            double m=Math.Min(w*.22,18);
            Stroke(Tint("Track",.65),1.8,new(w*.5-m,y-3.1),new(w*.49,y-4.9),new(w*.5+m,y-3.5));
        }
    }
}
