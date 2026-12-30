package app.oneclash;

// Decide from the window after insets. Each wider navigation style must
// retain every column that had already fitted just below its breakpoint.
final class LayoutPlan {
    final int margin,rail,body,columns;
    final boolean split;
    private static int count(int available,int min){return Math.max(1,Math.min(3,(available+12)/(min+12)));}
    LayoutPlan(int width,int labelWidth,float scale){
        int min=Math.max(296,Math.round(296+Math.max(0,scale-1)*142));
        int narrow=width<360?12:16;
        int side=0,gap=narrow;
        if(width>=720){
            int required=count(719-32,min);
            int proposed=Math.max(72,Math.min(96,labelWidth+12));
            if(count(width-proposed-32,min)>=required)side=proposed;
        }
        if(width>=960&&labelWidth<=94){
            int required=count(959-side-32,min);
            if(count(width-192-48,min)>=required){side=192;gap=24;}
        }
        rail=side;margin=gap;body=width-rail-2*margin;
        columns=count(body,min);
        split=columns>=2;
    }
}
