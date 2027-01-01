using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Lantern;

internal sealed record AgentStatus(string? Controller=null,string? Session=null,DateTimeOffset? Since=null,string[]? History=null,bool Ok=true,string Version="",bool Contact=false,string? Screen=null,bool Locked=false,string Stream="");
internal sealed record AgentEvent(DateTimeOffset Time,string Event,string Kind,string Controller,string Pin,string Detail="");

// The installed background service. It only dials out to the one Controller that an
// administrator paired on this PC. Only the bundled Sunshine listens on the network, and it
// accepts that Controller only while a Lantern session is open.
internal sealed class Agent(string folder,Func<PairLink> open,ILaunch launch,string pipe=Agent.PipeName,bool loopback=false,int port=StreamHost.DefaultPort,string? staged=null,StationUpdates? updates=null,Func<ProgramPlace[]>? programs=null,IServices? services=null,string streamSettings="")
{
    internal const string PipeName="Lantern.Agent";
    readonly object sync=new();
    readonly StreamHost streaming=new(folder,launch,port,(loopback?"bind_address = 127.0.0.1\n":"")+streamSettings); // On loopback, Windows has no reason to ask about the firewall
    readonly StagedFolder staging=new(staged??Path.Combine(folder,"staged"),staged!=null,launch);
    readonly Removals removals=new(launch,programs); // Outlives a session, so an uninstall is never cut off halfway
    ChatDesk chat=null!; // Made when the service starts
    (System.Net.IPAddress Address,string Pin,long At)? heard; // The last check-in that the Controller answered
    CancellationTokenSource? session;
    volatile bool contact; // The Controller answered since this service started
    string? kind;
    DateTimeOffset since;
    KnownPeer? controller;
    CloseRule? closing; // What closes the tray icon on this PC
    string? screen; // The monitor that is shown right now, or null for the primary one
    readonly SemaphoreSlim guessing=new(1,1);
    System.Security.Cryptography.X509Certificates.X509Certificate2? signer;
    string LogPath=>Path.Combine(folder,"sessions.log");

    internal async Task Run(CancellationToken ct)
    {
        chat=new(folder,Chatting,loopback);
        // Up to 0.32.0, anyone at the PC could pause access. Nobody could lift a pause left over from then.
        try{File.Delete(Path.Combine(folder,"paused"));}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
        var commands=Commands(ct);
        using var ending=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var warm=streaming.Run(()=>{lock(sync)return controller?.Pin;},ending.Token);
        var presence=CheckIns(ending.Token);
        var talking=Task.WhenAll(chat.Run(ending.Token),chat.Measure(ending.Token));
        string self="";
        DateTime stamp=default;
        int quiet=0;
        string profile=Path.Combine(folder,"Workstation.bin");
        try
        {
        while(true)
        {
            ct.ThrowIfCancellationRequested();
            if(commands.IsFaulted)await commands;
            if(warm.IsFaulted)await warm;
            try
            {
                var written=File.Exists(profile)?File.GetLastWriteTimeUtc(profile):default;
                if(written!=stamp)
                {
                    KnownPeer? next=null;
                    CloseRule? rule=null;
                    System.Security.Cryptography.X509Certificates.X509Certificate2? identity=null;
                    if(written!=default)using(var link=open()){self=link.Pin;next=link.Peers.SingleOrDefault();rule=link.Closing;if(next!=null)identity=link.Signer();}
                    // A check-in may still be using the old one, so it is not disposed here.
                    lock(sync){if(controller?.Pin!=next?.Pin)contact=false;controller=next;signer=identity;closing=rule;}
                    stamp=written;quiet=0;
                }
                if(controller is {} peer)
                {
                    // Chat proves that the Controller is there. A session renews by itself.
                    // This runs between sessions, because only one can have the profile open.
                    if(Lasting.Due(peer)&&chat.Online)
                    {
                        using var link=open();
                        if(link.Renew(peer.Pin))Record("renewed the pairing","this PC",peer);
                    }
                    // Look at the last address each time, and search the subnet now and then.
                    var found=await PairLink.FindController(self,peer,quiet++%5==0,ct,loopback);
                    if(found is {} f){contact=true;await Serve(f.Local,f.Peer,ct);quiet=0;}
                }
            }
            catch(Exception ex)when(!ct.IsCancellationRequested&&ex is not OutOfMemoryException){}
            await Task.Delay(1500,ct);
        }
        }
        finally
        {
            // Streaming is down before the service reports that it stopped.
            ending.Cancel();
            await warm.ContinueWith(_=>{},TaskScheduler.Default);
            await presence.ContinueWith(_=>{},TaskScheduler.Default);
            await talking.ContinueWith(_=>{},TaskScheduler.Default);
        }
    }

