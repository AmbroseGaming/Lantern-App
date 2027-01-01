using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Lantern;

// Runs in the signed-in or sign-in screen session, started by the service for one Controller
// session. It follows Windows between the normal desktop, the lock screen and UAC prompts.
internal static unsafe class DesktopHost
{
    [StructLayout(LayoutKind.Sequential)] struct RECT{public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct MonitorInfo{public int Size;public RECT Bounds,Work;public uint Flags;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Name;}
    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo{public int Size,Width,Height;public short Planes,Bits;public int Compression,ImageSize,XPels,YPels,Used,Important;public int Color;}
    [StructLayout(LayoutKind.Sequential)] struct CursorInfo{public int Size,Flags;public nint Cursor;public Point Position;}
    [StructLayout(LayoutKind.Sequential)] struct IconInfo{public int Icon,X,Y;public nint Mask,Color;}
    [StructLayout(LayoutKind.Sequential)] struct MouseData{public int X,Y,Data;public uint Flags,Time;public nint Extra;}
    [StructLayout(LayoutKind.Sequential)] struct KeyData{public ushort Vk,Scan;public uint Flags,Time;public nint Extra;}
    [StructLayout(LayoutKind.Explicit)] struct InputData{[FieldOffset(0)]public MouseData Mouse;[FieldOffset(0)]public KeyData Key;}
    [StructLayout(LayoutKind.Sequential)] struct INPUT{public uint Type;public InputData Data;}
    delegate bool MonitorProc(nint monitor,nint dc,nint rect,nint data);
    [DllImport("user32.dll",SetLastError=true)] static extern nint OpenInputDesktop(uint flags,bool inherit,uint access);
    [DllImport("user32.dll",SetLastError=true)] static extern bool SetThreadDesktop(nint desktop);
    [DllImport("user32.dll")] static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformation(nint obj,int index,StringBuilder text,int size,out int needed);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(nint dc,nint clip,MonitorProc proc,nint data);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetMonitorInfo(nint monitor,ref MonitorInfo info);
    [DllImport("user32.dll")] static extern nint GetDC(nint window);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint window,nint dc);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(nint value);
    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")] static extern bool GetIconInfo(nint icon,out IconInfo info);
    [DllImport("user32.dll")] static extern bool DrawIconEx(nint dc,int x,int y,nint icon,int w,int h,int step,nint brush,int flags);
    [DllImport("user32.dll",SetLastError=true)] static extern uint SendInput(uint count,INPUT* input,int size);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateDIBSection(nint dc,ref BitmapInfo info,uint usage,out nint bits,nint section,uint offset);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc,nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] static extern bool BitBlt(nint dc,int x,int y,int w,int h,nint source,int sx,int sy,uint op);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);

    // One per thread. SetThreadDesktop only affects its caller.
    sealed class Desktop
    {
        nint handle;
        internal string Name="";
        internal bool Attach(out bool changed)
        {
            changed=false;
            nint next=OpenInputDesktop(0,false,0x10000000);
            if(next==0)return false;
            var text=new StringBuilder(256);
            GetUserObjectInformation(next,2,text,512,out _);
            if(text.ToString()==Name){CloseDesktop(next);return true;}
            if(!SetThreadDesktop(next)){CloseDesktop(next);return false;}
            if(handle!=0)CloseDesktop(handle);
            handle=next;Name=text.ToString();changed=true;
            return true;
        }
    }
    sealed class Surface(DesktopScreen area) : IDisposable
    {
        nint screen,memory,bitmap,old,bits;
        internal DesktopScreen Area=>area;
        internal int Stride=>area.W*4;
        internal bool Create()
        {
            screen=GetDC(0);
            memory=CreateCompatibleDC(screen);
            var info=new BitmapInfo{Size=40,Width=area.W,Height=-area.H,Planes=1,Bits=32};
            bitmap=CreateDIBSection(screen,ref info,0,out bits,0,0);
            if(bitmap==0||bits==0)return false;
            old=SelectObject(memory,bitmap);
            return true;
        }
        internal bool Grab(bool cursor)
        {
            if(!BitBlt(memory,0,0,area.W,area.H,screen,area.X,area.Y,0x00CC0020|0x40000000))return false;
            if(cursor)
            {
                var info=new CursorInfo{Size=Marshal.SizeOf<CursorInfo>()};
                if(GetCursorInfo(ref info)&&(info.Flags&1)!=0&&GetIconInfo(info.Cursor,out var icon))
                {
                    DrawIconEx(memory,info.Position.X-area.X-icon.X,info.Position.Y-area.Y-icon.Y,info.Cursor,0,0,0,0,3);
                    DeleteObject(icon.Mask);DeleteObject(icon.Color);
                }
            }
            GdiFlush();
            return true;
        }
        internal ReadOnlySpan<byte> Pixels=>new((void*)bits,Stride*area.H);
        internal byte* Raw=>(byte*)bits;
        public void Dispose()
        {
            if(old!=0)SelectObject(memory,old);
            if(bitmap!=0)DeleteObject(bitmap);
            if(memory!=0)DeleteDC(memory);
            if(screen!=0)ReleaseDC(0,screen);
        }
    }
    internal static DesktopScreen[] Monitors()
    {
        var list=new List<DesktopScreen>();
        var numbers=MonitorHost.Numbered();
        EnumDisplayMonitors(0,0,(m,_,_,_)=>{
            var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};
            if(GetMonitorInfo(m,ref info))
                list.Add(new(info.Name,info.Bounds.Left,info.Bounds.Top,info.Bounds.Right-info.Bounds.Left,info.Bounds.Bottom-info.Bounds.Top,(info.Flags&1)!=0));
            return true;
        },0);
        // A monitor that Windows gives no number gets the next free one.
        int free=numbers.Length;
        for(int i=0;i<list.Count;i++)list[i]=list[i] with{Number=Array.IndexOf(numbers,list[i].Name) is >=0 and var n?n+1:++free};
        return [.. list.Where(s=>s.W is >0 and <=DesktopWire.MaxSide&&s.H is >0 and <=DesktopWire.MaxSide).OrderByDescending(s=>s.Primary).ThenBy(s=>s.X).ThenBy(s=>s.Y)];
    }

    static readonly BlockingCollection<byte[]> inputs=new(4096);
    static readonly SemaphoreSlim window=new(2,2);
    static volatile string wanted="";
    static volatile bool refresh;
    static DesktopScreen[] screens=[];
    static DesktopScreen? target;

    internal static int Run(string pipeName,bool control)
    {
        SetProcessDpiAwarenessContext(-4); // Per monitor, so coordinates are real pixels.
        SetThreadExecutionState(0x80000003);
        using var pipe=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous);
        pipe.Connect(10000);
        using var stop=new CancellationTokenSource();
        var capture=new Thread(()=>{try{Capture(pipe,control,stop.Token);}catch(Exception){}finally{stop.Cancel();}}){IsBackground=true};
        capture.Start();
        Thread? typing=null;
        if(control){typing=new Thread(()=>Inject(stop.Token)){IsBackground=true};typing.Start();}
        try
        {
            while(true)
            {
                var (type,body)=DesktopWire.Read(pipe,DesktopWire.MaxCommand,stop.Token).GetAwaiter().GetResult();
                switch(type)
                {
                    case DesktopWire.Ack:if(window.CurrentCount<2)window.Release();break;
                    case DesktopWire.Input when control&&body.Length==DesktopWire.InputSize:inputs.TryAdd(body);break;
                    case DesktopWire.Select when body.Length==1:
                        var all=screens;
                        if(body[0]<all.Length)wanted=all[body[0]].Name;
                        break;
                    case DesktopWire.Refresh:refresh=true;break;
                }
            }
        }
        catch(Exception){}
        stop.Cancel();
        typing?.Join(1000);
        capture.Join(1000);
        return 0;
    }

    static void Capture(Stream pipe,bool control,CancellationToken ct)
    {
        void Send(byte type,byte[] body)=>DesktopWire.Write(pipe,type,body,ct).GetAwaiter().GetResult();
        void Tell(string text)=>Send(DesktopWire.Note,Encoding.UTF8.GetBytes(text));
        var desktop=new Desktop();
        Surface? surface=null;
        byte[] previous=[];
        bool[] moving=[],rough=[];
        int sequence=0,failures=0;
        long checkedAt=0,sentAt=0;
        string note="";
        void Say(string text){if(note!=text){note=text;Tell(text);}}
        try
        {
            while(!ct.IsCancellationRequested)
            {
                long now=Environment.TickCount64;
                if(!desktop.Attach(out bool switched))
                {
                    if(++failures==20)Say("Windows is showing a protected screen.");
                    Thread.Sleep(100);continue;
                }
                if(switched||surface==null||now-checkedAt>1000||(wanted!=""&&surface.Area.Name!=wanted))
                {
                    checkedAt=now;
                    var found=Monitors();
                    if(found.Length==0){Say("No display is attached. Add a dummy plug or a virtual display.");Thread.Sleep(1000);continue;}
                    var pick=found.FirstOrDefault(s=>s.Name==wanted)??found[0];
                    if(wanted!=""&&pick.Name!=wanted)wanted="";
                    bool listed=screens.SequenceEqual(found);
                    if(!listed||surface==null||surface.Area!=pick)
                    {
                        screens=found;
                        Send(DesktopWire.Screens,JsonSerializer.SerializeToUtf8Bytes(new DesktopScreens(found,Array.IndexOf(found,pick))));
                    }
                    if(switched||surface==null||surface.Area!=pick)
                    {
                        surface?.Dispose();
                        surface=new Surface(pick);
                        if(!surface.Create()){surface.Dispose();surface=null;Thread.Sleep(250);continue;}
                        target=pick;
                        previous=[];
                    }
                }
                if(!surface.Grab(!control))
                {
                    if(++failures==20)Say("The screen cannot be read right now.");
                    if(failures%10==0){surface.Dispose();surface=null;}
                    Thread.Sleep(100);continue;
                }
                failures=0;
                Say(desktop.Name=="Default"?"":"Windows sign-in or permission screen");
                int width=surface.Area.W,height=surface.Area.H,stride=surface.Stride;
                int cols=(width+DesktopWire.Tile-1)/DesktopWire.Tile,lines=(height+DesktopWire.Tile-1)/DesktopWire.Tile;
                bool full=refresh||previous.Length!=stride*height;
                refresh=false;
                if(full){previous=new byte[stride*height];moving=new bool[cols*lines];rough=new bool[cols*lines];}
                var runs=new List<(int X,int Y,int W,int H,bool Rough)>();
                var pixels=surface.Pixels;
                for(int row=0;row<lines;row++)
                {
                    int y=row*DesktopWire.Tile,h=Math.Min(DesktopWire.Tile,height-y);
                    for(int col=0;col<cols;col++)
                    {
                        int x=col*DesktopWire.Tile,w=Math.Min(DesktopWire.Tile,width-x),index=row*cols+col;
                        bool changed=full;
                        for(int i=0;i<h&&!changed;i++)
                        {
                            int at=(y+i)*stride+x*4;
                            changed=!pixels.Slice(at,w*4).SequenceEqual(previous.AsSpan(at,w*4));
                        }
                        // Moving areas lose some color depth, then settle to exact pixels.
                        bool send=changed||rough[index],low=changed&&moving[index]&&!full;
                        moving[index]=changed;rough[index]=low;
                        if(!send)continue;
                        if(runs.Count>0&&runs[^1] is var r&&r.Y==y&&r.X+r.W==x&&r.Rough==low&&r.W<DesktopWire.Tile*8)
                            runs[^1]=r with{W=r.W+w};
                        else runs.Add((x,y,w,h,low));
                    }
                }
                if(runs.Count==0&&now-sentAt<1000){Thread.Sleep(12);continue;}
                pixels.CopyTo(previous);
                var packed=new byte[runs.Count][];
                byte[] image=previous;
                Parallel.For(0,runs.Count,new ParallelOptions{MaxDegreeOfParallelism=Math.Clamp(Environment.ProcessorCount/2,1,6)},
                    i=>{var r=runs[i];packed[i]=DesktopWire.Pack(image,stride,r.X,r.Y,r.W,r.H,r.Rough);});
                window.Wait(ct);
                Send(DesktopWire.Frame,DesktopWire.Join(width,height,++sequence,[..packed]));
                sentAt=now;
                int spent=(int)(Environment.TickCount64-now);
                if(spent<30)Thread.Sleep(30-spent);
            }
        }
        finally{surface?.Dispose();}
    }

    static void Inject(CancellationToken ct)
    {
        var desktop=new Desktop();
        var keys=new HashSet<(ushort Vk,ushort Scan,bool Extended)>();
        var buttons=new HashSet<int>();
        void Mouse(int x,int y,int data,uint flags)
        {
            var input=new INPUT{Type=0,Data=new(){Mouse=new(){X=x,Y=y,Data=data,Flags=flags}}};
            SendInput(1,&input,sizeof(INPUT));
        }
        void Press(ushort vk,ushort scan,bool extended,bool down)
        {
            var input=new INPUT{Type=1,Data=new(){Key=new(){Vk=vk,Scan=scan,Flags=(extended?1u:0)|(down?0u:2)}}};
            SendInput(1,&input,sizeof(INPUT));
        }
        void Click(int button,bool down)
        {
            var (flag,data)=button switch{0=>(2u,0),1=>(8u,0),2=>(32u,0),3=>(128u,1),_=>(128u,2)};
            Mouse(0,0,data,down?flag:flag<<1);
        }
        void Release()
        {
            foreach(var k in keys)Press(k.Vk,k.Scan,k.Extended,false);
            foreach(int b in buttons)Click(b,false);
            keys.Clear();buttons.Clear();
        }
        try
        {
            foreach(var body in inputs.GetConsumingEnumerable(ct))
            {
                desktop.Attach(out _);
                int A(int i)=>System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(body.AsSpan(1+4*i));
                switch(body[0])
                {
                    case DesktopWire.Move when target is {} t:
                        // Positions are fractions of the selected screen.
                        int left=GetSystemMetrics(76),top=GetSystemMetrics(77),wide=GetSystemMetrics(78),high=GetSystemMetrics(79);
                        long px=t.X+(long)Math.Clamp(A(0),0,65535)*(t.W-1)/65535-left,py=t.Y+(long)Math.Clamp(A(1),0,65535)*(t.H-1)/65535-top;
                        Mouse((int)((px*65536+wide/2)/Math.Max(1,wide)),(int)((py*65536+high/2)/Math.Max(1,high)),0,0xC001);
                        break;
                    case DesktopWire.Button when A(0) is >=0 and <=4:
                        bool down=A(1)!=0;
                        if(down)buttons.Add(A(0));else buttons.Remove(A(0));
                        Click(A(0),down);
                        break;
                    case DesktopWire.Wheel:Mouse(0,0,Math.Clamp(A(0),-1200,1200),A(1)!=0?0x1000u:0x800u);break;
                    case DesktopWire.Key when A(0) is >0 and <255:
                        var key=((ushort)A(0),(ushort)A(1),(A(2)&2)!=0);
                        bool pressed=(A(2)&1)!=0;
                        if(pressed)keys.Add(key);else keys.Remove(key);
                        Press(key.Item1,key.Item2,key.Item3,pressed);
                        break;
                    case DesktopWire.ReleaseAll:Release();break;
                }
            }
        }
        catch(OperationCanceledException){}
        finally{Release();}
    }
}
