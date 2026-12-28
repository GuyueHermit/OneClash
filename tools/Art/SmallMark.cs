using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

// One pixel on the smallest tray icon is two design units. These independent
// pen paths give the eyes and cheeks more room than the detailed desktop art.
internal static class SmallMark
{
    internal static Bitmap Draw(string state,int size)
    {
        var bitmap=new Bitmap(256,256,PixelFormat.Format32bppArgb);
        using var g=Graphics.FromImage(bitmap);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.ScaleTransform(8,8);
        bool idle=state=="Idle", waiting=state=="Linking", tiny=size<=20;
        string ink="#102644",paper="#FFF8E8",coral="#FF7665";
        string hair=idle?"#93A4DD":waiting?"#FFBD49":"#00C8BC";
        string light=idle?"#D5D7FF":waiting?"#FFF4A3":"#A7FFDA";
        const string gold="#FFE17E";
        static SolidBrush Paint(string hex)=>new(ColorTranslator.FromHtml(hex));
        static Pen Line(string hex,float weight)=>new(ColorTranslator.FromHtml(hex),weight){
            StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        void Shape(GraphicsPath path,string color,float outline=1.1f)
        {
            using var fill=Paint(color);
            g.FillPath(fill,path);
            if(outline>0){using var pen=Line(ink,outline);g.DrawPath(pen,path);}
            path.Dispose();
        }
        void Oval(float x,float y,float w,float h,string color)
        {
            using var fill=Paint(color);
            g.FillEllipse(fill,x-w/2,y-h/2,w,h);
        }
        void Stroke(string color,float w,params PointF[] points)
        {
            using var p=Line(color,w);
            g.DrawLines(p,points);
        }
        void Arc(string color,float w,PointF a,PointF b,PointF c,PointF d)
        {
            using var p=Line(color,w);
            g.DrawBezier(p,a,b,c,d);
        }
        void Sides(Action<bool> draw)
        {
            draw(false);
            var save=g.Save();
            g.TranslateTransform(32,0);g.ScaleTransform(-1,1);
            draw(true);g.Restore(save);
        }
        Sides(_=>{
            var tail=new GraphicsPath();
            tail.AddBezier(8,6,3,-1,-6,31,12,30);
            tail.AddBezier(12,30,4,25,5,17,10,11);
            tail.CloseFigure();
            Shape(tail,hair);
            if(!tiny)Arc(light,1,new(3,13),new(3,12),new(4,10),new(4.5f,9));
            Arc(ink,2.2f,new(11,2),new(13,1),new(15,2),new(16,5));
        });
        var face=new GraphicsPath();
        face.AddEllipse(5.35f,6,21.3f,22);
        Shape(face,paper,1.4f);
        var fringe=new GraphicsPath();
        fringe.AddBezier(5,20,2,8,9,4,16,4);
        fringe.AddBezier(16,4,26,3,27.8f,11,27,19.5f);
        fringe.AddLine(27,19.5f,24.8f,14);
        fringe.AddBezier(24.8f,14,22,14,19.5f,11,18,10);
        fringe.AddLine(18,10,18,16);
        fringe.AddBezier(18,16,15,15,13.7f,12,13,10);
        fringe.AddBezier(13,10,10,14,9,14,8,14);
        fringe.CloseFigure();
        Shape(fringe,hair,1.1f);
        Sides(_=>{
            Stroke(ink,3.9f,new(7.1f,9.4f),new(9.4f,4));
            Stroke(coral,1.8f,new(7.1f,9.4f),new(9.4f,4));
        });
        if(!tiny)
        {
            Arc(light,1.15f,new(11.7f,8),new(12.5f,7),new(13.7f,6.8f),new(14.2f,6.7f));
            Sides(_=>Stroke(coral,1.2f,new(8.3f,21.4f),new(9.5f,21.1f)));
        }
        if(idle)
        {
            Oval(22.2f,10,4.9f,4.9f,ink);
            Oval(22.2f,10,3.6f,3.6f,gold);
            Oval(21.1f,9.1f,3.3f,3.3f,hair);
            Sides(_=>Arc(ink,tiny?2.1f:1.65f,new(9.1f,17.6f),new(10.2f,19.9f),new(12.2f,19.9f),new(13.3f,17.7f)));
            Arc(ink,1.2f,new(14.7f,22.2f),new(15.5f,23),new(16.3f,23),new(17.2f,22.2f));
        }
        else if(waiting)
        {
            Stroke("#E54423",1.75f,new(22,7.5f),new(20.6f,10.1f),new(23.4f,9.8f),new(21.6f,12.4f));
            Sides(_=>Stroke(ink,1.85f,new(9.7f,16.4f),new(13,18.3f),new(9.7f,20.3f)));
            Oval(16,22.6f,2.5f,2.5f,ink);
        }
        else
        {
            var star=new GraphicsPath();
            star.AddPolygon(new PointF[]{new(22,7.1f),new(23,8.8f),new(25,9),new(23.4f,10.5f),new(23.7f,12.4f),
                new(22,11.5f),new(20.3f,12.4f),new(20.6f,10.5f),new(19,9),new(21,8.8f)});
            Shape(star,gold,.65f);
            Sides(_=>{
                Oval(11.7f,18.25f,3.3f,5.5f,ink);
                if(!tiny)Oval(12,17,1.35f,1.55f,"#FFFFFF");
            });
            var mouth=new GraphicsPath();
            mouth.AddBezier(13.9f,21.3f,14.3f,25.4f,17.8f,25.4f,18.1f,21.3f);
            mouth.CloseFigure();Shape(mouth,coral,.85f);
        }
        Arc(ink,1.4f,new(5.8f,20),new(6,23),new(8.7f,24.4f),new(10.4f,24.2f));
        Oval(10.7f,24.2f,3.4f,2.1f,ink);
        return bitmap;
    }
}