    // Tells the paired Controller that this PC is on, also during a session. This gives no access.
    async Task CheckIns(CancellationToken ct)
    {
        for(int round=0;;round++)
        {
            try
            {
                KnownPeer? to;System.Security.Cryptography.X509Certificates.X509Certificate2? identity;
                lock(sync){to=controller;identity=signer;}
                if(to!=null&&identity!=null)
                    if(await CheckIn.Once(identity,to,AgentState.Ready,round%3==0,ct,loopback) is {} at)
                    {
                        contact=true;
                        lock(sync)heard=(at,to.Pin,Environment.TickCount64);
                    }
                if(round%12==0)Finished();
            }
            catch(Exception ex)when(!ct.IsCancellationRequested&&ex is not OutOfMemoryException){}
            await Task.Delay(CheckIn.Interval,ct);
        }
    }

    // Whom chat may talk to right now. It has an address only shortly after an answered check-in,
    // so nothing knocks on a Controller that is closed or busy pairing.
    ChatCall? Chatting()
    {
        lock(sync)
        {
            if(controller==null||signer==null)return null;
            return new(signer,controller,heard is {} h&&h.Pin==controller.Pin&&Environment.TickCount64-h.At<12_000?h.Address:null);
        }
    }

    // Notes in the history how an update ended, and clears its files away.
    void Finished()
    {
        if(updates==null)return;
        KnownPeer? to;
        lock(sync)to=controller;
        if(to!=null&&updates.Files.Outcome() is {Logged:false} last)
        {
            Record(last.Result switch{Updating.Updated=>"updated Lantern",Updating.Kept=>"update undone",_=>"update failed"},Sessions.Update,to,$"{last.From} to {last.To}{(last.Note==""?"":". "+last.Note)}");
            updates.Files.Save(last with{Logged=true});
        }
        if(!updates.Leaving)updates.Files.Tidy();
    }

