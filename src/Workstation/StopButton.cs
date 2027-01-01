using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Lantern;

// The round X for the person at this PC. It ends the remote control session and nothing else.
// It shows only while the mouse is at the top center of the monitor that is being controlled.
internal sealed class StopButton : Form
{
    [DllImport("kernel32.dll")] static extern uint WTSGetActiveConsoleSessionId();
    // Remote control always shows the console session. Someone signed in from elsewhere has the tray icon.
    internal static bool Fits(string kind)=>Sessions.OnScreen(kind)&&System.Diagnostics.Process.GetCurrentProcess().SessionId==(int)WTSGetActiveConsoleSessionId();
    readonly System.Windows.Forms.Timer watch=new(){Interval=60};
    readonly ToolTip tip=new(){ShowAlways=true};
    readonly Action stop;
    string? monitor;
    long left;
    bool hot;
    protected override bool ShowWithoutActivation=>true;
    protected override CreateParams CreateParams{get{var p=base.CreateParams;p.ExStyle|=0x08000088;return p;}} // No activation, no taskbar button, topmost
    internal StopButton(Action end)
    {
        stop=end;
        Text=AccessibleName="End remote control";
        FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;StartPosition=FormStartPosition.Manual;
        AutoScaleMode=AutoScaleMode.None;DoubleBuffered=true;Cursor=Cursors.Hand;
        BackColor=Color.FromArgb(176,44,70);
        tip.SetToolTip(this,"End remote control of this PC");
        _=Handle;
        watch.Tick+=(_,_)=>Look(Cursor.Position,Environment.TickCount64);
        watch.Start();
    }
    // Null is the primary monitor.
    internal void Follow(string? name)=>monitor=name;
    static int S(int v,int dpi)=>v*dpi/96;
    // The mouse has to touch the edge, so that work near the top of the screen does not call the button.
    internal static Rectangle Edge(Rectangle screen,int dpi)=>new(screen.X+screen.Width/2-S(130,dpi),screen.Y,S(260,dpi),S(3,dpi));
    // A little below the edge, so a click on the edge itself still reaches the program there.
    internal static Rectangle Place(Rectangle screen,int dpi)=>new(screen.X+(screen.Width-S(46,dpi))/2,screen.Y+S(10,dpi),S(46,dpi),S(46,dpi));
    // Room to move from the edge to the button.
    internal static Rectangle Near(Rectangle screen,int dpi)=>new(screen.X+screen.Width/2-S(130,dpi),screen.Y,S(260,dpi),S(80,dpi));
    static Rectangle Area(string? name)=>(Screen.AllScreens.FirstOrDefault(s=>s.DeviceName==name)??Screen.PrimaryScreen)?.Bounds??default;
    void Look(Point mouse,long now)
    {
        var screen=Area(monitor);
        if(screen.Width==0)return;
        if(Visible)
        {
            if(Place(screen,DeviceDpi)!=Bounds){Hide();return;} // The monitor changed
            if(Near(screen,DeviceDpi).Contains(mouse))left=now;
            else if(now-left>700)Hide();
            return;
        }
        if(!Edge(screen,DeviceDpi).Contains(mouse))return;
        var at=Place(screen,DeviceDpi);
        Bounds=at;
        using(var round=new GraphicsPath()){round.AddEllipse(0,0,at.Width,at.Height);Region=new Region(round);}
        left=now;hot=false;
        Show();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.Clear(hot?Color.FromArgb(226,62,92):BackColor);
        using var ring=new Pen(Color.White,S(2,DeviceDpi));
        int edge=S(2,DeviceDpi);
        g.DrawEllipse(ring,edge,edge,Width-2*edge-1,Height-2*edge-1);
        using var cross=new Pen(Color.White,S(4,DeviceDpi)){StartCap=LineCap.Round,EndCap=LineCap.Round};
        int a=S(16,DeviceDpi),b=Width-1-a;
        g.DrawLine(cross,a,a,b,b);g.DrawLine(cross,b,a,a,b);
    }
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hot=true;Invalidate();}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hot=false;Invalidate();}
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if(e.Button==MouseButtons.Left)stop();
    }
    protected override void WndProc(ref Message m)
    {
        if(m.Msg==0x21){m.Result=3;return;} // The program in front keeps the keyboard.
        base.WndProc(ref m);
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){watch.Dispose();tip.Dispose();}
        base.Dispose(disposing);
    }
    internal static void CheckUi()
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("End remote control: "+what);}
        // A second monitor to the left and above, at 150 %.
        foreach(var (screen,dpi) in new[]{(new Rectangle(0,0,1920,1080),96),(new Rectangle(-2560,-400,2560,1440),144),(new Rectangle(1920,200,1080,1920),96)})
        {
            var button=Place(screen,dpi);
            int middle=screen.X+screen.Width/2;
            Require(Edge(screen,dpi).Contains(middle,screen.Y)&&!Edge(screen,dpi).Contains(middle,screen.Y+S(12,dpi))&&!Edge(screen,dpi).Contains(screen.X+20,screen.Y),"only the top center calls it");
            Require(screen.Contains(button)&&Math.Abs(button.X+button.Width/2-middle)<=1&&Near(screen,dpi).Contains(button)&&!button.IntersectsWith(Edge(screen,dpi)),"its place");
        }
        int ended=0;
        using var form=new StopButton(()=>ended++){Opacity=0};
        form.watch.Stop();
        form.Follow(@"\\.\NO-SUCH-DISPLAY"); // A monitor that was unplugged leaves the primary one.
        var area=Screen.PrimaryScreen!.Bounds;
        Point top=new(area.X+area.Width/2,area.Y),away=new(area.X+5,area.Bottom-5);
        form.Look(away,0);
        Require(!form.Visible,"starts hidden");
        form.Look(top,1000);
        Require(form.Visible&&form.Bounds==Place(area,form.DeviceDpi),"shows at the top center");
        using(var shot=new Bitmap(form.Width,form.Height))
        {
            form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
            shot.Save("stop-button.local.png");
        }
        form.Look(new(form.Left+5,form.Top+5),5000);
        form.Look(away,5400);
        Require(form.Visible,"waits a moment");
        form.Look(away,5800);
        Require(!form.Visible&&ended==0,"goes away by itself");
        form.OnMouseClick(new(MouseButtons.Right,1,5,5,0));
        form.OnMouseClick(new(MouseButtons.Left,1,5,5,0));
        Require(ended==1,"a click ends the session");
    }
}
