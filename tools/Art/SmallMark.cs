using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

// Idle, linking and online share a single silhouette. Keep
// the 400-unit artboard registered to the first head on the design sheet.
internal static class SmallMark
{
    // Compact cubic paths, drawn at large scale before rasterizing each ICO frame.
    sealed class Shape(float x,float y)
    {
        readonly GraphicsPath path=new();
        public Shape C(float ax,float ay,float bx,float by,float endX,float endY)
        {
            path.AddBezier(x,y,ax,ay,bx,by,endX,endY);
            x=endX;y=endY;
            return this;
        }
        public Shape L(float endX,float endY)
        {
            path.AddLine(x,y,endX,endY);
            x=endX;y=endY;
            return this;
        }
        public GraphicsPath Close()
        {
            path.CloseFigure();
            return path;
        }
    }

    internal static Bitmap Draw(string state,int size)
    {
        const string ink="#0C2A41",cream="#FFEFDE",rose="#FF5685";
        string hair=state switch{
            "Idle"=>"#ABB1EC", "Linking"=>"#FFCE48", "OneClash"=>"#50E7D1",
            _=>throw new ArgumentOutOfRangeException(nameof(state))
        };
        string shadow=state switch{"Idle"=>"#777FC7","Linking"=>"#EF9347",_=>"#10B4B7"};
        string chalk=state switch{"Idle"=>"#CDD1F5","Linking"=>"#FFE490",_=>"#92F7E3"};
        bool small=size<=32,tiny=size<=20,bright=state=="OneClash";
        // Align the eyes to pixel centers so a glance is still legible at 16 DIP.
        float pixel=400f/size;
        float Snap(float pos,float origin)=>(MathF.Floor((pos-origin)/pixel)+.5f)*pixel+origin;
        float eyeX=Snap(239,93.5f),eyeY=Snap(285,22.75f);
        if(bright&&small)
        {
            // With open eyes, snapping x independently can add an entire
            // pixel between the pupils. Keep their separation proportional.
            eyeX=tiny?Snap(239,93.5f):240;
            eyeY=tiny?Snap(275,22.75f):284;
        }
        int pixels=small?800:1254;
        var bitmap=new Bitmap(pixels,pixels,PixelFormat.Format32bppArgb);
        using var g=Graphics.FromImage(bitmap);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.PixelOffsetMode=PixelOffsetMode.Half;
        g.ScaleTransform(pixels/400f,pixels/400f);
        g.TranslateTransform(-93.5f,-22.75f);
        float edge=tiny?15:small?12:9.1f;
        static SolidBrush Paint(string color)=>new(ColorTranslator.FromHtml(color));
        static Pen Line(string color,float width)=>new(ColorTranslator.FromHtml(color),width){
            StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        void Fill(Shape shape,string color,float width=0)
        {
            using var path=shape.Close();
            using var brush=Paint(color);
            g.FillPath(brush,path);
            if(width>0){using var pen=Line(ink,width);g.DrawPath(pen,path);}
        }
        void Dot(float x,float y,float w,float h,string color)
        {
            using var brush=Paint(color);
            g.FillEllipse(brush,x-w/2,y-h/2,w,h);
        }
        void Pair(Action draw)
        {
            draw();
            var saved=g.Save();
            g.TranslateTransform(587,0);g.ScaleTransform(-1,1);
            draw();g.Restore(saved);
        }

        // Return both rounded tails behind the cheeks with a single curve.
        // Keep the space beneath the chin open even on a 16 px taskbar.
        Pair(()=>{
            Fill(new Shape(192,130)
                .C(146,147,115.8f,198,115.8f,267.5f)
                .C(115.8f,335,146,405.5f,195,405.8f)
                .C(214,406,230,392,229.5f,374)
                .C(229,359,229,348,241,334)
                .L(245,168),hair,edge);
            if(!small)
            {
                // Two tapered strokes follow the outside and return of the tail.
                Fill(new Shape(132,308).C(148,358,193,387,221,366)
                    .C(227,413,153,428,132,308),shadow);
                Fill(new Shape(137,269).C(129,231,148,201,166,190)
                    .C(148,211,143,233,137,269),chalk);
                using var pencil=Line(shadow,5.4f);
                g.DrawBezier(pencil,160,239,149,270,156,324,180,347);
            }
            else if(bright)
                Fill(new Shape(132,306).C(147,350,193,386,220,367)
                    .C(221,417,151,419,132,306),shadow);
            Fill(new Shape(177,280)
                .C(174,295,180,316,188,325)
                .C(194,333,208,327,224,323)
                .L(225,286).C(204,292,186,289,177,280),rose,edge);
        });
        Fill(new Shape(157.5f,179)
            .C(163,163,181,128,189,114.5f)
            .C(190,112,192,112,195,113)
            .L(221,123).C(224,124,224,126,222,130)
            .L(184,201).C(177,197,166,189,159.5f,184)
            .C(157,182,157,181,157.5f,179),rose,edge);
        Fill(new Shape(366,128)
            .C(364,124,366,123,369,122)
            .L(395,113.2f).C(399,112,400,113,402,116)
            .C(410,130,424,158,429,173)
            .C(430,176,429,178,427,180)
            .L(407,200).L(378,149),rose,edge);

        // The face gains about half a pixel at small sizes.
        var faceTransform=g.Save();
        if(small)
        {
            g.TranslateTransform(293.5f,286);
            g.ScaleTransform(tiny?1.11f:1.05f,1.035f);
            g.TranslateTransform(-293.5f,-286);
        }
        Fill(new Shape(231,205)
            .C(203,218,184,263,199,286)
            .C(204,293,199,317,219,333)
            .C(237,348,263,356.6f,293.5f,356.6f)
            .C(326,356.6f,354,347,373,330)
            .C(392,312,391,284,388,248)
            .L(339,192),cream,edge);
        g.Restore(faceTransform);
        var bangs=new Shape(197,289)
            .C(176,286,173,268,173,247)
            .C(173,224,178,206,188,191)
            .C(213,147,228,126,267.5f,117)
            .C(234,85,267,39.8f,311,39.8f)
            .C(329,39.8f,344,46,344,57.5f)
            .C(344,65,338,68.4f,330.3f,68.7f)
            .C(301,69.3f,287,93.6f,300,114)
            .C(346,117,375,136,397,180)
            .C(415,216,419,265,411.5f,286.5f);
        if(small)bangs.C(396,238,346,254,308,220);
        else bangs.C(394,250,354,273,309.5f,235);
        if(small&&bright&&!tiny)
            bangs.C(315,237,319,252,318,267)
                .C(306,262,295,251,285,247)
                .C(262,244,237,234,222,211);
        else if(small)
            bangs.C(314,230,317,242,316,253)
                .C(303,248,291,241,283,236)
                .C(256,234,236,227,222,208);
        else
            bangs.C(317,249,321.5f,268,318.5f,283.4f)
                .C(309,279,293,267,283,259.5f)
                .C(256,258,234,244,222,219.5f);
        bangs.C(196,240,190,264,197,289);
        Fill(bangs,hair,edge);

        // Ink tapers to a point where the locks meet. Suppress hairline
        // details at notification sizes instead of averaging them into gray.
        if(!small)
        {
            Fill(new Shape(207,196).C(217,146,263,116,314,127)
                .C(259,129,230,150,207,196),chalk);
            Fill(new Shape(292,62).C(276,65,263,83,269,103)
                .C(270,84,279,72,292,62),chalk);
            Fill(new Shape(306,180).C(340,223,391,219,407,258)
                .C(385,229,333,241,306,180),shadow);
            Fill(new Shape(226,214).C(237,240,268,248,299,254)
                .C(268,224,257,216,255,199)
                .C(264,226,239,230,226,214),shadow);
            // A few short parallel strokes soften the large areas of flat
            // colour. They never enter the 16 to 32 px status marks.
            using(var hatch=Line(chalk,4.4f))
            {
                g.DrawBezier(hatch,324,151,335,154,348,164,353,171);
                g.DrawLine(hatch,337,166,345,173);
                g.DrawLine(hatch,257,169,250,180);
                g.DrawLine(hatch,267,165,259,179);
                g.DrawLine(hatch,275,166,271,172);
            }
            Fill(new Shape(242,150).C(221,166,207,195,221,227)
                .L(227,221).C(216,195,224,168,242,150),ink);
            Fill(new Shape(220,180).C(195,187,177,205,172,227)
                .L(179,226).C(184,207,201,196,220,180),ink);
            Fill(new Shape(247,191).C(247,219,261,247,283,264)
                .L(292,261).C(270,240,254,218,247,191),ink);
            Fill(new Shape(293,211).C(297,223,306,235,313,252)
                .L(319,237).C(308,229,299,220,293,211),ink);
            Fill(new Shape(299,171).C(311,202,347,228,382,236)
                .C(399,240,410,247,412,266).L(416,253)
                .C(411,238,396,233,382,230)
                .C(347,221,317,197,299,171),ink);
        }

        else if(bright)
        {
            // Two locks, not a straight fringe, frame the eyes even at 16 px.
            Fill(new Shape(246,182).C(243,214,260,246,286,259)
                .L(295,254).C(270,235,253,211,246,182),ink);
            Fill(new Shape(302,164).C(312,199,354,232,404,239)
                .L(402,231).C(353,220,321,195,302,164),shadow);
            using var stroke=Line(chalk,9);
            g.DrawBezier(stroke,234,155,250,136,281,129,312,132);
        }

        // The left headset microphone is fixed while the expression changes.
        using(var boom=Line(ink,small?11:7))
            g.DrawBezier(boom,203,316,205,333,217,338,232,339);
        Dot(232.5f,338.8f,small?30:25,small?23:20,ink);
        if(!small)Dot(232,338,15,10,rose);
        foreach(int x in new[]{224,346})
        {
            if(bright&&tiny)Dot(x+10,314,31,14,rose);
            else if(small)Dot(x+10,320,tiny?27:24,tiny?13:11,rose);
            else
            {
                using var blush=Line(rose,3.7f);
                int y=state=="Idle"?321:323;
                for(int i=0;i<3;i++)g.DrawLine(blush,x+i*8,y,x+i*8+4.5f,y-6);
            }
        }

        if(state=="Idle")
        {
            Pair(()=>{
                using var eyelid=Line(ink,tiny?20:small?15:11);
                if(small)
                {
                    g.DrawBezier(eyelid,eyeX-20,eyeY-8,eyeX-10,eyeY+8,eyeX+11,eyeY+8,eyeX+20,eyeY-6);
                    return;
                }
                g.DrawBezier(eyelid,216,284.8f,226,295.4f,251,299,261,287.5f);
                using var lash=Line(ink,4.5f);
                g.DrawLine(lash,220,289,214,295.5f);
                g.DrawLine(lash,229,294,224,300.5f);
                g.DrawLine(lash,239,296,238,302.5f);
            });
            Dot(294,329,small?35:27,small?31:24.5f,ink);
            Dot(294,329,small?22:18.5f,small?18:15.5f,"#FF9BA7");
        }
        else if(state=="Linking")
        {
            // Round-ended, inward-facing chevrons, widened at tray sizes.
            Pair(()=>{
                using var stroke=Line(ink,tiny?18:small?14:11.1f);
                float outside=small?eyeX-17:226,inside=small?eyeX+17:254;
                float middle=small?eyeY:290f,spread=tiny?20:17;
                g.DrawLines(stroke,new PointF[]{
                    new(outside,small?middle-spread:275f),new(inside,middle),
                    new(outside,small?middle+spread:305f)
                });
            });
            // The corners dip below the centre of the wave to suggest effort.
            // Simplify the wave where the whole mouth spans just 3 to 6 pixels.
            using var mouth=Line(ink,tiny?14:small?10:6.3f);
            if(tiny)
                g.DrawBezier(mouth,262,335,274,316,314,316,326,335);
            else if(small)
            {
                g.DrawBeziers(mouth,new PointF[]{
                    new(262,335),new(269,317),new(276,315),new(284,324),
                    new(290,332),new(298,332),new(304,324),
                    new(312,315),new(319,317),new(326,335)
                });
            }
            else
            {
                g.DrawBeziers(mouth,new PointF[]{
                    new(265,333),new(268,327),new(270,322),new(274,322),
                    new(278,322),new(280,330.5f),new(284,330.5f),
                    new(288,330.5f),new(290,322),new(294,322),
                    new(298,322),new(300,330.5f),new(304,330.5f),
                    new(308,330.5f),new(310,322),new(314,322),
                    new(318,322),new(320,327),new(323,333)
                });
            }
        }
        else
        {
            if(!small)
            {
                Pair(()=>{
                    // Taper the lashes clear of the headset.
                    Fill(new Shape(212,292)
                        .C(206,287,207,270,214,265)
                        .C(231,248,256,253,260,277)
                        .C(239,252,215,268,212,292),ink);
                    Fill(new Shape(216,267).C(209,267,208,264,206,262)
                        .C(204,267,209,274,212,275).L(216,267),ink);
                    Fill(new Shape(210,276).C(205,277,203,274,202,273)
                        .C(203,279,205,282,210,282),ink);
                });
            }
            foreach(float x in small?new[]{eyeX,587-eyeX}:new[]{241.5f,349.5f})
            {
                if(small)
                {
                    float side=x<293.5f?-1:1;
                    if(tiny)
                    {
                        // Reserve one whole unblended ink dot for each pupil.
                        Dot(x,eyeY,1.85f*pixel,2.45f*pixel,ink);
                        Dot(x,eyeY+pixel*.79f,1.2f*pixel,.64f*pixel,"#35DED4");
                        Dot(x-pixel*.27f,eyeY-pixel*.68f,pixel*.62f,pixel*.62f,"#FFFFFF");
                        continue;
                    }
                    Dot(x,eyeY-14,49,51,cream);
                    Dot(x,eyeY,45,54,ink);
                    Fill(new Shape(x,eyeY-25)
                        .C(x+side*11,eyeY-28,x+side*26,eyeY-16,x+side*32,eyeY-23)
                        .C(x+side*30,eyeY-9,x+side*25,eyeY-7,x+side*13,eyeY-5),ink);
                    Dot(x,eyeY+13,28,15,"#16DDD0");
                    Dot(x-5,eyeY-11,16,16,"#FFFFFF");
                }
                else
                {
                    Dot(x,286,40,50.5f,ink);
                    Fill(new Shape(x-14,293)
                        .C(x-11,291,x-9,290,x-7,290)
                        .C(x-4,298,x+4,300,x+7,288)
                        .C(x+11,288,x+13,291,x+14,294)
                        .C(x+12,309,x-11,312,x-14,293),"#18ECDB");
                    Dot(x-3,278.3f,14.3f,15.3f,"#FFFFFF");
                    Dot(x+9.6f,294,4.3f,4.3f,"#A8FFF3");
                }
            }
            if(tiny)
            {
                float y=Snap(317,22.75f)+pixel*.12f;
                Fill(new Shape(293.5f-pixel*1.17f,y-pixel*.56f)
                    .L(293.5f+pixel*1.17f,y-pixel*.61f)
                    .C(310,y+pixel*1.22f,277,y+pixel*1.22f,293.5f-pixel*1.17f,y-pixel*.56f),"#F46260",6);
            }
            else if(small)
            {
                Fill(new Shape(271,312).C(280,310,305,310,317,311)
                    .C(316,349,279,351,271,312),"#FF756F",6.3f);
            }
            else
            {
                Fill(new Shape(275.5f,315).C(284,312,307,310,313,313)
                    .C(316,334,290,350,275.5f,315),"#F88783",5);
                Fill(new Shape(286,324).C(291,321,301,320,308,322)
                    .C(303,333,293,336,286,324),"#FFB7A2");
            }
        }
        return bitmap;
    }
}