    async Task Serve(LocalAddress local,KnownPeer peer,CancellationToken ct)
    {
        using var link=open();
        if(!link.Peers.Any(p=>p.Pin==peer.Pin))return;
        using var c=CancellationTokenSource.CreateLinkedTokenSource(ct);
        bool again=false;
        try
        {
            await link.Trial(local,peer,c.Token,async(stream,token)=>{
                SessionAsk ask;
                using(var early=CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    early.CancelAfter(TimeSpan.FromSeconds(10));
                    ask=await DiagWire.Read<SessionAsk>(stream,early.Token);
                }
                async Task Refuse(string why){Record("refused",ask.Kind,peer,why);await DiagWire.Write(stream,new SessionReply(false,why,Version:Updating.Running),token);}
                if(!Sessions.Known(ask.Kind)){await DiagWire.Write(stream,new SessionReply(false,"Update Lantern on both PCs."),token);return;}
                if(ask.Version!=Sessions.Version){await Refuse("Update Lantern on both PCs.");return;}
                if(ask.Kind==Sessions.Update&&updates==null){await Refuse("Updates are not available on that PC.");return;}
                if(ask.Kind!=Sessions.Update&&updates is {Leaving:true}){await Refuse("Lantern is being updated on that PC. Try again in a few minutes.");return;}
                lock(sync){session=c;kind=ask.Kind;screen=null;since=DateTimeOffset.Now;}
                using var notices=new Notices(launch,ask.Kind,peer.Name);
                // No session starts unless every signed-in user can see the notice.
                if(!notices.Show()){await Refuse("The PC could not show the session notice.");return;}
                link.Relocate(peer);
                Record("started",ask.Kind,peer);
                if(link.Follow(ask.Closing))
                {
                    lock(sync)closing=link.Closing;
                    Record(ask.Closing!.Needed?"set the close password":"removed the close password",ask.Kind,peer);
                }
                string result="ended";
                void Note(string what,string detail)=>Record(what,ask.Kind,peer,detail);
                Task Staged(StageAsk what,Func<StageReply,Task> reply)=>staging.Answer(what,reply,Note,token);
                try
                {
                    await DiagWire.Write(stream,new SessionReply(true,Staging:true,Version:Updating.Running,Monitors:true),token);
                    var watch=notices.Keep(c);
                    switch(ask.Kind)
                    {
                        case Sessions.Unpair:link.Forget(peer);await DiagWire.Write(stream,new SessionReply(true,"Removed"),token);break;
                        case Sessions.Stream:await streaming.Session(stream,peer.Address,Staged,name=>{lock(sync)screen=name;},token);break;
                        case Sessions.Monitor or Sessions.Control:await new DesktopRelay(launch,Staged,name=>{lock(sync)screen=name;}).Run(stream,ask.Kind==Sessions.Control,token);break;
                        case Sessions.Settings:break; // The question itself carried them
                        case Sessions.Update:await updates!.Receive(stream,link.UpdateKey,Note,token);break;
                        case Sessions.RestartPc or Sessions.RestartLantern:
                            bool whole=ask.Kind==Sessions.RestartPc;
                            string? why=removals.Current is {Done:false}?"A program is being uninstalled there. Try again when that is done.":whole?launch.RestartPc(peer.Name):null;
                            if(why==null)Note(whole?"restarted this PC":"restarted Lantern","");else Note("refused",why);
                            await DiagWire.Write(stream,new SessionReply(why==null,why??""),token);
                            again=!whole&&why==null;
                            break;
                        case Sessions.Stage:await staging.Receive(stream,Note,token);break;
                        default:
                            await new DiagnosticHost(null,_=>null,_=>false,new(ask.Kind==Sessions.Files,History,Note,removals,new(services??new WindowsServices(),Note),new(launch,Note))).Run(stream,token);
                            break;
                    }
                }
                catch(Exception ex)when(ex is IOException or OperationCanceledException or EndOfStreamException)
                {
                    result=c.IsCancellationRequested?"ended on this PC":"ended";
                }
                catch(Exception ex){result="failed "+ex.GetType().Name;}
                finally{Record("ended",ask.Kind,peer,$"{result} after {(DateTimeOffset.Now-since).TotalSeconds:N0} s");}
            });
        }
        finally
        {
            lock(sync){session=null;kind=null;screen=null;}
            if(again)launch.RestartLantern();
        }
    }

    // For setup, which changes this PC while the service runs.
    internal static void Note(string folder,string what,string detail)
    {
        try{File.AppendAllText(Path.Combine(folder,"sessions.log"),JsonSerializer.Serialize(new AgentEvent(DateTimeOffset.Now,what,"setup",Environment.MachineName,"",detail))+"\n");}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
    }
    void Record(string what,string about,KnownPeer peer,string detail="")
    {
        try
        {
            lock(sync)
            {
                if(File.Exists(LogPath)&&new FileInfo(LogPath).Length>4*1024*1024)File.Move(LogPath,LogPath+".old",true);
                File.AppendAllText(LogPath,JsonSerializer.Serialize(new AgentEvent(DateTimeOffset.Now,what,about,peer.Name,peer.Pin[..12],detail))+"\n");
            }
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException)
        {
            // A session without a record is not allowed to begin.
            if(what=="started")throw;
        }
    }
    string[] History()
    {
        lock(sync)
        {
            if(!File.Exists(LogPath))return [];
            var lines=new List<string>();
            foreach(var line in File.ReadLines(LogPath).TakeLast(200))
                try
                {
                    if(JsonSerializer.Deserialize<AgentEvent>(line) is {} e)
                        lines.Add($"{e.Time.LocalDateTime:g}   {e.Controller}   {e.Kind}   {e.Event}{(e.Detail==""?"":"   •   "+e.Detail)}");
                }
                catch(JsonException){}
            lines.Reverse();
            return [..lines];
        }
    }

