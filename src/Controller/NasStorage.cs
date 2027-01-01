using System.Drawing.Drawing2D;
using System.Text.RegularExpressions;
using Renci.SshNet;

namespace Lantern;

// Trouble says when the volume runs without all its drives. Null when the NAS did not say.
internal sealed record Volume(string Mount,long Size,long Used,long Free,string? Trouble=null);

// What df and the kernel said about a NAS. Reading it changes nothing there and needs no extra rights.
internal sealed partial record StorageReading(Volume[] Volumes,DateTime At,int? Heat=null)
{
    internal long Size=>Volumes.Sum(v=>v.Size);
    internal long Used=>Volumes.Sum(v=>v.Used);
    internal long Free=>Volumes.Sum(v=>v.Free);
    // Linux may keep a part back for itself, so this is the share of what can be used.
    internal static double Share(long used,long free)=>used+free<=0?0:Math.Clamp((double)used/(used+free),0,1);
    internal double Full=>Share(Used,Free);

    // One command in the sign-in that reads the storage, so nothing calls the NAS more often than before.
    const string Split="--lantern--",Ask="env LC_ALL=C df -Pk 2>/dev/null || env LC_ALL=C df -k 2>/dev/null; echo "+Split+"; cat /proc/mdstat 2>/dev/null; echo "+Split+"; cat /sys/class/hwmon/hwmon*/temp*_input /sys/class/thermal/thermal_zone*/temp 2>/dev/null; true";
    [GeneratedRegex(@"^(md\w+)\s*:\s*active.*$")] private static partial Regex ArrayLine();
    [GeneratedRegex(@"\[(\d+)/(\d+)\]\s+\[[U_]+\]")] private static partial Regex ArrayParts();
    // The arrays of Linux, with what is wrong with them. Some NAS keep room for drives in their own small
    // arrays, so only the arrays that hold a volume count.
    internal static Dictionary<string,string> Arrays(string text)
    {
        var found=new Dictionary<string,string>();
        string name="";
        bool failed=false;
        foreach(string line in text.Split('\n').Select(l=>l.Trim()))
        {
            if(ArrayLine().Match(line) is {Success:true} a){name="/dev/"+a.Groups[1].Value;failed=line.Contains("(F)");continue;}
            if(name=="")continue;
            if(ArrayParts().Match(line) is {Success:true} p&&int.TryParse(p.Groups[1].Value,out int all)&&int.TryParse(p.Groups[2].Value,out int there))
            {
                found[name]=there<all||failed?$"{Math.Min(there,all)} of {all} drives work.":"";
            }
            else if(found.GetValueOrDefault(name) is {Length:>0}&&(line.Contains("recovery =")||line.Contains("resync =")))found[name]+=" It is being rebuilt.";
        }
        return found;
    }
    // In thousandths of a degree. Sensors that are not connected show nonsense.
    internal static int? Warmest(string text)
    {
        var all=text.Split('\n').Select(l=>long.TryParse(l.Trim(),out long t)?t/1000:0).Where(t=>t is >0 and <125).ToArray();
        return all.Length==0?null:(int)all.Max();
    }

    [GeneratedRegex(@"^(\S.*?)\s+(\d+)\s+(\d+)\s+(-?\d+)\s+\d+%\s+(/.*)$")] private static partial Regex Line();
    [GeneratedRegex(@"^/volume[1-9]\d*$")] private static partial Regex Numbered();

