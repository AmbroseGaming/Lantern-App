using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Lantern;

// Views or controls one PC through its installed service.
internal sealed class RemoteWindow : Form
{
    static readonly Color Base=Shelf.Back,Amber=Shelf.Amber;
    readonly bool control;
    readonly CancellationTokenSource session;
    readonly View view;
    readonly Label info=new(){AutoSize=false,Width=430,Height=35,TextAlign=ContentAlignment.MiddleLeft,ForeColor=Amber,AutoEllipsis=true,UseMnemonic=false,Margin=new(8,3,3,3)};
    readonly ComboBox displays=new SoftChoice{Width=210,Margin=new(3,6,8,3),Enabled=false};
    readonly SoftCheck fit=new(){Text="Fit window",Checked=true,AutoSize=true,Margin=new(6,9,12,3)};
    readonly Panel scroll=new(){Dock=DockStyle.Fill,AutoScroll=true,BackColor=Base};
    readonly SemaphoreSlim sending=new(1,1);
    readonly Queue<(byte Type,byte[] Body)> outgoing=new();
    Stream? stream;
    bool filling;
    string note="";
    int frames;
    long measured=Environment.TickCount64;
    string rate="",staged="";
    long stagedAt;
    internal Func<bool> CanStage=()=>false;
    readonly string name;
    readonly StagedMenu? installers;
    readonly KeyboardButton? keys;
    readonly System.Windows.Forms.Timer typing=new(){Interval=100};
    bool mine; // The user asked for their own keyboard. It lasts until they come back to the picture.
    internal RemoteWindow(string pc,CancellationTokenSource c,bool allowInput)
    {
        name=pc;session=c;control=allowInput;
        Text=$"Lantern  •  {pc}  •  {(control?"Remote control":"View only")}";
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font=new Font("Segoe UI",10);
        BackColor=Base;ForeColor=Color.White;
        StartPosition=FormStartPosition.CenterScreen;
        MinimumSize=new(720,420);ClientSize=new(1180,720);
        view=new View(this){Location=Point.Empty};
        scroll.Controls.Add(view);
        var (top,bar,side)=RemoteBar.Make(this);
        var stop=RemoteBar.Button("End session",session.Cancel,Shelf.Close);Shelf.Danger(stop);
        side.Controls.Add(stop);
        bar.Controls.AddRange([displays,fit]);
        if(control)
        {
            var run=RemoteBar.Button("",()=>{},Shelf.Box);
            installers=new(run,pc,ask=>Send(DesktopWire.Stage,JsonSerializer.SerializeToUtf8Bytes(ask)),
                text=>{staged=text;stagedAt=Environment.TickCount64;ShowInfo();},()=>view.Focus());
            bar.Controls.Add(run);
            keys=new(pc,()=>{if(mine)view.Focus();else TakeKeyboard();});
            bar.Controls.Add(keys);
            Disposed+=(_,_)=>installers.Dispose();
            typing.Tick+=(_,_)=>Track();
            typing.Start();
        }
        bar.Controls.Add(info);
        Controls.Add(scroll);Controls.Add(top);
        info.Text="Waiting for the Lantern service on "+pc+"…";
        fit.CheckedChanged+=(_,_)=>Arrange();
        scroll.Resize+=(_,_)=>Arrange();
        displays.SelectedIndexChanged+=(_,_)=>{
            if(!filling&&displays.SelectedIndex>=0)Send(DesktopWire.Select,[(byte)displays.SelectedIndex]);
            view.Focus();
        };
        FormClosing+=(_,_)=>session.Cancel();
        Deactivate+=(_,_)=>{view.Release();mine=false;keys?.Display(false);};
        Disposed+=(_,_)=>typing.Dispose();
    }
    // The remote PC has the keyboard exactly while the picture has the focus. It goes back there after
    // every use of the bar, unless the user wants their own keyboard.
    void Track()
    {
        if(ActiveForm==this&&stream!=null&&!mine&&!view.Focused&&MouseButtons==MouseButtons.None&&!displays.DroppedDown&&installers is not {Showing:true})view.Focus();
        keys?.Display(view.Capturing);
    }
    void TakeKeyboard(){mine=true;ActiveControl=null;view.Release();keys?.Display(false);}
    void Arrange()
    {
        if(view.Picture is not {} size)return;
        var room=scroll.ClientSize;
        if(!fit.Checked){view.Size=size;return;}
        double k=Math.Min((double)room.Width/size.Width,(double)room.Height/size.Height);
        view.Size=new(Math.Max(1,(int)(size.Width*k)),Math.Max(1,(int)(size.Height*k)));
        view.Location=new((room.Width-view.Width)/2,(room.Height-view.Height)/2);
    }
    internal async Task Run(Stream connection,CancellationToken ct)
    {
        stream=connection;
        installers?.Connected(CanStage());
        view.Focus();
        info.Text="Connected. Waiting for the first picture…";
        byte[] image=[];
        int width=0,height=0;
        try
        {
            while(true)
            {
                var (type,body)=await DesktopWire.Read(connection,DesktopWire.MaxFrame,ct);
                switch(type)
                {
                    case DesktopWire.Screens:
                        var list=JsonSerializer.Deserialize<DesktopScreens>(body)??throw new InvalidDataException();
                        if(list.Screens is not {Length:>0 and <=32})throw new InvalidDataException();
                        filling=true;
                        displays.Items.Clear();
                        for(int i=0;i<list.Screens.Length;i++)displays.Items.Add($"Monitor {(list.Screens[i].Number>0?list.Screens[i].Number:i+1)}  •  {list.Screens[i].W} × {list.Screens[i].H}");
                        displays.SelectedIndex=Math.Clamp(list.Current,0,list.Screens.Length-1);
                        displays.Enabled=list.Screens.Length>1;
                        filling=false;
                        break;
                    case DesktopWire.Note:
                        if(body.Length>1000)throw new InvalidDataException();
                        note=Encoding.UTF8.GetString(body);
                        ShowInfo();
                        break;
                    case DesktopWire.Staged when installers!=null:
                        installers.Receive(JsonSerializer.Deserialize<StageReply>(body));
                        break;
                    case DesktopWire.Frame:
                        var (w,h,_,count)=DesktopWire.Header(body);
                        if(w!=width||h!=height)
                        {
                            width=w;height=h;image=new byte[w*h*4];
                            view.SetImage(image,w,h);
                            Arrange();
                        }
                        if(count>0)
                        {
                            var target=image;
                            await Task.Run(()=>{lock(target)DesktopWire.Apply(body,target,w,h);},ct);
                            view.Invalidate();
                            frames++;
                        }
                        Send(DesktopWire.Ack,[]);
                        long now=Environment.TickCount64;
                        if(now-measured>=1000){rate=$"{frames*1000/(now-measured)} updates/s";frames=0;measured=now;ShowInfo();}
                        break;
                    default:throw new InvalidDataException();
                }
            }
        }
        finally{stream=null;}
    }
    void ShowInfo()=>info.Text=note!=""?note:staged!=""&&Environment.TickCount64-stagedAt<15000?staged:$"{(control?"Controlling":"Viewing")} {name}   •   {rate}";
    // Keeps order without letting mouse movement pile up behind a slow connection.
    async void Send(byte type,byte[] body)
    {
        if(stream==null)return;
        if(type==DesktopWire.Input&&body[0]==DesktopWire.Move&&outgoing.Count>0&&outgoing.Last() is {Type:DesktopWire.Input} last&&last.Body[0]==DesktopWire.Move)
        {body.CopyTo(last.Body,0);return;}
        outgoing.Enqueue((type,body));
        if(!await sending.WaitAsync(0))return;
        try
        {
            while(outgoing.Count>0&&stream is {} s)
            {
                var next=outgoing.Dequeue();
                await DesktopWire.Write(s,next.Type,next.Body,session.Token);
            }
        }
        catch(Exception){session.Cancel();}
        finally{sending.Release();}
    }

