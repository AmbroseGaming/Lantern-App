namespace Lantern;

internal enum Side{Left,Right,Top,Bottom}

// Which monitor of the remote PC comes next, and where its picture is in Lantern's window.
internal static class MonitorMap
{
    // Sunshine switches with F1 to F12.
    internal const int Keys=12;
    internal static bool Fits(DesktopScreens? all)=>all is {Screens.Length:<=32}&&all.Current>=-1&&all.Current<all.Screens.Length&&
        all.Screens.All(s=>s is {Name.Length:<=64,W:>0 and <=DesktopWire.MaxSide,H:>0 and <=DesktopWire.MaxSide,X:>-1000000 and <1000000,Y:>-1000000 and <1000000,Number:>=0 and <100,Key:>=-1 and <100});
    // Left to right as they stand on the desk. Monitors above each other go from top to bottom.
    internal static DesktopScreen[] Row(DesktopScreen[] all)=>[..all.OrderBy(s=>s.X*2+s.W).ThenBy(s=>s.Y)];
    // Where the mouse comes out when it leaves a monitor. At is the place along that edge, from 0 to 1.
    internal static (DesktopScreen Screen,double X,double Y)? Next(DesktopScreen[] all,DesktopScreen from,Side side,double at)
    {
        bool across=side is Side.Left or Side.Right;
        double along=across?from.Y+at*from.H:from.X+at*from.W;
        DesktopScreen? best=null;double least=double.MaxValue;
        foreach(var s in all)
        {
            bool touches=side switch{Side.Left=>s.X+s.W==from.X,Side.Right=>s.X==from.X+from.W,Side.Top=>s.Y+s.H==from.Y,_=>s.Y==from.Y+from.H};
            int start=across?s.Y:s.X,size=across?s.H:s.W,own=across?from.Y:from.X,length=across?from.H:from.W;
            if(!touches||s==from||start>=own+length||start+size<=own)continue; // Only at a corner does not count.
            // Where the monitors do not line up, the mouse slides to the nearest place that exists.
            double gap=along<start?start-along:along>start+size?along-start-size:0;
            if(gap<least){least=gap;best=s;}
        }
        if(best==null)return null;
        double place=Math.Clamp((along-(across?best.Y:best.X))/(across?best.H:best.W),0,1);
        return side switch{Side.Left=>(best,1,place),Side.Right=>(best,0,place),Side.Top=>(best,place,1),_=>(best,place,0)};
    }
    static Rectangle Inside(Rectangle room,int w,int h)
    {
        if(room.Width<=0||room.Height<=0||w<=0||h<=0)return room;
        double scale=Math.Min((double)room.Width/w,(double)room.Height/h);
        int x=Math.Max(1,(int)Math.Round(w*scale)),y=Math.Max(1,(int)Math.Round(h*scale));
        return new(room.X+(room.Width-x)/2,room.Y+(room.Height-y)/2,x,y);
    }
    // Moonlight fits the stream into its window, and Sunshine fits the monitor into the stream. Both add black bars.
    internal static Rectangle Picture(Rectangle window,Size stream,DesktopScreen screen)=>Inside(Inside(window,stream.Width,stream.Height),screen.W,screen.H);
    // The local place for a point on that monitor, a little away from the edge that the mouse came through.
    internal static Point Entry(Rectangle picture,double x,double y)
    {
        int gap=Math.Min(8,Math.Min(picture.Width,picture.Height)/4);
        return new(Math.Clamp(picture.X+(int)(x*picture.Width),picture.X+gap,picture.Right-1-gap),Math.Clamp(picture.Y+(int)(y*picture.Height),picture.Y+gap,picture.Bottom-1-gap));
    }