    // Local controls for the people using this PC. They can see sessions, end one
    // that shows this PC's screen, and chat with the Controller. Nothing here keeps the Controller out,
    // because a program that took over this PC could use it too. Pairing changes need an administrator and never go through this pipe.
    NamedPipeServerStream Listen(bool first)
    {
        var rules=new PipeSecurity();
        rules.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        rules.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.InteractiveSid,null),PipeAccessRights.ReadWrite,AccessControlType.Allow));
        using var me=WindowsIdentity.GetCurrent();
        rules.AddAccessRule(new(me.User!,PipeAccessRights.FullControl,AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(pipe,PipeDirection.InOut,NamedPipeServerStream.MaxAllowedServerInstances,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous|(first?PipeOptions.FirstPipeInstance:0),0,4096,rules);
    }
    async Task Commands(CancellationToken ct)
    {
        bool first=true;
        while(true)
        {
            var server=Listen(first);
            first=false;
            try{await server.WaitForConnectionAsync(ct);}
            catch{server.Dispose();throw;}
            _=Answer(server,ct);
        }
    }
    async Task Answer(NamedPipeServerStream server,CancellationToken ct)
    {
        using(server)
        try
        {
            var bytes=new byte[1];
            var word=new StringBuilder();
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(5000);
            while(word.Length<16&&await server.ReadAsync(bytes,limit.Token)==1&&bytes[0]!='\n')word.Append((char)bytes[0]);
            if(word.ToString()=="chat"){await chat.Serve(server,ct);return;}
            bool ok=true;
            switch(word.ToString())
            {
                case "end":ok=End();break;
                // Setup runs with administrator rights. The icon must not, so the service opens it for whoever is signed in.
                case "tray":foreach(uint user in launch.Users())launch.Tray(user);break;
                case "close":
                    var typed=new List<byte>();
                    while(typed.Count<1024&&await server.ReadAsync(bytes,limit.Token)==1&&bytes[0]!='\n')typed.Add(bytes[0]);
                    ok=await MayClose(Encoding.UTF8.GetString([..typed]),limit.Token);
                    break;
                case "status":case "watch":case "history":break;
                default:return;
            }
            CancellationToken ends;
            AgentStatus status;
            AgentStatus Now()=>new(controller?.Name,kind,session==null?null:since,word.ToString()=="history"?History():null,ok,Updating.Running,contact,screen,closing is {Needed:true},streaming.State);
            async Task Tell(CancellationToken until)=>await server.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(status)+"\n"),until);
            lock(sync)
            {
                status=Now();
                ends=session?.Token??new CancellationToken(true);
            }
            await Tell(limit.Token);
            if(word.ToString()=="watch")
            {
                // The notice stays up until this pipe closes, which also covers a stopped service.
                var gone=server.ReadAsync(bytes,ct).AsTask();
                while(!ends.IsCancellationRequested&&!gone.IsCompleted&&Active(ends))
                {
                    // The round X follows the monitor that the Controller picks.
                    if(status.Screen!=screen){lock(sync)status=Now();await Tell(ct);}
                    await Task.WhenAny(gone,Task.Delay(400,ct));
                }
            }
        }
        catch(Exception ex)when(ex is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException){}
    }
    bool Active(CancellationToken token){lock(sync)return session!=null&&session.Token==token;}
    bool End()
    {
        lock(sync)
        {
            if(!Sessions.OnScreen(kind))return false;
            try{session?.Cancel();}catch(ObjectDisposedException){}
            return true;
        }
    }
    // One guess at a time, and a wrong one costs a second.
    async Task<bool> MayClose(string password,CancellationToken ct)
    {
        await guessing.WaitAsync(ct);
        try
        {
            CloseRule? rule;KnownPeer? peer;
            lock(sync){rule=closing;peer=controller;}
            if(rule is not {Needed:true})return true;
            if(!rule.Fits(password)){await Task.Delay(1000,ct);return false;}
            if(peer!=null)Record("closed the Lantern icon","this PC",peer);
            return true;
        }
        finally{guessing.Release();}
    }

    internal static async Task<AgentStatus?> Ask(string command,string pipe=PipeName,int wait=700)
    {
        try
        {
            using var client=new NamedPipeClientStream(".",pipe,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification);
            await client.ConnectAsync(wait);
            using var limit=new CancellationTokenSource(5000);
            await client.WriteAsync(Encoding.UTF8.GetBytes(command+"\n"),limit.Token);
            using var reader=new StreamReader(client,Encoding.UTF8);
            var line=await reader.ReadLineAsync(limit.Token);
            return line==null?null:JsonSerializer.Deserialize<AgentStatus>(line);
        }
        catch(Exception ex)when(ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException or JsonException){return null;}
    }
}

