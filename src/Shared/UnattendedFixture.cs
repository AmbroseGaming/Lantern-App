using System.Diagnostics;

namespace Lantern;

// Loopback only, with disposable profiles. The real agent, protocol and desktop helper run
// without the Windows service, so no administrator rights are needed.
internal static class UnattendedFixture
{
    const string Quiet="Lantern sample quiet",Asks="Lantern sample asks",Fails="Lantern sample fails",Fixed="Lantern sample fixed";
    const string SampleName="Lantern sample setup.exe",ClosePassword="close it please";
    static readonly byte[] Pretend=[0xFF,0xD8,0xFF,1,2,3,4,5];
    static void Require(bool ok,string what){if(!ok){Console.Error.WriteLine("Unattended check: "+what);throw new InvalidDataException(what);}}
#if WORKSTATION
    sealed class LocalLaunch(string pipe) : ILaunch
    {
        internal int Notices,Refused;
        public uint? Console=>1;
        public uint[] Users()=>[1];
        public Process Desktop(uint session,string pipe,bool control)=>
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!,$"--desktop {pipe} {(control?"control":"view")}"){UseShellExecute=false,CreateNoWindow=true})!;
        public Process Monitors(uint session,string pipe)=>
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!,$"{MonitorHost.Argument} {pipe}"){UseShellExecute=false,CreateNoWindow=true})!;
        public Process Stream(uint session,string exe,string arguments)=>
            Process.Start(new ProcessStartInfo(exe,arguments){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(exe)!})!;
        public bool StreamAccess(bool open,string exe,int port)=>true;
        internal readonly List<string> Opened=[];
        // Stands in for the signed-in user's helper. The sample is not a real program and never runs.
        public Process? Open(uint session,string installer)
        {
            lock(Opened)Opened.Add(installer);
            using var made=Process.Start(new ProcessStartInfo("ping.exe","-n 2 127.0.0.1"){CreateNoWindow=true,UseShellExecute=false})!;
            return Process.GetProcessById(made.Id);
        }
        internal required ProgramPlace Programs;
        public string? Sid(uint session)=>Programs.Sid;
        internal int Trays,PcRestarts,LanternRestarts;
        public string? RestartPc(string controller){Interlocked.Increment(ref PcRestarts);return null;}
        public void RestartLantern()=>Interlocked.Increment(ref LanternRestarts);
        public void Tray(uint session)=>Interlocked.Increment(ref Trays);
        public Process? Run(uint? session,string program,string arguments)
        {
            Require(session==1,"a user's program is removed as that user");
            return Process.Start(new ProcessStartInfo(program,arguments){UseShellExecute=false,CreateNoWindow=true});
        }
        // Without a real program: the helper only says what it was given.
        internal readonly List<string> Started=[];
        public Process? Start(uint session,string order)
        {
            lock(Started)Started.Add(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(order)));
            int code=Started.Count==1?0:1223;
            return Process.Start(new ProcessStartInfo("cmd.exe","/c exit "+code){UseShellExecute=false,CreateNoWindow=true});
        }
        // Stands in for the window on the PC and the person who clicks through the uninstaller.
        public Process? OpenUninstaller(uint session,string key)
        {
            using var item=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Programs.Path+"\\"+key.Split('|')[1]);
            var command=Removals.Split((string)item!.GetValue("UninstallString")!)!.Value;
            return Process.Start(new ProcessStartInfo(command.Program,command.Arguments){UseShellExecute=false,CreateNoWindow=true});
        }
        public Process? Notice(uint session,string kind,string controller)
        {
            Interlocked.Increment(ref Notices);
            // Someone at the PC tries to stop every session that does not show its screen.
            if(!Sessions.OnScreen(kind)&&Agent.Ask("end",pipe).GetAwaiter().GetResult() is {Ok:false})Interlocked.Increment(ref Refused);
            return Process.GetCurrentProcess();
        }
    }
    // Made-up programs in a list of their own, which Windows does not show. Their uninstallers only delete their own entry.
    static ProgramPlace SamplePrograms()
    {
        string path=@"Software\LanternTest-"+Guid.NewGuid().ToString("N");
        using var home=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(path);
        void Add(string id,string name,params (string Name,object Value)[] values)
        {
            using var key=home.CreateSubKey(id);
            key.SetValue("DisplayName",name);key.SetValue("DisplayVersion","1.0");
            foreach(var (n,v) in values)key.SetValue(n,v);
        }
        string Delete(string id)=>$"reg.exe delete \"HKCU\\{path}\\{id}\" /f";
        Add("quiet",Quiet,("QuietUninstallString",Delete("quiet")),("UninstallString",@"C:\Missing\setup.exe"));
        Add("ask",Asks,("UninstallString",Delete("ask")));
        Add("fails",Fails,("QuietUninstallString",Delete("nothing-here")));
        Add("fixed",Fixed,("UninstallString",Delete("fixed")),("NoRemove",1));
        Add("self","Lantern Workstation",("UninstallString",Delete("self")));
        using var me=System.Security.Principal.WindowsIdentity.GetCurrent();
        return new("test",Microsoft.Win32.RegistryHive.CurrentUser,Microsoft.Win32.RegistryView.Registry64,path,"User test",me.User!.Value);
    }
    internal static async Task Check(PairLink link,string folder,KnownPeer peer,CancellationToken ct)
    {
        var programs=SamplePrograms();
        try{await Check(link,folder,peer,programs,ct);}
        finally{Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(programs.Path,false);}
    }
    // Shows this PC in its own window. Its Sunshine hears the keys that change the monitor, but presses nothing
    // here and leaves the mouse alone. Otherwise the picture and this PC would answer each other forever.
    // Sunshine shares a taken port on Windows without an error, and then the other copy answers. So every run takes its own.
    static int StreamPort()
    {
        var used=System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties();
        var taken=used.GetActiveTcpListeners().Concat(used.GetActiveUdpListeners()).Select(e=>e.Port).ToHashSet();
        // It uses numbers from 5 below to 21 above. All stay under the ones that Windows hands out.
        var free=Enumerable.Range(0,25).Select(i=>48305+i*30).Where(p=>!Enumerable.Range(p-5,27).Any(taken.Contains)).ToArray();
        return free[System.Security.Cryptography.RandomNumberGenerator.GetInt32(free.Length)];
    }
    internal static async Task Screens(PairLink link,string folder,CancellationToken ct)
    {
        link.Dispose();
        var programs=SamplePrograms();
        try
        {
            string pipe="Lantern.Check."+Guid.NewGuid().ToString("N");
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
            string quiet="mouse = disabled\nkeybindings = ["+string.Join(", ",new[]{0x10,0x11,0x12,0xA0,0xA1,0xA2,0xA3,0xA4,0xA5,0x87}.Select(k=>$"0x{k:X2}, 0xE8"))+"]\n";
            var run=new Agent(folder,()=>new PairLink(folder),new LocalLaunch(pipe){Programs=programs},pipe,true,StreamPort(),programs:()=>[programs],streamSettings:quiet).Run(stop.Token);
            Console.WriteLine("READY");Console.Out.Flush();
            var end=Task.Run(Console.In.ReadLine,ct);
            // What the round X would follow.
            var seen=new List<string>();
            while(!run.IsCompleted&&!end.IsCompleted)
            {
                if((await Agent.Ask("status",pipe))?.Screen is {} now&&seen.LastOrDefault()!=now)seen.Add(now);
                await Task.Delay(100,ct);
            }
            if(run.IsCompleted)await run;
            Console.WriteLine("ROUND X "+string.Join(" ",seen));
            stop.Cancel();
            try{await run;}catch(OperationCanceledException){}
        }
        finally{Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(programs.Path,false);}
    }
    // Only serves until the script says stop.
    internal static async Task Two(PairLink link,string folder,CancellationToken ct)
    {
        link.Dispose();
        var programs=SamplePrograms();
        try
        {
            string pipe="Lantern.Check."+Guid.NewGuid().ToString("N");
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var run=new Agent(folder,()=>new PairLink(folder),new LocalLaunch(pipe){Programs=programs},pipe,true,StreamPort(),programs:()=>[programs],services:new ServiceDesk.Sample()).Run(stop.Token);
            Console.WriteLine("READY");Console.Out.Flush();
            await Task.WhenAny(run,Console.In.ReadLineAsync(ct).AsTask());
            if(run.IsCompleted)await run;
            stop.Cancel();
            try{await run;}catch(OperationCanceledException){}
        }
        finally{Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(programs.Path,false);}
    }
    static async Task Check(PairLink link,string folder,KnownPeer peer,ProgramPlace programs,CancellationToken ct)
    {
        link.Dispose();
        string pipe="Lantern.Check."+Guid.NewGuid().ToString("N");
        var launch=new LocalLaunch(pipe){Programs=programs};
        File.WriteAllText(Path.Combine(folder,"paused"),"1"); // Left over from 0.31.0
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        // The Controller's side makes a release key for this run only. Nothing is installed here.
        string keyFile=Path.Combine(folder,"release.test");
        while(!File.Exists(keyFile))await Task.Delay(100,ct);
        using(var own=new PairLink(folder)){Require(own.UpdateKey==ReleaseKey.Public,"an earlier pairing keeps the built-in update key");own.TakeKey(File.ReadAllText(keyFile));own.SetRenewed(peer.Pin,null);}
        var files=new UpdateFiles(Path.Combine(folder,"updates"),false);
        var jobs=new List<UpdateJob>();
        var updates=new StationUpdates(files,job=>{
            Require(job.Key==File.ReadAllText(keyFile),"the runner gets the key from pairing");
            jobs.Add(job);
            Require(files.Intact(job.Release,File.ReadAllText(keyFile),ct).Result,"the update arrived whole");
            files.Save(job);
            // Stands in for the runner. The update fails and the PC keeps its version.
            _=Task.Run(async()=>{
                while(!File.Exists(Path.Combine(folder,"finish.test")))await Task.Delay(100,ct);
                files.Save(new UpdateOutcome(job.From,job.Release.Version,Updating.Kept,"Test failure.",DateTime.UtcNow));
                files.EndJob();
            },ct);
        });
        var services=new ServiceDesk.Sample();
        var agent=new Agent(folder,()=>new PairLink(folder),launch,pipe,true,StreamPort(),updates:updates,programs:()=>[programs],services:services);
        var run=agent.Run(stop.Token);
        // The tray app's part of chat, over the real local pipe.
        ChatView? talk=null;
        bool metInSession=false;
        var tray=Task.Run(async()=>{
            using var client=new System.IO.Pipes.NamedPipeClientStream(".",pipe,System.IO.Pipes.PipeDirection.InOut,System.IO.Pipes.PipeOptions.Asynchronous);
            await client.ConnectAsync(5000,ct);
            await client.WriteAsync("chat\n"u8.ToArray(),ct);
            bool answered=false;
            try
            {
                await ChatWire.Write(client,new ChatSay(Picture:Pretend),stop.Token);
                while(true)
                {
                    talk=await ChatWire.Read<ChatView>(client,stop.Token,8*1024*1024);
                    if(answered||!talk.Lines.Any(l=>l is {Mine:false,Text:"Is this on?"}))continue;
                    answered=true;
                    await ChatWire.Write(client,new ChatSay("Yes",true),stop.Token);
                }
            }
            catch(Exception ex)when(ex is OperationCanceledException or IOException){}
        },ct);
        bool stopped=false;
        while(true)
        {
            await Task.WhenAny(run,Task.Delay(200,ct));
            if(run.IsCompleted)await run;
            ct.ThrowIfCancellationRequested();
            var status=await Agent.Ask("status",pipe);
            Require(status!=null,"local status");
            if(!stopped&&status!.Session==Sessions.Control)
            {
                await Task.Delay(1500,ct);
                metInSession=talk is {Online:true};
                Require(status.Contact,"reports contact");
                Require((await Agent.Ask("status",pipe))?.Screen is {Length:>0},"the round X knows the monitor");
                // Older commands that kept the Controller out are gone.
                Require(await Agent.Ask("pause",pipe)==null&&(await Agent.Ask("status",pipe)) is {Session:Sessions.Control},"nobody can pause access");
                Require((await Agent.Ask("status",pipe)) is {Locked:true}&&(await Agent.Ask("close\nwrong one",pipe)) is {Ok:false}&&
                    (await Agent.Ask("close\n",pipe)) is {Ok:false}&&(await Agent.Ask("close\n"+ClosePassword,pipe)) is {Ok:true},"the close password");
                Require((await Agent.Ask("end",pipe)) is {Ok:true},"the round X");
                await Task.Delay(1500,ct);
                Require((await Agent.Ask("status",pipe))?.Session!=Sessions.Control,"the round X ends remote control");
                Require(talk is {Online:true},"chat stays");
                Require((await Agent.Ask("tray",pipe)) is {Ok:true}&&launch.Trays==1,"setup can open the tray icon");
                stopped=true;
            }
            if(stopped&&status!.Controller==null)break;
        }
        Require((await Agent.Ask("status",pipe)) is {Contact:false,Locked:false} last&&last.Version==Updating.Running,"reports its version and contact");
        Require(jobs.Count==1&&jobs[0].From==Updating.Running&&jobs[0].Release.Version=="99.0.0","only the genuine newer version is installed");
        Require(metInSession,"chat works during a session");
        var history=(await Agent.Ask("history",pipe))!.History!;
        Require(history.Count(h=>h.Contains("renewed the pairing"))==1,"renews by itself, without a session");
        Require(!history.Any(h=>h.Contains("Is this on?")),"messages stay out of the session history");
        foreach(string kind in new[]{Sessions.Files,Sessions.Diagnostics,Sessions.Stage,Sessions.Update,Sessions.Settings,Sessions.RestartPc,Sessions.RestartLantern,Sessions.Monitor,Sessions.Control,Sessions.Unpair})
            Require(history.Any(h=>h.Contains(kind)&&h.Contains("started")),"history "+kind);
        int streamed=history.Count(h=>h.Contains("   stream   started"));
        Require(streamed==(StreamHost.Available?2:0),"two streaming sessions");
        Require(launch.Notices==9+streamed+history.Count(h=>h.Contains("   update   started")),"one notice for each session");
        Require(launch is {PcRestarts:1,LanternRestarts:1}&&history.Any(h=>h.Contains("restarted this PC"))&&history.Any(h=>h.Contains("restarted Lantern")),"each restart happens once");
        Require(launch.Refused==launch.Notices-streamed-2,"only sessions that show the screen can be ended here");
        Require(history.Count(h=>h.Contains("set the close password"))==1&&history.Any(h=>h.Contains("closed the Lantern icon")),"history of the close password");
        Require(!File.Exists(Path.Combine(folder,"paused")),"an old pause is lifted");
        string sample=Path.Combine(folder,"staged",Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Parcel.Fixture())),SampleName);
        Require(launch.Opened.Count==1&&launch.Opened[0]==sample,"only the chosen installer opens");
        foreach(string what in new[]{"uninstalled   •   "+Quiet,"uninstalled   •   "+Asks,"opened uninstaller   •   "+Asks,"uninstall failed   •   "+Fails})
            Require(history.Any(h=>h.Contains("   "+what+" 1.0")),"history of "+what);
        using(var left=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(programs.Path)!)
            Require(left.GetSubKeyNames().Order().SequenceEqual(["fails","fixed","self"]),"only the chosen programs were removed");
        foreach(string what in new[]{"staged","opened installer","removed installer"})
            Require(history.Any(h=>h.Contains("   "+what+"   •   "+SampleName)),"history of "+what);
        Require(!Directory.EnumerateFileSystemEntries(Path.Combine(folder,"staged")).Any(),"removed from the PC");
        Require(history.Count(h=>h.Contains("refused update"))==3&&history.Any(h=>h.Contains("installing update")),"history of updates");
        Directory.Delete(Path.Combine(folder,"staged"));
        Directory.Delete(files.Home,true);
        File.Delete(keyFile);File.Delete(Path.Combine(folder,"finish.test"));
        stop.Cancel();
        try{await run;}catch(OperationCanceledException){}
        await tray;
        Require(!Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories).Any(f=>System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(f)).Contains(ClosePassword)),"the close password is not kept");
        foreach(var file in Directory.GetFiles(folder,"chat-*.json"))File.Delete(file);
        File.Delete(Path.Combine(folder,"sessions.log"));
        if(Directory.Exists(Path.Combine(folder,"stream")))Directory.Delete(Path.Combine(folder,"stream"),true);
        using var after=new PairLink(folder);
        Require(after.Peers.Length==0,"remote removal");
    }
