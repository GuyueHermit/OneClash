using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

// The three faces share a single silhouette. The coordinates in the 1254-unit
// drawing keep the eyes 284 units apart with their centers at the same height.
// Only stroke weight and the smallest highlights vary at notification sizes.
internal static class SmallMark
{
    internal static Bitmap Draw(string state,int size)
    {
        int pixels=size<=28?512:1254;
        var bitmap=new Bitmap(pixels,pixels,PixelFormat.Format32bppArgb);
        using var g=Graphics.FromImage(bitmap);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.ScaleTransform(pixels/1254f,pixels/1254f);
        bool idle=state=="Idle", waiting=state=="Linking", small=size<=28;
        string ink=idle?"#202D49":waiting?"#293042":"#023940";
        string hair=idle?"#94A6CD":waiting?"#FFBE56":"#32D1C7";
        string trim=idle?"#D57289":"#F94D87";
        const string paper="#FFF5E9", pink="#FF758F";
        float edge=small?42:28;
        static SolidBrush Paint(string hex)=>new(ColorTranslator.FromHtml(hex));
        static Pen Line(string hex,float weight)=>new(ColorTranslator.FromHtml(hex),weight){
            StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        void Fill(GraphicsPath path,string color,float width=0)
        {
            using var brush=Paint(color);
            g.FillPath(brush,path);
            if(width>0){using var stroke=Line(ink,width);g.DrawPath(stroke,path);}
            path.Dispose();
        }
        void Oval(float x,float y,float w,float h,string color)
        {
            using var brush=Paint(color);
            g.FillEllipse(brush,x-w/2,y-h/2,w,h);
        }
        void Pair(Action draw)
        {
            draw();
            var saved=g.Save();
            g.TranslateTransform(1254,0);g.ScaleTransform(-1,1);
            draw();g.Restore(saved);
        }

        // Paired curls, rectangular clips and the two ear cups.
        Pair(()=>{
            var curl=new GraphicsPath();
            curl.AddBezier(255,344,100,348,27,542,38,742);
            curl.AddBezier(38,742,48,983,161,1170,341,1152);
            curl.AddBezier(341,1152,402,1147,425,1081,392,1046);
            curl.AddBezier(392,1046,387,1041,378,1042,375,1050);
            curl.AddBezier(375,1050,351,1094,275,1085,275,971);
            curl.AddBezier(275,971,275,806,393,667,386,488);
            curl.CloseFigure();Fill(curl,hair,edge);
            var clip=new GraphicsPath();
            clip.AddBezier(253,245,260,230,273,223,292,228);
            clip.AddLine(292,228,373,249);
            clip.AddBezier(373,249,395,255,403,276,392,303);
            clip.AddLine(392,303,251,612);
            clip.AddLine(251,612,153,531);
            clip.AddBezier(153,531,141,519,141,504,149,487);
            clip.CloseFigure();Fill(clip,ink);
            var stripe=new GraphicsPath();
            stripe.AddPolygon([new Point(297,261),new Point(350,274),new Point(231,550),new Point(186,518)]);
            Fill(stripe,trim);
            var ear=new GraphicsPath();
            ear.AddBezier(258,661,217,685,217,871,264,915);
            ear.AddBezier(264,915,288,939,384,934,424,914);
            ear.AddLine(424,914,436,691);
            ear.CloseFigure();Fill(ear,ink);
            var accent=new GraphicsPath();
            accent.AddBezier(270,733,266,813,276,883,297,890);
            accent.AddLine(297,890,358,891);
            accent.AddLine(358,891,327,741);
            accent.CloseFigure();Fill(accent,trim);
        });

        var face=new GraphicsPath();
        face.AddBezier(344,781,344,625,433,417,627,417);
        face.AddBezier(627,417,821,417,910,625,910,781);
        face.AddBezier(910,781,910,949,787,1048,627,1048);
        face.AddBezier(627,1048,467,1048,344,949,344,781);
        face.CloseFigure();Fill(face,paper,edge+5);

        // Keep the hair and top curl in one continuous hand-inked contour.
        var fringe=new GraphicsPath();
        fringe.AddBezier(504,284,393,230,487,94,614,90);
        fringe.AddBezier(614,90,677,87,708,112,711,135);
        fringe.AddBezier(711,135,714,147,706,152,695,151);
        fringe.AddBezier(695,151,591,139,546,222,599,261);
        fringe.AddBezier(599,261,855,240,1006,456,1014,668);
        fringe.AddBezier(1014,668,1017,755,1004,818,958,803);
        fringe.AddBezier(958,803,875,773,761,661,711,526);
        fringe.AddBezier(711,526,686,594,673,680,683,751);
        fringe.AddBezier(683,751,685,772,677,777,662,775);
        fringe.AddBezier(662,775,599,763,515,649,504,508);
        fringe.AddBezier(504,508,421,609,362,739,373,809);
        fringe.AddBezier(373,809,377,829,369,835,349,830);
        fringe.AddBezier(349,830,254,804,218,755,228,638);
        fringe.AddBezier(228,638,255,456,365,325,504,284);
        fringe.CloseFigure();Fill(fringe,hair,edge);

        Pair(()=>{
            if(idle)
            {
                using var p=Line(ink,small?62:33);
                g.DrawBezier(p,430,779,444,842,530,842,540,779);
            }
            else if(waiting)
            {
                using var p=Line(ink,small?55:34);
                g.DrawLines(p,new Point[]{new(443,735),new(533,782),new(443,831)});
            }
            else Oval(485,783,small?127:105,small?173:150,ink);
            Oval(443,883,small?86:79,small?48:43,pink);
        });
        if(idle)
        {
            using var mouth=Line(ink,small?36:18);
            g.DrawBezier(mouth,589,902,604,927,650,927,665,902);
        }
        else if(waiting)
        {
            Oval(627,912,small?91:69,small?97:76,pink);
        }
        else
        {
            if(size>16)
            {
                int dot=small?50:35;
                Oval(493,744,dot,dot,"#FFFFFF");
                Oval(777,744,dot,dot,"#FFFFFF");
            }
            var smile=new GraphicsPath();
            smile.AddBezier(568,886,566,877,571,873,581,873);
            smile.AddLine(581,873,673,873);
            smile.AddBezier(673,873,683,873,688,877,686,886);
            smile.AddBezier(686,886,672,977,582,977,568,886);
            smile.CloseFigure();Fill(smile,pink);
        }
        using var boom=Line(ink,small?44:25);
        g.DrawBezier(boom,341,849,343,918,401,947,491,939);
        Oval(500,937,86,small?60:55,ink);
        return bitmap;
    }
}