    internal static Volume[] Parse(string text,Dictionary<string,string>? arrays=null)
    {
        var found=new List<(string Device,Volume Volume)>();
        string held="";
        foreach(string raw in text.Split('\n'))
        {
            string line=(held+raw).TrimEnd();
            // Without -P, a long device name pushes its numbers to the next line.
            held=line.Length>0&&!line.Any(char.IsWhiteSpace)?line+" ":"";
            if(Line().Match(line) is not {Success:true} m)continue;
            if(!long.TryParse(m.Groups[2].Value,out long size)||!long.TryParse(m.Groups[3].Value,out long used)||!long.TryParse(m.Groups[4].Value,out long free))continue;
            if(size is <=0 or >long.MaxValue/1024/1024||used<0||used>size||free>size)continue;
            string mount=new(m.Groups[5].Value.Where(c=>!char.IsControl(c)).Take(80).ToArray());
            found.Add((m.Groups[1].Value,new(mount,size*1024,used*1024,Math.Max(0,free)*1024)));
        }
        // ASUSTOR and Synology call their volumes /volume1 and up. /volume0 is the system's own small one.
        var volumes=found.Where(f=>Numbered().IsMatch(f.Volume.Mount)).ToArray();
        if(volumes.Length==0)
            volumes=[..found.Where(f=>f.Device.StartsWith("/dev/")&&!f.Device.StartsWith("/dev/loop")&&!f.Volume.Mount.StartsWith("/boot")&&f.Volume.Size>=1L<<30)];
        // Shared folders repeat the volume that they are on.
        return [..volumes.GroupBy(f=>f.Device).Select(g=>g.MinBy(f=>f.Volume.Mount.Length).Volume with{Trouble=arrays?.GetValueOrDefault(g.Key)}).OrderBy(v=>v.Mount.Length).ThenBy(v=>v.Mount,StringComparer.Ordinal)];
    }
    internal static async Task<StorageReading> Read(SshClient client,CancellationToken ct)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(15_000);
        try
        {
            using var ask=client.CreateCommand(Ask);
            await ask.ExecuteAsync(limit.Token).ConfigureAwait(false);
            var parts=ask.Result.Split(Split);
            var volumes=Parse(parts[0],parts.Length>1?Arrays(parts[1]):null);
            return volumes.Length>0?new(volumes,DateTime.Now,parts.Length>2?Warmest(parts[2]):null):throw new SshProblem("Signed in, but the NAS did not say how much storage it has.");
        }
        catch(Exception ex)when(ex is Renci.SshNet.Common.SshException or OperationCanceledException or IOException or InvalidOperationException)
        {
            ct.ThrowIfCancellationRequested();
            throw new SshProblem("Signed in, but the storage could not be read. This account may not run commands.");
        }
    }
    // Counts the way Windows does, so 1 TB is 1024 GB.
    internal static string Amount(long bytes)
    {
        string[] units=["bytes","KB","MB","GB","TB","PB"];
        double value=bytes;int i=0;
        while(value>=1000&&i<units.Length-1){value/=1024;i++;}
        return i==0?$"{bytes:N0} bytes":$"{(value>=100?Math.Round(value).ToString("N0"):value>=10?value.ToString("N1"):value.ToString("N2"))} {units[i]}";
    }
}

// The ring and the NAS icon, for the card and the window.
internal static class StorageLook
{
    internal static readonly Color Used=Color.FromArgb(196,164,255),Free=Color.FromArgb(58,60,84),Amber=Color.FromArgb(255,191,98),Bad=Color.FromArgb(255,130,150);
    internal static Color For(double full)=>full>=0.97?Bad:full>=0.9?Amber:Used;
    internal static void Ring(Graphics g,Rectangle r,float thick,double full,Color color)
    {
        var inner=RectangleF.Inflate(r,-thick/2,-thick/2);
        using var rest=new Pen(Free,thick);
        g.DrawEllipse(rest,inner);
        if(full<=0)return;
        using var part=new Pen(color,thick);
        // A sliver stays visible, and only a full NAS closes the ring.
        g.DrawArc(part,inner,-90,(float)Math.Clamp(full*360,3,full>=1?360:357));
    }
    // A box with four drive bays, each with its light.
    internal static void Icon(Graphics g,Rectangle r,Color color)
    {
        float w=r.Width/11f,gap=w*0.9f;
        using var pen=new Pen(color,Math.Max(1.4f,r.Width/14f)){LineJoin=LineJoin.Round};
        g.DrawRectangle(pen,r.X,r.Y,r.Width,r.Height);
        using var fill=new SolidBrush(color);
        float bay=(r.Width-gap*5)/4;
        for(int i=0;i<4;i++)
        {
            float x=r.X+gap+i*(bay+gap);
            using var soft=new SolidBrush(Color.FromArgb(110,color));
            g.FillRectangle(soft,x,r.Y+r.Height*0.2f,bay,r.Height*0.42f);
            g.FillRectangle(fill,x,r.Y+r.Height*0.72f,bay,Math.Max(1.4f,r.Height*0.1f));
        }
    }
}