#else
    // Two PCs hold a file session at once, over the shared link, and files go from one to the other.
    internal static async Task Two(PairLink link,string folder,CancellationToken ct)
    {
        link.Protect("correct horse battery");
        Require(link.Peers.Length==2,"two paired PCs");
        var (one,two)=(link.Peers[0],link.Peers[1]);
        string a=Directory.CreateDirectory(Path.Combine(folder,"a")).FullName,b=Directory.CreateDirectory(Path.Combine(folder,"b")).FullName;
        var big=new byte[40_000_000];new Random(5).NextBytes(big);
        File.WriteAllBytes(Path.Combine(a,"big.bin"),big);
        Directory.CreateDirectory(Path.Combine(a,"mods","deep"));File.WriteAllText(Path.Combine(a,"mods","deep","測試.txt"),"b");
        using(var slow=new FileStream(Path.Combine(a,"slow.bin"),FileMode.CreateNew))slow.SetLength(3L*1024*1024*1024);
        Console.WriteLine("READY");Console.Out.Flush();
        using var first=CancellationTokenSource.CreateLinkedTokenSource(ct);
        await link.Unattended(one,Sessions.Files,first.Token,async(s,t)=>{
            IFileSide from=await RemoteSide.Greet(s,"One",first,t);
            // Twice, because the system on the left can be changed.
            for(int round=0;round<2;round++)
            {
                using var second=CancellationTokenSource.CreateLinkedTokenSource(first.Token);
                try
                {
                    await link.Unattended(two,Sessions.Files,second.Token,async(s2,t2)=>{
                        IFileSide to=await RemoteSide.Greet(s2,"Two",second,t2);
                        Require(!link.PeerClosed(one.Pin)&&!link.PeerClosed(two.Pin),"both are open");
                        var queue=new FileQueue((_,_)=>throw new InvalidDataException("Nothing is there yet"),_=>{},first.Token);
                        FileJob Job(string name,bool dir=false)=>new(from,to,Path.Combine(a,name),b,name,dir,0,true){Between=("One","Two")};
                        if(round==0)
                        {
                            var clock=Stopwatch.StartNew();
                            queue.Add([Job("big.bin"),Job("mods",true)]);
                            await queue.Idle;
                            Require(queue.Jobs.Count==4&&queue.Jobs.All(j=>j.State==JobState.Done&&j.Between!=null),"every copy is done: "+string.Join("; ",queue.Jobs.Select(j=>j.Name+" "+j.Note)));
                            Require(File.ReadAllBytes(Path.Combine(b,"big.bin")).SequenceEqual(big)&&File.ReadAllText(Path.Combine(b,"mods","deep","測試.txt"))=="b","the same content");
                            Require(File.Exists(Path.Combine(a,"big.bin")),"a copy leaves the original");
                            Console.WriteLine($"COPY {big.Length/1e6/clock.Elapsed.TotalSeconds:N0} MB/s");
                            return;
                        }
                        // The second PC goes away in the middle of a copy.
                        queue.Add([Job("slow.bin"),Job("mods",true)]);
                        while(queue.Current is not {Copied:>64_000_000})await Task.Delay(20,t2);
                        second.Cancel();
                        await queue.Idle;
                        Require(queue.Jobs.All(j=>j is {State:JobState.Failed,Note:"The connection ended"}),"a lost connection fails its copies: "+string.Join("; ",queue.Jobs.Select(j=>j.Name+" "+j.State+" "+j.Note)));
                    });
                }
                catch(Exception ex)when(round==1&&second.IsCancellationRequested&&ex is OperationCanceledException or IOException){}
                Require((await from.Browse(a,t)).Rows.Length==3&&!link.PeerClosed(one.Pin),"the first PC stays connected");
            }
            // The big one can go on later. The small one leaves nothing.
            string[] Left()=>[..Directory.GetFiles(b).Where(f=>Path.GetFileName(f)!="big.bin")];
            for(int i=0;i<50&&Left().Length!=1;i++)await Task.Delay(100,t);
            Require(Left() is [var part]&&part.EndsWith(".partial")&&new FileInfo(part).Length>=Unfinished.Least,"only the interrupted copy waits: "+string.Join(", ",Left().Select(Path.GetFileName)));
        });
        OwnerLock.Lock();
    }
    internal static async Task Check(PairLink link,string folder,KnownPeer peer,CancellationToken ct)
    {
        async Task Refused(string why)
        {
            try{await link.Unattended(peer,Sessions.Files,ct,(_,_)=>Task.CompletedTask);}
            catch(Exception ex)when(ex is InvalidDataException or OwnerLockedException){return;}
            Require(false,why);
        }
        await Refused("owner password required");
        string recovery=link.Protect("correct horse battery");
        string pin=link.Pin;
        OwnerLock.Lock();
        await Refused("locked");
        link.Dispose();
        using var open=new PairLink(folder);
        link=open;
        Require(open.Protected&&open.Pin==pin&&open.Peers.Single()==peer,"sealed profile keeps its pairing");
        Require(!open.Unlock("wrong password here")&&!OwnerLock.Unlocked,"wrong password");
        Require(open.Unlock(recovery.ToLowerInvariant().Replace("-"," "),true),"recovery code");
        open.ChangePassword("another long password");
        OwnerLock.Lock();
        Require(!open.Unlock("correct horse battery"),"old password");
        Require(open.Unlock("another long password"),"new password");
        try{open.SetClosing("another long password");Require(false,"the owner password must stay here");}catch(InvalidDataException){}
        open.SetClosing(ClosePassword);
        Require(open.Closing is {Needed:true} rule&&rule.Fits(ClosePassword),"close password");

        // Nobody is calling yet, so the wait must end by itself without claiming an answer.
        bool? heard=null;
        using(var brief=CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            brief.CancelAfter(1500);
            try{await open.Unattended(peer,Sessions.Files,brief.Token,(_,_)=>Task.CompletedTask,null,null,ours=>heard=ours);Require(false,"silence");}
            catch(OperationCanceledException)when(!ct.IsCancellationRequested){}
        }
        Require(heard==null&&Dashboard.NoAnswer("PC",heard).Contains("Set up Lantern remote access"),"explains a PC that is not set up");
        using var signer=System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var point=signer.ExportParameters(false).Q;
        File.WriteAllText(Path.Combine(folder,"release.new"),Convert.ToHexString(point.X!)+Convert.ToHexString(point.Y!));
        File.Move(Path.Combine(folder,"release.new"),Path.Combine(folder,"release.test"));
        bool called=false;
        var dir=Directory.CreateTempSubdirectory("LanternUnattended");
        try
        {
            File.WriteAllBytes(Path.Combine(dir.FullName,"sample.bin"),Parcel.Fixture());
            byte[]? wallpaper=null;HealthFacts? health=null;
            Console.WriteLine("READY");Console.Out.Flush();
            using var chat=new ChatHost(Path.Combine(dir.FullName,"chat"),()=>{},(_,_)=>{},loopback:true,pictured:_=>"",picture:(pin,bytes)=>{if(pin==peer.Pin)wallpaper=bytes;},health:(pin,f)=>{if(pin==peer.Pin)Volatile.Write(ref health,f);});
            chat.Follow(open.Pin,open.Peers);
            chat.Introduce(open.Vouch);
            chat.Start();
            // The status of a PC is visible without the owner password, and chat works.
            OwnerLock.Lock();
            using(var fleet=new FleetPresence(()=>{},loopback:true,reach:_=>Task.FromResult(true)))
            {
                fleet.Follow(open.Pin,open.Peers);
                fleet.Start();
                while(fleet.Look(peer.Pin).State!=Health.Online)await Task.Delay(100,ct);
                Require(chat.Log(peer.Pin).Say("Is this on?")==null,"chat message accepted");
                while(chat.Log(peer.Pin).Lines is not [{Done:true},{Mine:false,Text:"Yes"}])await Task.Delay(100,ct);
                while(Volatile.Read(ref wallpaper)==null)await Task.Delay(100,ct);
                while(Volatile.Read(ref health)==null)await Task.Delay(100,ct);
                Require(health!.Drives.Any(d=>d.Name=="C:"&&d.Free>0),"health readings while locked");
                Require(wallpaper!.SequenceEqual(Pretend)&&!OwnerLock.Unlocked,"chat and the wallpaper while locked");
                open.SetRenewed(peer.Pin,null);
                Require(!Dashboard.TestRenewal(open,chat),"no renewal while locked");
            }
            Require(open.Unlock("another long password"),"unlock after the status check");
            Require(Dashboard.TestRenewal(open,chat),"renews over chat once unlocked");
            foreach(string kind in new[]{Sessions.Files,Sessions.Diagnostics})
                await open.Unattended(peer,kind,ct,async(s,t)=>{
                    Task<DiagResult> Ask(string action,int id=0,long stamp=0,string? name=null)=>DiagWire.Query(s,new(action,id,stamp,Name:name),t);
                    var magic=new byte[4];await s.ReadExactlyAsync(magic,t);
                    bool files=kind==Sessions.Files;
                    Require((await Ask("processes")).Ok!=files,"scope of "+kind);
                    if(files)Require(!(await Ask("apps")).Ok&&!(await Ask("uninstall")).Ok&&!(await Ask("uninstall-ask")).Ok&&!(await Ask("services")).Ok&&!(await Ask("service-stop",name:"idle")).Ok&&!(await Ask("start-program",name:"x")).Ok,"no programs or services in a file session");
                    Require((await Ask("history")).History?.Length>0,"remote history");
                    if(!files)
                    {
                        Require((await Ask("hardware")).Hardware?.Length>=5,"hardware");
                        using var child=Process.Start(new ProcessStartInfo("ping.exe","-n 60 127.0.0.1"){CreateNoWindow=true,UseShellExecute=false})!;
                        try
                        {
                            var row=(await Ask("processes")).Processes!.Single(p=>p.Pid==child.Id);
                            Require(!(await Ask("end-process",row.Pid,row.Started+1)).Ok,"stale process");
                            Require((await Ask("end-process",row.Pid,row.Started)).Ok&&child.WaitForExit(5000),"end process");
                        }
                        finally{if(!child.HasExited)child.Kill();}
                        await CheckPrograms(s,t);
                        Require((await Ask("services")).Services!.Single(r=>r.Name=="web") is {State:ServiceRow.Running,Also:[{Name:"shop"}]},"lists services");
                        Require(!(await Ask("service-stop",name:"web")).Ok&&!(await Ask("service-restart",name:"LanternAgent")).Ok&&(await Ask("services")).Services!.Where(r=>r.Name is "web" or "shop" or "LanternAgent").All(r=>r.State==ServiceRow.Running),"stops no service that was not agreed to, and never Lantern");
                        Require((await DiagWire.Query(s,new("service-restart",Name:"web",Also:["shop"]),t)) is {Ok:true,Message:"Title web was restarted.",Services.Length:>5},"restarts a service");
                        Require((await Ask("starts")).Starts!=null&&!(await Ask("start-program",name:" ")).Ok,"start menu");
                        Require((await DiagWire.Query(s,new("start-program",Name:@"C:\Tools\app.exe",Extra:"--quiet"),t)) is {Ok:true,Message:"app was started."},"starts a program");
                        Require((await Ask("start-program",name:"other")) is {Ok:false,Message:var no}&&no.Contains("answered No"),"says when it was declined");
                        string past=string.Join("\n",(await Ask("history")).History!);
                        Require(past.Contains("restarting service")&&past.Contains("started program")&&!past.Contains("--quiet"),"session history of services and programs");
                        await DiagWire.Write(s,new DiagRequest("end"),t);
                        return;
                    }
                    // The file transfer window's own requests, through the real service and connection.
                    using(var end=CancellationTokenSource.CreateLinkedTokenSource(t))
                    {
                        var side=new RemoteSide(s,"PC",end);
                        Require((await side.Browse("",t)).Rows.Any(r=>r.Name.Equals(Path.GetPathRoot(dir.FullName),StringComparison.OrdinalIgnoreCase)),"file transfer lists drives");
                        string sent=Path.Combine(dir.FullName,"transfer.bin");
                        await using(var target=await side.Write(sent,Parcel.Fixture().Length,DateTime.UtcNow,false,t))
                        {
                            await target.Next(Parcel.Fixture(),t);
                            await target.Finish(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Parcel.Fixture())),t);
                        }
                        Require(File.ReadAllBytes(sent).SequenceEqual(Parcel.Fixture()),"file transfer content");
                        await side.Delete(sent,t);
                        Require(!File.Exists(sent),"file transfer deletes");
                    }
                    var list=await Ask("root");
                    Require(list.Files!.Any(f=>f.Name.Equals(Path.GetPathRoot(dir.FullName),StringComparison.OrdinalIgnoreCase)),"drives");
                    Require(!(await Ask("folder",name:"x")).Ok,"folder needs a drive");
                    foreach(string part in dir.FullName.Split('\\'))
                    {
                        var next=list.Files!.Single(f=>f.Name.TrimEnd('\\').Equals(part,StringComparison.OrdinalIgnoreCase));
                        list=await Ask("enter",next.Id,list.Stamp);
                        Require(list.Ok,"enter "+part);
                    }
                    Require(!(await Ask("folder",name:@"..\escape")).Ok,"folder name");
                    list=await Ask("folder",name:"inner");
                    Require(list.Ok&&Directory.Exists(Path.Combine(dir.FullName,"inner")),"new folder");
                    var item=list.Files!.Single(f=>f.Name=="sample.bin");
                    string copy=Path.Combine(dir.CreateSubdirectory("local").FullName,"back.bin");
                    Require((await DiagWire.Download(s,item,list.Stamp,copy,t,large:true)).Ok&&File.ReadAllBytes(copy).SequenceEqual(Parcel.Fixture()),"download");
                    await using(var source=File.OpenRead(copy))
                    {
                        var info=await DiagWire.Describe(source,t,true);
                        Require(!(await Ask("offer",name:null)).Ok,"empty offer");
                        Require((await DiagWire.Upload(s,source,info,t)).Ok,"upload into the open folder");
                        source.Position=0;
                        Require(!(await DiagWire.Upload(s,source,info,t)).Ok,"overwrite");
                    }
                    Require(File.ReadAllBytes(Path.Combine(dir.FullName,"back.bin")).SequenceEqual(Parcel.Fixture()),"uploaded content");
                    await DiagWire.Write(s,new DiagRequest("end"),t);
                },null,null,ours=>called|=ours);
            Require(called,"hears the paired PC");
            string setup=Path.Combine(dir.FullName,SampleName),wrong=Path.Combine(dir.FullName,"notes.txt");
            File.WriteAllBytes(setup,Parcel.Fixture());File.WriteAllText(wrong,"text");
            await open.Unattended(peer,Sessions.Stage,ct,async(s,t)=>{
                Require(open.CanStage,"announces staging");
                async Task<DiagResult> Offer(string path)
                {
                    await using var file=File.OpenRead(path);
                    return await DiagWire.Upload(s,file,await DiagWire.Describe(file,t,true),t);
                }
                Require(!(await Offer(wrong)).Ok,"only installers are staged");
                Require(!(await DiagWire.Query(s,new("root"),t)).Ok,"staging gives no file access");
                await using(var file=File.OpenRead(setup))
                {
                    var info=await DiagWire.Describe(file,t,true);
                    var first=await DiagWire.Upload(s,file,info,t);
                    Require(first.Ok&&first.Stamp==0,"stage an installer");
                    file.Position=0;
                    Require((await StageWindow.Send(s,file,info,_=>{},t)) is {Ok:true,Text:"Already staged"},"the same installer is not sent twice");
                }
            });
            // A Controller restored from a backup reaches the same PC without pairing again.
            string before=Path.Combine(dir.FullName,"before"),after=Path.Combine(dir.FullName,"after"),saved=Path.Combine(dir.FullName,"x"+Backup.Extension);
            Directory.CreateDirectory(Path.Combine(before,"Pairing"));
            File.Copy(Path.Combine(folder,PairLink.Role+".bin"),Path.Combine(before,"Pairing",PairLink.Role+".bin"));
            Require(Backup.Create(before,"another long password",saved) is {Pcs.Length:1},"makes a backup");
            using(var backup=Backup.Open(saved,"another long password")!)Backup.Restore(backup,after);
            OwnerLock.Lock();
            using(var restored=new PairLink(Path.Combine(after,"Pairing")))
            {
                Require(restored.Unlock("another long password")&&restored.Pin==open.Pin,"opens the restored Controller");
                await restored.Unattended(peer,Sessions.Settings,ct,(_,_)=>Task.CompletedTask);
            }
            foreach(string kind in new[]{Sessions.RestartPc,Sessions.RestartLantern})
                await open.Unattended(peer,kind,ct,async(s,t)=>Require((await DiagWire.Read<SessionReply>(s,t)).Ok,kind));
            await CheckUpdate(open,peer,signer,folder,setup,ct);
            foreach(string kind in new[]{Sessions.Monitor,Sessions.Control})
            {
                bool ended=false;
                try
                {
                    await open.Unattended(peer,kind,ct,async(s,t)=>{
                        byte[] image=[];
                        int w=0,h=0,frames=0,updated=0;
                        Task Ask(string action,string id="")=>DesktopWire.Write(s,DesktopWire.Stage,System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new StageAsk(action,id)),t);
                        async Task<StageReply> Reply()
                        {
                            while(true)
                            {
                                var (type,body)=await DesktopWire.Read(s,DesktopWire.MaxFrame,t);
                                if(type==DesktopWire.Staged)return System.Text.Json.JsonSerializer.Deserialize<StageReply>(body)!;
                            }
                        }
                        await Ask(Staging.List);
                        if(kind==Sessions.Control)
                        {
                            var staged=(await Reply()).Items!.Single();
                            Require(staged.Name==SampleName&&staged.Size==Parcel.Fixture().Length,"lists the staged installer");
                            await Ask(Staging.Open,new string('0',64));
                            Require((await Reply()).Note.Contains("no longer"),"unknown installer");
                            await Ask(Staging.Open,staged.Id);
                            Require((await Reply()).Note.StartsWith("Opening"),"opens the installer");
                            Require((await Reply()).Note.Contains("is open"),"reports that it opened");
                            await Ask(Staging.Remove,staged.Id);
                            Require((await Reply()).Items!.Length==0,"removes the installer");
                            // A picture that arrived meanwhile was skipped above. Ask for a whole one.
                            await DesktopWire.Write(s,DesktopWire.Ack,Array.Empty<byte>(),t);
                            await DesktopWire.Write(s,DesktopWire.Refresh,Array.Empty<byte>(),t);
                        }
                        var clock=Stopwatch.StartNew();
                        while(true)
                        {
                            (byte Type,byte[] Body) m;
                            try{m=await DesktopWire.Read(s,DesktopWire.MaxFrame,t);}
                            catch(Exception ex)when(kind==Sessions.Control&&frames>0&&ex is IOException){ended=true;return;}
                            Require(m.Type!=DesktopWire.Staged,"viewing cannot reach installers");
                            if(m.Type!=DesktopWire.Frame)continue;
                            var head=DesktopWire.Header(m.Body);
                            if(head.W!=w||head.H!=h){w=head.W;h=head.H;image=new byte[w*h*4];}
                            DesktopWire.Apply(m.Body,image,w,h);
                            frames++;if(head.Count>0)updated++;
                            await DesktopWire.Write(s,DesktopWire.Ack,Array.Empty<byte>(),t);
                            // Only a harmless release. The test never moves the real pointer.
                            await DesktopWire.Write(s,DesktopWire.Input,DesktopWire.Command(DesktopWire.ReleaseAll),t);
                            if(frames==1)Console.WriteLine($"SCREEN {w}x{h} first picture {clock.ElapsedMilliseconds} ms, {m.Body.Length/1024} KiB");
                            await DesktopWire.Write(s,DesktopWire.Refresh,Array.Empty<byte>(),t);
                            if(kind==Sessions.Monitor&&frames==30)
                            {
                                Console.WriteLine($"FULL {frames*1000/clock.ElapsedMilliseconds} whole pictures/s");
                                return;
                            }
                        }
                    });
                }
                catch(IOException)when(kind==Sessions.Control){ended=true;}
                Require(kind==Sessions.Monitor||ended,"the round X closes the connection");
            }
            if(MoonlightClient.Available)await CheckStream(open,peer,Path.Combine(folder,"moonlight"),ct);
            await open.Unattended(peer,Sessions.Unpair,ct,async(s,t)=>Require((await DiagWire.Read<SessionReply>(s,t)).Ok,"unpair"));
        }
        finally{dir.Delete(true);OwnerLock.Lock();}
    }
    static async Task CheckPrograms(Stream s,CancellationToken ct)
    {
        async Task<Entry[]> List()=>(await DiagWire.Query(s,new("apps"),ct)).Inventory!.Apps;
        Task<DiagResult> Remove(Entry? app,bool ask=false)=>DiagWire.Query(s,new(ask?"uninstall-ask":"uninstall",Program:app),ct);
        async Task<Removing> End()
        {
            while(true)
            {
                if((await DiagWire.Query(s,new("removal"),ct)).Removal is {Done:true} end)return end;
                await Task.Delay(200,ct);
            }
        }
        var apps=await List();
        Entry Pick(string name)=>apps.Single(a=>a.Name==name);
        Require(apps.Length==5&&Pick(Quiet).Removal=="quiet"&&Pick(Asks).Removal=="ask"&&Pick(Fixed).Removal=="none","how each program is removed");
        Require(!(await Remove(null)).Ok&&!(await Remove(Pick(Quiet) with{Version="2.0"})).Ok&&!(await Remove(Pick(Quiet) with{Key="test|missing"})).Ok&&
            !(await Remove(Pick(Quiet) with{Key=@"test|..\quiet"})).Ok,"only an exact entry is removed");
        Require(!(await Remove(Pick(Fixed))).Ok&&!(await Remove(Pick("Lantern Workstation"))).Ok,"protected programs");
        Require((await List()).Length==5,"refusals change nothing");
        Require((await Remove(Pick(Fails))).Ok&&!(await Remove(Pick(Quiet))).Ok,"one quiet uninstall at a time");
        Require(await End() is {Ok:false} failed&&failed.Note.Contains("error 1"),"a failed uninstall is not reported as done");
        Require((await Remove(Pick(Quiet))).Ok&&await End() is {Ok:true},"quiet uninstall");
        Require(!(await Remove(Pick(Quiet))).Ok,"already uninstalled");
        Require((await Remove(Pick(Asks))) is {Ok:true,Removal.Waiting:true}&&await End() is {Ok:true},"uninstaller with its own window");
        Require((await List()).Length==3,"the list follows");
    }
    static async Task CheckUpdate(PairLink link,KnownPeer peer,System.Security.Cryptography.ECDsa signer,string folder,string package,CancellationToken ct)
    {
        await using var source=new FileStream(package,FileMode.Open,FileAccess.Read,FileShare.Read);
        string digest=Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(source,ct));
        Release Sign(string version,System.Security.Cryptography.ECDsa by)=>new(version,source.Length,digest,Convert.ToBase64String(
            by.SignData(System.Text.Encoding.UTF8.GetBytes(Release.Text(version,source.Length,digest)),System.Security.Cryptography.HashAlgorithmName.SHA256)));
        async Task<string> Offer(Release release)
        {
            string state="";
            source.Position=0;
            await link.Unattended(peer,Sessions.Update,ct,async(s,t)=>state=(await UpdateWindow.Send(s,source,release,_=>{},t)).State);
            Require(link.PcVersion==Updating.Running,"the PC reports its version");
            return state;
        }
        async Task<UpdateReply> Ask()
        {
            UpdateReply? reply=null;
            await link.Unattended(peer,Sessions.Update,ct,async(s,t)=>reply=await UpdateWindow.Ask(s,t));
            return reply!;
        }
        using var stranger=System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        Require(await Offer(Sign("99.0.0",stranger))==Updating.Refused,"a forged update is refused");
        Require(await Offer(Sign("99.0.0",signer) with{Version="99.0.1"})==Updating.Refused,"a relabeled update is refused");
        Require(await Offer(Sign("0.1.0",signer))==Updating.Refused,"an older version is refused");
        Require(await Offer(Sign(Updating.Running,signer))==Updating.Current,"the same version is not installed again");
        Require(await Offer(Sign("99.0.0",signer))==Updating.Installing,"a genuine update is installed");
        try{await link.Unattended(peer,Sessions.Files,ct,(_,_)=>Task.CompletedTask);Require(false,"no other session during an update");}
        catch(InvalidDataException ex)when(ex.Message.Contains("being updated")){}
        File.WriteAllText(Path.Combine(folder,"finish.test"),"");
        UpdateReply last;
        while((last=await Ask()).State==Updating.Installing)await Task.Delay(300,ct);
        Require(UpdateWindow.Judge(link.PcVersion,last,"99.0.0") is {Ok:false,Stop:true} result&&result.Text.Contains("Test failure."),"the PC explains a failed update");
    }
    internal static async Task Screens(PairLink link,string folder,CancellationToken ct)
    {
        link.Protect("correct horse battery");
        Console.WriteLine("READY");Console.Out.Flush();
        var done=new TaskCompletionSource();
        var ui=new Thread(()=>{try{StreamWindow.CheckMonitors(link,folder,ct);done.SetResult();}catch(Exception ex){done.SetException(ex);}});
        ui.SetApartmentState(ApartmentState.STA);ui.Start();
        await done.Task;
    }
    // Real Sunshine and Moonlight, but only the app list is requested. No picture opens.
    static async Task CheckStream(PairLink link,KnownPeer peer,string home,CancellationToken ct)
    {
        using(var moonlight=new MoonlightClient(home))
        {
            // Moonlight sometimes has its answer but does not end, while it waits for a download of its own. So ask twice.
            async Task<bool> Reaches(string host)=>await Once(host)||await Once(host);
            async Task<bool> Once(string host)
            {
                using var p=moonlight.Start(true,"list",host);
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(12000);
                try{await p.WaitForExitAsync(limit.Token);return p.ExitCode==0;}
                catch(OperationCanceledException)when(!ct.IsCancellationRequested){p.Kill();return false;}
            }
            Require(File.ReadAllText(Path.Combine(home,"Moonlight Game Streaming Project","Moonlight.ini")).Contains("richpresence=false"),"no Discord activity");
            string at="";
            int setups=0,lists=0;
            // The first PIN is wrong, so setting up has to go on with a second one.
            int pins=0;
            moonlight.Mistype=pin=>++pins==1?pin=="1111"?"2222":"1111":pin;
            moonlight.Staged=reply=>{if(reply?.Items!=null)lists++;};
            moonlight.CanSwitch=()=>link.About(peer.Pin).Monitors;
            DesktopScreens? monitors=null;
            moonlight.Monitors=all=>monitors=all;
            for(int i=0;i<2;i++)
            {
                var clock=Stopwatch.StartNew();
                // The second round ends as End session and the window's X do, by canceling.
                bool cancel=i==1,canceled=false;
                using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
                try
                {
                    await link.Unattended(peer,Sessions.Stream,stop.Token,async(s,t)=>{var talking=moonlight.Run(s,System.Net.IPAddress.Loopback,
                        text=>{if(text.StartsWith("Setting up"))setups++;},null,async host=>{
                            at=host;
                            Console.WriteLine($"STREAM ready {clock.ElapsedMilliseconds} ms");
                            Require(await Reaches(host),"streaming access during a session");
                            for(int wait=0;wait<60&&monitors==null;wait++)await Task.Delay(100,t);
                            Require(monitors is {Screens.Length:>0,Current:>=0}&&monitors.Screens[monitors.Current] is {Key:0,Number:>0},"the monitors of the other PC");
                            Console.WriteLine("MONITORS "+string.Join(" ",MonitorMap.Row(monitors!.Screens).Select(m=>$"{m.Number}{(m.Primary?"*":"")}({m.W}x{m.H} F{m.Key+1})")));
                            monitors=null;
                            if(cancel){stop.Cancel();stop.Token.ThrowIfCancellationRequested();}
                        },t);moonlight.Ask(new(Staging.List),t);await talking;});
                }
                catch(OperationCanceledException)when(cancel&&!ct.IsCancellationRequested){canceled=true;}
                Require(canceled==cancel,"canceling ends the session");
                await Task.Delay(1500,ct);
                Require(!await Reaches(at),"no streaming access after a session");
            }
            Require(setups is >=2 and <=6,"streaming pairs once, after the refused PIN");
            Require(lists==2,"staged installers during streaming");
        }
        await Task.Delay(300,ct);
        Directory.Delete(home,true);
    }
#endif
}
