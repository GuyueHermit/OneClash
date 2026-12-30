using System.Windows.Shapes;
using ShapePath=System.Windows.Shapes.Path;

namespace OneClash.UI;

internal static partial class Ui
{
    static readonly Dictionary<string,string> Paths=new()
    {
        ["house"]="M2.5,10.5 L12,2.8 21.5,10.5V21H15V14H9V21H2.5Z",
        ["adjust"]="M2,7H6 M10,7H22 M2,17H14 M18,17H22 M6,5H10V9H6Z M14,15H18V19H14Z",
        ["prompt"]="M4,5L11,12 4,19 M12,19H21",
        ["bars"]="M4,20V17 M9,20V13 M14,20V9 M19,20V4",
        ["repeat"]="M4,11A8,8 0 0 1 18,6L20,8 M20,3V8H15 M20,13A8,8 0 0 1 6,18L4,16 M4,21V16H9",
        ["overview"]="M4,3H9Q10,3 10,4V10Q10,11 9,11H4Q3,11 3,10V4Q3,3 4,3Z M15,3H20Q21,3 21,4V7Q21,8 20,8H15Q14,8 14,7V4Q14,3 15,3Z M4,15H9Q10,15 10,16V20Q10,21 9,21H4Q3,21 3,20V16Q3,15 4,15Z M15,12H20Q21,12 21,13V20Q21,21 20,21H15Q14,21 14,20V13Q14,12 15,12Z",
        ["nodes"]="M3,12A9,9 0 1 0 21,12A9,9 0 1 0 3,12 M3,12H21 M12,3C6.7,7 6.7,17 12,21C17.3,17 17.3,7 12,3Z",
        ["subscriptions"]="M5,3H19A2,2 0 0 1 21,5V8A2,2 0 0 1 19,10H5A2,2 0 0 1 3,8V5A2,2 0 0 1 5,3ZM6.7,6.5H7 M5,14H19A2,2 0 0 1 21,16V19A2,2 0 0 1 19,21H5A2,2 0 0 1 3,19V16A2,2 0 0 1 5,14ZM6.7,17.5H7",
        ["rules"]="M3,6L12,2 21,6 12,10.3 3,6Z M3,11.8L12,16 21,11.8 M3,17.6L12,21.8 21,17.6",
        ["logs"]="M6,3H15L20,8V19Q20,21 18,21H6Q4,21 4,19V5Q4,3 6,3Z M14,3V9H20 M8,12H16 M8,16H13",
        ["settings"]="M10 2.5H14L14.7 5.2 17.2 6.6 20 5.9 22 9.3 20 11V13L22 14.7 20 18.1 17.2 17.4 14.7 18.8 14 21.5H10L9.3 18.8 6.8 17.4 4 18.1 2 14.7 4 13V11L2 9.3 4 5.9 6.8 6.6 9.3 5.2Z M8.5,12A3.5,3.5 0 1 0 15.5,12A3.5,3.5 0 1 0 8.5,12",


        ["arrow"]="M3,12H20 M13,5L20,12 13,19",
        ["corner"]="M6,18L18,6 M7,6H18V17",




        ["min"]="M4,12H20",
        ["max"]="M5,5H19V19H5Z",
        ["restore"]="M4,8H16V20H4Z M8,8V4H20V16H16",

        ["spark"]="M12,2L14.8,9.2 22,12 14.8,14.8 12,22 9.2,14.8 2,12 9.2,9.2Z",



        ["clipboard"]="M9,5H6Q4,5 4,7V19Q4,21 6,21H18Q20,21 20,19V7Q20,5 18,5H15 M9,3H15V7H9Z M8,12H16 M8,16H13",
        ["device"]="M4,4H20Q22,4 22,6V15Q22,17 20,17H4Q2,17 2,15V6Q2,4 4,4Z M12,17V21M8,21H16",
        ["route"]="M4,6A2.8,2.8 0 1 0 9.6,6A2.8,2.8 0 1 0 4,6M9.6,6H17A3,3 0 0 1 17,12H7A3,3 0 0 0 7,18H14.4 M14.4,18A2.8,2.8 0 1 0 20,18A2.8,2.8 0 1 0 14.4,18",

        ["bolt"]="M13,2L4,14H11L10,22 20,9H13Z",
        ["edit"]="M4,15L16,3Q17,2 18.5,3.5L20.5,5.5Q22,7 21,8L9,20 3,21Z M14,5L19,10",




        ["filter"]="M4,6H20M7,12H17M10,18H14",
        ["pause"]="M7,5V19M17,5V19",
        ["play"]="M6,4L20,12 6,20Z",
        ["timer"]="M3,12A9,9 0 1 0 21,12A9,9 0 1 0 3,12M12,7V12L16,14",

        ["pin"]="M9,3H15L16,10 19,13V15H5V13L8,10Z M12,15V22",
        ["plane"]="M21,3L14,21 10.5,13.5 3,10Z M10.5,13.5L21,3",
        ["command"]="M8,8V5A2.6,2.6 0 1 0 5,8H19A2.6,2.6 0 1 0 16,5V19A2.6,2.6 0 1 0 19,16H5A2.6,2.6 0 1 0 8,19Z",
        ["lock"]="M6,10H18Q20,10 20,12V19Q20,21 18,21H6Q4,21 4,19V12Q4,10 6,10Z M7,10V7A5,5 0 0 1 17,7V10 M12,14V17",
        ["memory"]="M5,5H19V19H5Z M9,9H15V15H9Z M9,5V2M15,5V2M9,19V22M15,19V22M5,9H2M5,15H2M19,9H22M19,15H22"
    };
    internal static readonly Lazy<Dictionary<string,string>> Actions=new(()=>Sheet!.Value.Element("interface")!
        .Elements("action").ToDictionary(x=>(string)x.Attribute("name")!,x=>(string)x.Attribute("d")!));
    static readonly Dictionary<string,Geometry> GlyphCache=[];
    public static Viewbox Icon(string name,double size=18,string color="Sub",double weight=1.7,bool fill=false)
    {
        if(!GlyphCache.TryGetValue(name,out var geom))
        {
            var data=Actions.Value.GetValueOrDefault(name)??Paths.GetValueOrDefault(name)??Actions.Value["info"];
            geom=Geometry.Parse(data);geom.Freeze();GlyphCache[name]=geom;
        }
        var pen=B(color);
        var path=new ShapePath{
            Data=geom,Stroke=pen,StrokeThickness=weight,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
            StrokeLineJoin=PenLineJoin.Round,Fill=fill?pen:null, Width=24,Height=24,SnapsToDevicePixels=false
        };
        var drawing=new Canvas{Width=24,Height=24,SnapsToDevicePixels=false};
        drawing.Children.Add(path);
        return new Viewbox { Width=size,Height=size,Child=drawing,VerticalAlignment=Vertical.Center, IsHitTestVisible=false,UseLayoutRounding=false };
    }
    public static Ellipse Dot(string color,double size=7)=>new(){Width=size,Height=size,Fill=B(color),VerticalAlignment=Vertical.Center};
}