    internal static void Check()
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Several monitors: "+what);}
        // 1 3 2 from left to right, the middle one smaller, and one above it.
        DesktopScreen left=new("1",-2560,0,2560,1440,false,1,1),middle=new("3",0,0,1366,768,true,3,0),right=new("2",1366,0,2560,1440,false,2,2),above=new("4",0,-1080,1920,1080,false,4,3);
        DesktopScreen[] all=[middle,right,left],four=[..all,above];
        Require(string.Concat(Row(all).Select(s=>s.Number))=="132","left to right");
        Require(Next(all,middle,Side.Left,.5) is {Screen.Number:1,X:1} l&&Math.Abs(l.Y-384/1440.0)<.001,"to the left");
        Require(Next(all,middle,Side.Right,1) is {Screen.Number:2,X:0} r&&Math.Abs(r.Y-768/1440.0)<.001,"to the right");
        Require(Next(all,left,Side.Right,.9) is {Screen.Number:3,Y:1},"slides to a smaller monitor");
        Require(Next(all,left,Side.Left,.5)==null&&Next(all,middle,Side.Top,.5)==null,"stops at the outside");
        Require(Next(four,middle,Side.Top,.5) is {Screen.Number:4,Y:1},"above");
        Require(Next(four,above,Side.Bottom,0) is {Screen.Number:3,Y:0},"back down");
        Require(Next(four,left,Side.Top,.5)==null,"a corner is not an edge");
        var picture=Picture(new(100,50,1920,1034),new(1920,1080),middle);
        Require(Math.Abs(picture.Height-1034)<=1&&Math.Abs(picture.Width-1838)<=1&&Math.Abs(picture.X-141)<=1,"black bars");
        Require(Picture(new(0,0,1920,1080),new(1920,1080),new("p",0,0,1080,1920,false)) is {Width:608,Height:1080,X:656},"an upright monitor");
        Require(picture.Contains(Entry(picture,0,0))&&picture.Contains(Entry(picture,1,1)),"the mouse arrives inside");
        Require(Fits(new(all,0))&&Fits(new([],-1))&&!Fits(new(all,3))&&!Fits(new([left with{W=0}],0)),"refuses impossible lists");

        MonitorSwitch.Check(Require);
        Rectangle box=new(100,100,800,600);
        bool Desk(Point p)=>new Rectangle(0,0,1920,1080).Contains(p);
        var follow=new MouseFollow();
        (Side,double)? Go(int x,int y,bool held=false,bool front=true,long now=0)=>follow.Feed(box,new(x,y),held,front,now,Desk);
        Require(Go(500,400)==null&&Go(899,400)==null&&Go(960,400) is (Side.Right,var at)&&Math.Abs(at-.5)<.01,"leaves to the right");
        Require(Go(980,400)==null,"once only");
        Go(500,400);Require(Go(500,60)==null,"the bar above stays in reach");
        Go(500,400);Require(Go(500,60,true)==null,"a button pressed outside");
        Go(500,400);Go(500,390,true);Require(Go(500,60,true) is (Side.Top,_),"a drag goes up");
        Go(500,400);Go(90,400,false,false);Require(Go(80,400)==null,"another window is in front");
        Go(500,400);Require(Go(1100,705) is (Side.Right,_),"a corner takes the edge that was crossed first");
        // The picture ends where the local screen ends, so the mouse can only push against the edge.
        box=new(0,46,1920,1034);follow=new();
        Require(Go(1919,500)==null&&Go(1919,500,now:100)==null&&Go(1919,500,now:300) is (Side.Right,_),"pushes against the edge");
        Require(Go(1919,500,now:900)==null,"does not go on by itself");
        Go(1500,500,now:1000);Require(Go(1919,500,now:1010)==null&&Go(1500,500,now:1100)==null&&Go(1919,500,now:1300)==null,"a short touch is not enough");
    }
}

