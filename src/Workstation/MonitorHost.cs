using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lantern;

// Reads how the monitors of this PC stand, how Windows numbers them and which key makes Sunshine show each one.
internal static unsafe class MonitorHost
{
    internal const string Argument="--monitors",Pipe="Lantern.Monitors.";
    [StructLayout(LayoutKind.Sequential,Pack=4)] struct PathInfo{public long Source;public int SourceId,SourceMode,SourceFlags;public long Target;public int TargetId,TargetMode,Technology,Rotation,Scaling,Rate,Per,Lines,Available,TargetFlags,Flags;}
    [StructLayout(LayoutKind.Sequential,Pack=4,CharSet=CharSet.Unicode)] struct SourceName{public int Type,Size;public long Adapter;public int Id;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Name;}
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags,out uint paths,out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags,ref uint paths,[Out] PathInfo[] list,ref uint modes,byte[] details,nint topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref SourceName name);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(nint value);
    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(in Guid id,out nint factory);

    // Windows does not say which numbers its Settings show. They follow the graphics card's connectors.
    internal static string[] Numbered()
    {
        if(GetDisplayConfigBufferSizes(2,out uint paths,out uint modes)!=0)return [];
        var list=new PathInfo[paths];
        if(QueryDisplayConfig(2,ref paths,list,ref modes,new byte[Math.Max(1,modes)*64],0)!=0)return [];
        var cards=list.Take((int)paths).Select(p=>p.Target).Distinct().ToList();
        var names=new List<string>();
        foreach(var p in list.Take((int)paths).OrderBy(p=>cards.IndexOf(p.Target)).ThenBy(p=>(uint)p.TargetId))
        {
            var name=new SourceName{Type=1,Size=Marshal.SizeOf<SourceName>(),Adapter=p.Source,Id=p.SourceId};
            if(DisplayConfigGetDeviceInfo(ref name)==0&&!names.Contains(name.Name))names.Add(name.Name);
        }
        return [..names];
    }
    // The same order in which Sunshine counts them.
    static List<string> Switches()
    {
        var names=new List<string>();
        static void Free(nint o)=>((delegate* unmanaged<nint,uint>)(*(nint**)o)[2])(o);
        if(CreateDXGIFactory1(new("770aae78-f26f-4dba-a829-253c83d1b387"),out nint factory)<0)return names;
        byte* about=stackalloc byte[96]; // Name, place, attached, rotation and handle
        try
        {
            for(uint a=0;a<32;a++)
            {
                nint card;
                if(((delegate* unmanaged<nint,uint,nint*,int>)(*(nint**)factory)[12])(factory,a,&card)<0)break;
                try
                {
                    for(uint o=0;o<32;o++)
                    {
                        nint output;
                        if(((delegate* unmanaged<nint,uint,nint*,int>)(*(nint**)card)[7])(card,o,&output)<0)break;
                        if(((delegate* unmanaged<nint,byte*,int>)(*(nint**)output)[7])(output,about)>=0&&*(int*)(about+80)!=0)
                            names.Add(new string((char*)about,0,32).Split('\0')[0]);
                        Free(output);
                    }
                }
                finally{Free(card);}
            }
        }
        finally{Free(factory);}
        return names;
    }
    internal static DesktopScreen[] Read()
    {
        var keys=Switches();
        return [..DesktopHost.Monitors().Select(s=>s with{Key=keys.IndexOf(s.Name)})];
    }
    // Runs in the session that is on the screen, because the service itself sees no monitors.
    internal static int Run(string pipeName)
    {
        SetProcessDpiAwarenessContext(-4);
        using var pipe=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous);
        pipe.Connect(10000);
        // A byte asks for a change on the screen. Nothing means that the service is gone.
        var word=pipe.ReadAsync(new byte[1]).AsTask();
        DesktopScreen[]? told=null,seen=null;
        long read=0;
        try
        {
            while(true)
            {
                if(word.IsCompleted)
                {
                    if(word.Result==0)break;
                    word=pipe.ReadAsync(new byte[1]).AsTask();
                    Speck.Show(DesktopHost.Monitors(),word);
                }
                var plain=DesktopHost.Monitors();
                if(seen==null||!plain.SequenceEqual(seen)||Environment.TickCount64-read>5000)
                {
                    seen=plain;read=Environment.TickCount64;
                    var now=Read();
                    if(told==null||!now.SequenceEqual(told))
                    {
                        DesktopWire.Write(pipe,DesktopWire.Screens,JsonSerializer.SerializeToUtf8Bytes(now),default).GetAwaiter().GetResult();
                        told=now;
                    }
                }
                word.Wait(500);
            }
        }
        catch(Exception ex)when(ex is IOException or AggregateException or ObjectDisposedException){}
        return 0;
    }
    internal static void Check()
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Monitors of this PC: "+what);}
        var all=Read();
        Require(all.Select(s=>s.Number).Distinct().Count()==all.Length&&all.All(s=>s.Number>0),"every monitor has its own number");
        DesktopScreen[] two=[new("a",0,0,1920,1080,true,1,0),new("b",-1280,-200,1280,1024,false,2,1)];
        Require(ShownMonitor.Find(two,(1280,200))==0&&ShownMonitor.Find(two,(0,0))==1&&ShownMonitor.Find(two,(5,5))==-1&&ShownMonitor.Find(two,null)==0,"finds the one that Sunshine shows");
        Require(Speck.Show(DesktopHost.Monitors(),Task.Delay(Timeout.Infinite),2)==all.Length,"a changing dot on every monitor");
        // The helper as the service uses it: tells the monitors, changes the screen when asked, and ends with the service.
        string name=Pipe+Guid.NewGuid().ToString("N");
        var server=DesktopRelay.Private(name);
        int before=Speck.Times;
        var helper=Task.Run(()=>Run(name));
        Require(server.WaitForConnectionAsync().Wait(5000),"the helper connects");
        using(var limit=new CancellationTokenSource(5000))Require(JsonSerializer.Deserialize<DesktopScreen[]>(DesktopWire.Read(server,1<<16,limit.Token).Result.Body)!.Length==all.Length,"the helper tells the monitors");
        server.WriteByte(1);
        for(int i=0;i<50&&Speck.Times==before;i++)Thread.Sleep(100);
        server.Dispose();
        Require(Speck.Times==before+1&&helper.Wait(5000),"changes the screen when asked, and ends");
        string file=Path.GetTempFileName();
        try
        {
            File.WriteAllText(file,"Offset             : 9x9\n");
            var log=new ShownMonitor(file);
            Require(log.Read()==null,"ignores an earlier session");
            File.AppendAllText(file,"[x]: Info: \nCapture size       : 1920x1080\nOffset             : 1280x200\nVirtual Desktop    : 3200x1280\nOffset             : 0x");
            Require(log.Read()==(1280,200)&&log.Starts==1,"reads a place");
            File.AppendAllText(file,"0\n");
            Require(log.Read()==(0,0),"waits for the whole line");
            File.WriteAllText(file,"Offset             : 7x8\n");
            Require(log.Read()==(7,8)&&log.Starts==3,"a new log");
        }
        finally{File.Delete(file);}
    }
}

