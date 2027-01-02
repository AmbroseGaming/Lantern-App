using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Lantern;

// Lantern's private Moonlight. It uses portable mode from its own data folder, so a
// Moonlight that the user installed keeps its own settings, PCs and identity.
internal sealed partial class MoonlightClient : IDisposable
{
    static string Exe=>Path.Combine(AppContext.BaseDirectory,"moonlight","Moonlight.exe");
    internal static bool Available=>File.Exists(Exe);
    readonly string home;
    readonly ProcessJob job=new();
    string Settings=>Path.Combine(home,"Moonlight Game Streaming Project","Moonlight.ini");
    internal MoonlightClient(string folder)
    {
        home=folder;
        Directory.CreateDirectory(Path.GetDirectoryName(Settings)!);
        // Moonlight looks for this file in the folder it starts in. Without it, it would
        // use the shared per-user profile, so nothing starts before the file exists.
        File.WriteAllText(Path.Combine(home,"portable.dat"),"");
        // Lantern already knows the address. Do not look for other PCs.
        if(!File.Exists(Settings))File.WriteAllText(Settings,"[General]\nmdns=false\n");
        // Remote control must not show up as an activity on the owner's Discord.
        string saved=Read();
        if(!saved.Contains("richpresence=false"))
            File.WriteAllText(Settings,Regex.Replace(saved,@"^richpresence=.*\r?\n","",RegexOptions.Multiline).Replace("[General]","[General]\nrichpresence=false"));
        foreach(var old in Directory.GetFiles(home,"Moonlight-*.log").Order().SkipLast(5))
            try{File.Delete(old);}catch(IOException){}
    }
    string Read()
    {
        for(int i=0;;i++)
            try{return File.Exists(Settings)?File.ReadAllText(Settings):"";}
            catch(IOException)when(i<10){Thread.Sleep(50);}
    }
    [GeneratedRegex(@"^(certificate|\d+\\srvcert)=""?@ByteArray\((.*?)\)""?\r?$",RegexOptions.Multiline)] private static partial Regex Certs();
    IEnumerable<(string Key,string Print)> Prints()=>Certs().Matches(Read()).Select(m=>(m.Groups[1].Value,StreamStage.Fingerprint(m.Groups[2].Value.Replace(@"\n","\n"))));
    internal string Client=>Prints().FirstOrDefault(p=>p.Key=="certificate").Print??"";
    internal bool Knows(string cert)=>cert!=""&&Prints().Any(p=>p.Key!="certificate"&&p.Print==cert);
    // Ctrl+Alt+Shift+Z makes Moonlight ignore the keyboard while its window stays in front. It cannot be
    // turned off, and only the log tells. Returns true when that happened since the last call.
    string log="";
    long logAt;
    DateTime logFrom;
    internal bool LetGo()
    {
        const string sign="Detected mouse capture toggle combo";
        try
        {
            if(log=="")
            {
                log=Directory.GetFiles(home,"Moonlight-*.log").Where(f=>File.GetCreationTimeUtc(f)>=logFrom).OrderByDescending(File.GetCreationTimeUtc).FirstOrDefault()??"";
                logAt=0;
                if(log=="")return false;
            }
            using var file=new FileStream(log,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(file.Length<=logAt)return false;
            file.Position=logAt;
            var bytes=new byte[Math.Min(file.Length-logAt,1<<20)];
            int read=file.ReadAtLeast(bytes,bytes.Length,false),whole=Array.LastIndexOf(bytes,(byte)'\n',Math.Max(0,read-1))+1;
            if(whole==0){if(read==bytes.Length&&read==1<<20)logAt+=read;return false;}
            logAt+=whole;
            return Regex.Matches(System.Text.Encoding.UTF8.GetString(bytes,0,whole),sign).Count%2==1;
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return false;}
    }
    // Call before the picture's process starts, so an earlier log is never read.
    internal void NewLog(){log="";logFrom=DateTime.UtcNow.AddSeconds(-1);}
    internal Process Start(bool hidden,params string[] arguments)
    {
        // Hidden needs the shell, which passes the first window's state on to Moonlight.
        var info=new ProcessStartInfo(Exe){WorkingDirectory=home,UseShellExecute=true,WindowStyle=hidden?ProcessWindowStyle.Hidden:ProcessWindowStyle.Normal};
        foreach(var a in arguments)info.ArgumentList.Add(a);
        var p=Process.Start(info)??throw new InvalidOperationException("Moonlight did not start.");
        try{job.Add(p);}catch{p.Kill();throw;}
        return p;
    }
    internal static void End(Process? p,bool dispose=true)
    {
        try{if(p is {HasExited:false})p.Kill();}catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception){}
        if(dispose)p?.Dispose();
    }
    // Runs Lantern's side of the session. Show is null for the hidden check.
    internal Action<StageReply?>? Staged;
    internal Func<string,string>? Mistype; // For the test of a refused PIN
    // An older Workstation ends the session when it is asked about its monitors.
    internal Func<bool> CanSwitch=()=>false;
    internal Action<DesktopScreens>? Monitors;
    Stream? wire;
    readonly SemaphoreSlim sending=new(1,1);
    async Task Send(StreamGo message,CancellationToken ct)
    {
        await sending.WaitAsync(ct);
        try{await DiagWire.Write(wire!,message,ct);}finally{sending.Release();}
    }
    // The bar's requests about staged installers share the session with the streaming steps.
    internal async void Ask(StageAsk ask,CancellationToken ct)
    {
        if(wire==null)return;
        try{await Send(new(StreamStage.Staging,Stage:ask),ct);}
        catch(Exception ex)when(ex is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException){}
    }
    internal async Task Run(Stream stream,IPAddress address,Action<string> say,Func<string,Process>? show,Func<string,Task>? check,CancellationToken ct)
    {
        Process? pairing=null,viewer=null;
        Task? checking=null;
        wire=stream;
        try
        {
            string host="";
            int tries=0;
            var next=DiagWire.Read<StreamState>(stream,ct);
            while(true)
            {
                if(viewer!=null)
                {
                    await Task.WhenAny(next,viewer.WaitForExitAsync(ct));
                    ct.ThrowIfCancellationRequested();
                    if(!next.IsCompleted)
                    {
                        // The PC may be switching Windows sessions. Otherwise the user closed the window.
                        await Task.WhenAny(next,Task.Delay(1500,ct));
                        if(!next.IsCompleted){_=next.ContinueWith(t=>_=t.Exception,TaskScheduler.Default);return;}
                    }
                }
                if(checking!=null)
                {
                    await Task.WhenAny(next,checking);
                    if(checking.IsCompleted){_=next.ContinueWith(t=>_=t.Exception,TaskScheduler.Default);await checking;return;}
                }
                var state=await next;
                next=DiagWire.Read<StreamState>(stream,ct);
                switch(state.Stage)
                {
                    case StreamStage.None:throw new StreamUnavailableException(state.Note is {Length:<200} why?why:"");
                    case StreamStage.Wait:
                        End(viewer);viewer=null;
                        say("Starting remote control on the other PC. The first start can take about half a minute.");
                        break;
                    case StreamStage.Ready:
                        if(state.Port is <1024 or >65000||state.Cert is not {Length:64})throw new InvalidDataException();
                        host=$"{address}:{state.Port}";
                        if(Client!=""&&Client==state.Client&&Knows(state.Cert))
                        {
                            await Send(new(StreamStage.Go,Client:Client),ct);
                            break;
                        }
                        // Moonlight and Sunshine now and then disagree about a correct PIN. A new one settles it.
                        if(++tries>6)throw new InvalidDataException("The streaming certificates do not match. Nothing was opened.");
                        End(pairing);pairing=null;
                        say("Setting up remote control with this PC for the first time…");
                        pin=RandomNumberGenerator.GetInt32(10000).ToString("D4");
                        await Send(new(StreamStage.Pair,pin),ct);
                        break;
                    case StreamStage.Pairing:
                        if(pin==""||host=="")throw new InvalidDataException();
                        pairing=Start(true,"pair",host,"--pin",Mistype?.Invoke(pin)??pin);
                        pin="";
                        break;
                    case StreamStage.Confirm:
                        for(int i=0;i<70&&!Knows(state.Cert);i++)await Task.Delay(150,ct);
                        End(pairing);pairing=null;
                        await Send(new(StreamStage.Saved),ct);
                        break;
                    case StreamStage.Go:
                        say("Connected.");
                        if(CanSwitch())await Send(new(StreamStage.Monitors),ct);
                        if(check!=null){checking=check(host);break;}
                        viewer=show!(host);
                        break;
                    case StreamStage.Staged when Staged!=null:Staged(state.Staged);break;
                    case StreamStage.Monitors when CanSwitch():
                        if(!MonitorMap.Fits(state.Monitors))throw new InvalidDataException();
                        Monitors?.Invoke(state.Monitors!);
                        break;
                    default:throw new InvalidDataException();
                }
            }
        }
        finally{wire=null;End(pairing);End(viewer);}
    }
    string pin="";
    public void Dispose()=>job.Dispose();
}
internal sealed class StreamUnavailableException(string why) : Exception(why);

