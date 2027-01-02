using Renci.SshNet;

namespace Lantern;

// The game servers of one Linux system. It reads every few seconds while the window is open.
// It changes something only after a click: start, stop, the settings file and a port in ufw.
internal sealed class GameWindow : Form
{
    internal const string Glyph="\uE7FC";
    static readonly TimeSpan Pace=TimeSpan.FromSeconds(10),Quick=TimeSpan.FromSeconds(2),WallPace=TimeSpan.FromMinutes(1);
    const int Power=6,Setup=7,Open=8;
    readonly string name,host;
    readonly CancellationTokenSource session;
    readonly Func<GameServer[],bool> keep;
    readonly Action<GameReading> console;
    readonly DarkList list=new(){MultiSelect=false,Tall=40,AccessibleName="Game servers"};
    readonly Label title=FileLook.Text("Game servers",Color.White),about=FileLook.Text("Reading…",FileLook.Muted),foot=FileLook.Text("",FileLook.Muted);
    readonly TextBox detail=new(){Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,ForeColor=Shelf.Muted,AccessibleName="Details"};
    readonly ContextMenuStrip menu=Shelf.Dress(new ContextMenuStrip());
    readonly Button find,add,make,openPort,copies;
    readonly SemaphoreSlim line=new(1,1);
    readonly SemaphoreSlim nudge=new(0,1);
    GameServer[] servers;
    GameReading[] rows=[];
    Dictionary<GameServer,(int Now,int Most,string Version)> players=[];
    SshClient? client;
    GameLook? last;
    internal Action<int,int>? Counted;
    // Whether this is the owner password, and whether there is one at all.
    internal Func<string,bool> IsOwner=_=>false;
    internal Func<bool> HasOwner=()=>true;
    int S(int v)=>v*DeviceDpi/96;
    protected override bool ShowWithoutActivation=>Opacity==0;
    internal GameWindow(string system,string address,GameServer[] known,CancellationTokenSource c,Func<GameServer[],bool> save,Action<GameReading> openConsole,Action commandLine)
    {
        name=system;host=address;servers=known;session=c;keep=save;console=openConsole;
        Text="Lantern  •  Game servers on "+system;
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font=new Font("Segoe UI",9.5f);BackColor=FileLook.Base;ForeColor=Color.White;
        StartPosition=FormStartPosition.CenterScreen;
        ClientSize=new(S(1080),S(600));MinimumSize=new(S(980),S(440));
        Padding=new(S(20),S(12),S(20),S(8));
        title.Font=new Font("Segoe UI",14.5f,FontStyle.Bold);
        find=FileLook.Button("Find servers…",()=>_=Find(true),Shelf.Search);
        add=FileLook.Button("Add by hand…",()=>Edit(null),Shelf.Add);
        make=FileLook.Button("New server…",()=>Choices(make!),Shelf.Box);
        var bar=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=5,RowCount=1,Margin=Padding.Empty};
        bar.ColumnStyles.Add(new(SizeType.Percent,100));for(int i=0;i<4;i++)bar.ColumnStyles.Add(new(SizeType.AutoSize));
        bar.Controls.AddRange([title,FileLook.Button("Command line",commandLine,Shelf.Keys),find,add,make]);
        list.SetColumns(("Server",16,false),("Game",21,false),("State",14,false),("Port",12,false),("Players",7,false),("Memory",8,false),("",6,false),("",8,false),("",8,false));
        list.Cell=(i,column)=>i>=rows.Length?("",Color.White):Cell(rows[i],column);
        list.PushColumns=[Power,Setup,Open];
        list.Push=(i,column)=>i>=rows.Length||last==null?null:Offer(rows[i],column);
        list.Pushed=(i,column)=>{
            if(i>=rows.Length)return;
            var r=rows[i];
            if(column==Open)OpenConsole(r);else if(column==Setup)_=Settings(r);else if(r.Running)Stop(r,false);else Start(r);
        };
        list.SelectedIndexChanged+=(_,_)=>Describe();
        list.DoubleClick+=(_,_)=>{if(Picked is {Screen:not ""} r&&!list.OverPush)OpenConsole(r);};
        list.KeyDown+=(_,e)=>{
            if(e.KeyCode==Keys.Enter&&Picked is {Screen:not ""} r){e.SuppressKeyPress=true;OpenConsole(r);}
            else if(e.KeyData is Keys.Apps or (Keys.Shift|Keys.F10)&&list.Chosen is [var i]){e.SuppressKeyPress=true;Menu(list.GetItemRect(i).Location+new Size(S(40),S(20)));}
        };
        list.MouseUp+=(_,e)=>{if(e.Button==MouseButtons.Right&&Picked!=null)Menu(e.Location);};
        var page=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Margin=Padding.Empty};
        page.RowStyles.Add(new(SizeType.Absolute,S(48)));page.RowStyles.Add(new(SizeType.Absolute,S(30)));page.RowStyles.Add(new(SizeType.Percent,100));
        page.RowStyles.Add(new(SizeType.Absolute,S(134)));page.RowStyles.Add(new(SizeType.Absolute,S(28)));
        title.Margin=about.Margin=foot.Margin=Padding.Empty;
        detail.Margin=new(S(14),S(21),S(14),S(12));
        Shelf.Field(detail,Shelf.Strip,38,13,false);
        openPort=FileLook.Button("Open port…",()=>_=OpenPort(),Shelf.Shield);openPort.Visible=false;openPort.Margin=new(S(14),S(12),0,0);
        var lower=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
        lower.ColumnStyles.Add(new(SizeType.Percent,100));lower.ColumnStyles.Add(new(SizeType.AutoSize));
        copies=FileLook.Button("Backups…",()=>{if(Picked is {} r&&HasWorld(r))_=Backups();else AllBackups();},Shelf.Save);copies.Visible=false;copies.Margin=new(S(14),S(12),0,0);
        var side=new FlowLayoutPanel{AutoSize=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Margin=Padding.Empty};
        side.Controls.AddRange([copies,openPort]);
        lower.Controls.AddRange([detail,side]);
        page.Controls.AddRange([bar,about,list,lower,foot]);
        Controls.Add(page);
        FileLook.DarkTitle(this);
        Resize+=(_,_)=>{if(WindowState!=FormWindowState.Minimized)Nudge();};
        FormClosing+=(_,e)=>{
            if(e.CloseReason==CloseReason.UserClosing&&!session.IsCancellationRequested&&jobs.FirstOrDefault(j=>j.Value.Again).Key is {} waits&&
                LanternBox.Show(this,$"{waits.Name} has not started again yet. Close anyway?\n\nLantern starts it only while this window is open, so it may stay off.","Close anyway",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)e.Cancel=true;
        };
        FormClosed+=(_,_)=>{
            foreach(var j in jobs.Values)j.Entry.Done("The window was closed before the end was known",true);
            jobs.Clear();
            try{session.Cancel();}catch(ObjectDisposedException){}
        };
        find.Enabled=add.Enabled=make.Enabled=false;
        Display(null);
    }
    static (string,Color) Cell(GameReading r,int column)=>column switch{
        0=>(r.Server.Name,Color.White),
        1=>(r.Game,FileLook.Muted),
        2=>(r.Said,r.State switch{GameState.On=>Color.White,GameState.Starting or GameState.Closed or GameState.Idle or GameState.Missing=>FileLook.Amber,_=>FileLook.Muted}),
        3=>(r.Port==0?"–":r.Port.ToString(),r.Note!=""&&r.State!=GameState.Unknown?FileLook.Amber:Color.White),
        4=>("",Color.White),
        5=>(r.Memory==0?"–":StorageReading.Amount(r.Memory),FileLook.Muted),
        _=>("",Color.White)};
    static Color Tint(GameState s)=>s switch{GameState.On=>Shelf.Green,GameState.Starting=>Shelf.Yellow,GameState.Closed or GameState.Idle or GameState.Missing=>Shelf.Amber,_=>Shelf.Faint};
    GameReading? Picked=>list.Chosen is [var i]&&i<rows.Length?rows[i]:null;
    void Nudge(){if(nudge.CurrentCount==0)try{nudge.Release();}catch(SemaphoreFullException){}}

    void Display(GameLook? look)
    {
        var picked=Picked?.Server;
        last=look??last;
        rows=look?.Servers??[..servers.Select(s=>rows.FirstOrDefault(r=>r.Server==s)??new GameReading(s,GameState.Unknown))];
        list.Cell=(i,column)=>i>=rows.Length?("",Color.White):
            column==0?(rows[i].Server.Name,Color.White):
            column==4?(players.TryGetValue(rows[i].Server,out var p)&&rows[i].State==GameState.On?$"{p.Now} of {p.Most}":"–",FileLook.Muted):
            column==2&&last==null?("Reading…",FileLook.Muted):
            column==2&&jobs.TryGetValue(rows[i].Server,out var job)&&(job.Stops?rows[i].Running:!rows[i].Running)?(job.Stops?"Stopping…":"Starting…",FileLook.Amber):
            column==3?PortCell(rows[i]):Cell(rows[i],column);
        list.Dot=i=>i<rows.Length&&last!=null?Tint(rows[i].State):Shelf.Faint;
        list.SelectedIndices.Clear();
        list.SetCount(rows.Length);
        int at=picked==null?-1:Array.FindIndex(rows,r=>r.Server==picked);
        if(at>=0)list.SelectedIndices.Add(at);
        list.Invalidate();
        int on=rows.Count(r=>r.State==GameState.On);
        title.Text="Game servers"+(rows.Length>0&&last!=null?$"   {on} of {rows.Length} on":"");
        if(last is {} l)
        {
            about.Text=$"{name}   •   {host}   •   "+(l.Account==GameAccount.Root?"Signed in as root":l.Account==GameAccount.Sudo?$"Signed in as {l.User}, with sudo":$"Signed in as {l.User}, a normal account")+
                (l.MemoryAll>0?$"   •   RAM {StorageReading.Amount(l.MemoryFree)} free of {StorageReading.Amount(l.MemoryAll)}":"")+(l.DiskFree>0?$"   •   Disk {StorageReading.Amount(l.DiskFree)} free":"");
            if(look!=null)Counted?.Invoke(on,rows.Length);
        }
        Describe();
    }
    void Describe()
    {
        string text;
        if(Picked is {} r)
        {
            var s=r.Server;
            var lines=new List<string>{s.Name+"   •   "+(r.Game==""?"":r.Game+"   •   ")+(last==null?"Reading…":r.Said)};
            lines.Add(string.Join("   •   ",new[]{s.Folder,s.Script==""?"no start script":s.Script,r.Screen!=""?"screen "+r.Screen:s.Session!=""?"screen "+s.Session:"no screen"}.Where(t=>t!="")));
            var more=new List<string>();
            if(s.User!="")more.Add("runs as "+s.User);
            if(r.Open is {Length:>0} open)more.Add((open.Length==1?"open port ":"open ports ")+string.Join(", ",open.Take(12)));
            if(players.TryGetValue(s,out var p)&&r.State==GameState.On&&p.Version!="")more.Add("version "+p.Version);
            if(more.Count>0)lines.Add(string.Join("   •   ",more));
            if(r.Backup)lines.Add("A backup, restore or update is running.");
            if(r.Note!="")lines.Add(r.Note);
            if(last!=null&&wall.Said(GameWall.Needs(r)) is {Length:>0} fire)lines.Add(fire);
            if(r.Running&&r.Screen=="")lines.Add("It does not run in a screen that this account can open, so there is no console here.");
            text=string.Join("\r\n",lines);
        }
        else text=servers.Length==0?"No game servers in the list yet. Choose Find servers, or add one by hand.":"Choose a server to see everything about it.";
        if(last is {Account:not GameAccount.Root} l)
            text+=$"\r\n{l.User} sees only its own screens and programs. Start scripts are read from {l.Home}. For servers that root runs, sign in as root.";
        if(detail.Text!=text)detail.Text=text;
        copies.Visible=last!=null;copies.Text=Picked is {} kept&&HasWorld(kept)?"Backups…":"All backups…";
        openPort.Visible=last!=null&&Picked is {} shut&&wall.Missing(GameWall.Needs(shut)).Length>0;
    }
    new void Menu(Point at)
    {
        if(Picked is not {} r)return;
        while(menu.Items.Count>0)menu.Items[0].Dispose();
        void Add(string label,bool on,Action run){var item=menu.Items.Add(label);item.Enabled=on;item.Click+=(_,_)=>run();}
        bool free=client!=null&&!Waits(r.Server);
        Add("Start",free&&GameControl.NoStart(r)==null,()=>Start(r));
        Add("Stop…",free&&CanStop(r),()=>Stop(r,false));
        Add("Restart…",free&&CanStop(r)&&r.Server is {Script:not "",Session:not ""},()=>Stop(r,true));
        Add("Open console",r.Screen!="",()=>OpenConsole(r));
        menu.Items.Add(new ToolStripSeparator());
        if(r.Satisfactory)Add("How to change the port…",true,()=>LanternBox.Show(this,"Satisfactory takes its ports from the start script, not from a settings file.\n\nPut them between the quotes of START_ARGS, such as START_ARGS=\"-Port=7787 -ReliablePort=8899\". The first is for the game and needs TCP and UDP, the second is for messages over TCP. Then restart the server and check the firewall here.","Port of Satisfactory",MessageBoxButtons.OK,MessageBoxIcon.Information));
        else Add("Settings…",Offer(r,Setup)!=null,()=>_=Settings(r));
        Add("Backups…",client!=null&&HasWorld(r),()=>_=Backups());
        Add("All backups…",client!=null,AllBackups);
        if(GameUpdates.Offered(r))Add("Update…",free,()=>Update(r));
        if(wall.Missing(GameWall.Needs(r)).Length>0)Add("Open port…",client!=null,()=>_=OpenPort());
        menu.Items.Add(new ToolStripSeparator());
        Add("Edit entry…",add.Enabled,()=>Edit(r.Server));
        Add("Take off this list only",add.Enabled,()=>Drop(r.Server));
        Add("Delete server…",free&&!r.Running&&r.Real!="",()=>Delete(r));
        menu.Show(list,at);
    }
    void OpenConsole(GameReading r)
    {
        if(Foreign(r))
        {
            LanternBox.Show(this,$"This screen belongs to {r.ScreenUser}. Lantern is signed in as {last!.User}, and Linux lets only {r.ScreenUser} open it.","Console",MessageBoxButtons.OK,MessageBoxIcon.Information);
            return;
        }
        console(r);
    }
    bool Save(GameServer[] next)
    {
        if(!keep(next)){foot.ForeColor=FileLook.Amber;foot.Text="Could not save the list. Nothing was changed.";return false;}
        servers=next;
        Display(null);Nudge();
        return true;
    }
    void Edit(GameServer? old)
    {
        using var form=new GameDialog(old,last?.Home??"/root");
        if(form.ShowDialog(this)!=DialogResult.OK||form.Result is not {} next||IsDisposed)return;
        int at=old==null?-1:Array.IndexOf(servers,old);
        if(old!=null&&at<0)return;
        if(servers.Where((_,i)=>i!=at).Contains(next)){foot.Text=next.Name+" is already in the list.";return;}
        Save(at<0?[..servers,next]:[..servers[..at],next,..servers[(at+1)..]]);
    }
    void Drop(GameServer server)
    {
        if(LanternBox.Show(this,$"Take {server.Name} off this list?\n\nThe server, its script and its files stay as they are. Find servers brings it back.","Take off",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        Save([..servers.Where(s=>s!=server)]);
    }

    // ---------------- what the buttons do
    sealed class Job{internal bool Stops,Again,Slow,Twice,Asked;internal DateTime Since=DateTime.UtcNow;internal DateTime? Ended;internal ActivityRun Entry=null!;}
    readonly Dictionary<GameServer,Job> jobs=[];
    // A stop that shows no effect after half a minute can be sent again.
    bool Waits(GameServer s)=>jobs.TryGetValue(s,out var j)&&!(j.Stops&&DateTime.UtcNow-j.Since>TimeSpan.FromSeconds(30));
    GameWall wall=GameWall.Unasked;
    DateTime wallAt;
    bool working;
    string? Offer(GameReading r,int column)=>column switch{
        Open=>r.Screen!=""?"Console":null,
        Setup=>r.Kind.Contains("Minecraft")&&r.State!=GameState.Missing?"Settings":null,
        _=>client==null&&!testing||Waits(r.Server)?null:r.Running?CanStop(r)?"Stop":null:GameControl.NoStart(r)==null?"Start":null};
    bool testing;
    // Linux lets only the owner of a screen type into it.
    bool Foreign(GameReading r)=>last is {} l&&r.ScreenUser!=""&&r.ScreenUser!=l.User;
    bool CanStop(GameReading r)=>GameControl.NoStop(r)==null&&!Foreign(r);
    (string,Color) PortCell(GameReading r)
    {
        var (text,color)=Cell(r,3);
        return wall.State!=WallState.On||r.Port==0?(text,color):wall.All(GameWall.Needs(r)) switch{
            WallView.Open=>(text+"  open",r.Taken?FileLook.Amber:Color.White),WallView.Partly=>(text+"  partly",FileLook.Amber),WallView.Shut=>(text+"  closed",FileLook.Amber),WallView.Refused=>(text+"  blocked",FileLook.Amber),_=>(text,color)};
    }
    void Tell(string text,bool problem=false){if(IsDisposed)return;foot.ForeColor=problem?FileLook.Amber:FileLook.Muted;foot.Text=text;told=DateTime.UtcNow+TimeSpan.FromSeconds(problem?60:15);}
    DateTime told;
    static bool Broken(Exception ex)=>ex is TimeoutException or InvalidDataException or Renci.SshNet.Common.SshException or IOException or ObjectDisposedException or InvalidOperationException or System.Net.Sockets.SocketException;
    // One click at a time. What is on the screen may be ten seconds old, so every step looks again first.
    async void Do(string what,Func<CancellationToken,Task> run)
    {
        if(working||client==null)return;
        working=true;
        try{await run(session.Token);}
        catch(OperationCanceledException){}
        catch(Exception ex)when(Broken(ex)){Tell(ex is InvalidDataException?ex.Message:$"{what}: the server did not answer. Look at the state before you try again.",true);}
        finally{working=false;if(!IsDisposed){list.Invalidate();Nudge();}}
    }
    async Task<GameReading> Fresh(GameServer s,CancellationToken ct)=>(await Look(servers.Contains(s)?servers:[s],ct)).Servers.First(r=>r.Server==s);
    void Start(GameReading r)=>Do("Start "+r.Server.Name,async ct=>{
        if(r.Twin!=""&&LanternBox.Show(this,$"Start {r.Server.Name}?\n\nIt has the same folder as {r.Twin}, so this opens the same world.","Start",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        await StartNow(r.Server,ct);
    });
    async Task StartNow(GameServer s,CancellationToken ct)
    {
        Tell($"Starting {s.Name}…");
        var now=await Fresh(s,ct);
        if(GameControl.NoStart(now) is {} no)throw new InvalidDataException($"{s.Name} was not started. {no}");
        var job=new Job{Entry=ActivityLog.Begin(ActivityLog.Install,name,"Start game server "+s.Name,s.Script)};
        jobs[s]=job;list.Invalidate();
        try
        {
            string token=GameProbe.Token();
            var (code,said)=GameControl.Started(await Ask(GameControl.StartCommand(token,s),ct),token);
            if(code!=0)
            {
                string why=said.Split('\n').Select(l=>l.Trim()).LastOrDefault(l=>l!="")??"";
                throw new InvalidDataException($"The start script of {s.Name} ended with an error"+(code==124?", because it took too long":"")+(why==""?".":": "+new string([..why.Where(c=>!char.IsControl(c)).Take(160)])));
            }
            Tell($"The start script of {s.Name} has run. A modpack can take some minutes.");
        }
        catch(Exception ex)when(Broken(ex)){jobs.Remove(s);job.Entry.Done(ex is InvalidDataException?ex.Message:"The connection broke off",true);throw;}
    }
    void Stop(GameReading r,bool again)=>Do((again?"Restart ":"Stop ")+r.Server.Name,async ct=>{
        var s=r.Server;
        string more,token=GameProbe.Token(),what=again?"Restart":"Stop";bool loses=false;
        string then=again?" When it is off, Lantern runs its start script. Keep this window open until then.":"";
        if(r.Satisfactory)
        {
            string user=s.User!=""?s.User:last?.User??"root";
            string age=(await Ask(GameControl.SaveAgeCommand(user),ct)).Trim();
            using var form=new GameStopDialog(s.Name,what,long.TryParse(age,out long seconds)&&seconds>=0?$"The last save is {Span(seconds)} old.":"Lantern found no save, so it cannot say how old the last one is.");
            if(form.ShowDialog(this)!=DialogResult.OK||IsDisposed||ct.IsCancellationRequested)return;
            await StopNow(s,again,ct,form.Secret,form.Secret==null);
            return;
        }
        if(r.Palworld)
        {
            loses=!(await Ask(GameControl.PalworldCommand(token,s,false),ct)).Contains(token+" ready");
            more=(loses?"Everything since the last automatic save is lost, which is up to 30 seconds by default. Palworld saves before it stops only through its web interface, and that is off or does not answer here. Lantern sends Ctrl+C to its console instead.":"Lantern stops it through its own web interface, which saves the world first.")+then;
        }
        else if(r.Valheim)more="Lantern sends Ctrl+C to its console. Valheim then saves the world and ends. Players who are on it lose the connection."+then;
        else more=(players.TryGetValue(s,out var p)&&p.Now>0?p.Now==1?"1 player is on it now. ":$"{p.Now} players are on it now. ":"")+"Lantern types stop in its console, which saves the world first."+then;
        if(LanternBox.Show(this,$"{what} {s.Name}?\n\n{more}",what,MessageBoxButtons.YesNo,loses?MessageBoxIcon.Warning:MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        await StopNow(s,again,ct,null,loses);
    });
    static string Span(long seconds)=>seconds<90?$"{seconds} seconds":seconds<5400?$"{seconds/60} minutes":seconds<172800?$"{seconds/3600} hours":$"{seconds/86400} days";
    async Task StopNow(GameServer s,bool again,CancellationToken ct,string? secret=null,bool force=false)
    {
        var now=await Fresh(s,ct);
        if(GameControl.NoStop(now) is {} no)throw new InvalidDataException($"{s.Name} was not stopped. {no}");
        if(last is {} l&&now.ScreenUser!=""&&now.ScreenUser!=l.User)throw new InvalidDataException($"The screen of {s.Name} belongs to {now.ScreenUser}, so {l.User} cannot stop it.");
        // Sent again. A restart stays one.
        if(jobs.Remove(s,out var before)){again|=before.Again;before.Entry.Done("Sent again",true);}
        var job=new Job{Stops=true,Again=again,Entry=ActivityLog.Begin(ActivityLog.Install,name,(again?"Restart":"Stop")+" game server "+s.Name)};
        jobs[s]=job;list.Invalidate();
        try
        {
            string t=GameProbe.Token();
            if(!force&&(now.Satisfactory||now.Palworld))
            {
                string said=now.Palworld?await Ask(GameControl.PalworldCommand(t,s,true),ct):await Ask(GameControl.FactoryCommand(t,now.Port>0?now.Port:7777),ct,GameControl.FactoryLogin(secret??""));
                if(GameControl.Refused(said,t) is {} refused)throw new InvalidDataException($"{refused} {s.Name} was not stopped.");
            }
            else if(!(await Ask(now.Kind.Contains("Minecraft")?GameControl.StopCommand(now.Screen):GameControl.InterruptCommand(now.Screen),ct)).Contains("typed"))throw new InvalidDataException($"The console of {s.Name} did not take the command. Nothing was stopped.");
            Tell(force?$"{s.Name} is stopping…":$"{s.Name} is saving and stopping…");
        }
        catch(Exception ex)when(Broken(ex)){jobs.Remove(s);job.Entry.Done(ex is InvalidDataException?ex.Message:"The connection broke off",true);throw;}
    }
    // What became of a start or stop, after each look. Lantern never ends a server by force.
    async Task Follow(GameLook look,CancellationToken ct)
    {
        foreach(var (s,job) in jobs.ToArray())
        {
            var past=DateTime.UtcNow-job.Since;
            if(look.Servers.FirstOrDefault(r=>r.Server==s) is not {} r){jobs.Remove(s);job.Entry.Done("Taken off the list",true);continue;}
            void End(string said,bool problem=false){jobs.Remove(s);job.Entry.Done(said,problem);Tell(said,problem);}
            if(!job.Stops)
            {
                if(r.State==GameState.On)End($"{s.Name} is on.");
                else if(r.State==GameState.Closed)End($"{s.Name} runs, but its port is still closed. Look at its console.",true);
                // The usual script types into a screen that it has just opened. Now and then that is too early, and the screen stays empty.
                else if(r.State==GameState.Idle&&past>TimeSpan.FromSeconds(15))End($"The start script opened a screen for {s.Name}, but no game started in it. Open its console to see why. Typing exit there closes it, then you can start again.",true);
                else if(r.Running&&!job.Asked&&!working&&past>TimeSpan.FromSeconds(10)&&r.Kind.Contains("Minecraft")&&s.Folder!=""&&r.Screen!=""&&!Foreign(r))await Missing(r,job,ct);
                else if(!r.Running&&past>TimeSpan.FromSeconds(15))End($"{s.Name} did not stay on. Its log or its start script may say why.",true);
            }
            else if(r.Running&&r.Up is {} up&&up+TimeSpan.FromSeconds(4)<past)End($"{s.Name} stopped and started again by itself. Its start script seems to do that.",!job.Again);
            else if(r.Running)
            {
                if(past>TimeSpan.FromSeconds(8)&&!job.Twice&&r.Kind.Contains("Minecraft")&&s.Folder!=""&&r.Screen!="")
                {
                    job.Twice=true;
                    if((await Ask(GameControl.StopAgainCommand(s,r.Screen),ct)).Contains("typed"))Tell($"{s.Name} did not react to the first stop, so Lantern has sent it again…");
                }
                if(past<TimeSpan.FromMinutes(2)||job.Slow)continue;
                job.Slow=true;
                string line=s.Folder==""?"":new([..(await Ask(GameControl.LastLineCommand(s),ct)).Trim().Where(c=>!char.IsControl(c)).Take(160)]);
                Tell($"{s.Name} is still stopping after two minutes. Lantern keeps waiting."+(line==""?" Look at its console.":" Last line: "+line),true);
            }
            // A screen can take some seconds to close after its game, for example when someone has scrolled back in it.
            else if(r.State==GameState.Idle&&DateTime.UtcNow-(job.Ended??=DateTime.UtcNow)<TimeSpan.FromSeconds(15))continue;
            else if(r.State==GameState.Unknown)End($"Lantern cannot tell whether {s.Name} has stopped.",true);
            else if(!job.Again)End(r.State==GameState.Idle?$"{s.Name} has stopped. Its screen is still open.":$"{s.Name} has stopped.");
            else
            {
                End($"{s.Name} has stopped. Starting it again…");
                try{await StartNow(s,ct);}
                catch(Exception ex)when(ex is InvalidDataException or TimeoutException){Tell(ex is InvalidDataException?ex.Message:$"{s.Name} is off, and the start did not answer.",true);}
            }
        }
    }
    // Forge waits for an answer that nobody would see without opening the console.
    async Task Missing(GameReading r,Job job,CancellationToken ct)
    {
        var s=r.Server;
        if((await Ask(GameControl.MissingCommand(s),ct)).Trim().Split(' ') is not ["waits",var count])return;
        job.Asked=true;
        bool go=LanternBox.Show(this,$"Continue starting {s.Name}?\n\nIts world has {count} kinds of things, such as blocks or items, that no mod of this version has any more. This is common after a modpack was updated. logs/latest.log in the folder of the server names them.\n\nIf you continue, they are removed from the world for good. If not, the server stops and the world stays as it is. After an update, you can then undo that with Update.","Continue",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
        if(IsDisposed||ct.IsCancellationRequested)return;
        // The question may have been open for a long time.
        if(!(await Ask(GameControl.MissingCommand(s),ct)).Contains("waits")){Tell($"{s.Name} does not wait for an answer any more.");return;}
        bool typed=(await Ask(GameControl.AnswerCommand(r.Screen,go),ct)).Contains("typed");
        ActivityLog.Add(ActivityLog.Install,name,$"Missing things in the world of {s.Name}",!typed?"The answer did not arrive":go?$"Continued without {count}":"Stopped, the world stays as it is");
        if(!typed){Tell($"The console of {s.Name} did not take the answer. Open it and type /fml confirm or /fml cancel.",true);return;}
        if(!go){jobs.Remove(s);job.Entry.Done("Stopped, because its world has things that no mod has any more",true);Tell($"{s.Name} stops, and its world stays as it is.");}
    }
    async Task ReadWall(CancellationToken ct)
    {
        string token=GameProbe.Token();
        wallAt=DateTime.UtcNow;
        wall=GameWall.Parse(await Ask(GameWall.ReadCommand(token),ct),token);
        if(!IsDisposed){list.Invalidate();Describe();}
    }
    Task OpenPort(){if(Picked is {} r)Do("Open port",ct=>OpenPort(r,GameWall.Needs(r),ct));return Task.CompletedTask;}
    async Task OpenPort(GameReading r,GameNeed[] needs,CancellationToken ct)
    {
        await ReadWall(ct);
        if(wall.State!=WallState.On)throw new InvalidDataException(wall.Said(needs));
        var shut=wall.Missing(needs);
        if(shut.Length==0){Tell(wall.Said(needs),wall.All(needs)!=WallView.Open);return;}
        string rules=string.Join("\n",shut.Select(GameWall.Rule));
        if(LanternBox.Show(this,$"Open {(shut.Length==1?"this port":"these ports")} for {r.Server.Name}?\n\nLantern runs exactly this on {name}:\n\n{rules}\n\nEveryone who can reach the server can then connect to {(shut.Length==1?"it":"them")}. The other rules and your router stay as they are.","Open port",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        var entry=ActivityLog.Begin(ActivityLog.Access,name,"Open port for "+r.Server.Name,rules);
        try
        {
            await Ask(GameWall.OpenCommand(shut),ct);
            await ReadWall(ct);
            bool open=wall.All(shut)==WallView.Open;
            entry.Done(open?"Open":"ufw did not open it",!open);
            Tell(wall.Said(needs),!open);
        }
        catch(Exception ex)when(Broken(ex)||ex is OperationCanceledException){entry.Done("The connection broke off",true);throw;}
    }
    // Which other server or program has this port. Null when nobody does.
    string? Holder(GameReading mine,int port)=>
        rows.FirstOrDefault(r=>r.Server!=mine.Server&&(r.Port==port||r.Open?.Contains(port)==true)) is {} other?other.Server.Name:
        last?.Listening?.Contains(port)==true&&mine.Open?.Contains(port)!=true?"another program":null;
    Task Settings(GameReading r){Do("Settings of "+r.Server.Name,ct=>Settings(r,ct));return Task.CompletedTask;}
    async Task Settings(GameReading r,CancellationToken ct)
    {
        if(r.Twin!=""&&LanternBox.Show(this,$"Open the settings of {r.Server.Name} and {r.Twin}?\n\nThey have the same folder, so there is only one settings file. What you change here, also the port, counts for both.","Open",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        Tell("Reading the settings…");
        string token=GameProbe.Token();
        var (file,writable)=GameProperties.FromAnswer(await Ask(GameProperties.ReadCommand(token,r.Server),ct),token);
        if(IsDisposed||ct.IsCancellationRequested)return;
        Tell("");
        using var form=new GameSettingsWindow(r.Server.Name,file,writable,r.Running||r.Rival!="",port=>Holder(r,port),port=>wall.State==WallState.Unasked?"":wall.Said([new(port,false)]),async changes=>{
            byte[] next=file.With(changes);
            string t=GameProbe.Token();
            string copy=GameProperties.Saved(await Ask(GameProperties.WriteCommand(t,r.Server,file.Hash,next,DateTime.Now),ct,next),t);
            // Names only. A value could be a password.
            ActivityLog.Add(ActivityLog.Install,name,"Settings of "+r.Server.Name,"Saved. The old file is "+copy,detail:string.Join(", ",changes.Keys));
            return copy;
        });
        if(form.ShowDialog(this)!=DialogResult.OK||IsDisposed||ct.IsCancellationRequested||form.Copy=="")return;
        await AfterSettings(r,file,form.Changes,form.Copy,ct);
    }
    static bool HasWorld(GameReading r)=>r.Server.Folder!=""&&r.State!=GameState.Missing&&(r.Satisfactory||r.World!=""||r.Kind.Contains("Minecraft"));
    Task Backups(){if(Picked is {} r)Do("Backups of "+r.Server.Name,ct=>Backups(r,ct));return Task.CompletedTask;}
    // Also of servers that are deleted, which have no entry to open them from.
    void AllBackups()=>Do("All backups",async ct=>{
        Tell("Reading the backups…");
        async Task<GameBackupPlace[]> Read(){string t=GameProbe.Token();return GameBackups.Every(await Ask(GameBackups.EveryCommand(t),ct),t,servers);}
        var first=await Read();
        if(IsDisposed||ct.IsCancellationRequested)return;
        Tell("");
        using var form=new GameAllBackupsWindow(name,first,Read,async place=>{
            var entry=ActivityLog.Begin(ActivityLog.Files,name,"Delete backups of "+place.Place,$"{place.Count} backups, {StorageReading.Amount(place.Size)}");
            try{string t=GameProbe.Token();GameBackups.Forgotten(await Ask(GameBackups.ForgetCommand(t,place.Place),ct),t);entry.Done("Deleted, and checked that they are gone");}
            catch(Exception ex)when(Broken(ex)||ex is OperationCanceledException){entry.Done(ex is InvalidDataException?ex.Message:"The connection broke off",true);throw;}
        });
        form.ShowDialog(this);
    });
    // Whose saves they are. Only Satisfactory keeps them in the home folder of its account.
    string SavesOf(GameReading r)=>r.Satisfactory?r.Server.User!=""?r.Server.User:last?.User??"root":"";
    async Task<string> WorldOf(GameReading r,CancellationToken ct)
    {
        if(r.Satisfactory)return "SaveGames";
        if(r.World!="")return r.World;
        string t=GameProbe.Token();
        return GameBackups.World(GameProperties.FromAnswer(await Ask(GameProperties.ReadCommand(t,r.Server),ct),t).File["level-name"])??
            throw new InvalidDataException("level-name in the settings is not a folder inside the server. Lantern leaves such a world alone.");
    }
    void Update(GameReading r)=>Do("Update "+r.Server.Name,ct=>Updates(r.Server,ct));
    // Waits for what runs there in the background and returns its last word.
    async Task<string> Ends(GameServer s,string what,CancellationToken ct)
    {
        while(true)
        {
            await Task.Delay(700,ct);
            string t=GameProbe.Token();
            var (running,said)=GameBackups.State(await Ask(GameBackups.StateCommand(t,s),ct),t);
            if(running){if(said.StartsWith("running "))Tell($"{what}: {said[8..]}…");continue;}
            return said.StartsWith("done")?said[4..].Trim():throw new InvalidDataException(said.StartsWith("failed ")?said[7..]:"It was cut off before the end. Try again.");
        }
    }
    static async Task<T> Listed<T>(string who,Func<Task<T>> read)
    {
        try{return await read();}
        catch(Exception ex)when(ex is System.Text.Json.JsonException or KeyNotFoundException or FormatException){throw new InvalidDataException(who+" answered differently than expected. Nothing was changed.");}
    }
    async Task Updates(GameServer s,CancellationToken ct)
    {
        Tell($"Looking at the version of {s.Name}…");
        async Task<(GameReading,string)> Gate(){var look=await Look(servers.Contains(s)?servers:[..servers,s],ct);var one=look.Servers.First(x=>x.Server==s);return (one,GameUpdates.No(one,look.Servers)??"");}
        async Task<GameInstalled> Read(GameReading of){string t=GameProbe.Token();return GameUpdates.Installed(await Ask(GameUpdates.LookCommand(t,of),ct),t);}
        var (r,stop)=await Gate();
        var i=await Read(r);
        if(GameUpdates.Unfit(r,i) is {} unfit)throw new InvalidDataException($"{s.Name}: {unfit}");
        string token,world=HasWorld(r)?await WorldOf(r,ct):"",user=SavesOf(r);
        if(i.Halfway&&stop=="")
        {
            token=GameProbe.Token();GameBackups.Begun(await Ask(GameUpdates.RepairCommand(token,s,world,i),ct),token);
            await Ends(s,s.Name,ct);i=await Read(r);
        }
        token=GameProbe.Token();
        var kept=world==""?null:GameBackups.List(await Ask(GameBackups.ListCommand(token,s,world,user),ct),token);
        token=GameProbe.Token();
        var host=GameInstall.Host(await Ask(GameInstall.HostCommand(token),ct),token);
        string from,about;var newer=new List<(string,Func<Task<(GameUpdate,string)>>)>();
        (GameUpdate,string) With(GameUpdate u)=>(u,GameUpdates.Plan(r,i,u,from!,kept is {Need:>0},kept!=null));
        if(GameUpdates.Steam(r) is {} game)
        {
            Tell("Asking Steam for the newest version…");
            await Ask(GameUpdates.SteamCommand(GameProbe.Token(),r,i),ct);
            (long Build,DateTime At)? newest=null;
            for(var until=DateTime.UtcNow.AddSeconds(125);newest==null&&DateTime.UtcNow<until;){await Task.Delay(700,ct);token=GameProbe.Token();newest=GameUpdates.SteamNewest(await Ask(GameUpdates.SteamAnswer(token,s),ct),token);}
            if(newest is not {Build:>0} n)throw new InvalidDataException("Steam did not say which version is the newest. Try again later.");
            from="build "+i.Build;about="Lantern backs up the world first. Steam has only its newest version, so this cannot be undone. Players need the new version of the game too.";
            if(n.Build!=i.Build){string to="build "+n.Build;newer.Add(("Build "+n.Build+(n.At==default?"":$"   •   {n.At:d}"),()=>Task.FromResult(With(new(to,Steam:game)))));}
        }
        else if(i.Pack>0)
        {
            Tell("Reading FTB's list of versions…");
            var pack=await Listed("FTB",async()=>GamePacks.Read(await Fetch(GamePacks.About(i.Pack),ct)))??throw new InvalidDataException($"FTB has no finished version of this pack (number {i.Pack}) any more.");
            from=pack.Versions.FirstOrDefault(v=>v.Id==i.PackVersion)?.Version??(i.PackSays==""?"number "+i.PackVersion:i.PackSays);
            about="Lantern backs up the world first, and FTB's installer updates a copy of the pack. Mods that you added stay, but settings of the pack that you changed can be replaced.";
            foreach(var v in pack.Versions.Where(v=>v.Id>i.PackVersion))newer.Add((v.ToString(),()=>Task.FromResult(With(new(v.Version,Pack:v)))));
        }
        else
        {
            Tell("Reading the versions of Minecraft…");
            var all=await Listed("Mojang",async()=>GameInstall.Versions(await Fetch(GameInstall.List,ct)));
            var mine=all.FirstOrDefault(v=>v.Id==i.Version)??throw new InvalidDataException($"{s.Name}: Mojang has no finished version called {i.Version}. {GameUpdates.Foreign}");
            var was=await Listed("Mojang",async()=>GameInstall.Jar(await Fetch(mine.Url,ct)));
            if(was.Sha1!=i.Sha1)throw new InvalidDataException($"{s.Name}: {GameUpdates.Foreign}");
            from=i.Version;about="Lantern backs up the world first. The new version converts the world at its first start, which cannot be turned back without that backup.";
            foreach(var v in all.Where(v=>v.At>mine.At).OrderByDescending(v=>v.At))newer.Add((v.Id,async()=>{
                var next=await Listed("Mojang",async()=>GameInstall.Jar(await Fetch(v.Url,ct)));
                var (java,package,problem)=GameUpdates.Java(i,host,was,next);
                if(problem!="")throw new InvalidDataException(problem);
                return With(new(next.Id,Jar:next,Java:java,Package:package));
            }));
        }
        if(IsDisposed||ct.IsCancellationRequested)return;
        Tell("");
        // Without the world of that moment, the old version would open the newer one.
        var back=i.Before is {} b&&(b.Backup==""?kept is not {Need:>0}:kept?.Backups.Any(k=>k.File==b.Backup)==true)?i.Before:null;
        string installed=(i.Pack>0?i.PackName+" ":GameUpdates.Steam(r) is {}?r.Kind+", ":"Minecraft ")+from;
        using var form=new GameUpdateDialog(s.Name,installed,about,[..newer],stop,back==null?"":$"It brings back {back.Version}"+(back.Backup==""?".":$" and the world of {GameBackups.When(back.Backup):g}."));
        if(form.ShowDialog(this)!=DialogResult.OK||IsDisposed||ct.IsCancellationRequested)return;
        // The question may have been open for a long time.
        (r,stop)=await Gate();
        if(stop!="")throw new InvalidDataException($"{s.Name} was not changed. {stop}");
        var still=await Read(r);
        if(still.Sha1!=i.Sha1||still.PackVersion!=i.PackVersion||still.Build!=i.Build||still.Before!=i.Before)throw new InvalidDataException($"{s.Name} has changed in the meantime. Nothing was done. Look again.");
        if(form.Undo)await UndoUpdate(s,i,back!,world,user,kept,ct);else if(form.Result is {} u)await UpdateNow(s,i,u,from,world,user,kept is {Need:>0},ct);
    }
    async Task UpdateNow(GameServer s,GameInstalled i,GameUpdate u,string from,string world,string user,bool has,CancellationToken ct)
    {
        var entry=ActivityLog.Begin(ActivityLog.Install,name,$"Update {s.Name} to {u.To}","From "+from);
        try
        {
            string token,backup="";
            if(has)
            {
                token=GameProbe.Token();
                GameBackups.Begun(await Ask(GameBackups.BackupCommand(token,s,world,"",user,from,s.Keep,DateTime.Now),ct),token);
                try{backup=await Ends(s,$"{s.Name}, backup",ct);}
                catch(InvalidDataException ex){throw new InvalidDataException($"{s.Name} was not updated, because the backup did not work. {ex.Message}");}
            }
            token=GameProbe.Token();
            GameBackups.Begun(await Ask(GameUpdates.Command(token,s,world,i,u,from,backup),ct),token);
            string said=await Ends(s,s.Name,ct);
            string to=u.Steam!=null&&said!=""?"build "+said:u.To;
            entry.Done("Updated to "+to);
            Tell($"{s.Name} is updated to {to}. Start it and have a look."+(u.Steam==null?" If something is wrong, stop it and choose Update again to undo it.":""));
        }
        catch(OperationCanceledException){entry.Done("The window was closed. The server finishes the step that it is at by itself",true);throw;}
        catch(Exception ex)when(Broken(ex)){entry.Done(ex is InvalidDataException?ex.Message:"The connection broke off. The server finishes the step that it is at by itself",true);throw;}
    }
    async Task UndoUpdate(GameServer s,GameInstalled i,GameBefore back,string world,string user,GameBackupList? kept,CancellationToken ct)
    {
        var entry=ActivityLog.Begin(ActivityLog.Install,name,$"Undo the update of {s.Name}","Back to "+back.Version);
        try
        {
            string token,aside="";
            // The world first. If the rest fails after that, the newer version can still open it.
            if(back.Backup!="")
            {
                token=GameProbe.Token();
                GameBackups.Begun(await Ask(GameBackups.RestoreCommand(token,s,world,user,kept!.Backups.First(k=>k.File==back.Backup),DateTime.Now),ct),token);
                aside=await Ends(s,$"{s.Name}, world",ct);
            }
            token=GameProbe.Token();
            GameBackups.Begun(await Ask(GameUpdates.UndoCommand(token,s,world,i),ct),token);
            await Ends(s,s.Name,ct);
            entry.Done("Back at "+back.Version);
            Tell($"{s.Name} is back at {back.Version}."+(aside==""?"":$" The newer world is in its folder as {aside}."));
        }
        catch(OperationCanceledException){entry.Done("The window was closed. The server finishes the step that it is at by itself",true);throw;}
        catch(Exception ex)when(Broken(ex)){entry.Done(ex is InvalidDataException?ex.Message:"The connection broke off. The server finishes the step that it is at by itself",true);throw;}
    }
    async Task Backups(GameReading r,CancellationToken ct)
    {
        Tell("Reading the backups…");
        var s=r.Server;
        string user=SavesOf(r);
        Task<string> World()=>WorldOf(r,ct);
        async Task<(GameReading,GameBackupList)> Read()
        {
            string t=GameProbe.Token();
            var all=GameBackups.List(await Ask(GameBackups.ListCommand(t,s,await World(),user),ct),t);
            return (await Fresh(s,ct),all);
        }
        async Task Begin(GameBackup? back)
        {
            var now=await Fresh(s,ct);
            if((back==null?GameBackups.NoBackup(now):GameBackups.NoRestore(now)) is {} no)throw new InvalidDataException(no);
            string world=await World(),t=GameProbe.Token();
            string version=players.TryGetValue(s,out var p)&&now.State==GameState.On?p.Version:"";
            GameBackups.Begun(await Ask(back==null?GameBackups.BackupCommand(t,s,world,now.Running&&r.Kind.Contains("Minecraft")?now.Screen:"",user,version,s.Keep,DateTime.Now):
                GameBackups.RestoreCommand(t,s,world,user,back,DateTime.Now),ct),t);
        }
        bool Number(int keep)
        {
            var next=s with{Keep=keep};
            int at=Array.IndexOf(servers,s);
            if(at<0||!Save([..servers[..at],next,..servers[(at+1)..]]))return false;
            if(players.Remove(s,out var p))players[next]=p;
            if(jobs.Remove(s,out var job))jobs[next]=job;
            s=next;
            list.SelectedIndices.Clear();list.SelectedIndices.Add(at);
            return true;
        }
        // Setting things right after a cut-off comes first, because the saving of the server could still be paused.
        var first=await Read();
        if(first.Item2.Broken)await Ask(GameBackups.RecoverCommand(s),ct);
        if(IsDisposed||ct.IsCancellationRequested)return;
        Tell("");
        using var form=new GameBackupsWindow(s.Name,s.Keep,r.Satisfactory,first,Read,Begin,Number,
            what=>ActivityLog.Begin(ActivityLog.Install,name,what+" of "+s.Name),()=>ct.IsCancellationRequested);
        form.ShowDialog(this);
    }
    // Reads a page of Mojang. The size is limited, because the answer comes from outside.
    internal static Func<string,CancellationToken,Task<string>> Fetch=async(url,ct)=>{
        using var web=new HttpClient{Timeout=TimeSpan.FromSeconds(20),MaxResponseContentBufferSize=8<<20};
        try{return await web.GetStringAsync(url,ct);}
        catch(Exception ex)when(ex is HttpRequestException||ex is TaskCanceledException&&!ct.IsCancellationRequested){throw new InvalidDataException($"{new Uri(url).Host} could not be read. Check the internet connection of this PC.");}
    };
    async Task Create(CancellationToken ct)
    {
        Tell("Reading the versions of Minecraft…");
        string token=GameProbe.Token();
        var host=GameInstall.Host(await Ask(GameInstall.HostCommand(token),ct),token);
        GameVersion[] versions;
        try{versions=GameInstall.Versions(await Fetch(GameInstall.List,ct));}
        catch(Exception ex)when(ex is System.Text.Json.JsonException or KeyNotFoundException or FormatException){throw new InvalidDataException("Mojang's list of versions looks different than expected.");}
        if(versions.Length==0)throw new InvalidDataException("Mojang's list of versions is empty.");
        var look=await Look(servers,ct);
        if(IsDisposed||ct.IsCancellationRequested)return;
        Tell("");
        GameOrder order;
        using(var form=new GameNewDialog(name,host,versions,GameInstall.FreePort(look.Servers,look.Listening??[]),async(v,title,port,memory)=>{
            GameJar jar;
            try{jar=GameInstall.Jar(await Fetch(v.Url,ct));}
            catch(Exception ex)when(ex is System.Text.Json.JsonException or KeyNotFoundException or FormatException){throw new InvalidDataException("Mojang's answer looks different than expected. Nothing was changed.");}
            if(GameInstall.No(host,jar) is {} no)throw new InvalidDataException(no);
            return GameInstall.Order(host,title,port,memory,jar,look.Servers,look.Listening??[]);
        }))
        {
            if(form.ShowDialog(this)!=DialogResult.OK||form.Result is not {} wanted||IsDisposed||ct.IsCancellationRequested)return;
            order=wanted;
        }
        await Install(order,host,ct);
    }
    // The kinds of new servers, below the button.
    void Choices(Control below)
    {
        var kinds=Shelf.Dress(new ContextMenuStrip());
        kinds.Items.Add("Minecraft…").Click+=(_,_)=>Do("New server",Create);
        kinds.Items.Add("FTB modpack…").Click+=(_,_)=>Do("New server",CreatePack);
        kinds.Items.Add("Steam game…").Click+=(_,_)=>Do("New server",CreateSteam);
        kinds.Closed+=(_,_)=>BeginInvoke(kinds.Dispose);
        kinds.Show(below,0,below.Height+2);
    }
    // The packs with these numbers, in that order. One that cannot be read is left out.
    static async Task<GamePack[]> Packs(string list,CancellationToken ct)
    {
        try
        {
            using var few=new SemaphoreSlim(6);
            var all=await Task.WhenAll(GamePacks.Ids(await Fetch(list,ct)).Take(30).Select(async id=>{
                await few.WaitAsync(ct);
                try{return GamePacks.Read(await Fetch(GamePacks.About(id),ct));}
                catch(Exception ex)when(ex is InvalidDataException or System.Text.Json.JsonException){return null;}
                finally{few.Release();}
            }));
            return [..all.OfType<GamePack>()];
        }
        catch(System.Text.Json.JsonException){throw new InvalidDataException("FTB's list looks different than expected.");}
    }
    async Task CreatePack(CancellationToken ct)
    {
        Tell("Reading FTB's list of modpacks…");
        string token=GameProbe.Token();
        var reading=Packs(GamePacks.Popular,ct);
        var host=GameInstall.Host(await Ask(GameInstall.HostCommand(token),ct),token);
        var popular=await reading;
        if(popular.Length==0)throw new InvalidDataException("FTB's list of modpacks is empty.");
        var look=await Look(servers,ct);
        if(IsDisposed||ct.IsCancellationRequested)return;
        Tell("");
        GameOrder order;
        using(var form=new GamePackDialog(name,host,popular,GameInstall.FreePort(look.Servers,look.Listening??[]),text=>Packs(text.Trim()==""?GamePacks.Popular:GamePacks.Search(text),ct),(v,title,port,memory)=>{
            var jar=GameInstall.Of(v);
            if(GameInstall.No(host,jar) is {} no)throw new InvalidDataException(no);
            return Task.FromResult(GameInstall.Order(host,title,port,memory,jar,look.Servers,look.Listening??[],v));
        }))
        {
            if(form.ShowDialog(this)!=DialogResult.OK||form.Result is not {} wanted||IsDisposed||ct.IsCancellationRequested)return;
            order=wanted;
        }
        await Install(order,host,ct);
    }
    async Task CreateSteam(CancellationToken ct)
    {
        Tell("Looking at what the system has…");
        string token=GameProbe.Token();
        var host=GameInstall.Host(await Ask(GameInstall.HostCommand(token),ct),token);
        var look=await Look(servers,ct);
        if(IsDisposed||ct.IsCancellationRequested)return;
        Tell("");
        GameOrder order;
        using(var form=new GameSteamDialog(name,host,g=>GameInstall.FreePort(look.Servers,look.Listening??[],g),(game,title,port,password)=>{
            var none=new GameJar("","","",0,0);
            if(GameInstall.No(host,none,game) is {} no)throw new InvalidDataException(no);
            return GameInstall.Order(host,title,port,game.Memory,none,look.Servers,look.Listening??[],null,new(game,password));
        }))
        {
            if(form.ShowDialog(this)!=DialogResult.OK||form.Result is not {} wanted||IsDisposed||ct.IsCancellationRequested)return;
            order=wanted;
        }
        await Install(order,host,ct);
    }
    async Task Install(GameOrder order,GameHost host,CancellationToken ct)
    {
        var entry=ActivityLog.Begin(ActivityLog.Install,name,"New game server "+order.Name,GameInstall.Plan(order,host));
        try
        {
            string token=GameProbe.Token();
            if(!(await Ask(GameInstall.Command(token,order,host),ct)).Contains(token+" begun"))throw new InvalidDataException("The installation could not begin. Nothing was changed.");
            string said;
            do
            {
                await Task.Delay(700,ct);
                said=GameRemoval.Said(await Ask(GameInstall.StateCommand(token,order),ct),token);
                if(said.StartsWith("running "))Tell($"{order.Name}: {said[8..]}…");
            }
            while(said.StartsWith("running "));
            await Ask(GameInstall.TidyCommand(order),ct);
            if(said!="done")throw new InvalidDataException(said.StartsWith("failed ")?said[7..]:"The server did not say how it ended. Look at the folder "+order.Folder);
            entry.Done("Installed");
            Save([..servers,GameInstall.Entry(order)]);
            Tell($"{order.Name} is installed. Choose Start, then Open port if others cannot join.");
        }
        catch(OperationCanceledException){entry.Done("The window was closed. The server goes on with it by itself. Find servers shows it afterwards",true);throw;}
        catch(Exception ex)when(Broken(ex)){entry.Done(ex is InvalidDataException?ex.Message:"The connection broke off. The server goes on with it by itself. Find servers shows it afterwards",true);throw;}
    }
    void Delete(GameReading r)=>Do("Delete "+r.Server.Name,ct=>DeleteNow(r.Server,ct));
    async Task DeleteNow(GameServer s,CancellationToken ct)
    {
        // The entries on the same folder are the same server, so they go together.
        async Task<(GameReading One,GameReading[] All,GameServer[] Others)> Group()
        {
            var look=await Look(servers,ct);
            var one=look.Servers.FirstOrDefault(r=>r.Server==s)??throw new InvalidDataException(s.Name+" is not in the list any more.");
            GameReading[] all=one.Real==""?[one]:[..look.Servers.Where(r=>r.Real==one.Real)];
            if(GameRemoval.No(all) is {} no)throw new InvalidDataException($"{s.Name} was not deleted. {no}");
            return (one,all,[..look.Servers.Where(r=>!all.Contains(r)).Select(r=>r.Server)]);
        }
        while(true)
        {
            Tell("Looking at what would be deleted…");
            var (one,all,others)=await Group();
            string token=GameProbe.Token();
            var plan=GameRemoval.Plan(await Ask(GameRemoval.PlanCommand(token,s,others,GameRemoval.Scripts(all.Select(r=>r.Server),others)),ct),token);
            if(plan.Problem!="")throw new InvalidDataException($"Lantern does not delete {plan.Folder}. {plan.Problem}");
            if(IsDisposed||ct.IsCancellationRequested||!HasOwner())return;
            Tell("");
            using var form=new GameDeleteDialog($"{name} ({host})",one,[..all.Where(r=>r!=one).Select(r=>r.Server.Name)],plan,HasWorld(one),IsOwner);
            var answer=form.ShowDialog(this);
            if(IsDisposed||ct.IsCancellationRequested)return;
            if(answer==DialogResult.Retry){await Backups(one,ct);if(IsDisposed||!servers.Contains(s))s=servers.FirstOrDefault(x=>x.Folder==s.Folder&&x.Name==s.Name)??s;continue;}
            if(answer!=DialogResult.OK)return;
            // The question may have been open for a long time.
            var (_,still,rest)=await Group();
            if(!still.Select(r=>r.Server).SequenceEqual(all.Select(r=>r.Server)))throw new InvalidDataException("The list has changed. Nothing was deleted.");
            string gone=string.Join(", ",new[]{plan.Folder,plan.Link}.Concat(form.Scripts?plan.Scripts:[]).Append(form.Backups?plan.BackupFolder:"").Where(t=>t!=""));
            var entry=ActivityLog.Begin(ActivityLog.Files,name,"Delete game server "+string.Join(" and ",all.Select(r=>r.Server.Name)),gone);
            try
            {
                Tell($"Deleting {s.Name}…");
                token=GameProbe.Token();
                if(!(await Ask(GameRemoval.DeleteCommand(token,s,plan,rest,form.Scripts,form.Backups,DateTime.Now),ct)).Contains(token+" begun"))throw new InvalidDataException("The deletion could not begin. Nothing was deleted.");
                string said;
                do
                {
                    await Task.Delay(700,ct);
                    said=GameRemoval.Said(await Ask(GameRemoval.StateCommand(token,s),ct),token);
                }
                while(said.StartsWith("running "));
                await Ask(GameRemoval.TidyCommand(s),ct);
                if(said!="done")throw new InvalidDataException(said.StartsWith("failed ")?said[7..]:"The server did not say how the deletion ended. Look at the folder.");
                entry.Done("Deleted, and checked that it is gone");
                Save([..servers.Where(x=>!all.Any(r=>r.Server==x))]);
                Tell($"{s.Name} is deleted."+(plan.Backups>0&&!form.Backups?$" Its backups are still in {plan.BackupFolder}.":""));
            }
            catch(OperationCanceledException){entry.Done("The window was closed. The server goes on with it by itself",true);throw;}
            catch(Exception ex)when(Broken(ex)){entry.Done(ex is InvalidDataException?ex.Message:"The connection broke off. The server goes on with it by itself",true);throw;}
            return;
        }
    }
    async Task AfterSettings(GameReading r,GameProperties before,IReadOnlyDictionary<string,string> changes,string copy,CancellationToken ct)
    {
        Tell($"Saved. The old file is beside it as {copy}.");
        if(changes.TryGetValue("server-port",out var typed)&&int.TryParse(typed,out int port))
        {
            await ReadWall(ct);
            GameNeed now=new(port,false);
            string left=int.TryParse(before["server-port"],out int was)&&wall.HasRule(new(was,false))?$" The rule for the old port {was} is still in ufw. Lantern leaves it there.":"";
            if(wall.Missing([now]).Length>0)await OpenPort(r,[now],ct);
            Tell("Saved. "+wall.Said([now])+left,wall.All([now])!=WallView.Open);
        }
        var state=await Fresh(r.Server,ct);
        if(!state.Running){if(state.Rival!="")Tell($"Saved. {state.Rival} runs from the same folder and uses the new settings after its next start.",true);return;}
        bool can=CanStop(state)&&r.Server is {Script:not "",Session:not ""};
        if(!can){LanternBox.Show(this,$"{r.Server.Name} uses the new settings after its next start.\n\nUntil then it keeps the old ones. Commands that change settings in the game, such as whitelist on, can undo what you saved.","Settings",MessageBoxButtons.OK,MessageBoxIcon.Information);return;}
        string on=players.TryGetValue(r.Server,out var p)&&p.Now>0?p.Now==1?" 1 player is on it now.":$" {p.Now} players are on it now.":"";
        if(LanternBox.Show(this,$"Restart {r.Server.Name} now?\n\nIt keeps the old settings until it restarts.{on} The world is saved first. Until the restart, commands that change settings in the game, such as whitelist on, can undo what you saved.","Restart",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)await StopNow(r.Server,true,ct);
    }

    async Task<string> Ask(string command,CancellationToken ct,byte[]? input=null)
    {
        await line.WaitAsync(ct);
        try
        {
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(25_000);
            using var ask=client!.CreateCommand(command);
            try
            {
                await Task.Run(async()=>{
                    var run=ask.ExecuteAsync(limit.Token);
                    // A command that refuses does not wait for its input. Its answer says why.
                    if(input!=null)try{using var to=ask.CreateInputStream();to.Write(input);}catch(Exception ex)when(ex is IOException or ObjectDisposedException or InvalidOperationException or Renci.SshNet.Common.SshException){}
                    await run;
                },limit.Token);
            }
            catch(OperationCanceledException)when(!ct.IsCancellationRequested){throw new TimeoutException();}
            return ask.Result;
        }
        finally{line.Release();}
    }
    async Task<GameLook> Look(GameServer[] about,CancellationToken ct)
    {
        string token=GameProbe.Token();
        return GameProbe.Judge(await Ask(GameProbe.LookCommand(token,about),ct),token,about);
    }
    bool finding;
    async Task Find(bool asked)
    {
        if(finding||client==null)return;
        finding=true;find.Enabled=false;
        foot.ForeColor=FileLook.Muted;foot.Text="Looking for game servers…";
        try
        {
            var ct=session.Token;
            string token=GameProbe.Token();
            var look=await Look(servers,ct);
            var all=GameProbe.Find(await Ask(GameProbe.FindCommand(token),ct),token,look.Others);
            if(IsDisposed||ct.IsCancellationRequested)return;
            bool Have(GameServer g)=>servers.Any(s=>g.Script!=""&&s.Script==g.Script||g.Session!=""&&s.Session==g.Session||g.Folder!=""&&s.Folder==g.Folder);
            var news=all.Where(f=>!Have(f.Server)).ToArray();
            foot.Text="";
            var moved=GameProbe.Moved(all,servers);
            // Not ticked, because the entry may have been corrected by hand.
            news=[..news,..moved.Select(m=>new GameFound(m.New,"Changed in its start script. Now "+(m.Old.Folder!=m.New.Folder?m.New.Folder:"screen "+m.New.Session),false))];
            using var form=new GameFindDialog(news,look.Home,servers.Length>0);
            if(form.ShowDialog(this)==DialogResult.OK&&!IsDisposed&&form.Chosen.Length>0)
                Save([..servers.Select(s=>moved.Where(m=>m.Old==s&&form.Chosen.Contains(m.New)).Select(m=>m.New).FirstOrDefault()??s),..form.Chosen.Where(c=>!moved.Any(m=>m.New==c))]);
        }
        catch(OperationCanceledException){}
        catch(Exception ex)when(ex is TimeoutException or InvalidDataException or Renci.SshNet.Common.SshException or IOException or ObjectDisposedException or InvalidOperationException or System.Net.Sockets.SocketException)
        {
            if(!IsDisposed){foot.ForeColor=FileLook.Amber;foot.Text=ex is InvalidDataException?ex.Message:"The search did not finish. Try again.";}
        }
        finally{finding=false;if(!IsDisposed)find.Enabled=true;}
    }
    // Runs until the window closes.
    internal async Task Run(SshClient signedIn,CancellationToken ct)
    {
        client=signedIn;
        find.Enabled=add.Enabled=make.Enabled=true;
        bool first=servers.Length==0;
        while(true)
        {
            var now=servers;
            try
            {
                var look=await Look(now,ct);
                // The list can change while the answer is under way.
                if(now==servers)
                {
                    foreach(var gone in players.Keys.Except(look.Servers.Where(r=>r.State==GameState.On).Select(r=>r.Server)).ToArray())players.Remove(gone);
                    await Follow(look,ct);
                    Display(look);
                    if(DateTime.UtcNow-wallAt>WallPace)await ReadWall(ct);
                    if(!finding&&!working&&DateTime.UtcNow>told){foot.ForeColor=FileLook.Muted;foot.Text=$"Read at {DateTime.Now:T}, again every {Pace.TotalSeconds:0} seconds while this window is open";}
                    if(first){first=false;_=Find(false);}
                    var counts=await Task.WhenAll(look.Servers.Where(r=>r.State==GameState.On&&r.Port>0&&r.Kind.Contains("Minecraft")).Select(async r=>(r.Server,Count:await GameProbe.Players(host,r.Port,ct))));
                    foreach(var (server,count) in counts)if(count is {} p)players[server]=p;else players.Remove(server);
                    list.Invalidate();Describe();
                }
            }
            catch(TimeoutException)when(signedIn.IsConnected){foot.ForeColor=FileLook.Amber;foot.Text="The server did not answer in time. Lantern tries again.";}
            if(now==servers)await nudge.WaitAsync(jobs.Count>0?Quick:Pace,ct);
            while(WindowState==FormWindowState.Minimized)await Task.Delay(500,ct);
        }
    }
    protected override void Dispose(bool disposing){if(disposing)menu.Dispose();base.Dispose(disposing);}

    internal void TestPush(int i,int column=Open)=>list.Pushed(i,column);
    internal string? TestOffer(int i,int column)=>list.Push(i,column);
    internal string TestCell(int i,int column)=>list.Cell(i,column).Text;
    internal bool TestBusy=>working||jobs.Count>0;
    internal string TestWhy=>$"working {working}, jobs {string.Join(", ",jobs.Select(j=>$"{j.Key.Name} stops {j.Value.Stops} again {j.Value.Again} since {j.Value.Since:T}"))}, reading {line.CurrentCount==0}";
    internal void TestRestart(int i)=>Stop(rows[i],true);
    internal void TestOpenPort()=>_=OpenPort();
    internal void TestBackups()=>_=Backups();
    internal void TestAllBackups()=>AllBackups();
    internal void TestNewSteam()=>Do("New server",CreateSteam);
    internal void TestNewPack()=>Do("New server",CreatePack);
    internal void TestNew()=>Do("New server",Create);
    internal void TestUpdate(int i)=>Update(rows[i]);
    internal void TestDelete(int i)=>Delete(rows[i]);
    internal bool TestPortButton=>openPort.Visible;
    internal string TestSaid=>title.Text+"\n"+about.Text+"\n"+detail.Text+"\n"+foot.Text;
    internal GameReading[] TestRows=>rows;
    internal string TestPlayers(int i)=>list.Cell(i,4).Text;
    internal void TestPick(int i){list.SelectedIndices.Clear();list.SelectedIndices.Add(i);}
    internal void Shot(string file){using var shot=new Bitmap(Width,Height);DrawToBitmap(shot,new(Point.Empty,shot.Size));shot.Save(file);}
    internal static void CheckUi()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Game servers: "+what);}
        using var c=new CancellationTokenSource();
        GameServer[] known=[new("Builders","/home/games/builders","builders","/root/start-builders.sh"),new("Factory","/home/steam/factory","factory","/root/start-factory.sh","steam"),new("Skies","/home/games/skies","skies","/root/start-skies.sh"),new("Old world","/home/games/old")];
        GameServer[]? kept=null;GameReading? opened=null;
        using var form=new GameWindow("Game server","192.168.1.30",known,c,s=>{kept=s;return true;},r=>opened=r,()=>{}){Opacity=0,ShowInTaskbar=false};
        form.Show();
        Require(form.rows.Length==4&&form.title.Text=="Game servers","shows the saved list before it knows anything");
        form.players[known[0]]=(1,20,"1.21.1");
        GameLook Sample(GameAccount a,string user,string home)=>new([new(known[0],GameState.On,"Modded Minecraft",25565,TimeSpan.FromMinutes(192),"1234.builders",user,9L<<30,[25565],"Skies uses the same port, so only one of them can be on.",About:"FTB StoneBlock 3 1.11.7"),
            new(known[1],GameState.On,"Satisfactory",7777,TimeSpan.FromDays(2.2),"1300.factory",user,6L<<30,[7777,8888]),new(known[2],GameState.Off,"Modded Minecraft",25565,Note:"Port 25565 is in use by Builders.",Taken:true,About:"Modded Minecraft 1.21.1"),
            new(known[3],GameState.Starting,"Minecraft",25570,TimeSpan.FromSeconds(40),"",user,1L<<30,About:"Minecraft 1.21.11")],[],user,a,home,13L<<30,31L<<30,402L<<30);
        form.testing=true;
        form.wall=GameWall.Parse("t status\nStatus: active\nDefault: deny (incoming), allow (outgoing)\n25565/tcp                  ALLOW IN    Anywhere\n7777                       ALLOW IN    Anywhere\n","t");
        form.Display(Sample(GameAccount.Root,"root","/root"));
        form.TestPick(0);Application.DoEvents();
        Require(form.title.Text.EndsWith("2 of 4 on")&&form.about.Text.Contains("as root")&&form.detail.Text.Contains("same port")&&form.TestPlayers(0)=="1 of 20"&&form.TestPlayers(1)=="–","what it says: "+form.TestSaid);
        form.Shot("games.local.png");
        Require(form.TestCell(0,1)=="FTB StoneBlock 3 1.11.7"&&form.TestCell(1,1)=="Satisfactory","the modpack and its version");
        form.TestPush(0);Require(opened?.Screen=="1234.builders","opens the console");
        Require(form.TestOffer(2,Open)==null&&form.TestOffer(3,Open)==null,"no console without a screen");
        Require(form.TestOffer(0,Power)=="Stop"&&form.TestOffer(1,Power)=="Stop"&&form.TestOffer(2,Power)==null&&form.TestOffer(3,Power)==null&&form.TestOffer(0,Setup)=="Settings"&&form.TestOffer(1,Setup)==null,"what each server offers");
        Require(form.TestCell(0,3)=="25565  open"&&form.list.Cell(0,3).Color==Color.White&&form.list.Cell(2,3).Color==FileLook.Amber&&form.TestCell(1,3)=="7777  closed"&&form.TestCell(3,3)=="25570  closed"&&form.detail.Text.Contains("25565/tcp is open")&&!form.openPort.Visible,"what ufw lets in");
        form.TestPick(1);Require(form.detail.Text.Contains("8888/tcp is closed")&&form.openPort.Visible,"offers to open a port");
        form.TestPick(3);Require(form.detail.Text.Contains("no console"),"says why there is no console");
        form.Display(Sample(GameAccount.Sudo,"sam","/home/sam"));
        Require(form.about.Text.Contains("sam, with sudo")&&form.detail.Text.Contains("only its own screens")&&form.Picked?.Server==known[3],"a normal account, and the choice stays");
        form.Shot("games-sudo.local.png");
        Require(form.Save([known[0]])&&kept is [{Name:"Builders"}]&&form.rows.Length==1&&form.rows[0].State==GameState.On,"a shorter list keeps what it knows");
        GameDialog.CheckUi();
        GameFindDialog.CheckUi();
        GameSettingsWindow.CheckUi();
        GameBackupsWindow.CheckUi();
        GameDeleteDialog.CheckUi();
        GameNewDialog.CheckUi();
        GamePackDialog.CheckUi();
        GameStopDialog.CheckUi();
        GameSteamDialog.CheckUi();
        GameAllBackupsWindow.CheckUi();
        GameUpdateDialog.CheckUi();
    }
}

internal sealed class GameDialog : SupportForm
{
    internal GameServer? Result;
    readonly Label status;
    readonly TextBox name,folder;
    internal GameDialog(GameServer? old,string home):base(old==null?"Add a game server":"Edit game server",400)
    {
        MinimizeBox=false;
        Head(GameWindow.Glyph,old==null?"Add a game server":"Edit game server","This only tells Lantern where to look. Nothing changes on the server.");
        name=Input("Name");name.Text=old?.Name??"";name.MaxLength=60;
        folder=Input("Folder of the server, such as "+(home=="/root"?"/home/minecraft/world1":home+"/servers/world1"));folder.Text=old?.Folder??"";folder.MaxLength=400;
        var screen=Input("Screen name, if it uses one",false,0,340);screen.Text=old?.Session??"";screen.MaxLength=80;
        var port=Input("Port, if known",false,352,160);port.Text=old is {Port:>0}?old.Port.ToString():"";port.MaxLength=5;
        var script=Input($"Start script, such as {home}/start-world1.sh");script.Text=old?.Script??"";script.MaxLength=400;
        status=Say("",2,6);status.ForeColor=Shelf.Amber;
        var save=Make(old==null?"Add":"Save",(_,_)=>{
            try{Result=GameServer.Parse(name.Text,folder.Text,screen.Text,script.Text,port.Text) with{User=old?.User??"",Keep=old?.Keep??GameBackups.Usual};DialogResult=DialogResult.OK;}
            catch(InvalidDataException ex){status.Text=ex.Message;}
        },true);
        var cancel=Make("Cancel",(_,_)=>DialogResult=DialogResult.Cancel);
        Foot(cancel,save);AcceptButton=save;CancelButton=cancel;
    }
    internal static void CheckUi()
    {
        using var form=new GameDialog(null,"/root"){Opacity=0,ShowInTaskbar=false};
        form.Show();
        ((Button)form.AcceptButton!).PerformClick();
        if(form.Result!=null||form.status.Text=="")throw new InvalidOperationException("Empty game server");
        using(var shot=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(shot,new(Point.Empty,shot.Size));shot.Save("games-add.local.png");}
        form.name.Text="World";form.folder.Text="/srv/world/";
        ((Button)form.AcceptButton!).PerformClick();
        if(form.Result!=new GameServer("World","/srv/world"))throw new InvalidOperationException("Game server by hand");
    }
}

internal sealed class GameFindDialog : SupportForm
{
    internal GameServer[] Chosen=[];
    readonly TickList? names;
    internal GameFindDialog(GameFound[] found,string home,bool some):base("Find servers",420,620)
    {
        MinimizeBox=false;
        Head(GameWindow.Glyph,found.Length==0?some?"Nothing new found":"No game servers found":found.Length==1?"1 server found":$"{found.Length} servers found",
            $"Lantern read the start scripts in {home}, the open screens and the usual game folders. It started and changed nothing.");
        var close=Make(found.Length==0?"Close":"Cancel",(_,_)=>DialogResult=DialogResult.Cancel,found.Length==0);
        CancelButton=close;
        if(found.Length==0){Say("If a server is missing, choose Add by hand.");Foot(close);AcceptButton=close;return;}
        names=new TickList{AccessibleName="Servers found"};
        Block(names,Math.Clamp(found.Length*32+8,76,264));
        foreach(var f in found)names.Add(f.Server.Name+"   •   "+f.Why,f.Sure);
        var save=Make("Add to the list",(_,_)=>{Chosen=[..found.Where((_,i)=>names.GetItemChecked(i)).Select(f=>f.Server)];DialogResult=DialogResult.OK;},true);
        Foot(close,save);AcceptButton=save;
    }
    internal static void CheckUi()
    {
        GameFound[] found=[new(new("Builders","/a","builders","/root/start-builders.sh"),"Start script start-builders.sh",true),new(new("test","/b","test"),"Runs in the screen test. No script found",true),new(new("old","/c"),"Minecraft server folder. No script found",false)];
        using var form=new GameFindDialog(found,"/root",false){Opacity=0,ShowInTaskbar=false};
        form.Show();Application.DoEvents();
        using(var shot=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(shot,new(Point.Empty,shot.Size));shot.Save("games-found.local.png");}
        form.names!.SetItemChecked(1,false);
        ((Button)form.AcceptButton!).PerformClick();
        if(form.Chosen is not [{Name:"Builders"}])throw new InvalidOperationException("Chosen game servers");
        using var none=new GameFindDialog([],"/home/sam",true){Opacity=0,ShowInTaskbar=false};
        none.Show();
    }
}

sealed partial class Dashboard
{
    static string GamesFile=>Path.Combine(DataFolder,"game-servers.json");
    readonly Dictionary<string,GameWindow> gameWindows=new(StringComparer.OrdinalIgnoreCase);
    // What the page last said, for the card. The card itself never signs in.
    readonly Dictionary<string,(int On,int All,DateTime At)> gameCounts=new(StringComparer.OrdinalIgnoreCase);
    internal static GameServer[] GamesOf(string file,string address)=>
        (ReadJson<Dictionary<string,GameServer[]>>(file)??[]).FirstOrDefault(p=>p.Key.Equals(address,StringComparison.OrdinalIgnoreCase)).Value is {} list?[..list.Where(g=>g!=null).Select(GameServer.Clean).Where(g=>g.Name!=""&&(g.Folder!=""||g.Session!=""))]:[];
    // Null forgets the list of that system.
    internal static bool KeepGames(string file,string address,GameServer[]? list)
    {
        var all=ReadJson<Dictionary<string,GameServer[]>>(file)??[];
        foreach(string k in all.Keys.Where(k=>k.Equals(address,StringComparison.OrdinalIgnoreCase)).ToArray())all.Remove(k);
        if(list!=null)all[address]=list;
        return Keep(file,all);
    }
    void MoveGames(string from,string to)
    {
        if(from.Equals(to,StringComparison.OrdinalIgnoreCase))return;
        if(gameWindows.TryGetValue(from,out var open))open.Close();
        gameCounts.Remove(from);
        var list=GamesOf(GamesFile,from);
        if(list.Length>0&&KeepGames(GamesFile,to,list))KeepGames(GamesFile,from,null);
    }
    void ForgetGames(string address)
    {
        if(gameWindows.TryGetValue(address,out var open))open.Close();
        gameCounts.Remove(address);
        if(File.Exists(GamesFile))KeepGames(GamesFile,address,null);
    }
    string? GamesLine(SshSystem s)=>!s.Games||!gameCounts.TryGetValue(s.Address,out var c)||c.All==0?null:
        $"{c.On} of {c.All} servers on"+(gameWindows.ContainsKey(s.Address)?"":$"  •  at {c.At:t}");
    void OpenGames(SshSystem system)
    {
        if(gameWindows.TryGetValue(system.Address,out var open)&&!open.IsDisposed)
        {
            if(open.WindowState==FormWindowState.Minimized)open.WindowState=FormWindowState.Normal;
            open.Activate();return;
        }
        OpenLinux(system,"Game servers",info=>new SshClient(info),(client,user,c)=>{
            var window=new GameWindow(system.Name,system.Host,GamesOf(GamesFile,system.Address),c,list=>KeepGames(GamesFile,system.Address,list),r=>OpenConsole(system,r),()=>OpenShell(system));
            window.IsOwner=secret=>{using var link=new PairLink(Profiles);return link.IsOwner(secret);};
            window.HasOwner=()=>{
                bool? has=null;
                try{using var link=new PairLink(Profiles);has=link.Protected;}catch(Exception ex)when(ex is not OutOfMemoryException){}
                if(has==null){LanternBox.Show(window,"The pairing profile is busy right now. Try again in a moment.","Delete server");return false;}
                return has==true||OwnerDialog.Ensure(window,Profiles);
            };
            window.Counted=(on,all)=>{gameCounts[system.Address]=(on,all,DateTime.Now);HealthChanged();};
            gameWindows[system.Address]=window;
            window.Disposed+=(_,_)=>{gameWindows.Remove(system.Address);HealthChanged();};
            return (window,ct=>window.Run(client,ct));
        });
    }
    // Joins the screen next to anyone who already has it open. Closing the window only leaves it.
    void OpenConsole(SshSystem system,GameReading r)=>OpenLinux(system,"Console of "+r.Server.Name,info=>new SshClient(info),(client,user,c)=>{
        var window=new ShellWindow(system.Name,user,c,r.Server.Name,ConsoleCommand(r.Screen));
        return (window,ct=>window.Run(client,ct));
    });
    internal static string ConsoleCommand(string screen)=>" exec screen -U -x "+GameProbe.Quote(screen)+"\r";
}