    // The picture and, during control, the keyboard and mouse.
    sealed class View : Control
    {
        [StructLayout(LayoutKind.Sequential)] struct KeyInfo{public int Vk,Scan,Flags,Time;public nint Extra;}
        delegate nint Hook(int code,nint message,nint data);
        [DllImport("user32.dll")] static extern nint SetWindowsHookExW(int id,Hook hook,nint module,uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(nint hook);
        [DllImport("user32.dll")] static extern nint CallNextHookEx(nint hook,int code,nint message,nint data);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern nint GetModuleHandleW(string? name);
        readonly RemoteWindow owner;
        readonly Hook hook;
        nint installed;
        byte[]? pixels;
        Bitmap? bitmap;
        internal Size? Picture=>bitmap?.Size;
        internal View(RemoteWindow window)
        {
            owner=window;hook=OnKey;
            SetStyle(ControlStyles.Selectable|ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.Opaque,true);
            TabStop=true;
            AccessibleName="Remote screen";
        }
        internal void SetImage(byte[] data,int w,int h){bitmap?.Dispose();pixels=data;bitmap=new Bitmap(w,h,PixelFormat.Format32bppRgb);}
        protected override void OnPaint(PaintEventArgs e)
        {
            if(bitmap==null||pixels==null){e.Graphics.Clear(Base);return;}
            // A frame may be arriving. Show the last complete one.
            if(Monitor.TryEnter(pixels,50))
                try
                {
                    var bits=bitmap.LockBits(new(Point.Empty,bitmap.Size),ImageLockMode.WriteOnly,bitmap.PixelFormat);
                    try{Marshal.Copy(pixels,0,bits.Scan0,pixels.Length);}finally{bitmap.UnlockBits(bits);}
                }
                finally{Monitor.Exit(pixels);}
            e.Graphics.CompositingMode=CompositingMode.SourceCopy;
            e.Graphics.PixelOffsetMode=PixelOffsetMode.Half;
            e.Graphics.InterpolationMode=Size==bitmap.Size?InterpolationMode.NearestNeighbor:InterpolationMode.Bilinear;
            e.Graphics.DrawImage(bitmap,ClientRectangle);
        }
        void Input(byte kind,int a=0,int b=0,int c=0){if(owner.control)owner.Send(DesktopWire.Input,DesktopWire.Command(kind,a,b,c));}
        internal void Release()=>Input(DesktopWire.ReleaseAll);
        void Point_(MouseEventArgs e)=>Input(DesktopWire.Move,(int)(65535L*Math.Clamp(e.X,0,Width-1)/Math.Max(1,Width-1)),(int)(65535L*Math.Clamp(e.Y,0,Height-1)/Math.Max(1,Height-1)));
        static int Index(MouseButtons b)=>b switch{MouseButtons.Left=>0,MouseButtons.Right=>1,MouseButtons.Middle=>2,MouseButtons.XButton1=>3,_=>4};
        protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);Point_(e);}
        protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);Focus();Point_(e);Input(DesktopWire.Button,Index(e.Button),1);}
        protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);Point_(e);Input(DesktopWire.Button,Index(e.Button),0);}
        protected override void OnMouseWheel(MouseEventArgs e){if(owner.control){((HandledMouseEventArgs)e).Handled=true;Input(DesktopWire.Wheel,e.Delta);}else base.OnMouseWheel(e);}
        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            owner.mine=false;held.Clear();
            if(owner.control&&installed==0)installed=SetWindowsHookExW(13,hook,GetModuleHandleW(null),0);
        }
        internal bool Capturing=>installed!=0&&Focused&&owner.stream!=null&&Form.ActiveForm==owner;
        readonly HashSet<int> held=[];
        void Unhook(){if(installed!=0){UnhookWindowsHookEx(installed);installed=0;}}
        protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);Unhook();Release();}
        // While the picture has focus, Alt+Tab and the Windows key go to the remote PC.
        nint OnKey(int code,nint message,nint data)
        {
            if(code<0||!Focused||owner.stream==null||Form.ActiveForm!=owner)return CallNextHookEx(installed,code,message,data);
            var key=Marshal.PtrToStructure<KeyInfo>(data);
            bool down=message is 0x100 or 0x104;
            if(down)held.Add(key.Vk);else held.Remove(key.Vk);
            // The same shortcut as in the fast remote control. It never reaches the other PC.
            if(down&&key.Vk==0x5A&&(held.Contains(0xA2)||held.Contains(0xA3))&&(held.Contains(0xA4)||held.Contains(0xA5))&&(held.Contains(0xA0)||held.Contains(0xA1)))
            {
                owner.BeginInvoke(owner.TakeKeyboard);
                return 1;
            }
            Input(DesktopWire.Key,key.Vk,key.Scan,(down?1:0)|((key.Flags&1)!=0?2:0));
            return 1;
        }
        protected override void Dispose(bool disposing)
        {
            Unhook();
            if(disposing)bitmap?.Dispose();
            base.Dispose(disposing);
        }
    }
    // Real clicks in a real window, so it runs with --picture-check and not with the self-test.
    internal static async Task<bool> CheckKeyboard(Func<Control,Task> click)
    {
        using var c=new CancellationTokenSource();
        using var form=new RemoteWindow("Sample",c,true);
        form.view.SetImage(new byte[640*360*4],640,360);form.Arrange();
        form.Show();form.Activate();
        form.stream=Stream.Null;
        bool Remote()=>form.view.Focused&&form.keys!.Remote;
        await Task.Delay(500);bool open=Remote();
        await click(form.keys!);bool own=!Remote();
        await click(form.info);bool stays=!Remote();
        await click(form.view);bool back=Remote();
        await click(form.fit);bool bar=Remote();
        form.TakeKeyboard();await Task.Delay(300);own&=!Remote();
        await click(form.keys!);bool again=Remote();
        form.stream=null;
        Console.WriteLine($"BASIC opened={open} button={own} stays={stays} picture={back} bar={bar} again={again}");
        return open&&own&&stays&&back&&bar&&again;
    }
    internal static void CheckUi()
    {
        using var c=new CancellationTokenSource();
        using var form=new RemoteWindow("Sample",c,false){Opacity=0,ShowInTaskbar=false};
        form.Show();
        const int w=640,h=360;
        var source=new byte[w*h*4];
        for(int i=0;i<source.Length;i+=4){source[i]=(byte)(i/4%w);source[i+1]=(byte)(i/4/w);source[i+2]=90;}
        var tiles=new List<byte[]>();
        for(int y=0;y<h;y+=DesktopWire.Tile)tiles.Add(DesktopWire.Pack(source,w*4,0,y,w,Math.Min(DesktopWire.Tile,h-y),false));
        var image=new byte[w*h*4];
        DesktopWire.Apply(DesktopWire.Join(w,h,1,tiles),image,w,h);
        for(int i=0;i<source.Length;i+=4)if(image[i]!=source[i]||image[i+1]!=source[i+1]||image[i+2]!=90)throw new InvalidOperationException("Desktop tiles");
        // A tile that reaches past the image must be refused.
        var wrong=DesktopWire.Pack(source,w*4,0,0,64,64,false);
        wrong[0]=0x02;wrong[1]=0x60;
        try{DesktopWire.Apply(DesktopWire.Join(w,h,2,[wrong]),image,w,h);throw new InvalidOperationException("Tile bounds");}
        catch(InvalidDataException){}
        form.view.SetImage(image,w,h);form.Arrange();
        using var shot=new Bitmap(form.Width,form.Height);
        form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
        shot.Save("remote.local.png");
    }
}

