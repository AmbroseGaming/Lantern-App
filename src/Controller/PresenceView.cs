using System.Text.Json;

namespace Lantern;

// Shows which systems are on, which are ready and which need someone to look at them.
sealed partial class Dashboard
{
    FleetPresence presence=null!;
    readonly List<SshSystem> linux=[];
    readonly Dictionary<SshSystem,HealthReport> linuxHealth=[];
    readonly HashSet<SshSystem> asking=[];
    readonly HashSet<string> signing=new(StringComparer.OrdinalIgnoreCase);
    SshSafe? safe;
    Dictionary<string,DateTime> seen=[];
    // Rare enough that a server does not mistake it for a break-in attempt.
    readonly System.Windows.Forms.Timer sshTimer=new(){Interval=300_000};
    static string DataFolder=>Path.GetDirectoryName(Profiles)!;
    static string LinuxFile=>Path.Combine(DataFolder,"ssh-systems.json");
    static string SignInFile=>Path.Combine(DataFolder,"ssh-signins.json");
    static string SeenFile=>Path.Combine(DataFolder,"last-seen.json");
    internal static T? ReadJson<T>(string file) where T:class
    {
        try{return File.Exists(file)?JsonSerializer.Deserialize<T>(File.ReadAllText(file)):null;}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException){return null;}
    }
    internal static bool Keep<T>(string file,T value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file+".new",JsonSerializer.Serialize(value));
            File.Move(file+".new",file,true);
            return true;
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return false;}
    }
    void InitPresence(bool interactive)
    {
        presence=new(()=>{
            try{if(IsHandleCreated&&!IsDisposed)BeginInvoke(HealthChanged);}
            catch(InvalidOperationException){} // The window is closing.
        });
        Disposed+=(_,_)=>{presence.Dispose();sshTimer.Dispose();};
        if(!interactive)return;
        InitUpdates();
        InitChat();
        InitStorage();
        InitHealth();
        try{safe=new(SignInFile);}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){} // Signing in reports it.
        seen=ReadJson<Dictionary<string,DateTime>>(SeenFile)??[];
        foreach(var s in ReadJson<SshSystem[]>(LinuxFile)??[])
        {
            try{linux.Add(SshSystem.Parse(s.Name??"",s.Host??"",s.Port.ToString()) with{Nas=s.Nas,Games=s.Games&&!s.Nas});}
            catch(InvalidDataException){}
        }
        // Everything is checked as soon as the main window opens.
        Shown+=async(_,_)=>{
            bool alone=quiet; // No longer set after the first wait
            CheckLinux();sshTimer.Start();ReadAllStorage();
            // A new Controller starts with its owner password. Nothing can be paired or reached without one.
            if(FirstStart())
            {
                if(OwnerDialog.Ensure(this,Profiles,out bool restore))status.Text="Next, choose Add or remove a system, then Windows PC.";
                else if(restore){RestoreBackup(true);if(StartAgain)return;}
            }
            if(IsDisposed)return;
            // Run from a folder, there is no installer rule yet. Ask before listening, because Windows
            // would otherwise offer its own rule, which is open to every port and address.
            bool open=await Task.Run(PrivateLan.Configured);
            // Nobody asked for Lantern at sign-in, so it does not ask for anything either.
            if(!open&&!IsDisposed&&!alone)open=await PrivateLan.Ask(this,true);
            if(IsDisposed)return;
            presence.Blocked=!open;
            presence.Start();
            ListenForChat();
        };
        sshTimer.Tick+=(_,_)=>{CheckLinux();RenewPairings();};
        FormClosing+=(_,e)=>{
            if(e.CloseReason==CloseReason.UserClosing&&!ConfirmClosing()){e.Cancel=true;return;}
            SaveSeen();
        };
    }
    internal static bool FirstStart()
    {
        if(!File.Exists(Path.Combine(Profiles,PairLink.Role+".bin")))return true;
        try{using var link=new PairLink(Profiles);return !link.Protected&&link.Peers.Length==0;}
        catch(Exception){return false;}
    }
    void SaveSeen()
    {
        if(StartAgain)return; // The restored file is newer than what this window knows.
        foreach(var (pin,at) in presence.Seen())seen[pin]=at;
        foreach(var (system,report) in linuxHealth)if(report.Seen is {} at)seen[system.Address]=at;
        Keep(SeenFile,seen);
    }
    async void CheckFirewall()
    {
        bool open=await Task.Run(PrivateLan.Configured);
        if(IsDisposed)return;
        presence.Blocked=!open;
        ListenForChat();
    }
    void CheckAll()
    {
        CheckFirewall();
        presence.CheckNow();
        CheckLinux();
        ReadAllStorage();
    }
    void CheckLinux(){foreach(var s in linux.ToArray())_=CheckSsh(s);}
    // After a refusal nothing calls there by itself for a while. More calls can make a server block this PC longer.
    readonly Dictionary<string,DateTime> resting=new(StringComparer.OrdinalIgnoreCase);
    bool Resting(SshSystem s)=>signing.Contains(s.Address)||resting.TryGetValue(s.Address,out var until)&&DateTime.UtcNow<until;
    void Rest(SshSystem s,Exception? why)
    {
        if(why is SshRefused or SshBlocked)resting[s.Address]=DateTime.UtcNow.AddMinutes(why is SshBlocked?10:30);
        if(why is SshRefused)heldStorage.Add(s.Address);
        if(why is SshBlocked){linuxHealth[s]=new(Health.Silent,SshHealth(s).Seen);HealthChanged();}
    }
    // Many servers on the internet ignore ping, so silence says something only about a system that answered before,
    // or about a NAS, which is on this network.
    readonly HashSet<string> pinged=new(StringComparer.OrdinalIgnoreCase);
    Health Judge(SshSystem system,bool answers,HealthReport before)
    {
        if(answers){pinged.Add(system.Address);return Health.Online;}
        if(system.Nas||pinged.Contains(system.Address))return Health.Gone;
        // A sign-in is the only proof here. It counts for a while.
        return before is {State:Health.Online,Seen:{} at}&&DateTime.Now-at<TimeSpan.FromMinutes(10)?Health.Online:before.State==Health.Silent?Health.Silent:Health.Unknown;
    }
    async Task CheckSsh(SshSystem system)
    {
        if(!asking.Add(system))return;
        try
        {
            var before=SshHealth(system);
            if(before.State is not Health.Online)linuxHealth[system]=before with{State=Health.Checking};
            HealthChanged();
            bool answers=await SshCheck.Look(system,closing.Token);
            sshMisses[system.Address]=answers?0:sshMisses.GetValueOrDefault(system.Address)+1;
            if(IsDisposed||!linux.Contains(system))return;
            var state=Judge(system,answers,before);
            // It is on, but SSH turned this PC away a moment ago.
            if(state==Health.Online&&before.State==Health.Silent&&resting.TryGetValue(system.Address,out var until)&&DateTime.UtcNow<until)state=Health.Silent;
            linuxHealth[system]=new(state,answers?DateTime.Now:before.Seen);
        }
        catch(OperationCanceledException){}
        finally{asking.Remove(system);}
        if(!IsDisposed)HealthChanged();
    }
    HealthReport SshHealth(SshSystem s)=>linuxHealth.TryGetValue(s,out var known)?known:
        new(Health.Checking,seen.TryGetValue(s.Address,out var at)?at:null);
    // Only the self-test stands in for real PCs.
    Dictionary<string,HealthReport>? stand;
    Dictionary<string,int>? letters;
    HealthReport HealthOf(Target t)=>t.Peer is {} p?stand?.GetValueOrDefault(p.Pin)??presence.Look(p.Pin):t.Ssh is {} s?SshHealth(s):new(Health.Online);
    static string Describe(Target t,HealthReport health)=>health.State switch{
        Health.Online=>"Online",
        Health.Restarting=>"Restarting…",
        Health.Paused=>"Online  •  access paused",
        Health.Outdated=>"Online  •  older Lantern",
        Health.Silent=>t.Ssh!=null?"On, but SSH is not answering":"Lantern is not answering",
        Health.Gone=>"No answer  •  may be off",
        Health.Unknown=>t.Ssh!=null?"Does not answer ping":"Status unavailable",
        _=>"Checking…"};
    // Short enough for a tile. The tooltip has the time.
    static string Day(DateTime at)=>at.Date==DateTime.Today?at.ToString("t"):at.Date==DateTime.Today.AddDays(-1)?"yesterday":at.ToString("d");
    static string When(DateTime? at)=>at is not {} t?"Never":t.Date==DateTime.Today?t.ToString("t"):t.Date==DateTime.Today.AddDays(-1)?"Yesterday "+t.ToString("t"):t.ToString("d");
    const string Tips="Right-click for actions   •   Double-click a paired PC to control it";
    void HealthChanged()
    {
        if(IsDisposed||view!=View.Targets)return;
        foreach(Control c in cards.Controls)c.Invalidate();
        if(cards.Controls.Count>0)ShowOverview();
    }
    // One line that answers "is everything all right?" without reading the cards.
    string Overview()
    {
        var others=machines.Where(m=>!m.Local).Select(m=>(m.Name,Health:HealthOf(m),Pc:m.Peer!=null)).ToArray();
        if(others.Length==0)return "";
        if(others.Any(o=>o.Pc&&o.Health.State==Health.Unknown))
            return (presence.PortBusy?"Another program or a second Lantern window is using the check-in port":"To see which PCs are online, choose Settings, then Allow");
        int online=others.Count(o=>o.Health.State is Health.Online or Health.Paused or Health.Outdated);
        var check=others.Where(o=>o.Health.NeedsChecking).Select(o=>o.Name).ToArray();
        return $"{online} of {others.Length} online"+(check.Length==0?"":"   •   Needs checking: "+string.Join(", ",check.Take(3))+(check.Length>3?$" and {check.Length-3} more":""));
    }

    void OpenAdd()
    {
        while(actions.Items.Count>0)actions.Items[0].Dispose();
        actions.Items.Add("Windows PC…").Click+=(_,_)=>OpenPairing(true);
        actions.Items.Add("NAS over SSH…").Click+=(_,_)=>EditSsh(null,true);
        actions.Items.Add("Linux system over SSH…").Click+=(_,_)=>EditSsh(null);
        actions.Items.Add(new ToolStripSeparator());
        actions.Items.Add("Saved pairings…").Click+=(_,_)=>OpenPairing(false);
        actions.Show(addSystem,new Point(addSystem.Width,0));
    }
    void EditSsh(SshSystem? old,bool nas=false)
    {
        using var form=new SshDialog(old,nas);
        if(form.ShowDialog(this)!=DialogResult.OK||form.Result is not {} next||next==old)return;
        if(linux.Any(s=>s!=old&&s.Address.Equals(next.Address,StringComparison.OrdinalIgnoreCase))){status.Text=next.Address+" is already in the list.";return;}
        var list=linux.ToList();
        int at=old==null?-1:list.IndexOf(old);
        if(at<0)list.Add(next);else list[at]=next;
        if(!SaveLinux(list))return;
        status.Text=next.Name+(old==null?" added.":" saved.");
        Note(next.Name,old==null?next.Nas?"NAS added":"Linux system added":"Linux system changed",next.Address);
        if(old!=null)
        {
            try{safe?.Move(old.Address,next.Address);}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){status.Text=next.Name+" saved, but its sign-in has to be set up again.";}
            Looks.Move(KeyOf(old),KeyOf(next));
            MoveGames(old.Address,next.Address);
            if(view==View.Targets)Filter();
        }
        if(old!=null)_=CheckSsh(next); // Signing in to a new one shows it too.
        if(old!=null&&old.Address!=next.Address)ForgetStorage(old.Address);
        if(old==null)SetSignIn(next);else if(next.Nas)_=ReadStorage(next,false);
    }
    bool SafeReady()
    {
        if(safe==null)
        {
            try{safe=new(SignInFile);}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){status.Text="The saved sign-ins cannot be read right now.";return false;}
        }
        return OwnerDialog.EnsureIfProtected(this,Profiles);
    }
    bool KeepSignIn(SshSystem system,SshSignIn item)
    {
        try{safe!.Set(system.Address,item);return true;}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){status.Text="Signed in, but the sign-in could not be saved.";return false;}
    }
    void SetSignIn(SshSystem system)
    {
        if(!SafeReady())return;
        using var form=new SshSignInDialog(system,safe!.Find(system.Address));
        signing.Add(system.Address);
        DialogResult answer;
        try{answer=form.ShowDialog(this);}finally{signing.Remove(system.Address);}
        if(answer!=DialogResult.OK||form.Result is not {} item)
        {
            Rest(system,form.Problem);
            if(!covered&&!IsDisposed&&!Resting(system)&&linux.Contains(system))_=CheckSsh(system);
            return;
        }
        if(!KeepSignIn(system,item))return;
        Note(system.Name,"Sign-in saved for "+item.User,item.ByKey?"With an SSH key":"With a password");
        ForgetStorage(system.Address);
        SignedIn(system,item.User,form.About);
        resting.Remove(system.Address);
        if(system.Nas){storage[system.Address]=(form.Reading,form.Problem?.Message);HealthChanged();}
    }
    void SignedIn(SshSystem system,string user,string about)
    {
        linuxHealth[system]=new(Health.Online,DateTime.Now);
        HealthChanged();
        status.Text=$"Signed in to {system.Name} as {user}."+(about==""?"":" It runs "+about+".");
    }
    // Signs in with what is saved. Lantern never does this by itself. Returns null after saying what went wrong.
    async Task<(T Client,string User)?> EnterSsh<T>(SshSystem system,Func<Renci.SshNet.ConnectionInfo,T> create,CancellationToken ct) where T:Renci.SshNet.BaseClient
    {
        if(safe?.Find(system.Address)==null)SetSignIn(system);
        if(safe?.Find(system.Address)==null||!SafeReady()||safe.Find(system.Address) is not {} item||!signing.Add(system.Address))return null;
        status.Text=$"Signing in to {system.Name}…";
        T? client=null;
        bool given=false;
        string? problem=null;
        string why="";
        try
        {
            var secret=SshSafe.Unpack(item);
            (client,string hostKey)=await SshSignInDialog.Connect(this,system,item.User,secret,item.HostKey,false,create,ct);
            // Locking the fleet meanwhile stops this too.
            if(IsDisposed||ct.IsCancellationRequested)return null;
            // An owner password that was set later now protects this one too.
            bool stale=item.HostKey!=hostKey||!item.Owned&&OwnerLock.Unlocked;
            if(stale&&safe.Find(system.Address)==item&&!KeepSignIn(system,SshSafe.Pack(item.User,secret,hostKey)))return null;
            linuxHealth[system]=new(Health.Online,DateTime.Now);
            HealthChanged();
            given=true;
            resting.Remove(system.Address);
            return (client,item.User);
        }
        catch(OperationCanceledException){}
        catch(Exception ex)when(ex is SshProblem or InvalidDataException or OwnerLockedException){problem=ex.Message;why=(ex as SshProblem)?.Why??"";Rest(system,ex);}
        finally{signing.Remove(system.Address);if(!given)client?.Dispose();}
        if(problem!=null&&!IsDisposed&&!covered)
        {
            status.Text=system.Name+": "+problem;
            ActivityLog.Add(ActivityLog.Session,system.Name,"Sign in as "+item.User,problem,true,why);
            // The status line alone is easy to miss.
            LanternBox.Show(this,problem,"Could not sign in to "+system.Name,MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
        return null;
    }
    readonly List<CancellationTokenSource> linuxSessions=[];
    void EndLinuxSessions(){foreach(var c in linuxSessions.ToArray())c.Cancel();}
    // Linux windows do not use the check-in port, so several can be open, also next to a session with a PC.
    async void OpenLinux<T>(SshSystem system,string what,Func<Renci.SshNet.ConnectionInfo,T> create,Func<T,string,CancellationTokenSource,(Form Window,Func<CancellationToken,Task> Run)> open) where T:Renci.SshNet.BaseClient
    {
        using var c=CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        linuxSessions.Add(c);
        if(await EnterSsh(system,create,c.Token) is not {} entered){linuxSessions.Remove(c);return;}
        using var client=entered.Client;
        var entry=ActivityLog.Begin(ActivityLog.Session,system.Name,$"{what} as {entered.User}");
        Form? window=null;
        string? problem=null;
        try
        {
            client.KeepAliveInterval=TimeSpan.FromSeconds(30);
            var (form,run)=open(client,entered.User,c);
            window=form;
            form.Show();
            status.Text=$"Signed in to {system.Name} as {entered.User}.";
            await run(c.Token);
        }
        catch(OperationCanceledException){}
        catch(InvalidDataException ex){problem=ex.Message;}
        catch(Exception ex)when(ex is Renci.SshNet.Common.SshException or System.Net.Sockets.SocketException or IOException or InvalidOperationException)
        {
            problem=$"The session with {system.Name} could not start or broke off.\n\nThe server may not allow this for {entered.User}."+(system.Nas&&what=="File transfer"?" On an ASUSTOR NAS, SFTP has its own switch next to SSH.":"");
        }
        finally
        {
            linuxSessions.Remove(c);
            entry.Done(problem?.Split('\n')[0]??"Ended",problem!=null);
            window?.Dispose();
            // Saying goodbye to a server that is gone can take a while.
            await Task.Run(()=>{try{client.Dispose();}catch(Exception ex)when(ex is Renci.SshNet.Common.SshException or System.Net.Sockets.SocketException or IOException or InvalidOperationException){}});
        }
        if(IsDisposed)return;
        status.Text="Session with "+system.Name+" ended.";
        if(problem!=null&&!covered)LanternBox.Show(this,problem,"Session with "+system.Name,MessageBoxButtons.OK,MessageBoxIcon.Warning);
    }
    void OpenShell(SshSystem system)=>OpenLinux(system,"Command line",info=>new Renci.SshNet.SshClient(info),(client,user,c)=>{
        var window=new ShellWindow(system.Name,user,c);
        return (window,ct=>window.Run(client,ct));
    });
    static string CopiesFile=>Path.Combine(DataFolder,"unfinished-copies.json");
    void OpenLinuxFiles(SshSystem system,bool find=false)=>OpenLinux(system,"File transfer",info=>new Renci.SshNet.SftpClient(info),(client,user,c)=>{
        var window=new FileTransferWindow(system.Name,c,()=>!client.IsConnected,true){Systems=()=>FilePartners(null,system,null),Key=KeyOf(system),Store=CopiesFile,FindFirst=find};
        return (window,ct=>window.Serve(new SftpSide(client),"signed in as "+user,ct));
    });
    string OnlyCopy(SshSystem system)=>safe?.Find(system.Address) is {ByKey:true}?"\n\nIf you no longer have the original key file, this is your only copy of the key. Choose No.":"";
    // Lantern may hold the only copy of a key, so a locked Lantern deletes nothing.
    bool OwnerAllows()=>OwnerLock.Unlocked||OwnerDialog.EnsureIfProtected(this,Profiles,true);
    void ForgetSignIn(SshSystem system)
    {
        if(!OwnerAllows())return;
        if(LanternBox.Show(this,$"Forget the saved sign-in for {system.Name}?\n\nLantern deletes its encrypted copy of the password or key. Your own key file and the server stay as they are.{OnlyCopy(system)}","Forget sign-in",
            MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        if(DropSignIn(system)){Note(system.Name,"Saved sign-in forgotten");status.Text="Sign-in for "+system.Name+" forgotten.";HealthChanged();}
    }
    bool DropSignIn(SshSystem system)
    {
        try{safe?.Remove(system.Address);ForgetStorage(system.Address);return true;}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){status.Text="Could not delete the saved sign-in.";return false;}
    }
    void RemoveSsh(SshSystem system)
    {
        if(!OwnerAllows())return;
        if(LanternBox.Show(this,$"Remove {system.Name} ({system.Address}) from Lantern, with its saved sign-in?\n\nNothing changes on that system.{OnlyCopy(system)}","Remove system",
            MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        if(!DropSignIn(system))return;
        if(!SaveLinux(linux.Where(s=>s!=system).ToList()))return;
        Looks.Forget(KeyOf(system));
        ForgetGames(system.Address);
        status.Text=system.Name+" removed.";
        Note(system.Name,"Linux system removed",system.Address);
    }
    bool SaveLinux(List<SshSystem> list)
    {
        if(!Keep(LinuxFile,list)){status.Text="Could not save the list. Nothing was changed.";return false;}
        linux.Clear();linux.AddRange(list);
        foreach(var gone in linuxHealth.Keys.Except(linux).ToArray())linuxHealth.Remove(gone);
        machines.RemoveAll(m=>m.Ssh!=null);
        machines.AddRange(linux.Select(s=>new Target(null,s)));
        if(view==View.Targets)Filter();
        return true;
    }
}

internal sealed class SshDialog : SupportForm
{
    readonly Label status;
    readonly SoftRadio box,games;
    internal SshSystem? Result;
    internal SshDialog(SshSystem? old,bool nas=false):base(old==null?nas?"Add a NAS":"Add a Linux system":"Edit system",368)
    {
        MinimizeBox=false;
        Head(nas||old?.Nas==true?Shelf.Disk:old?.Games==true?GameWindow.Glyph:Shelf.Server,old==null?nas?"Add a NAS":"Add a Linux system":"Edit system",
            old==null?"Lantern checks whether the system is on. Next, you can set up signing in.":"A new address asks you to check the server's key again before Lantern signs in.");
        var name=Input("Name");name.Text=old?.Name??"";name.MaxLength=63;
        var host=Input("Host name or IP address",false,0,388);host.Text=old?.Host??"";host.MaxLength=253;
        var port=Input("SSH port",false,400,112);port.Text=(old?.Port??22).ToString();port.MaxLength=5;
        Place(new Label{Text="What it is for",ForeColor=Shelf.Muted,UseMnemonic=false},22,Y,512,22);Y+=26;
        var plain=Place(new SoftRadio{Text="General"},24,Y,166,36);
        box=Place(new SoftRadio{Text="Storage (NAS)"},197,Y,166,36);
        games=Place(new SoftRadio{Text="Game servers"},370,Y,166,36);
        Y+=36+10;
        var what=Say("",2,4);
        void Explain()=>what.Text=games.Checked?"A double-click opens its game servers. The command line stays in the right-click menu.":box.Checked?"Shows its storage, read every 15 minutes.":"A double-click opens its command line.";
        foreach(var r in new[]{plain,box,games})r.CheckedChanged+=(_,_)=>Explain();
        (old?.Nas??nas?box:old?.Games==true?games:plain).Checked=true;
        status=Say("",2,6);status.ForeColor=Shelf.Amber;
        var save=Make(old==null?"Add":"Save",(_,_)=>{
            try{Result=SshSystem.Parse(name.Text,host.Text,port.Text) with{Nas=box.Checked,Games=games.Checked};DialogResult=DialogResult.OK;}
            catch(InvalidDataException ex){status.Text=ex.Message;}
        },true);
        var cancel=Make("Cancel",(_,_)=>DialogResult=DialogResult.Cancel);
        Foot(cancel,save);AcceptButton=save;CancelButton=cancel;
    }
    internal static void CheckUi()
    {
        using var form=new SshDialog(null){Opacity=0,ShowInTaskbar=false};
        form.Show();
        ((Button)form.AcceptButton!).PerformClick();
        if(form.Result!=null||form.status.Text.Length==0)throw new InvalidOperationException("Empty SSH system");
        using var shot=new Bitmap(form.Width,form.Height);
        form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
        shot.Save("ssh-system.local.png");
        using var edit=new SshDialog(new("Game server","192.168.1.30",22,false,true)){Opacity=0,ShowInTaskbar=false};
        edit.Show();
        if(!edit.games.Checked)throw new InvalidOperationException("Game servers choice");
        using(var other=new Bitmap(edit.Width,edit.Height)){edit.DrawToBitmap(other,new Rectangle(Point.Empty,other.Size));other.Save("ssh-games.local.png");}
        edit.box.Checked=true;((Button)edit.AcceptButton!).PerformClick();
        if(edit.Result is not {Nas:true,Games:false})throw new InvalidOperationException("One purpose at a time");
    }
}
