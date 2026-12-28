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
        ["list"]="M5,3H19V21H5Z M9,8H15 M9,12H15 M9,16H12",
        ["bars"]="M4,20V17 M9,20V13 M14,20V9 M19,20V4",
        ["exit"]="M10,4H4V20H10 M9,12H21 M16,7L21,12 16,17",
        ["repeat"]="M4,11A8,8 0 0 1 18,6L20,8 M20,3V8H15 M20,13A8,8 0 0 1 6,18L4,16 M4,21V16H9",
        ["overview"]="M4,3H9Q10,3 10,4V10Q10,11 9,11H4Q3,11 3,10V4Q3,3 4,3Z M15,3H20Q21,3 21,4V7Q21,8 20,8H15Q14,8 14,7V4Q14,3 15,3Z M4,15H9Q10,15 10,16V20Q10,21 9,21H4Q3,21 3,20V16Q3,15 4,15Z M15,12H20Q21,12 21,13V20Q21,21 20,21H15Q14,21 14,20V13Q14,12 15,12Z",
        ["nodes"]="M3,12A9,9 0 1 0 21,12A9,9 0 1 0 3,12 M3,12H21 M12,3C6.7,7 6.7,17 12,21C17.3,17 17.3,7 12,3Z",
        ["subscriptions"]="M5,3H19A2,2 0 0 1 21,5V8A2,2 0 0 1 19,10H5A2,2 0 0 1 3,8V5A2,2 0 0 1 5,3ZM6.7,6.5H7 M5,14H19A2,2 0 0 1 21,16V19A2,2 0 0 1 19,21H5A2,2 0 0 1 3,19V16A2,2 0 0 1 5,14ZM6.7,17.5H7",
        ["rules"]="M3,6L12,2 21,6 12,10.3 3,6Z M3,11.8L12,16 21,11.8 M3,17.6L12,21.8 21,17.6",
        ["connections"]="M2,12H6.5L10,3.5 14.5,20.5 18,12 22,12",
        ["logs"]="M6,3H15L20,8V19Q20,21 18,21H6Q4,21 4,19V5Q4,3 6,3Z M14,3V9H20 M8,12H16 M8,16H13",
        ["settings"]="M10 2.5H14L14.7 5.2 17.2 6.6 20 5.9 22 9.3 20 11V13L22 14.7 20 18.1 17.2 17.4 14.7 18.8 14 21.5H10L9.3 18.8 6.8 17.4 4 18.1 2 14.7 4 13V11L2 9.3 4 5.9 6.8 6.6 9.3 5.2Z M8.5,12A3.5,3.5 0 1 0 15.5,12A3.5,3.5 0 1 0 8.5,12",
        ["power"]="M12.2 2.4Q11.7 6.6 12 11.6 M6.1 5.6C.1 10.8 4.1 21.4 12.4 21.1C20.1 21 23.5 11.1 17.8 5.3",
        ["down"]="M12,3.5V20M5,13L12,20 19,13",
        ["up"]="M12,20V3.5M5,10.5L12,3.5 19,10.5",
        ["arrow"]="M3,12H20 M13,5L20,12 13,19",
        ["corner"]="M6,18L18,6 M7,6H18V17",
        ["chevron"]="M9,5L16,12 9,19",
        ["unfold"]="M6,9L12,15 18,9",
        ["back"]="M21,12H4 M11,5L4,12 11,19",
        ["check"]="M4,12L9.5,17.5 20,6.5",
        ["close"]="M5,5L19,19 M5,19L19,5",
        ["min"]="M4,12H20",
        ["max"]="M5,5H19V19H5Z",
        ["restore"]="M4,8H16V20H4Z M8,8V4H20V16H16",
        ["add"]="M12,4V20 M4,12H20",
        ["speed"]="M4.5,19A9.3,9.3 0 1 1 19.5,19 M6.5,19H17.5 M12,14L17.6,8.4 M10.5,14A1.5,1.5 0 1 0 13.5,14A1.5,1.5 0 1 0 10.5,14",
        ["spark"]="M12,2L14.8,9.2 22,12 14.8,14.8 12,22 9.2,14.8 2,12 9.2,9.2Z",
        ["star"]="M10.6 3Q11.9 .7 13.5 3.4L16 8.1L21 8.8Q23.1 9.2 21.2 11.6L17.8 15.1L18.6 19.7Q19.1 22.2 16.6 21L12.1 18.7L7.5 21Q5 22.4 5.5 19.2L6.1 14.8L2.6 11.5Q.3 9 3.3 8.7L8.3 8.1Z",
        ["refresh"]="M20,4V10H14 M20,10A8.5,8.5 0 0 0 4.9,7 M4,20V14H10 M4,14A8.5,8.5 0 0 0 19.1,17",
        ["search"]="M3,10.5A7.5,7.5 0 1 0 18,10.5A7.5,7.5 0 1 0 3,10.5 M16,16L21,21",
        ["copy"]="M9,8H19Q21,8 21,10V19Q21,21 19,21H10Q8,21 8,19V10Q8,8 10,8Z M15,5Q15,3 13,3H5Q3,3 3,5V13Q3,15 5,15",
        ["clipboard"]="M9,5H6Q4,5 4,7V19Q4,21 6,21H18Q20,21 20,19V7Q20,5 18,5H15 M9,3H15V7H9Z M8,12H16 M8,16H13",
        ["shield"]="M12,2L20,5V11C20,16 16,20 12,22C8,20 4,16 4,11V5Z M8.5,11.5L11,14 15.5,9.5",
        ["device"]="M4,4H20Q22,4 22,6V15Q22,17 20,17H4Q2,17 2,15V6Q2,4 4,4Z M12,17V21M8,21H16",
        ["route"]="M4,6A2.8,2.8 0 1 0 9.6,6A2.8,2.8 0 1 0 4,6M9.6,6H17A3,3 0 0 1 17,12H7A3,3 0 0 0 7,18H14.4 M14.4,18A2.8,2.8 0 1 0 20,18A2.8,2.8 0 1 0 14.4,18",
        ["network"]="M9,3H15V9H9Z M3,16H9V22H3Z M15,16H21V22H15Z M12,9V12H6V16 M12,12H18V16",
        ["link"]="M10,13A4.8,4.8 0 0 1 10,6L12,4A5,5 0 1 1 20,11L17,14 M14,11A4.8,4.8 0 0 1 14,18L12,20A5,5 0 1 1 4,13L7,10",
        ["bolt"]="M13,2L4,14H11L10,22 20,9H13Z",
        ["folder"]="M2,6Q2,4 4,4H9L12,7H20Q22,7 22,9V18Q22,20 20,20H4Q2,20 2,18Z M2,10H22",
        ["edit"]="M4,15L16,3Q17,2 18.5,3.5L20.5,5.5Q22,7 21,8L9,20 3,21Z M14,5L19,10",
        ["trash"]="M3,6H21 M5,6L6,20Q6,21 8,21H16Q18,21 18,20L19,6 M9,6V3H15V6 M10,10V17 M14,10V17",
        ["more"]="M3,12A1,1 0 1 0 5,12A1,1 0 1 0 3,12 M11,12A1,1 0 1 0 13,12A1,1 0 1 0 11,12 M19,12A1,1 0 1 0 21,12A1,1 0 1 0 19,12",
        ["moon"]="M20.5,14A9,9 0 1 1 10,3.5A7.3,7.3 0 0 0 20.5,14Z",
        ["sun"]="M7,12A5,5 0 1 0 17,12A5,5 0 1 0 7,12 M12,1V3M12,21V23M1,12H3M21,12H23 M4,4L5.5,5.5M18.5,18.5L20,20M4,20L5.5,18.5M18.5,5.5L20,4",
        ["sort"]="M7,3V21M3,7L7,3 11,7 M17,21V3M13,17L17,21 21,17",
        ["filter"]="M4,6H20M7,12H17M10,18H14",
        ["pause"]="M7,5V19M17,5V19",
        ["play"]="M6,4L20,12 6,20Z",
        ["stop"]="M5,5H19V19H5Z",
        ["timer"]="M3,12A9,9 0 1 0 21,12A9,9 0 1 0 3,12M12,7V12L16,14",
        ["info"]="M3,12A9,9 0 1 0 21,12A9,9 0 1 0 3,12 M12,11V16 M12,7.8V8",
        ["terminal"]="M3,6H21V20H3Z M7,10L10,13 7,16 M13,16H17",
        ["pin"]="M9,3H15L16,10 19,13V15H5V13L8,10Z M12,15V22",
        ["plane"]="M21,3L14,21 10.5,13.5 3,10Z M10.5,13.5L21,3",
        ["command"]="M8,8V5A2.6,2.6 0 1 0 5,8H19A2.6,2.6 0 1 0 16,5V19A2.6,2.6 0 1 0 19,16H5A2.6,2.6 0 1 0 8,19Z",
        ["lock"]="M6,10H18Q20,10 20,12V19Q20,21 18,21H6Q4,21 4,19V12Q4,10 6,10Z M7,10V7A5,5 0 0 1 17,7V10 M12,14V17",
        ["download"]="M12,3V15M7,10L12,15 17,10 M4,15V20H20V15",
        ["memory"]="M5,5H19V19H5Z M9,9H15V15H9Z M9,5V2M15,5V2M9,19V22M15,19V22M5,9H2M5,15H2M19,9H22M19,15H22"
    };
    static readonly Dictionary<string,Geometry> GlyphCache=[];
    public static Viewbox Icon(string name,double size=18,string color="Sub",double weight=1.8,bool fill=false)
    {
        string? stamp=name switch {
            "wave"=>"wave","house"=>"headset","nodes"=>"globe","link" or "subscriptions"=>"bow",
            "connections"=>"mic","list"=>"score","prompt" or "logs"=>"journal","adjust"=>"mixer",
            "refresh"=>"refresh","download"=>"download","copy"=>"copy","command"=>"keys",
            "device"=>"plug","folder"=>"folder","moon"=>"moon","sun"=>"sun","search"=>"lens",
            "shield"=>"shield","speed" when size>=16=>"gauge","star" when fill=>"starred",_=>null
        };
        if(stamp!=null)return Sticker(stamp,size);
        if(!GlyphCache.TryGetValue(name,out var geom))
        {
            geom=Geometry.Parse(Paths.GetValueOrDefault(name,Paths["info"]));geom.Freeze();GlyphCache[name]=geom;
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