sealed partial class Dashboard
{
    readonly System.Windows.Forms.Timer ownerTimer=new(){Interval=15000};
    string connecting="";
    void InitOwner(bool interactive)
    {
        if(!interactive)return;
        InitLock();
        // Lock again after half an hour without use.
        ownerTimer.Tick+=(_,_)=>{
            if(testing!=null||working.Count>0||linuxSessions.Count>0||InUse()){OwnerLock.Touch();return;}
            if(OwnerLock.Unlocked&&OwnerLock.Idle>TimeSpan.FromMinutes(30))LockFleet("After 30 minutes without use");
        };
        ownerTimer.Start();
        Disposed+=(_,_)=>ownerTimer.Dispose();
    }
    async Task Connect(KnownPeer peer,string kind,Func<CancellationTokenSource,PairLink,(Form Window,Func<Stream,CancellationToken,Task> Run)> create,Action<System.Net.IPAddress>? located=null)
    {
        if(testing!=null){status.Text="Finish the current connection first.";return;}
        if(Held(peer))return;
        if(!OwnerReady(this))return;
        if(!await LanAllowed(this)){status.Text="Allow LAN access first.";return;}
        if(testing!=null||IsDisposed||Held(peer))return;
        using var c=CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        testing=c;testingPin=peer.Pin;connecting="Connecting…";InvalidatePeer(peer);
        Form? window=null;
        var d=new Dialed();
        string? problem=null;
        const string cut="Ended by the other PC, or the connection was lost";
        string ending="Ended";
        var entry=ActivityLog.Begin(ActivityLog.Session,peer.Title(),SessionName(kind));
        try
        {
            using var loan=await BorrowSoon(c.Token);
            var link=loan.Link;
            IntroduceChat(link);
            var (form,run)=create(c,link);
            window=form;
            form.Show(this);
            await Call(d,link,peer,kind,c.Token,async(stream,token)=>{
                connecting=kind switch{Sessions.Control or Sessions.Stream=>"Remote control",Sessions.Monitor=>"Viewing",Sessions.Files=>"File transfer",_=>"Diagnostics open"};
                InvalidatePeer(peer);
                await run(stream,token);
            },located);
            if(!IsDisposed)status.Text="Session with "+peer.Title()+" ended.";
        }
        catch(Exception ex)
        {
            if(d.Reached&&!c.IsCancellationRequested)ending=cut;
            if(IsDisposed||closing.IsCancellationRequested)return;
            bool canceled=ex is OperationCanceledException&&(d.Reached||c.IsCancellationRequested);
            if(ex is InvalidDataException or OwnerLockedException)problem=ex.Message;
            else if(!canceled&&!d.Reached)problem=NoAnswer(peer.Title(),d.Heard);
            if(!d.Reached)ending="Canceled before it connected";
            status.Text=problem?.Split('\n')[0]??(d.Reached?$"Session with {peer.Title()} ended.":"Connection canceled.");
        }
        finally
        {
            entry.Done(problem?.Split('\n')[0]??ending,problem!=null);
            window?.Dispose();
            testing=null;testingPin=null;connecting="";
            if(!IsDisposed&&view==View.Targets)SwitchView(View.Targets);
        }
        // Say what went wrong in front of the user. The status line alone is easy to miss.
        if(problem!=null&&!IsDisposed&&!covered)LanternBox.Show(this,problem,(d.Reached?"Session with ":"Could not connect to ")+peer.Title(),MessageBoxButtons.OK,MessageBoxIcon.Warning);
    }
    static string SessionName(string kind)=>kind switch{
        Sessions.Stream=>"Remote control",Sessions.Control=>"Basic remote control",Sessions.Monitor=>"View screen",Sessions.Files=>"File transfer",_=>"Diagnostics"};
    static readonly TimeSpan AnswerTime=TimeSpan.FromSeconds(20);
    internal static string NoAnswer(string pc,bool? heard)=>heard switch{
        true=>$"{pc} answered, but the secure connection did not finish.\n\nTry again. If it keeps happening, open “Set up Lantern remote access” on {pc} and allow this Controller again.",
        false=>$"{pc} is set up for a different Controller.\n\nOn {pc}, open “Set up Lantern remote access” from the Start menu and allow this Controller.",
        _=>$"{pc} did not answer.\n\nThe usual reason is that remote access has not been set up there yet. An earlier pairing is not enough on its own.\n\n"+
            $"On {pc}, open “Set up Lantern remote access” from the Start menu, approve the administrator prompt and choose “Allow”.\n\n"+
            "If that is already done, check that the PC is on and on this network."};
    // Fast control first. Lantern's own picture takes over when Sunshine cannot run there.
    async void OpenControl(KnownPeer peer)
    {
        if(!MoonlightClient.Available){OpenDesktop(peer,true);return;}
        StreamWindow? window=null;
        var where=System.Net.IPAddress.Parse(peer.Address);
        await Connect(peer,Sessions.Stream,(c,link)=>{
            window=new(peer.Title(),c,Path.Combine(Profiles,"moonlight"),()=>where){CanStage=()=>link.About(peer.Pin).Staging,CanSwitch=()=>link.About(peer.Pin).Monitors,Follow=followMouse,FollowChanged=on=>{followMouse=on;SaveView();}};
            return (window,window.Run);
        },address=>where=address);
        if(window is {Basic:true}&&!IsDisposed)OpenDesktop(peer,true);
    }
    void OpenDesktop(KnownPeer peer,bool control)=>_=Connect(peer,control?Sessions.Control:Sessions.Monitor,(c,link)=>{
        var window=new RemoteWindow(peer.Title(),c,control){CanStage=()=>link.About(peer.Pin).Staging};
        return (window,window.Run);
    });
    void OpenFiles(KnownPeer peer,bool find=false)=>_=Connect(peer,Sessions.Files,(c,link)=>{
        var window=new FileTransferWindow(peer.Title(),c,()=>link.PeerClosed(peer.Pin)){Systems=()=>FilePartners(peer,null,link),Key=peer.Pin,Store=CopiesFile,FindFirst=find};
        return (window,window.Run);
    });
    void OpenRemoteTools(KnownPeer peer)=>_=Connect(peer,Sessions.Diagnostics,(c,link)=>{
        var window=new DiagnosticWindow(peer.Title(),c,()=>link.PeerClosed(peer.Pin));
        return (window,window.Run);
    });
}

// The bar above the picture in both remote windows. What ends the session is always at its right end.
internal static class RemoteBar
{
    internal static (Panel Top,FlowLayoutPanel Bar,FlowLayoutPanel Side) Make(Form form)
    {
        int S(int v)=>v*form.DeviceDpi/96;
        var top=new Panel{Dock=DockStyle.Top,Height=S(48),BackColor=Shelf.Pane};
        var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false,Padding=new(S(8),0,0,0)};
        var side=new FlowLayoutPanel{Dock=DockStyle.Right,WrapContents=false,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Padding=new(0,0,S(8),0)};
        top.Controls.Add(bar);top.Controls.Add(side);
        form.HandleCreated+=(_,_)=>Shelf.DarkTitle(form);
        return (top,bar,side);
    }
    internal static SoftButton Button(string text,Action act,string icon="")
    {
        var b=new SoftButton{Text=text,Icon=icon,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,TabStop=false,UseMnemonic=false,Margin=new(3,7,5,3)};
        b.Click+=(_,_)=>act();
        return b;
    }
}