// Sunshine sends a black picture until something on the desktop changes. On a PC that nobody uses, that can take
// until the first click. So a dot of two pixels in a corner of every monitor changes for a moment when it starts.
internal sealed class Speck : Form
{
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint window,nint after,int x,int y,int w,int h,uint flags);
    Speck(){FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;StartPosition=FormStartPosition.Manual;AutoScaleMode=AutoScaleMode.None;Text="Lantern";}
    protected override bool ShowWithoutActivation=>true;
    // On top, out of the way of the mouse and the keyboard, and in no list of windows.
    protected override CreateParams CreateParams{get{var p=base.CreateParams;p.ExStyle|=0x08000000|0x80000|0x20|0x80|8;return p;}}
    internal static int Times;
    internal static int Show(DesktopScreen[] all,Task stop,int turns=33)
    {
        var made=new List<Speck>();
        Times++;
        try
        {
            foreach(var s in all)
            {
                var one=new Speck{Opacity=0.99,Bounds=new(s.X+s.W-2,s.Y+s.H-2,2,2),BackColor=Color.Black};
                made.Add(one);one.Show();
                SetWindowPos(one.Handle,-1,s.X+s.W-2,s.Y+s.H-2,2,2,0x10);
            }
            for(int i=0;i<turns&&!stop.IsCompleted;i++)
            {
                foreach(var one in made){one.BackColor=i%2==0?Color.FromArgb(24,24,24):Color.Black;one.Update();}
                Application.DoEvents();Thread.Sleep(150);
            }
            return made.Count(m=>m.Visible&&m.Size==new Size(2,2));
        }
        finally{foreach(var one in made)one.Dispose();}
    }
}

