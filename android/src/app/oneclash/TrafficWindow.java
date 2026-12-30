package app.oneclash;

import java.util.*;

/** Rates belong to actual monotonic timestamps, not scheduler ticks. */
final class TrafficWindow {
    static final long WINDOW=60000,GAP=2500;
    static final class Point {
        final long at,down,up;
        Point(long at,long down,long up){this.at=at;this.down=down;this.up=up;}
        float fraction(long now){return (WINDOW-(now-at))/(float)WINDOW;}
        boolean follows(Point previous){return previous!=null&&at>previous.at&&at-previous.at<=GAP;}
    }
    private final ArrayDeque<Point> values=new ArrayDeque<>();
    void clear(){values.clear();}
    private void trim(long now){
        while(!values.isEmpty()&&values.getFirst().at<now-WINDOW)values.removeFirst();
    }
    void append(long now,long down,long up){
        trim(now);
        if(!values.isEmpty()&&values.getLast().at>=now)return;
        values.addLast(new Point(now,down,up));
    }
    boolean recent(long now,long latest){
        trim(now);return !values.isEmpty()&&values.getLast().at==latest&&now-latest<=4500;
    }
    List<Point> visible(long now){
        trim(now);
        List<Point> result=new ArrayList<>(values.size());
        for(Point p:values)if(p.at<=now)result.add(p);
        return result;
    }
}