// The remote screen inside Lantern. Moonlight draws straight to its own window, so nothing
// is copied and no delay is added. Lantern removes that window's frame, owns it and keeps it
// under the bar below. It stays a real foreground window, because the library Moonlight uses
// only treats a foreground window as focused. Without that, keys stick and the Windows key is lost.
internal sealed class StreamWindow : Form
{
    delegate bool Each(nint window,nint data);
    [StructLayout(LayoutKind.Sequential)] struct Area{public int L,T,R,B;}
    [DllImport("user32.dll")] static extern bool EnumWindows(Each each,nint data);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window,out int pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassNameW(nint window,char[] text,int size);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint window,out Area area);
    [DllImport("user32.dll")] static extern nint GetWindowLongPtrW(nint window,int index);
    [DllImport("user32.dll")] static extern nint SetWindowLongPtrW(nint window,int index,nint value);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint window,nint after,int x,int y,int w,int h,uint flags);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern nint WindowFromPoint(Point at);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags,int x,int y,uint data,nuint extra);
    [DllImport("user32.dll")] static extern void keybd_event(byte key,byte scan,uint flags,nuint extra);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint window,uint message,nint w,nint l);
    [StructLayout(LayoutKind.Sequential)] struct GuiThread{public int Size,Flags;public nint Active,Focus,Capture,Menu,Move,Caret;public Area Box;}
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread,ref GuiThread info);
    [StructLayout(LayoutKind.Sequential)] struct CursorState{public int Size,Flags;public nint Cursor;public Point At;}
    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CursorState state);
    [StructLayout(LayoutKind.Sequential)] struct Press{public uint Type,Pad;public ushort Key,Scan;public uint Flags,Time;public nint Extra;public long Rest;}
    [DllImport("user32.dll",SetLastError=true)] static extern uint SendInput(uint count,Press[] keys,int size);
    [DllImport("user32.dll")] static extern uint MapVirtualKeyW(uint code,uint kind);
    const int Style=-16,ExStyle=-20,Owner_=-8;
    const uint NoZ=4,NoActivate=0x10,FrameChanged=0x20,Async=0x4000;
    readonly CancellationTokenSource session;
    readonly MoonlightClient moonlight;
    readonly Func<IPAddress> address;
    readonly string name;
    readonly Panel body=new(){Dock=DockStyle.Fill,BackColor=Shelf.Back};
    readonly Label info=new(){Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleCenter,ForeColor=Color.FromArgb(255,197,102),UseMnemonic=false,Font=new Font("Segoe UI",12)};
    readonly Label hint=new(){AutoSize=true,ForeColor=Shelf.Muted,Margin=new(10,14,3,3),UseMnemonic=false};
    readonly Button full,run,end;
    readonly KeyboardButton keys;
    readonly StagedMenu installers;
    readonly FlowLayoutPanel bar;
    readonly Button followButton;
    readonly ToolTip tips=new();
    readonly List<Button> numbers=[];
    readonly MouseFollow crossing=new();
    DesktopScreens? monitors;
    Size stream;
    // The switch under way. X and Y are where the mouse arrives, or null when a button was clicked.
    sealed record Going(MonitorSwitch Way,int Number,(double X,double Y)? Arrive);
    Going? going;
    int shift;
    bool asked,complained;
    bool follow=true;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Follow{get=>follow;set{follow=value;crossing.Reset();followButton.Text="Follow mouse: "+(value?"on":"off");}}
    internal Action<bool>? FollowChanged;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<bool> CanSwitch{set=>moonlight.CanSwitch=value;}
    internal Func<bool> CanStage=()=>false;
    readonly System.Windows.Forms.Timer watch=new(){Interval=30},typing=new(){Interval=100},mouse=new(){Interval=15};
    bool mine; // The user asked for their own keyboard. It lasts until they come back to the remote screen.
    int steady;
    long leaving;
    Process? viewer;
    nint picture;
    long since;
    string trouble="";
    FormWindowState before;
    internal bool Basic{get;private set;}
    internal bool Shown_=>picture!=0;
    internal StreamWindow(string pc,CancellationTokenSource c,string folder,Func<IPAddress> where)
    {
        session=c;address=where;moonlight=new(folder);name=pc;
        Text=$"Lantern  •  {pc}  •  Remote control";
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font=new Font("Segoe UI",10);
        BackColor=body.BackColor;ForeColor=Color.White;
        StartPosition=FormStartPosition.CenterScreen;KeyPreview=true;
        MinimumSize=new(720,420);
        var room=Screen.PrimaryScreen!.WorkingArea;
        ClientSize=new(Math.Min(1280,room.Width-80),Math.Min(766,room.Height-90));
        info.Text="Waiting for the Lantern service on "+pc+"…";
        body.Controls.Add(info);
        (var top,bar,var side)=RemoteBar.Make(this);
        full=RemoteBar.Button("Full screen",ToggleFull,Shelf.Full);
        run=RemoteBar.Button("",()=>{},Shelf.Box);
        installers=new(run,pc,ask=>moonlight.Ask(ask,session.Token),text=>hint.Text=text,()=>{if(!IsDisposed&&IsHandleCreated)BeginInvoke(FocusPicture);});
        moonlight.Staged=installers.Receive;
        followButton=RemoteBar.Button("",()=>{Follow=!follow;FollowChanged?.Invoke(follow);},Shelf.Mouse);
        bar.Controls.AddRange([followButton,run,keys=new(pc,SwitchKeyboard),hint]);
        end=Shelf.Danger(RemoteBar.Button("End session",session.Cancel,Shelf.Close));
        side.Controls.AddRange([Shelf.Quiet(RemoteBar.Button("Basic control",()=>{Basic=true;session.Cancel();})),full,end]);
        followButton.Visible=false;
        tips.SetToolTip(followButton,"When it is on, the picture goes to the next monitor as soon as the mouse leaves it on that side, also while you drag something.");
        Follow=true;
        moonlight.Monitors=Arranged;
        Controls.Add(body);Controls.Add(top);
        body.SizeChanged+=(_,_)=>Fit();
        Move+=(_,_)=>Fit();
        ResizeEnd+=(_,_)=>FocusPicture();
        watch.Tick+=(_,_)=>Watch();
        typing.Tick+=(_,_)=>Track();
        mouse.Tick+=(_,_)=>Cross();
        FormClosing+=(_,_)=>session.Cancel();
    }
    // The other PC's monitors changed, or it shows another one now.
    void Arranged(DesktopScreens all)
    {
        if(IsDisposed)return;
        bool same=monitors!=null&&monitors.Screens.SequenceEqual(all.Screens);
        monitors=all;
        if(!same)NumberButtons();
        var shown=all.Current<0?null:all.Screens[all.Current];
        foreach(var b in numbers)
        {
            bool on=((DesktopScreen)b.Tag!).Name==shown?.Name;
            b.BackColor=on?Shelf.Purple:Shelf.Lit;b.ForeColor=on?Shelf.Ink:Color.White;
        }
        if(shown==null)return;
        // Until someone switches, Sunshine shows the first one that it counts.
        if(!asked)shift=Math.Max(0,shown.Key);
        if(going==null){if(!same)crossing.Reset();return;}
        if(shown.Name==going.Way.Name)
        {
            shift=going.Way.Shift;
            if(complained){complained=false;hint.Text="";}
            var (arrive,drag)=(going.Arrive,crossing.Dragging);
            going=null;crossing.Reset();
            // The user may have gone to another window in the meantime.
            if(arrive is not {} to||GetForegroundWindow()!=picture)return;
            var at=MonitorMap.Entry(Box(shown),to.X,to.Y);
            Cursor.Position=at;
            crossing.Arrived(at);
        }
    }
    void NumberButtons()
    {
        bar.SuspendLayout();
        foreach(var b in numbers){bar.Controls.Remove(b);b.Dispose();}
        numbers.Clear();
        var row=MonitorMap.Row(monitors!.Screens);
        bool several=row.Length>1;
        if(several)foreach(var s in row)
        {
            var b=new SoftButton{Text=s.Number.ToString(),AccessibleName=$"Monitor {s.Number}",Tag=s,Width=38*DeviceDpi/96,Height=full.Height,TabStop=false,Margin=new(2,7,2,3),Enabled=s.Key is >=0 and <MonitorMap.Keys};
            b.Click+=(_,_)=>{ActiveControl=null;Go(s,null);};
            tips.SetToolTip(b,$"Show monitor {s.Number}{(s.Primary?", the main one":"")}. {s.W} × {s.H}");
            bar.Controls.Add(b);numbers.Add(b);
            bar.Controls.SetChildIndex(b,numbers.Count-1);
        }
        followButton.Visible=several;
        MinimumSize=new(several?1000:760,420);
        bar.ResumeLayout();
    }
    Rectangle Box(DesktopScreen s)=>MonitorMap.Picture(body.RectangleToScreen(body.ClientRectangle),stream,s);
    void Go(DesktopScreen to,(double X,double Y)? arrive)
    {
        if(picture==0||to.Key is <0 or >=MonitorMap.Keys)return;
        var from=monitors is {Current:>=0} all?all.Screens[all.Current]:to;
        if(monitors is {Current:>=0}&&from.Name==to.Name){FocusPicture();return;}
        asked=true;
        going=new(new(from,to,shift,Environment.TickCount64),to.Number,arrive);
        FocusPicture();
        SendSwitch(going.Way.Key);
    }
    // Sunshine changes the monitor only for Ctrl+Alt+Shift and a function key in the stream.
    async void SendSwitch(int key)
    {
        // Moonlight passes keys on only while its window is in front.
        for(int i=0;i<20&&GetForegroundWindow()!=picture&&!IsDisposed;i++)await Task.Delay(15);
        if(IsDisposed||picture==0||GetForegroundWindow()!=picture){going=null;return;}
        SendInputs(Combination(key,k=>GetAsyncKeyState(k)<0));
    }
    // Keys that the user holds stay as they are. F24 at the end reaches the PC and does nothing there. Without
    // it, Windows could take the lone Alt and Shift for its own shortcuts, such as the next keyboard layout.
    internal static (int Key,bool Down)[] Combination(int key,Func<int,bool> held)
    {
        int[] press=[..new[]{0xA2,0xA4,0xA0}.Where(k=>!held(k)&&!held(k+1))];
        return [..press.Select(k=>(k,true)),(0x70+key,true),(0x70+key,false),(0x87,true),(0x87,false),..press.Reverse().Select(k=>(k,false))];
    }
    static void SendInputs((int Key,bool Down)[] keys)=>SendInput((uint)keys.Length,[..keys.Select(k=>new Press{Type=1,Key=(ushort)k.Key,Scan=(ushort)MapVirtualKeyW((uint)k.Key,0),Flags=k.Down?0u:2})],Marshal.SizeOf<Press>());
    // Follows the mouse to the next monitor.
    void Cross()
    {
        long now=Environment.TickCount64;
        if(going is {} g)
        {
            if(g.Way.Feed(monitors is {Current:>=0} all?all.Screens[all.Current]:null,now) is {} key)SendSwitch(key);
            if(!g.Way.Failed)return;
            going=null;crossing.Reset();
            complained=true;
            hint.Text=$"{name} did not switch to monitor {g.Number}.";
            return;
        }
        if(!follow||picture==0||monitors is not {Current:>=0,Screens.Length:>1} m||WindowState==FormWindowState.Minimized){crossing.Reset();return;}
        var from=m.Screens[m.Current];
        bool held=GetAsyncKeyState(1)<0||GetAsyncKeyState(2)<0||GetAsyncKeyState(4)<0;
        if(crossing.Feed(Box(from),Cursor.Position,held,GetForegroundWindow()==picture,now,p=>Screen.AllScreens.Any(s=>s.Bounds.Contains(p))) is not {} edge)return;
        if(MonitorMap.Next(m.Screens,from,edge.Side,edge.At) is {} next)Go(next.Screen,(next.X,next.Y));
    }
    void ToggleFull()
    {
        bool enter=FormBorderStyle!=FormBorderStyle.None;
        // The bar stays visible in full screen, so there is always a way out with the mouse.
        if(enter){before=WindowState;WindowState=FormWindowState.Normal;FormBorderStyle=FormBorderStyle.None;WindowState=FormWindowState.Maximized;}
        else{WindowState=FormWindowState.Normal;FormBorderStyle=FormBorderStyle.Sizable;WindowState=before;}
        full.Text=enter?"Exit full screen":"Full screen";
        Fit();
        BeginInvoke(FocusPicture);
    }
    // The remote screen has the keyboard exactly while its window is in front. Lantern puts it there
    // when the session opens and whenever the user comes back, and the button shows what is true.
    void Track()
    {
        nint front=GetForegroundWindow();
        if(picture==0||!IsWindow(picture)){steady=0;ShowKeyboard(false);return;}
        if(front==picture)
        {
            steady=0;
            if(moonlight.LetGo()){Recapture();mine=true;leaving=Environment.TickCount64+1000;}
            if(Environment.TickCount64<leaving){SetForegroundWindow(Handle);return;}
            mine=false;
            ShowKeyboard(true);
            return;
        }
        leaving=0;
        if(front!=Handle)
        {
            // Another program or a Lantern dialog. Coming back starts with the remote keyboard again.
            steady=0;if(front!=0)mine=false;
            ShowKeyboard(false);
            return;
        }
        if(mine){ShowKeyboard(false);return;}
        // A click on the bar or the frame. Wait until it is over, or the button would lose the mouse.
        if(Occupied()){steady=0;return;}
        if(++steady>=2)FocusPicture();
        if(steady>=8)ShowKeyboard(false);
    }
    bool Occupied()
    {
        if(installers.Showing||GetAsyncKeyState(1)<0||GetAsyncKeyState(2)<0||GetAsyncKeyState(4)<0)return true;
        var info=new GuiThread{Size=Marshal.SizeOf<GuiThread>()};
        return GetGUIThreadInfo(GetWindowThreadProcessId(Handle,out _),ref info)&&(info.Flags&0x1E)!=0; // Moving, or a menu is open
    }
    void SwitchKeyboard()
    {
        ActiveControl=null; // The space bar must not press this button again.
        mine=!mine&&picture!=0;
        if(mine)ShowKeyboard(false);else FocusPicture();
    }
    void ShowKeyboard(bool remote)
    {
        if(!keys.Display(remote)||picture==0)return;
        hint.Text=remote?"Ctrl+Alt+Shift+Z or the keyboard button gives you your own keyboard.":"Click the remote screen to type there.";
    }
    // Moonlight listens again after a click on its picture, and does not pass that click on.
    // Only correct right after LetGo. At any other time it would click on the remote PC.
    void Recapture()
    {
        if(!GetWindowRect(picture,out var r))return;
        nint middle=(r.B-r.T)/2<<16|(r.R-r.L)/2;
        PostMessageW(picture,0x200,0,middle);
        PostMessageW(picture,0x201,1,middle);
        PostMessageW(picture,0x202,0,middle);
    }
    void FocusPicture(){if(!IsDisposed&&picture!=0&&WindowState!=FormWindowState.Minimized)SetForegroundWindow(picture);}
    void Fit()
    {
        if(picture==0||WindowState==FormWindowState.Minimized||!body.IsHandleCreated)return;
        var r=body.RectangleToScreen(body.ClientRectangle);
        // Asynchronous, so a busy Moonlight can never freeze Lantern.
        if(r.Width>0&&r.Height>0)SetWindowPos(picture,0,r.X,r.Y,r.Width,r.Height,NoZ|NoActivate|Async);
    }
    void Watch()
    {
        if(viewer is not {} p)return;
        if(picture!=0)
        {
            if(IsWindow(picture)){since=Environment.TickCount64;return;}
            picture=0;ShowKeyboard(false);hint.Text="";info.Text="The picture closed.";watch.Interval=30;
        }
        nint found=0;
        var kind=new char[64];
        try
        {
            EnumWindows((w,_)=>{
                GetWindowThreadProcessId(w,out int owner);
                if(owner!=p.Id)return true;
                string type=new(kind,0,GetClassNameW(w,kind,kind.Length));
                if(type=="SDL_app"){if(IsWindowVisible(w)){found=w;return false;}return true;}
                // Moonlight's own menu window has nothing to add. Keep it off the screen and the taskbar.
                if(type.StartsWith("Qt")&&IsWindowVisible(w)&&GetWindowRect(w,out var a)&&a.L>-20000)
                {
                    SetWindowLongPtrW(w,ExStyle,(GetWindowLongPtrW(w,ExStyle)|0x80)&~0x40000);
                    SetWindowPos(w,0,-30000,-30000,0,0,1|NoZ|NoActivate|Async);
                }
                return true;
            },0);
        }
        catch(InvalidOperationException){return;}
        if(found!=0){Adopt(found);return;}
        if(Environment.TickCount64-since<25000)return;
        trouble=$"{name} accepted the connection, but no picture arrived.\n\nThis can happen when that PC has no monitor connected. Try “Basic remote control” from its right-click menu.";
        MoonlightClient.End(p,false);
    }
    void Adopt(nint window)
    {
        picture=window;
        // Popup without a caption, border or taskbar button, owned by this window.
        SetWindowLongPtrW(window,Style,(GetWindowLongPtrW(window,Style)&~(nint)0x00CF0000)|unchecked((nint)0x80000000L));
        SetWindowLongPtrW(window,ExStyle,(GetWindowLongPtrW(window,ExStyle)|0x80)&~(nint)0x40000);
        SetWindowLongPtrW(window,Owner_,Handle);
        SetWindowPos(window,0,0,0,0,0,1|2|NoZ|NoActivate|FrameChanged|Async);
        Fit();
        watch.Interval=400;
        info.Text="";
        mine=false;
        if(Form.ActiveForm==this||GetForegroundWindow()==window)FocusPicture();
    }
    internal async Task Run(Stream stream,CancellationToken ct)
    {
        try
        {
            var talking=moonlight.Run(stream,address(),text=>info.Text=text=="Connected."?"Opening the remote screen…":text,Show,null,ct);
            installers.Connected(CanStage());
            await talking;
            if(trouble!="")throw new InvalidDataException(trouble);
        }
        catch(StreamUnavailableException){Basic=true;}
        finally{watch.Stop();typing.Stop();mouse.Stop();}
    }
    Process Show(string host)
    {
        var size=Screen.FromControl(this).Bounds.Size;
        // Hidden applies to Moonlight's menu window only. The picture always shows itself.
        moonlight.NewLog();
        stream=size;going=null;
        viewer=moonlight.Start(true,"stream",host,"Desktop","--resolution",$"{size.Width}x{size.Height}","--fps","60",
            "--display-mode","windowed","--absolute-mouse","--capture-system-keys","always","--quit-after");
        picture=0;since=Environment.TickCount64;watch.Interval=30;watch.Start();typing.Start();mouse.Start();
        return viewer;
    }
    // Draws the frame as active while the remote screen inside it has the keyboard.
    protected override void WndProc(ref Message m)
    {
        if(m.Msg==0x86&&m.WParam==0&&picture!=0&&GetForegroundWindow()==picture)m.WParam=1;
        base.WndProc(ref m);
        // Coming back to Lantern with Alt+Tab or the taskbar puts the keyboard on the remote screen.
        // A click (2) must keep Lantern active, or the button loses the mouse before the click ends.
        if(m.Msg==6&&m.WParam==1&&picture!=0&&!mine)BeginInvoke(()=>{if(!mine)FocusPicture();});
    }
    protected override void Dispose(bool disposing){if(disposing){watch.Dispose();typing.Dispose();mouse.Dispose();tips.Dispose();installers.Dispose();moonlight.Dispose();}base.Dispose(disposing);}
    internal static void CheckUi()
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Monitor buttons: "+what);}
        Require(Combination(1,_=>false).Length==10&&Combination(1,k=>k==0xA3) is {Length:8} held&&!held.Any(k=>k.Key==0xA2)&&held.Contains((0x71,true)),"leaves a held key alone");
        Require(Marshal.SizeOf<Press>()==40,"key layout");
        var folder=Directory.CreateTempSubdirectory();
        try
        {
            using var c=new CancellationTokenSource();
            using var form=new StreamWindow("Sample PC",c,folder.FullName,()=>IPAddress.Loopback){Opacity=0,ShowInTaskbar=false};
            form.Show();
            Require(!form.followButton.Visible,"hidden for one monitor");
            DesktopScreen middle=new("3",0,0,1366,768,true,3,2),right=new("2",1366,0,2560,1440,false,2,0),left=new("1",-2560,0,2560,1440,false,1,1);
            form.Arranged(new([middle,right,left],0));
            Require(string.Concat(form.bar.Controls.Cast<Control>().Where(form.numbers.Contains).Select(b=>b.Text))=="132"&&form.followButton.Visible,"in the order on the desk");
            Color lit=form.numbers[1].BackColor;
            Require(lit!=form.numbers[0].BackColor,"shows which one is on");
            form.ClientSize=new(1280,766);
            using(var shot=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(shot,new(Point.Empty,shot.Size));shot.Save("stream-monitors.local.png");}
            form.Arranged(new([middle,right,left],2));
            Require(form.numbers[0].BackColor==lit&&form.numbers[1].BackColor!=lit,"follows a switch");
            bool? told=null;form.FollowChanged=on=>told=on;
            form.followButton.PerformClick();
            Require(told==false&&!form.Follow&&form.followButton.Text.EndsWith("off"),"can be turned off");
            form.Arranged(new([middle],0));
            Require(form.numbers.Count==0&&!form.followButton.Visible,"goes away with the other monitors");
            form.Arranged(new([],-1));
        }
        finally{folder.Delete(true);}
    }
    // Test: Moves the real mouse for about 15 seconds.
    internal static void CheckMonitors(PairLink link,string folder,CancellationToken ct)
    {
        using var c=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var peer=link.Peers.Single();
        var before=Cursor.Position;nint front=GetForegroundWindow();
        using var form=new StreamWindow("Check",c,Path.Combine(folder,"moonlight"),()=>IPAddress.Loopback){CanSwitch=()=>link.About(peer.Pin).Monitors};
        Exception? failed=null;
        void Require(bool ok,string what){Console.WriteLine((ok?"ok   ":"FAIL ")+what);if(!ok)throw new InvalidOperationException(what);}
        DesktopScreen? Now()=>form.monitors is {Current:>=0} m?m.Screens[m.Current]:null;
        async Task<bool> Until(Func<bool> done,int limit){for(var t=Stopwatch.StartNew();t.ElapsedMilliseconds<limit;await Task.Delay(10,ct))if(done())return true;return false;}
        async Task Steps()
        {
            Require(await Until(()=>form.picture!=0&&form.monitors!=null,40000),"picture and monitors");
            await Task.Delay(1500,ct);
            // Windows gives a window that a script opened the keyboard only after a real click.
            form.TopMost=true;await Task.Delay(100,ct);
            Cursor.Position=form.bar.PointToScreen(new(form.bar.Width-20,form.bar.Height/2));await Task.Delay(60,ct);
            mouse_event(2,0,0,0,0);await Task.Delay(60,ct);mouse_event(4,0,0,0,0);
            await Task.Delay(200,ct);form.TopMost=false;form.FocusPicture();
            Require(await Until(()=>GetForegroundWindow()==form.picture,3000),"the picture has the keyboard");
            var row=MonitorMap.Row(form.monitors!.Screens);
            Console.WriteLine("ORDER "+string.Join(" ",row.Select(s=>s.Number))+", first "+Now()?.Number);
            Require(row.Length>1&&Now() is {Primary:true},"starts with the main one");
            foreach(var s in row)
            {
                var clock=Stopwatch.StartNew();
                form.numbers.Single(b=>b.Text==s.Number.ToString()).PerformClick();
                Require(await Until(()=>Now()?.Name==s.Name,3000),$"button {s.Number} after {clock.ElapsedMilliseconds} ms");
                await Task.Delay(700,ct);
                using var shot=new Bitmap(form.Width,form.Height);
                using(var g=Graphics.FromImage(shot))g.CopyFromScreen(form.Location,Point.Empty,shot.Size);
                shot.Save($"monitor-{s.Number}.local.png");
            }
            form.numbers[0].PerformClick();
            Require(await Until(()=>Now()?.Name==row[0].Name,3000),"back to the left");
            async Task Move(DesktopScreen from,int step)
            {
                var box=form.Box(from);
                int y=box.Y+box.Height/3;
                for(int i=0;i<=8;i++){Cursor.Position=new(box.X+box.Width/2+step*(box.Width/2+24)*i/8,y);await Task.Delay(20,ct);}
            }
            async Task Follows(DesktopScreen from,DesktopScreen to,int step,string how)
            {
                var clock=Stopwatch.StartNew();
                await Move(from,step);
                Require(await Until(()=>Now()?.Name==to.Name&&form.going==null,3000),$"{how} {from.Number} to {to.Number} after {clock.ElapsedMilliseconds} ms");
                await Task.Delay(100,ct);
                var box=form.Box(to);
                Require(box.Contains(Cursor.Position)&&Math.Abs(Cursor.Position.X-(step>0?box.X:box.Right))<20,"the mouse arrives at the edge it came through");
            }
            for(int i=1;i<row.Length;i++)await Follows(row[i-1],row[i],1,"mouse");
            // The left button goes down in the picture and stays down.
            var last=form.Box(row[^1]);
            Cursor.Position=new(last.X+last.Width/2,last.Y+last.Height/3);await Task.Delay(150,ct);
            mouse_event(2,0,0,0,0);
            try
            {
                await Task.Delay(100,ct);
                for(int i=row.Length-1;i>0;i--){await Follows(row[i],row[i-1],-1,"drag");Require(GetAsyncKeyState(1)<0&&form.crossing.Dragging,"the button is still down");}
            }
            finally{mouse_event(4,0,0,0,0);}
            await Task.Delay(200,ct);
            form.Follow=false;
            await Move(row[0],1);await Task.Delay(700,ct);
            Require(Now()?.Name==row[0].Name,"stays when following is off");
            form.Follow=true;
            var top=form.Box(row[0]);
            Cursor.Position=new(top.X+top.Width/2,top.Y+40);await Task.Delay(60,ct);Cursor.Position=new(top.X+top.Width/2,top.Y-20);await Task.Delay(500,ct);
            Require(Now()?.Name==row[0].Name,"the bar stays in reach");
        }
        form.Shown+=async(_,_)=>{
            Task? session=null;
            try
            {
                session=link.Unattended(peer,Sessions.Stream,c.Token,form.Run);
                await Steps();
            }
            catch(Exception ex){failed=ex;}
            c.Cancel();
            try{if(session!=null)await session;}catch(Exception ex){if(failed!=null)Console.WriteLine("SESSION "+ex.Message);}
            Cursor.Position=before;SetForegroundWindow(front);
            form.Close();
        };
        Application.Run(form);
        if(failed!=null)throw new InvalidOperationException(failed.Message,failed);
    }
    // Developer check against a Sunshine that this private profile is already paired with.
    internal static int Check(string host,string folder)
    {
        using var c=new CancellationTokenSource();
        using var form=new StreamWindow("Check",c,folder,()=>IPAddress.Loopback);
        var clock=Stopwatch.StartNew();
        int result=2;
        form.Shown+=async(_,_)=>{
            try
            {
                using var p=form.Show(host);
                while(form.picture==0&&clock.Elapsed.TotalSeconds<25)await Task.Delay(20);
                Console.WriteLine($"PICTURE {(form.picture!=0?"inside":"missing")} after {clock.ElapsedMilliseconds} ms");
                if(form.picture==0)return;
                await Task.Delay(3000);
                bool Inside()
                {
                    var r=form.body.RectangleToScreen(form.body.ClientRectangle);
                    return GetWindowRect(form.picture,out var a)&&a.L==r.X&&a.T==r.Y&&a.R==r.Right&&a.B==r.Bottom;
                }
                void Save(string file)
                {
                    using var shot=new Bitmap(form.Width,form.Height);
                    using(var g=Graphics.FromImage(shot))g.CopyFromScreen(form.Location,Point.Empty,shot.Size);
                    shot.Save(file);
                }
                bool at=Inside(),keys=GetForegroundWindow()==form.picture;
                Save("stream-inside.local.png");
                form.Location=new(form.Left+40,form.Top+30);await Task.Delay(700);bool moved=Inside();
                form.ToggleFull();await Task.Delay(2500);bool wide=Inside();
                Save("stream-full.local.png");
                form.ToggleFull();await Task.Delay(1500);bool back=Inside();
                Console.WriteLine($"PLACED start={at} moved={moved} full={wide} back={back} keyboard={keys}");
                // Real clicks, from the remote screen to the bar, as a person does it.
                async Task<bool> Click(Control button)
                {
                    form.FocusPicture();await Task.Delay(600);
                    var old=Cursor.Position;
                    var spot=button.PointToScreen(new(button.Width/2,button.Height/2));
                    if(GetForegroundWindow()!=form.picture||WindowFromPoint(spot)!=button.Handle)return false;
                    Cursor.Position=spot;await Task.Delay(60);
                    mouse_event(2,0,0,0,0);await Task.Delay(90);mouse_event(4,0,0,0,0);
                    await Task.Delay(600);Cursor.Position=old;
                    return true;
                }
                var end=form.end;
                // The installer menu has to open above the picture and hand the keyboard back.
                form.installers.Connected(false);
                bool sent=await Click(form.run);
                var menu=form.installers.Area;
                bool listed=form.installers.Showing&&form.body.RectangleToScreen(form.body.ClientRectangle).IntersectsWith(menu)&&
                    WindowFromPoint(new(menu.X+menu.Width/2,menu.Bottom-6))!=form.picture;
                Save("stream-menu.local.png");
                form.installers.Close();await Task.Delay(600);
                listed&=GetForegroundWindow()==form.picture;
                Console.WriteLine($"MENU above the picture={listed}");
                sent&=await Click(form.full);
                bool wideClick=form.FormBorderStyle==FormBorderStyle.None;
                if(wideClick){await Task.Delay(1500);sent&=await Click(form.full);}
                bool returned=GetForegroundWindow()==form.picture;
                // The keyboard button, an empty part of the bar, the shortcut and another window.
                bool Remote()=>GetForegroundWindow()==form.picture&&form.keys.Remote;
                bool Local()=>GetForegroundWindow()==form.Handle&&!form.keys.Remote;
                bool Listening()
                {
                    // Moonlight hides the mouse pointer over its picture while it listens to the keyboard.
                    var state=new CursorState{Size=Marshal.SizeOf<CursorState>()};
                    return GetCursorInfo(ref state)&&state.Flags==0;
                }
                async Task<bool> Over()
                {
                    var old=Cursor.Position;
                    var middle=form.body.PointToScreen(new(form.body.Width/2,form.body.Height/2));
                    Cursor.Position=middle;await Task.Delay(200);Cursor.Position=new(middle.X+4,middle.Y+4);await Task.Delay(400);
                    bool hears=Listening();Cursor.Position=old;return hears;
                }
                bool open=Remote(),hears=await Over();
                sent&=await Click(form.keys);bool own=Local();
                Save("stream-keyboard.local.png");
                form.keys.PerformClick();await Task.Delay(600);bool again=Remote();
                sent&=await Click(form.hint);await Task.Delay(300);bool empty=Remote();
                foreach(byte k in new byte[]{0x11,0x12,0x10,0x5A}){keybd_event(k,0,0,0);await Task.Delay(30);}
                foreach(byte k in new byte[]{0x5A,0x10,0x12,0x11}){keybd_event(k,0,2,0);await Task.Delay(30);}
                await Task.Delay(800);bool shortcut=Local();
                form.SwitchKeyboard();await Task.Delay(600);bool resumed=Remote()&&await Over();
                bool away,came;
                using(var other=new Form{Text="Another window",ShowInTaskbar=false,Size=new(300,200)})
                {
                    other.Show();SetForegroundWindow(other.Handle);await Task.Delay(500);away=!form.keys.Remote&&GetForegroundWindow()==other.Handle;
                    SetForegroundWindow(form.Handle);await Task.Delay(700);came=Remote();
                }
                Console.WriteLine($"KEYBOARD opened={open} listening={hears} button={own} again={again} empty bar={empty} shortcut={shortcut} resumed={resumed} away={away} came back={came}");
                bool keyboard=open&&hears&&own&&again&&empty&&shortcut&&resumed&&away&&came;
                sent&=await Click(end);
                bool ended=c.IsCancellationRequested;
                Console.WriteLine($"CLICKED sent={sent} full screen={wideClick} keyboard returned={returned} end session={ended}");
                keyboard&=await RemoteWindow.CheckKeyboard(async button=>{
                    var old=Cursor.Position;
                    Cursor.Position=button.PointToScreen(new(button.Width/2,button.Height/2));await Task.Delay(60);
                    mouse_event(2,0,0,0,0);await Task.Delay(90);mouse_event(4,0,0,0,0);await Task.Delay(500);
                    Cursor.Position=old;
                });
                form.watch.Stop();form.typing.Stop();form.picture=0;
                form.Hide();
                // Ask it to quit by itself, so it writes its own statistics.
                p.CloseMainWindow();
                await Task.WhenAny(p.WaitForExitAsync(),Task.Delay(4000));
                MoonlightClient.End(p,false);
                result=at&&moved&&wide&&back&&sent&&listed&&wideClick&&returned&&ended&&keyboard?0:3;
            }
            catch(Exception ex){Console.WriteLine("FAILED "+ex);}
            finally{form.Close();}
        };
        Application.Run(form);
        return result;
    }
}

// Shows where the keyboard goes and switches it.
internal sealed class KeyboardButton : SoftButton
{
    readonly string pc;
    readonly ToolTip tip=new();
    internal bool Remote{get;private set;}
    internal KeyboardButton(string name,Action change)
    {
        pc=name.Length>20?name[..19]+"…":name;
        Icon=Shelf.Keys;AutoSize=true;AutoSizeMode=AutoSizeMode.GrowAndShrink;TabStop=false;UseMnemonic=false;Margin=new(3,7,5,3);
        Click+=(_,_)=>change();
        Remote=true;Display(false);
    }
    // Returns true when the state changed.
    internal bool Display(bool remote)
    {
        if(remote==Remote)return false;
        Remote=remote;
        Text="Keyboard: "+(remote?pc:"this PC");
        BackColor=remote?Shelf.DarkGreen:Shelf.DarkAmber;ForeColor=remote?Shelf.Green:Shelf.Amber;
        tip.SetToolTip(this,remote?"Your keyboard types on the remote PC. Click to use it on this PC.":"Your keyboard types on this PC. Click to use it on the remote PC.");
        return true;
    }
    protected override void Dispose(bool disposing){if(disposing)tip.Dispose();base.Dispose(disposing);}
}