// Keeps a visible notice in every signed-in session for as long as the Controller is connected.
internal sealed class Notices(ILaunch launch,string kind,string controller) : IDisposable
{
    readonly Dictionary<uint,Process> shown=[];
    readonly CancellationTokenSource done=new();
    internal bool Show()
    {
        try
        {
            foreach(uint id in launch.Users())
            {
                if(shown.TryGetValue(id,out var p)&&!p.HasExited)continue;
                var next=launch.Notice(id,kind,controller);
                if(next==null)
                {
                    // The user may have signed out in between.
                    if(launch.Users().Contains(id))return false;
                    continue;
                }
                shown[id]=next;
            }
            return true;
        }
        catch(Exception ex)when(ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException){return false;}
    }
    // Someone may sign in or close the notice mid-session. Show it again, or stop.
    internal async Task Keep(CancellationTokenSource session)
    {
        try
        {
            while(true)
            {
                await Task.Delay(2000,done.Token);
                if(!Show()){session.Cancel();return;}
            }
        }
        catch(Exception ex)when(ex is OperationCanceledException or ObjectDisposedException){}
    }
    public void Dispose()
    {
        done.Cancel();
        foreach(var p in shown.Values)p.Dispose();
    }
}

// Passes whole messages between the Controller and the desktop helper. The helper is
// replaced when Windows changes the console session, for example at sign-out.
internal sealed class DesktopRelay(ILaunch launch,Func<StageAsk,Func<StageReply,Task>,Task> staging,Action<string?> showing)
{
    volatile Stream? current;
    readonly SemaphoreSlim sending=new(1,1);
    // Only for a helper that the service starts itself.
    internal static NamedPipeServerStream Private(string name)
    {
        using var me=WindowsIdentity.GetCurrent();
        var rules=new PipeSecurity();
        rules.AddAccessRule(new(me.User!,PipeAccessRights.FullControl,AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous|PipeOptions.FirstPipeInstance,1<<20,1<<16,rules);
    }
    async Task Send(Stream remote,byte type,byte[] body,CancellationToken ct)
    {
        await sending.WaitAsync(ct);
        try{await DesktopWire.Write(remote,type,body,ct);}finally{sending.Release();}
    }
    internal async Task Run(Stream remote,bool control,CancellationToken ct)
    {
        using var end=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var commands=Forward(remote,control,end.Token);
        var screen=Screen(remote,control,end.Token);
        var first=await Task.WhenAny(commands,screen);
        end.Cancel();
        try{await Task.WhenAll(commands,screen);}catch(Exception)when(first.IsCompletedSuccessfully||first.IsCanceled||first.IsFaulted){}
        await first;
    }
    async Task Forward(Stream remote,bool control,CancellationToken ct)
    {
        while(true)
        {
            var (type,body)=await DesktopWire.Read(remote,DesktopWire.MaxCommand,ct);
            if(type is not (DesktopWire.Ack or DesktopWire.Input or DesktopWire.Select or DesktopWire.Refresh or DesktopWire.Stage))throw new InvalidDataException();
            // A monitor session can never reach the keyboard, the mouse or an installer.
            if(type is DesktopWire.Input or DesktopWire.Stage&&!control)continue;
            if(type==DesktopWire.Stage)
            {
                await staging(JsonSerializer.Deserialize<StageAsk>(body)??throw new InvalidDataException(),
                    reply=>Send(remote,DesktopWire.Staged,JsonSerializer.SerializeToUtf8Bytes(reply),ct));
                continue;
            }
            if(current is not {} helper)continue;
            try{await DesktopWire.Write(helper,type,body,ct);}
            catch(Exception ex)when(ex is IOException or ObjectDisposedException or InvalidOperationException){}
        }
    }
    async Task Screen(Stream remote,bool control,CancellationToken ct)
    {
        int failures=0;
        while(true)
        {
            ct.ThrowIfCancellationRequested();
            if(launch.Console is not uint id){await Task.Delay(500,ct);continue;}
            long started=Environment.TickCount64;
            string name="Lantern.Desktop."+Guid.NewGuid().ToString("N");
            using var server=Private(name);
            Process? helper=null;
            using var round=CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                helper=launch.Desktop(id,name,control);
                using(var wait=CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    wait.CancelAfter(15000);
                    await server.WaitForConnectionAsync(wait.Token);
                }
                current=server;
                _=Watch(id,round);
                while(true)
                {
                    var (type,body)=await DesktopWire.Read(server,DesktopWire.MaxFrame,round.Token);
                    if(type==DesktopWire.Screens&&JsonSerializer.Deserialize<DesktopScreens>(body) is {} all)showing(all.Screens.ElementAtOrDefault(all.Current)?.Name);
                    await Send(remote,type,body,ct);
                }
            }
            catch(Exception ex)when(!ct.IsCancellationRequested&&ex is IOException or OperationCanceledException or System.ComponentModel.Win32Exception or ArgumentException)
            {
                ct.ThrowIfCancellationRequested();
                if(remote is System.Net.Security.SslStream {CanWrite:false})throw;
            }
            finally
            {
                current=null;
                round.Cancel();
                try{helper?.Kill();}catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception){}
                helper?.Dispose();
            }
            failures=Environment.TickCount64-started<5000?failures+1:0;
            if(failures>=8)throw new InvalidDataException("The desktop helper keeps stopping.");
            await Send(remote,DesktopWire.Note,Encoding.UTF8.GetBytes("Windows is switching sessions…"),ct);
            await Task.Delay(500,ct);
        }
    }
    async Task Watch(uint id,CancellationTokenSource round)
    {
        try
        {
            while(launch.Console==id)await Task.Delay(500,round.Token);
            round.Cancel();
        }
        catch(Exception ex)when(ex is OperationCanceledException or ObjectDisposedException){}
    }
}