// One switch under way. A PC under load can take several seconds, and no news does not mean the wrong monitor.
// So the same key is pressed again, and another one only after a wrong monitor really appeared.
internal sealed class MonitorSwitch(DesktopScreen from,DesktopScreen to,int shift,long now)
{
    internal const int Patience=3000;
    string shown=from.Name;
    long since=now;
    bool again;
    internal string Name=>to.Name;
    // Shift is how far Sunshine's count is behind, when it cannot show one of the first monitors.
    internal int Key{get;private set;}=Math.Clamp(to.Key-shift,0,MonitorMap.Keys-1);
    internal int Shift=>to.Key-Key;
    internal bool Failed{get;private set;}
    // The key to press now, or null to wait.
    internal int? Feed(DesktopScreen? screen,long time)
    {
        if(screen!=null&&screen.Name!=shown){shown=screen.Name;since=time;}
        if(time-since<Patience)return null;
        int key=screen==null||shown==from.Name||shown==to.Name?Key:Key+to.Key-screen.Key;
        if(again||key is <0 or >=MonitorMap.Keys){Failed=true;return null;}
        again=true;since=time;
        return Key=key;
    }
    internal static void Check(Action<bool,string> require)
    {
        DesktopScreen two=new("2",-1920,0,1920,1080,false,2,1),one=new("1",0,0,1920,1080,true,1,0),three=new("3",1920,0,1920,1080,false,3,2);
        // A pretend Sunshine: it takes a while to switch, may miss keys, and counts from the first monitor that it can show.
        string? Try(DesktopScreen from,DesktopScreen to,int delay,int lost=0,int shift=0,int missing=0)
        {
            var going=new MonitorSwitch(from,to,shift,0);
            var row=new[]{one,two,three}.Skip(missing).ToArray();
            var coming=new Queue<(long At,DesktopScreen Screen)>();
            void Press(int key,long now){if(lost-->0)return;coming.Enqueue((now+delay,row[Math.Clamp(key,0,row.Length-1)]));}
            var shown=from;
            Press(going.Key,0);
            for(long now=0;now<20000;now+=15)
            {
                if(coming.TryPeek(out var next)&&next.At<=now)shown=coming.Dequeue().Screen;
                if(shown.Name==to.Name)return coming.All(c=>c.Screen==to)?null:"bounces away";
                if(going.Feed(shown,now) is {} key)Press(key,now);
                if(going.Failed)return "gave up on "+shown.Name;
            }
            return "never ends";
        }
        foreach(var from in new[]{one,two,three})foreach(var to in new[]{one,two,three})
        {
            if(from==to)continue;
            foreach(int delay in new[]{600,1600,2900,3100,5900})require(Try(from,to,delay)==null,$"{from.Number} to {to.Number} in {delay} ms");
            require(Try(from,to,700,1)==null,$"{from.Number} to {to.Number} when the first key is lost");
            if(from!=one&&to!=one)require(Try(from,to,700,0,1,1)==null,$"{from.Number} to {to.Number} when Sunshine leaves out the first one");
        }
        require(Try(one,two,700,9)=="gave up on 1","stays where it is when nothing answers");
        DesktopScreen four=new("4",3840,0,1920,1080,false,4,3);
        var wrong=new MonitorSwitch(one,three,0,0);
        require(wrong.Feed(four,1000)==null&&wrong.Feed(four,4100)==1&&wrong.Shift==1,"corrects a wrong monitor and remembers it");
    }
}

// Watches the local mouse and tells when it leaves the picture. A drag counts only when it began inside.
internal sealed class MouseFollow
{
    const int Push=220;
    bool was,down,drag,used;
    long pushing=-1;
    Point last;
    internal bool Dragging=>drag;
    internal void Reset(){was=false;pushing=-1;}
    // After Lantern has moved the mouse into the next picture.
    internal void Arrived(Point at){was=true;last=at;pushing=-1;used=false;}
    internal (Side Side,double At)? Feed(Rectangle box,Point mouse,bool held,bool front,long now,Func<Point,bool> onDesk)
    {
        bool inside=box.Contains(mouse);
        if(held&&!down)drag=inside&&front;
        if(!held)drag=false;
        down=held;
        if(!front||box.Width<2||box.Height<2||held&&!drag){Reset();return null;}
        if(inside)
        {
            was=true;last=mouse;
            Side? edge=mouse.X==box.X&&!onDesk(new(box.X-1,mouse.Y))?Side.Left:mouse.X==box.Right-1&&!onDesk(new(box.Right,mouse.Y))?Side.Right:
                mouse.Y==box.Bottom-1&&!onDesk(new(mouse.X,box.Bottom))?Side.Bottom:held&&mouse.Y==box.Y&&!onDesk(new(mouse.X,box.Y-1))?Side.Top:null;
            if(edge is not {} pushed){pushing=-1;used=false;return null;}
            if(pushing<0)pushing=now;
            if(used||now-pushing<Push)return null;
            used=true;
            return (pushed,Along(box,pushed,mouse.X,mouse.Y));
        }
        pushing=-1;
        if(!was)return null;
        // The edge that the way from the last place inside crossed first.
        double dx=mouse.X-last.X,dy=mouse.Y-last.Y,first=double.MaxValue;
        Side side=Side.Left;
        void Try(bool past,Side s,double t){if(past&&t<first){first=t;side=s;}}
        Try(mouse.X<box.X,Side.Left,(box.X-last.X)/dx);
        Try(mouse.X>=box.Right,Side.Right,(box.Right-1-last.X)/dx);
        Try(mouse.Y<box.Y,Side.Top,(box.Y-last.Y)/dy);
        Try(mouse.Y>=box.Bottom,Side.Bottom,(box.Bottom-1-last.Y)/dy);
        // While dragging, the mouse may slide along the outside to another edge.
        if(!held)was=false;
        // Lantern's own buttons are above the picture.
        if(side==Side.Top&&!held)return null;
        return held?(side,Along(box,side,mouse.X,mouse.Y)):(side,Along(box,side,last.X+dx*first,last.Y+dy*first));
    }
    static double Along(Rectangle box,Side side,double x,double y)=>Math.Clamp(side is Side.Left or Side.Right?(y-box.Y)/box.Height:(x-box.X)/box.Width,0,1);
}
