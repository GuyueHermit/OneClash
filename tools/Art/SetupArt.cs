using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

// The NSIS wizard rescales these at the monitor DPI. Use 2x the standard
// bitmap dimensions with solid pixels, keeping the logo optically centred.
internal static class SetupArt
{
    internal static void Write(string folder)
    {
        using var face=SmallMark.Draw("OneClash",512);
        using var banner=new Bitmap(328,628,PixelFormat.Format24bppRgb);
        using(var g=Graphics.FromImage(banner))
        {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            var bg=new Rectangle(0,0,banner.Width,banner.Height);
            using var wash=new LinearGradientBrush(bg,Color.FromArgb(222,246,250),Color.FromArgb(166,239,225),75);
            wash.InterpolationColors=new ColorBlend{
                Colors=[Color.FromArgb(221,244,248),Color.FromArgb(238,255,249),Color.FromArgb(172,239,227)],
                Positions=[0,.45f,1]
            };
            g.FillRectangle(wash,bg);
            using var line=new Pen(Color.FromArgb(164,255,255,255),2);
            for(int i=0;i<6;i++)g.DrawEllipse(line,-265-42*i,320-42*i,800+i*84,630+i*84);
            using var paper=new SolidBrush(Color.FromArgb(153,255,255,255));
            g.FillEllipse(paper,28,138,272,272);
            g.DrawImage(face,new Rectangle(48,158,232,232));
            void Star(int x,int y,int r,Color color)
            {
                using var sparkle=new SolidBrush(color);
                g.FillPolygon(sparkle,new Point[]{new(x,y-r),new(x+r/4,y-r/4),new(x+r,y),new(x+r/4,y+r/4),
                    new(x,y+r),new(x-r/4,y+r/4),new(x-r,y),new(x-r/4,y-r/4)});
            }
            var mint=Color.FromArgb(15,185,174);
            var pink=Color.FromArgb(255,134,161);
            Star(63,123,17,mint);Star(84,105,8,pink);Star(262,405,17,pink);
            Star(293,181,10,mint);Star(58,396,9,Color.White);
            using var label=new Font("Segoe UI",43,FontStyle.Bold,GraphicsUnit.Pixel);
            using var ink=new SolidBrush(Color.FromArgb(21,62,68));
            using var centre=new StringFormat{Alignment=StringAlignment.Center};
            g.DrawString("OneClash",label,ink,164,431,centre);
        }
        banner.Save(Path.Combine(folder,"panel.bmp"),ImageFormat.Bmp);
        using var header=new Bitmap(300,114,PixelFormat.Format24bppRgb);
        using(var g=Graphics.FromImage(header))
        {
            g.Clear(Color.White);
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            g.DrawImage(face,new Rectangle(184,8,98,98));
        }
        header.Save(Path.Combine(folder,"header.bmp"),ImageFormat.Bmp);
    }
}