// The details behind the ring on the card.
internal sealed class StorageWindow : SupportForm
{
    readonly Panel view=Shelf.DarkBars(new Panel{AutoScroll=true});
    readonly Label state;
    readonly Button again;
    readonly string name;
    StorageReading? now;
    int S(int v)=>v*DeviceDpi/96;
    sealed class Sheet:Control{internal Sheet(){DoubleBuffered=true;SetStyle(ControlStyles.ResizeRedraw,true);}}
    readonly Sheet sheet=new();
    internal StorageWindow(string nas,StorageReading? known,string? problem,Func<Task<(StorageReading? Reading,string? Problem)>> read):base("Storage on "+nas,460)
    {
        name=nas;MinimizeBox=false;
        Place(view,0,16,560,350);
        view.Controls.Add(sheet);
        sheet.Paint+=(_,e)=>Draw(e.Graphics);
        state=Place(new Label{ForeColor=Color.Gainsboro,TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false,AutoEllipsis=true},24,384,280,36);
        again=Make("Read again",async(_,_)=>{
            again!.Enabled=false;state.Text="Reading…";
            var (reading,wrong)=await read();
            if(IsDisposed)return;
            again.Enabled=true;Set(reading,wrong);
        });
        var close=Make("Close",(_,_)=>Close(),true);
        Y=380;Foot(again,close);
        CancelButton=close;
        Load+=(_,_)=>Set(known,problem);
        Shown+=(_,_)=>{if(known==null)again.PerformClick();};
    }
    void Set(StorageReading? reading,string? problem)
    {
        now=reading;
        state.ForeColor=problem==null?Color.Gainsboro:StorageLook.Amber;
        state.Text=problem??(now==null?"Not read yet":"Read "+(now.At.Date==DateTime.Today?"today at ":now.At.ToString("d")+" ")+now.At.ToString("t"));
        int extra=now is {Volumes.Length:>1}?now.Volumes.Length:0;
        int height=S(224+(extra==0?0:14+extra*56));
        bool scroll=height>view.ClientSize.Height;
        sheet.Bounds=new(0,0,view.Width-(scroll?SystemInformation.VerticalScrollBarWidth:0),height);
        sheet.Invalidate();
    }
    void Draw(Graphics g)
    {
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using var plain=new Font("Segoe UI",10);
        using var bold=new Font("Segoe UI",10,FontStyle.Bold);
        using var big=new Font("Segoe UI",16,FontStyle.Bold);
        void Say(string text,Font font,int x,int y,int width,Color color,TextFormatFlags side=TextFormatFlags.Left)=>
            TextRenderer.DrawText(g,text,font,new Rectangle(S(x),S(y),S(width),S(30)),color,side|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.VerticalCenter);
        Shelf.Fill(g,new(S(24),S(6),S(44),S(44)),S(12),Shelf.DarkPurple);
        StorageLook.Icon(g,new(S(33),S(18),S(26),S(19)),Accent);
        Say(name,big,84,13,450,Color.White);
        if(now==null)return;
        var color=StorageLook.For(now.Full);
        StorageLook.Ring(g,new(S(28),S(58),S(150),S(150)),S(22),now.Full,color);
        Say($"{now.Full:P0}",big,28,110,150,Color.White,TextFormatFlags.HorizontalCenter);
        Say("used",plain,28,134,150,Color.Gainsboro,TextFormatFlags.HorizontalCenter);
        void Row(int y,string label,long bytes,Color? dot)
        {
            if(dot is {} c){using var b=new SolidBrush(c);g.FillEllipse(b,S(208),S(y+9),S(12),S(12));}
            Say(label,plain,230,y,80,Color.Gainsboro);
            Say($"{bytes:N0} bytes",plain,290,y,176,Color.Gainsboro,TextFormatFlags.Right);
            Say(StorageReading.Amount(bytes),bold,466,y,66,Color.White,TextFormatFlags.Right);
        }
        Row(74,"Used",now.Used,color);
        Row(108,"Free",now.Free,StorageLook.Free);
        using(var line=new Pen(StorageLook.Free))g.DrawLine(line,S(208),S(147),S(532),S(147));
        Row(156,"Capacity",now.Size,null);
        if(now.Volumes.Length<2)return;
        for(int i=0;i<now.Volumes.Length;i++)
        {
            var v=now.Volumes[i];
            int y=232+i*56;
            double full=StorageReading.Share(v.Used,v.Free);
            Say(v.Mount,bold,28,y,200,Color.White);
            Say($"{StorageReading.Amount(v.Used)} used, {StorageReading.Amount(v.Free)} free of {StorageReading.Amount(v.Size)}",plain,190,y,342,Color.Gainsboro,TextFormatFlags.Right);
            Shelf.Fill(g,new(S(28),S(y+32),S(504),S(8)),S(4),StorageLook.Free);
            if(full>0)Shelf.Fill(g,new(S(28),S(y+32),Math.Max(S(8),(int)(S(504)*full)),S(8)),S(4),StorageLook.For(full));
        }
    }
    // Laid out like ASUSTOR's own list, with the numbers made up.
    internal const string Sample="""
        Filesystem           1024-blocks    Used Available Capacity Mounted on
        tmpfs                   450000      1200    448800   1% /tmp
        /dev/md0               2030400    650000   1275000  34% /volume0
        /dev/loop0               60000     60000         0 100% /share
        /dev/md1            11651000000 6874000000 4776000000  60% /volume1
        /dev/md1            11651000000 6874000000 4776000000  60% /share/Public
        /dev/md2             1952420860  29500000 1922920860   2% /volume2
        """;
    internal static void Check()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("NAS storage: "+what);}
        var v=StorageReading.Parse(Sample);
        Require(v.Length==2&&v[0] is {Mount:"/volume1",Size:11651000000L*1024,Free:4776000000L*1024}&&v[1].Mount=="/volume2","volumes once each, without the system's own");
        var other=StorageReading.Parse("Filesystem 1K-blocks Used Available Use% Mounted on\nudev 4000000 0 4000000 0% /dev\n/dev/mapper/a-very-long-name\n   200000000 50000000 140000000 27% /\n/dev/sda1 500000 100 499900 1% /boot/efi\n//pc/my share 900000000 1 899999999 1% /mnt/pc\n");
        Require(other is [{Mount:"/",Used:50000000L*1024}],"any other Linux, with a wrapped line");
        Require(StorageReading.Parse("sh: df: not found\n").Length==0&&StorageReading.Parse("/dev/md1 99999999999999999999 1 1 1% /volume1\n/dev/md1 5 9 1 1% /volume1").Length==0,"nonsense is refused");
        const string raid="Personalities : [raid1] [raid6]\nmd1 : active raid5 sda4[0] sdb4[1](F) sdc4[2]\n      11 blocks super 1.2 level 5, 64k chunk, algorithm 2 [3/2] [U_U]\n      [==>..]  recovery = 12.6% (1/2) finish=1min\n\nmd2 : active raid1 sdd4[0] sde4[1]\n      5 blocks super 1.2 [2/2] [UU]\n\nmd0 : active raid1 sda2[0] sdb2[1]\n      2 blocks super 1.2 [4/2] [UU__]\n\nunused devices: <none>\n";
        var arrays=StorageReading.Arrays(raid);
        var parts=StorageReading.Parse(Sample,arrays);
        Require(parts[0].Trouble=="2 of 3 drives work. It is being rebuilt."&&parts[1].Trouble==""&&StorageReading.Arrays("").Count==0,"a volume without all its drives");
        Require(StorageReading.Warmest("48000\n-1000\n\nx\n61500\n255000\n")==61&&StorageReading.Warmest("")==null,"the warmest sensor");
        Require(StorageReading.Amount(1_999_278_960_640)=="1.82 TB"&&StorageReading.Amount(1023)=="1.00 KB"&&StorageReading.Amount(12)=="12 bytes","amounts");
        var reading=new StorageReading(v,DateTime.Now);
        foreach(var (known,file) in new[]{(reading,"storage.local.png"),(reading with{Volumes=v[..1]},"storage-one.local.png")})
        {
            using var form=new StorageWindow("Home NAS",known,null,()=>Task.FromResult<(StorageReading?,string?)>((known,"The NAS did not answer."))){Opacity=0,ShowInTaskbar=false};
            form.Show();Application.DoEvents();
            using(var shot=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));shot.Save(file);}
            form.again.PerformClick();
            Require(form.state.Text=="The NAS did not answer."&&form.again.Enabled,"says what went wrong");
        }
    }
}