// The visible notice. A standard Windows toast, then a tray icon until the session ends.
internal sealed class SessionNotice : ApplicationContext
{
    readonly NotifyIcon icon=new();
    readonly ContextMenuStrip menu=Shelf.Dress(new ContextMenuStrip());
    readonly StopButton? stop;
    internal SessionNotice(string kind,string controller,string pipe=Agent.PipeName)
    {
        async void End()=>await Agent.Ask("end",pipe);
        string text=Sessions.Notice(controller,kind);
        icon.Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        icon.Text=(text.Length>60?text[..60]:text);
        menu.Items.Add(text).Enabled=false;
        if(Sessions.OnScreen(kind))menu.Items.Add("End this session",null,(_,_)=>End());
        if(StopButton.Fits(kind))stop=new(End);
        icon.ContextMenuStrip=menu;
        icon.Visible=true;
        icon.ShowBalloonTip(5000,"Lantern",text,ToolTipIcon.Info);
        Watch(pipe);
    }
    async void Watch(string pipe)
    {
        var shown=Task.Delay(6000);
        try
        {
            using var client=new NamedPipeClientStream(".",pipe,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification);
            await client.ConnectAsync(5000);
            await client.WriteAsync("watch\n"u8.ToArray());
            using var reader=new StreamReader(client);
            while(await reader.ReadLineAsync() is {} line)stop?.Follow(JsonSerializer.Deserialize<AgentStatus>(line)?.Screen);
        }
        catch(Exception ex)when(ex is IOException or TimeoutException or UnauthorizedAccessException or JsonException){}
        stop?.Dispose();
        await shown; // Let the toast finish even when a session was very short.
        icon.Visible=false;
        ExitThread();
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){stop?.Dispose();icon.Dispose();menu.Dispose();}
        base.Dispose(disposing);
    }
}