// Sunshine tells only its log which monitor it shows. Places count from the top left corner of all monitors.
internal sealed partial class ShownMonitor(string file)
{
    [GeneratedRegex(@"^Offset\s*: (-?\d{1,7})x(-?\d{1,7})\r?$",RegexOptions.Multiline)] private static partial Regex Places();
    long at=File.Exists(file)?new FileInfo(file).Length:0;
    (int X,int Y)? place;
    internal int Starts{get;private set;} // How often it began to show a monitor
    internal (int X,int Y)? Read()
    {
        try
        {
            using var log=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(log.Length<at)at=0; // Sunshine started again
            if(log.Length==at)return place;
            log.Position=at;
            var bytes=new byte[Math.Min(log.Length-at,1<<20)];
            int read=log.ReadAtLeast(bytes,bytes.Length,false),whole=read==0?0:Array.LastIndexOf(bytes,(byte)'\n',read-1)+1;
            if(whole==0){if(read==1<<20)at+=read;return place;}
            at+=whole;
            var found=Places().Matches(System.Text.Encoding.UTF8.GetString(bytes,0,whole));
            Starts+=found.Count;
            if(found.LastOrDefault() is {} m)place=(int.Parse(m.Groups[1].Value),int.Parse(m.Groups[2].Value));
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
        return place;
    }
    // Sunshine begins with the first one that it counts.
    internal static int Find(DesktopScreen[] all,(int X,int Y)? place)
    {
        if(all.Length==0)return -1;
        if(place is not {} p)return Array.FindIndex(all,s=>s.Key==0);
        int left=all.Min(s=>s.X),top=all.Min(s=>s.Y);
        return Array.FindIndex(all,s=>s.X-left==p.X&&s.Y-top==p.Y);
    }
}

// The service's part. Tells the Controller and the round X which monitor is shown, for as long as the session lasts.
internal sealed class MonitorWatch(ILaunch launch,string log,Func<DesktopScreens,Task> tell,Action<string?> showing)
{
    readonly ShownMonitor shown=new(log);
    internal async Task Run(CancellationToken ct)
    {
        while(true)
        {
            try{await Round(ct);}
            catch(Exception ex)when(!ct.IsCancellationRequested&&ex is IOException or OperationCanceledException or Win32Exception or InvalidOperationException or ArgumentException or JsonException){}
            await Task.Delay(1000,ct);
        }
    }
    async Task Round(CancellationToken ct)
    {
        if(launch.Console is not uint id)return;
        string name=MonitorHost.Pipe+Guid.NewGuid().ToString("N");
        using var server=DesktopRelay.Private(name);
        using var helper=launch.Monitors(id,name);
        try
        {
            using(var wait=CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                wait.CancelAfter(15000);
                await server.WaitForConnectionAsync(wait.Token);
            }
            DesktopScreen[]? all=null;
            DesktopScreens? told=null;
            int starts=0;
            var next=DesktopWire.Read(server,1<<16,ct);
            while(launch.Console==id)
            {
                // Often enough that the mouse does not wait for it when it goes to the next monitor.
                await Task.WhenAny(next,Task.Delay(30,ct));
                ct.ThrowIfCancellationRequested();
                if(next.IsCompleted)
                {
                    all=JsonSerializer.Deserialize<DesktopScreen[]>((await next).Body);
                    next=DesktopWire.Read(server,1<<16,ct);
                }
                if(all==null)continue;
                int current=ShownMonitor.Find(all,shown.Read());
                if(shown.Starts!=starts){starts=shown.Starts;await server.WriteAsync(new byte[]{1},ct);}
                if(told!=null&&told.Current==current&&ReferenceEquals(told.Screens,all))continue;
                told=new(all,current);
                showing(current<0?null:all[current].Name);
                await tell(told);
            }
        }
        finally{try{helper.Kill();}catch(Exception ex)when(ex is InvalidOperationException or Win32Exception){}}
    }
}
