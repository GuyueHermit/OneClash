using System.Windows.Shapes;

namespace OneClash.UI;

internal static partial class Ui
{
    internal sealed record ActionDrawing(Geometry Outline,double Width,string? Art);
    internal static readonly Lazy<Dictionary<string,ActionDrawing>> Actions=new(()=>Sheet!.Value.Element("interface")!
        .Elements("action").ToDictionary(x=>(string)x.Attribute("name")!,x=>
        {
            var shape=Geometry.Parse((string)x.Attribute("d")!);
            shape.Freeze();
            return new ActionDrawing(shape,(double)x.Attribute("w")!,(string?)x.Attribute("art"));
        }));

    // A semantic colour (warning, transfer direction, reverse ink) needs the
    // same single-stroke version in both clients. Keep the 24-unit viewport
    // untouched even for the smallest chevrons and window controls.
    static readonly Dictionary<(string,Color,double,bool),DrawingGroup> Outlines=[];
    public static Viewbox Icon(string name,double size=18,string color="Sub",double weight=0,bool fill=false)
    {
        var icon=Actions.Value[name];
        if(name=="star"&&fill&&color!="OnSolid")return Sticker("starred",size);
        if(icon.Art!=null&&color is "Sub" or "Muted" or "Ink" or "Accent")return Sticker(icon.Art,size);
        var brush=B(color);
        var width=weight>0?weight:icon.Width;
        var key=(name,brush.Color,width,fill);
        if(!Outlines.TryGetValue(key,out var group))
        {
            group=new DrawingGroup();
            using(var drawing=group.Open())drawing.DrawGeometry(fill?brush:null,Nib(brush,width),icon.Outline);
            group.Freeze();Outlines[key]=group;
        }
        return DrawingBox(group,size);
    }
    public static Ellipse Dot(string color,double size=7)=>new(){Width=size,Height=size,Fill=B(color),VerticalAlignment=Vertical.Center};
}