sealed partial class Dashboard
{
    // By address. The last reading stays on the card, with its time, when a newer one fails.
    readonly Dictionary<string,(StorageReading? Reading,string? Problem)> storage=new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> readingStorage=new(StringComparer.OrdinalIgnoreCase);
    // A refused sign-in is not repeated by itself, because a NAS may block this PC after a few of them.
    readonly HashSet<string> heldStorage=new(StringComparer.OrdinalIgnoreCase);
    readonly System.Windows.Forms.Timer storageTimer=new(){Interval=900_000};
    CancellationTokenSource storageStop=new();
    void InitStorage()
    {
        storageTimer.Tick+=(_,_)=>ReadAllStorage();
        storageTimer.Start();
        Disposed+=(_,_)=>{storageTimer.Dispose();storageStop.Cancel();};
    }
    void ReadAllStorage(){foreach(var s in linux.Where(s=>s.Nas&&!Resting(s)).ToArray())_=ReadStorage(s,false);}
    void StopStorage(){storageStop.Cancel();storageStop=new();}
    async Task ReadStorage(SshSystem system,bool asked)
    {
        string at=system.Address;
        if(covered||IsDisposed||safe?.Find(at) is not {} item)return;
        // Without the owner password there is nothing to sign in with.
        if(item.Owned&&!OwnerLock.Unlocked||!asked&&heldStorage.Contains(at)||!readingStorage.Add(at))return;
        var ct=storageStop.Token;
        StorageReading? reading=null;
        string? problem=null;
        bool refused=false;
        HealthChanged();
        try
        {
            // Not a use of Lantern, so it does not put off the automatic lock.
            var secret=SshSafe.Unpack(item,false);
            reading=await Task.Run(async()=>{
                using var client=await SshAccess.Open(system,item.User,secret,item.HostKey,i=>new SshClient(i),ct);
                return await StorageReading.Read(client,ct);
            });
        }
        catch(OperationCanceledException){}
        catch(OwnerLockedException){}
        catch(SshHostKeyException ex){refused=true;problem=ex.Changed?"The NAS shows a different key. Choose Change sign-in to check it.":"Choose Change sign-in to check the key of the NAS.";}
        catch(SshRefused ex){refused=true;problem=ex.Message;Rest(system,ex);heldStorage.Remove(at);}
        catch(SshBlocked ex)
        {
            problem=ex.Message;Rest(system,ex);
            ActivityLog.Add(ActivityLog.Session,system.Name,"Read storage as "+item.User,problem,true,ex.Why);
        }
        catch(Exception ex)when(ex is SshProblem or InvalidDataException){problem=ex.Message;refused=ex is InvalidDataException;}
        finally{readingStorage.Remove(at);}
        if(IsDisposed||ct.IsCancellationRequested||!linux.Contains(system)||safe?.Find(at)!=item){HealthChanged();return;}
        if(reading!=null)
        {
            heldStorage.Remove(at);resting.Remove(at);
            linuxHealth[system]=new(Health.Online,DateTime.Now);
            storage[at]=(reading,null);
            HearStorage(system,reading);
        }
        else if(problem!=null)
        {
            storage[at]=(storage.GetValueOrDefault(at).Reading,problem);
            if(refused&&heldStorage.Add(at))ActivityLog.Add(ActivityLog.Session,system.Name,"Read storage as "+item.User,problem,true);
        }
        HealthChanged();
    }
    // Against a server that has shut this PC out.
    internal static async Task TestRest(string folder,SshSystem system,SshSignIn item)
    {
        using var window=new Dashboard(false);
        window.safe=new(Path.Combine(folder,"rest-signins.json"));
        window.linux.Add(system);window.safe.Set(system.Address,item);
        await window.ReadStorage(system,false);
        if(window.storage[system.Address].Problem?.Contains("blocking")!=true||!window.Resting(system))throw new InvalidOperationException("NAS card: blocked");
        window.ReadAllStorage();window.CheckLinux();
        await Task.Delay(500);
    }
    // What Lantern does by itself in an hour, and Refresh, against a server that shuts out whoever leaves without a sign-in.
    internal static async Task TestHour(string folder,SshSystem system,SshSignIn item)
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("NAS hour: "+what);}
        using var window=new Dashboard(false);
        window.safe=new(Path.Combine(folder,"hour-signins.json"));
        window.linux.Add(system);
        await window.CheckSsh(system);
        Require(window.SshHealth(system).State==Health.Online,"online without a sign-in");
        window.safe.Set(system.Address,item);
        for(int minutes=0;minutes<=60;minutes+=5)
        {
            await window.CheckSsh(system);
            if(minutes%15==0)await window.ReadStorage(system,false);
            var (reading,problem)=window.storage.GetValueOrDefault(system.Address);
            Require(reading!=null&&problem==null&&window.SshHealth(system).State==Health.Online,$"minute {minutes}: {problem}");
        }
        // A server on the internet that ignores ping.
        var far=system with{Nas=false,Host="far.example"};
        Require(window.Judge(far,false,new(Health.Checking))==Health.Unknown&&window.Judge(far,false,new(Health.Online,DateTime.Now))==Health.Online&&
            window.Judge(far,false,new(Health.Online,DateTime.Now.AddHours(-1)))==Health.Unknown,"ignoring ping is not unreachable");
        Require(window.Judge(far,true,new(Health.Unknown))==Health.Online&&window.Judge(far,false,new(Health.Online))==Health.Gone&&window.Judge(system with{Host="nas.example"},false,new(Health.Checking))==Health.Gone,"silence after an answer is");
        window.linux.Add(far with{Host="127.0.0.1",Name="Plain Linux"});
        // Refresh does both at once.
        window.CheckLinux();await window.ReadStorage(system,false);
        // Turned away: red until the pause is over, although ping still answers.
        window.Rest(system,new SshBlocked("x"));
        await window.CheckSsh(system);
        Require(window.SshHealth(system).State==Health.Silent,"stays red after a refusal");
    }
    // The card's own reading against the throwaway server of the SSH test.
    internal static async Task TestStorage(string folder,SshSystem system,SshSignIn good,SshSignIn bad,Func<int> attempts)
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("NAS card: "+what);}
        using var window=new Dashboard(false);
        window.safe=new(Path.Combine(folder,"nas-signins.json"));
        system=system with{Nas=true};
        window.linux.Add(system);
        (StorageReading? Reading,string? Problem) Now()=>window.storage.GetValueOrDefault(system.Address);
        await window.ReadStorage(system,false);
        Require(Now()==default,"nothing without a sign-in");
        window.safe.Set(system.Address,good);
        await window.ReadStorage(system,false);
        Require(Now() is {Reading.Volumes.Length:1,Problem:null},"reads by itself: "+Now().Problem);
        window.safe.Set(system.Address,bad);
        await window.ReadStorage(system,false);
        int after=attempts();
        Require(Now() is {Reading:not null,Problem:not null},"keeps the last numbers and says what is wrong");
        await window.ReadStorage(system,false);
        Require(attempts()==after,"a refused sign-in is not tried again by itself");
        await window.ReadStorage(system,true);
        Require(attempts()>after,"asking tries again");
        window.safe.Set(system.Address,good);window.ForgetStorage(system.Address);
        var busy=window.ReadStorage(system,false);window.StopStorage();await busy;
        Require(Now()==default,"locking stops a reading");
        window.covered=true;after=attempts();
        await window.ReadStorage(system,true);
        Require(Now()==default&&attempts()==after,"locked means no reading");
    }
    void ForgetStorage(string address){storage.Remove(address);heldStorage.Remove(address);}
    void OpenStorage(SshSystem system)
    {
        if(!SafeReady())return;
        if(safe!.Find(system.Address)==null){SetSignIn(system);if(safe.Find(system.Address)==null)return;}
        var (reading,problem)=storage.GetValueOrDefault(system.Address);
        using var window=new StorageWindow(system.Name,reading,problem,async()=>{
            // One that is under way counts too.
            if(readingStorage.Contains(system.Address))while(readingStorage.Contains(system.Address))await Task.Delay(50);
            else await ReadStorage(system,true);
            return storage.GetValueOrDefault(system.Address);
        });
        window.ShowDialog(this);
    }
}
