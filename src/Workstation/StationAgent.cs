using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Lantern;

// Tray controls for the installed service. Pairing needs an administrator, closing may need the password from Controller.
sealed partial class Station
{
    readonly ToolStripMenuItem remoteState=new("Remote access: checking…"){Enabled=false},
        remoteHistory=new("Remote session history…"),remoteSetup=new("Set up remote access…");
    readonly System.Windows.Forms.Timer agentTimer=new(){Interval=3000};
    AgentStatus? agent;
    bool reminded;
    void InitAgent(bool interactive)
    {
        menu.Items.Add(remoteState);
        menu.Items.Add(remoteHistory);
        menu.Items.Add(remoteSetup);
        menu.Items.Add(new ToolStripSeparator());
        remoteHistory.Click+=(_,_)=>ShowHistory();
        remoteSetup.Click+=(_,_)=>AgentSetup.OpenElevated(this);
        ShowAgent();
        if(!interactive)return;
        agentTimer.Tick+=(_,_)=>RefreshAgent();
        agentTimer.Start();
        RefreshAgent();
    }
    // Remote access runs in the service, so it stays on when this icon is gone.
    async void CloseIcon()
    {
        var now=await Agent.Ask("status");
        if(IsDisposed)return;
        if(now==null&&AgentSetup.Installed)
        {
            LanternBox.Show(this,"The Lantern service is not answering, so Lantern cannot check whether closing needs a password. Try again in a moment.","Lantern");
            return;
        }
        if(now is {Locked:true})
        {
            using var prompt=new ClosePrompt(now.Controller??"your Controller",async typed=>(await Agent.Ask("close\n"+typed))?.Ok);
            if(prompt.ShowDialog(this)!=DialogResult.OK)return;
        }
        exiting=true;
        Close();
    }
    async void ShowHistory()
    {
        var lines=(await Agent.Ask("history"))?.History;
        if(IsDisposed)return;
        using var form=new HistoryWindow(lines??["The Lantern service did not answer."]);
        form.ShowDialog(this);
    }
    async void RefreshAgent()
    {
        var next=await Agent.Ask("status");
        if(IsDisposed)return;
        agent=next;
        ShowAgent();
        if(!reminded&&next is {Controller:null})
        {
            reminded=true;
            tray.ShowBalloonTip(10000,"Lantern remote access is not set up","Your Controller cannot reach this PC yet. Right-click the Lantern icon and choose Set up remote access.",ToolTipIcon.Info);
        }
    }
    void ShowAgent()
    {
        remoteState.Text=agent switch{
            null=>AgentSetup.Installed?"Remote access: service not running":"Remote access: not installed",
            {Controller:null}=>"Remote access: not set up",
            {Session:not null}=>$"Remote access: {agent.Controller} is connected",
            _=>$"Remote access: on for {agent.Controller}"};
        remoteHistory.Enabled=agent!=null;
        remoteSetup.Visible=AgentSetup.Installed;
        // The main window shows the same state as the tray menu.
        access.Text=remoteState.Text;
        card.On=agent is {Controller:not null};
        history.Enabled=remoteHistory.Enabled;
        setup.Enabled=AgentSetup.Installed;
        setup.Text=agent?.Controller==null?"Set up remote access":"Change remote access";
    }
}

// Asks for the password that the Controller set. The service checks it.
internal sealed class ClosePrompt : SupportForm
{
    readonly TextBox password;
    readonly Label status;
    readonly Button ok;
    internal ClosePrompt(string controller,Func<string,Task<bool?>> check):base("Close Lantern",272)
    {
        TopMost=true;MinimizeBox=false;
        Head(Shelf.Lock,"Close Lantern on this PC",$"This needs the password that was set on {controller}. {controller} can still reach this PC afterwards.");
        password=Input("Password",true);password.MaxLength=CloseRule.MaximumLength;
        status=Say("",1,8);status.ForeColor=Shelf.Amber;
        ok=Make("Close Lantern",async(_,_)=>{
            ok!.Enabled=false;status.Text="Checking…";
            var fits=await check(password.Text);
            if(IsDisposed)return;
            if(fits==true){DialogResult=DialogResult.OK;return;}
            status.Text=fits==false?"That password does not match.":"The Lantern service did not answer. Try again.";
            ok.Enabled=true;
            password.SelectAll();password.Focus();
        },true);
        var cancel=Make("Cancel",(_,_)=>DialogResult=DialogResult.Cancel);
        Foot(cancel,ok);
        AcceptButton=ok;CancelButton=cancel;
    }
    internal static void CheckUi()
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Close password window: "+what);}
        using var form=new ClosePrompt("STUDIO",typed=>Task.FromResult<bool?>(typed=="right one")){Opacity=0,ShowInTaskbar=false,TopMost=false};
        form.Show();
        Require(form.password.UseSystemPasswordChar,"hides the password");
        form.password.Text="wrong";form.ok.PerformClick();
        Require(form.DialogResult==DialogResult.None&&form.status.Text.Contains("does not match")&&form.ok.Enabled,"refuses a wrong password");
        using(var shot=new Bitmap(form.Width,form.Height))
        {
            form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
            shot.Save("close-prompt.local.png");
        }
        form.password.Text="right one";form.ok.PerformClick();
        Require(form.DialogResult==DialogResult.OK,"accepts the right one");
    }
}

internal sealed class HistoryWindow : SupportForm
{
    internal HistoryWindow(string[] lines):base("Remote session history",470)
    {
        MinimizeBox=false;
        Head(Shelf.Log,"Remote session history");
        Lines("History",330).Lines=lines.Length==0?["No remote sessions yet."]:lines;
        var close=Make("Close",(_,_)=>Close(),true);
        Foot(close);CancelButton=AcceptButton=close;
    }
}

// Opens at the end of an install by hand. Says nothing when remote access is already set up.
internal sealed class AfterInstall : SupportForm
{
    AfterInstall():base("Finish setup",250)
    {
        TopMost=true;
        Head(Shelf.Shield,"One step left","Your Controller cannot reach this PC until you allow it here, even if the two were already paired. Windows asks for administrator approval once. After that, nobody has to approve anything on this PC.");
        Foot(Make("Later",(_,_)=>Close()),Make("Set up remote access",(_,_)=>{Hide();AgentSetup.OpenElevated(this);Close();},true));
    }
    internal static int Run()
    {
        try{using var p=Process.Start(new ProcessStartInfo(Environment.ProcessPath!,"--tray"){UseShellExecute=true});}catch(Win32Exception){}
        // The service has just started. Give it a moment to answer.
        for(int i=0;i<20;i++)
        {
            var now=Agent.Ask("status").GetAwaiter().GetResult();
            if(now is {Controller:not null})return 0;
            if(now!=null&&i>=3)break;
            Thread.Sleep(500);
        }
        using var form=new AfterInstall();
        Application.Run(form);
        return 0;
    }
    internal static void CheckUi()
    {
        using var form=new AfterInstall(){Opacity=0,ShowInTaskbar=false,TopMost=false};
        form.Show();
        using var shot=new Bitmap(form.Width,form.Height);
        form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
        shot.Save("after-install.local.png");
    }
}

// What still keeps the Controller from reaching this PC. The first problem is the one to fix.
internal enum Fix{None,Start,Network,Pair}
internal sealed record SetupState((bool Done,string Text)[] Steps,string Headline,bool Ready,Fix Next)
{
    internal static SetupState Judge(AgentStatus? now,HomeNetwork net,TimeSpan paired)
    {
        string who=now?.Controller??"your Controller";
        bool reached=now is {Controller:not null,Contact:true};
        var steps=new[]{
            (now!=null,now!=null?"Lantern service is running":"Lantern service is not running"),
            (net.Private,net.Private?"This network is set to Private":"This network is not set to Private"),
            (now?.Controller!=null,now?.Controller!=null?"Paired with "+who:"Not paired with a Controller"),
            (reached,reached?who+" answers":"No answer from "+who+" yet"),
            (reached&&now!.Stream==StreamHost.Ready,reached&&now!.Stream==StreamHost.Ready?"Fast remote control is ready":"Fast remote control is not ready yet")};
        SetupState Say(string text,Fix next=Fix.None,bool ready=false)=>new(steps,text,ready,next);
        if(now==null)return Say("Lantern's background service is not answering.",Fix.Start);
        if(!net.Private)return net.Public!=null?
            Say($"Windows treats “{net.Public}” as a public network, which blocks fast remote control.",Fix.Network):
            Say("Connect this PC to your home network first.");
        if(now.Controller==null)return Say("One step left. Pair this PC with your Controller.",Fix.Pair);
        if(!now.Contact)return Say(paired.TotalSeconds<30?$"Checking that {who} answers…":$"{who} does not answer. Open Lantern there and keep it open for a moment.");
        if(now.Stream==StreamHost.Missing)return Say("Part of Lantern is missing on this PC. Run the installer again.");
        if(now.Stream!=StreamHost.Ready)return Say(paired.TotalMinutes<3?"Getting fast remote control ready. This can take a minute.":
            "Fast remote control does not start on this PC. Connect a monitor, or use Basic remote control.");
        return Say($"Ready. {who} can reach this PC from now on.",ready:true);
    }
}

// Opened with administrator rights. This is the one approval for unattended access.
internal sealed class AgentSetup : SupportForm
{
    internal const string Argument="--set-up-remote-access";
    internal static bool Installed
    {
        get
        {
            using var key=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+ServiceMain.Name);
            return key!=null;
        }
    }
    internal static void OpenElevated(Form owner)
    {
        try{using var p=Process.Start(new ProcessStartInfo(Environment.ProcessPath!,Argument){UseShellExecute=true,Verb="runas"});}
        catch(Win32Exception){LanternBox.Show(owner,"Setup needs administrator approval. Nothing was changed.","Lantern");}
    }
    static string Existing=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Lantern","Pairing");
    static readonly Color Good=Shelf.Green,Waiting=Shelf.Amber;
    readonly StepList steps=new();
    readonly Banner headline;
    readonly Label status;
    readonly Button go,pair,reuse,remove;
    readonly Action fit;
    readonly string folder;
    readonly bool machine;
    readonly System.Windows.Forms.Timer timer=new(){Interval=1500};
    readonly KnownPeer? saved=Saved();
    SetupState? shown;
    string? controller;
    long since=Environment.TickCount64;
    bool asking,busy;
    HomeNetwork network=new(true,null);
    AgentSetup(string target,bool machineWide):base("Remote access setup",590)
    {
        folder=target;machine=machineWide;
        Head(Shelf.Shield,"Remote access setup","The Controller you pair can view and control this PC and reach every drive at any time, also at the sign-in screen, without asking anyone here. Windows shows a notice when a session begins. The round X at the top center of the screen ends remote control.");
        Block(steps,5*32,12);
        headline=Block(new Banner{Text="Checking…"},56,12);
        go=Block(Make("",(_,_)=>Next(),true),42,10);go.Visible=false;
        pair=Block(Make("Pair with my Controller…",(_,_)=>Pair()),36,10);
        reuse=Action("",24,Y,250,(_,_)=>Reuse());
        remove=Shelf.Danger(Action("Turn off remote access",286,Y,250,(_,_)=>Remove()));
        Y+=36+12;
        status=Say("",3,0);
        End();
        fit=Trail(status);
        reuse.Visible=saved!=null;
        if(saved!=null)reuse.Text="Allow "+saved.Name;
        timer.Tick+=(_,_)=>Look();
        Disposed+=(_,_)=>timer.Dispose();
    }
    async void Look()
    {
        if(asking)return;
        asking=true;
        try
        {
            var now=await Agent.Ask("status");
            var net=await Task.Run(HomeNetwork.Read);
            if(!IsDisposed)Show(now,net);
        }
        finally{asking=false;}
    }
    void Show(AgentStatus? now,HomeNetwork net)
    {
        network=net;
        if(now?.Controller!=controller){controller=now?.Controller;since=Environment.TickCount64;}
        var next=SetupState.Judge(now,net,TimeSpan.FromMilliseconds(Environment.TickCount64-since));
        steps.Display(next.Steps);
        headline.Say(next.Headline,next.Ready?Good:next.Next==Fix.None?Accent:Waiting,next.Ready?Shelf.DarkGreen:next.Next==Fix.None?Shelf.DarkPurple:Shelf.DarkAmber);
        go.Text=next switch{{Ready:true}=>"Done",{Next:Fix.Start}=>"Start the service",{Next:Fix.Network}=>$"Make “{net.Public}” a private network…",{Next:Fix.Pair}=>"Pair with my Controller…",_=>""};
        go.Visible=go.Text!="";
        // The large button already offers it while nothing is paired.
        pair.Visible=next.Next!=Fix.Pair;
        pair.Text=controller==null?"Pair with my Controller…":"Pair with a different Controller…";
        go.Enabled=!busy;pair.Enabled=!busy&&now!=null;
        reuse.Enabled=!busy&&saved!=null&&saved.Name!=controller;
        remove.Enabled=!busy&&controller!=null;
        // Only the buttons that do something now, without gaps between them.
        int S(int v)=>v*DeviceDpi/96;
        bool other=next.Next!=Fix.Pair;
        remove.Visible=controller!=null;
        int y=headline.Bottom+S(12);
        if(go.Text!=""){go.Top=y;y=go.Bottom+S(10);}
        if(other)pair.SetBounds(S(24),y,controller!=null?S(250):S(512),S(36));
        remove.Top=y;
        if(other||controller!=null)y+=S(46);
        if(saved!=null){reuse.Top=y;y+=S(46);}
        status.Top=y+S(2);
        fit();
        if(next.Ready&&shown is not {Ready:true}&&machine&&HomeNetwork.SleepsAfter() is >0 and var minutes)
            status.Text=$"This PC sleeps after {minutes} minutes without use. It cannot be reached while it sleeps. You can change that in Windows Settings, Power.";
        shown=next;
    }
    void Next()
    {
        if(shown is {Ready:true}){Close();return;}
        switch(shown?.Next)
        {
            case Fix.Pair:Pair();break;
            case Fix.Network when network.Public is {} name:MakePrivate(name);break;
            case Fix.Start:
                try{using var p=Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"sc.exe"),"start "+ServiceMain.Name){UseShellExecute=false,CreateNoWindow=true});status.Text="Starting the service…";}
                catch(Win32Exception){status.Text="Windows could not start the service. Restart this PC.";}
                break;
        }
    }
    void MakePrivate(string name)
    {
        if(LanternBox.Show(this,$"Is “{name}” your own home network?\n\nA private network lets PCs on it see this PC. Choose No for a network in a hotel, café or other shared place.",
            "Private network",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        bool done=false;
        try{done=HomeNetwork.MakePrivate(name);}catch(Exception ex)when(ex is COMException or UnauthorizedAccessException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException){}
        status.Text=done?$"“{name}” is a private network now.":"Windows did not change the network. Open Windows Settings, Network, and choose Private network there.";
        if(done)Agent.Note(folder,"set the network to Private",name);
        Look();
    }
    static KnownPeer? Saved()
    {
        try
        {
            if(!File.Exists(Path.Combine(Existing,"Workstation.bin")))return null;
            using var link=new PairLink(Existing);
            return link.Peers.SingleOrDefault();
        }
        catch(Exception){return null;}
    }
    void Reuse()
    {
        try
        {
            using(var source=new PairLink(Existing))
            {
                var peer=source.Peers.Single();
                if(LanternBox.Show(this,$"Allow {peer.Name} ({peer.Address}) to view, control and manage files on this PC at any time, without asking again?",
                    "Allow remote access",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                source.CopyTo(folder,machine);
                Agent.Note(folder,"allowed a Controller",peer.Name);
            }
            status.Text="";
        }
        catch(Exception ex){status.Text=ex is InvalidDataException?ex.Message:"Close Pairing and any active session, then try again.";}
        Look();
    }
    void Pair()
    {
        busy=true;
        try
        {
            using var link=new PairLink(folder,machine);
            bool done=PairWindow.Guide(this,link);
            if(done)Agent.Note(folder,"paired with a Controller",link.Peers.Single().Name);
            status.Text=done?"":"No Controller was paired.";
        }
        catch(Exception){status.Text="End the active session first, then try again.";}
        finally{busy=false;}
        Look();
    }
    void Remove()
    {
        if(LanternBox.Show(this,$"Turn off remote access for {controller}? It cannot reach this PC again until you pair the two here.","Turn off remote access",
            MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        try
        {
            using(var link=new PairLink(folder,machine))foreach(var p in link.Peers)link.Forget(p);
            Agent.Note(folder,"turned off remote access","");
            status.Text="Remote access is off. The Controller can no longer reach this PC.";
        }
        catch(Exception){status.Text="A session is active. End it with the round X, then try again.";}
        Look();
    }
    internal static int Run()
    {
        using var me=System.Security.Principal.WindowsIdentity.GetCurrent();
        if(!new System.Security.Principal.WindowsPrincipal(me).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
        {
            // The Start menu shortcut opens without administrator rights. Ask Windows once.
            try{using var p=Process.Start(new ProcessStartInfo(Environment.ProcessPath!,Argument){UseShellExecute=true,Verb="runas"});return 0;}
            catch(Win32Exception){return 5;}
        }
        if(!Installed){LanternBox.Show("Install Lantern Workstation with its setup program first.","Lantern");return 2;}
        // Two setup windows would fight over the pairing file.
        using var single=new Mutex(true,@"Local\Lantern.Workstation.Setup",out bool first);
        if(!first){LanternBox.Show("Remote access setup is already open.","Lantern");return 0;}
        try{MachineFolder.Prepare(MachineFolder.Default);}
        catch(Exception ex){LanternBox.Show(ex.Message,"Lantern");return 3;}
        using var form=new AgentSetup(MachineFolder.Default,true);
        form.Shown+=async(_,_)=>{form.Look();form.timer.Start();await Agent.Ask("tray");};
        Application.Run(form);
        return 0;
    }
    internal static void CheckUi()
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Remote access setup: "+what);}
        HomeNetwork home=new(true,null),cafe=new(false,"Cafe");
        SetupState Judge(AgentStatus? now,HomeNetwork net,int seconds=0)=>SetupState.Judge(now,net,TimeSpan.FromSeconds(seconds));
        var full=new AgentStatus("STUDIO",Contact:true,Stream:StreamHost.Ready);
        Require(Judge(null,home) is {Next:Fix.Start,Ready:false},"a stopped service comes first");
        Require(Judge(full,cafe) is {Next:Fix.Network,Ready:false},"a public network is not ready");
        Require(Judge(full,new(false,null)) is {Next:Fix.None,Ready:false},"no network");
        Require(Judge(new(),home) is {Next:Fix.Pair,Ready:false},"asks to pair");
        Require(!Judge(full with{Contact=false},home).Ready&&Judge(full with{Contact=false},home,60).Headline.Contains("does not answer"),"the Controller has to answer");
        Require(!Judge(full with{Stream=StreamHost.Starting},home).Ready&&Judge(full with{Stream=StreamHost.Starting},home,600).Headline.Contains("monitor"),"streaming has to be ready");
        Require(Judge(full with{Stream=StreamHost.Missing},home).Headline.Contains("installer"),"missing files");
        Require(Judge(full,home) is {Ready:true} ready&&ready.Steps.All(s=>s.Done),"ready");
        _=HomeNetwork.Read();
        Require(HomeNetwork.SleepsAfter()>=0,"sleep time");
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            using var form=new AgentSetup(dir.FullName,false){Opacity=0,ShowInTaskbar=false};
            form.Show();
            void Shot(string name)
            {
                using var shot=new Bitmap(form.Width,form.Height);
                form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
                shot.Save(name);
            }
            form.Show(new(),home);
            Require(!form.remove.Enabled&&form.go.Visible&&form.go.Text.StartsWith("Pair")&&!form.pair.Visible,"starts with pairing");
            Shot("agent-setup.local.png");
            form.Show(full,cafe);
            Require(form.go.Text.Contains("Cafe"),"offers to change a public network");
            Shot("agent-setup-network.local.png");
            form.Show(full,home);
            Require(form.go.Text=="Done"&&form.remove.Enabled&&form.pair.Visible,"ends with Done");
            Shot("agent-setup-ready.local.png");
        }
        finally{dir.Delete(true);}
    }
}

// What is ready on this PC, one line each.
internal sealed class StepList : Control
{
    (bool Done,string Text)[] steps=[];
    internal StepList(){DoubleBuffered=true;TabStop=false;SetStyle(ControlStyles.ResizeRedraw,true);}
    internal void Display((bool Done,string Text)[] now)
    {
        if(steps.SequenceEqual(now))return;
        steps=now;AccessibleName=string.Join(". ",now.Select(s=>s.Text));Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        int S(int v)=>Shelf.S(this,v);
        for(int i=0;i<steps.Length;i++)
        {
            var row=new Rectangle(0,i*S(32),Width,S(32));
            var mark=new RectangleF(1,row.Y+S(5),S(22),S(22));
            if(steps[i].Done){Shelf.Fill(g,mark,S(11),Shelf.DarkGreen);Shelf.Check(g,mark,Shelf.Green);}
            else Shelf.Edge(g,mark,S(11),Shelf.Faint,1.3f);
            Shelf.Text(g,steps[i].Text,Font,new(S(36),row.Y,Width-S(36),row.Height),steps[i].Done?Color.White:Shelf.Muted);
        }
    }
}

// One line that matters, on its own color.
internal sealed class Banner : Control
{
    Color ground=Shelf.DarkPurple;
    internal Banner(){DoubleBuffered=true;TabStop=false;ForeColor=Shelf.Purple;SetStyle(ControlStyles.ResizeRedraw,true);}
    internal void Say(string text,Color color,Color back){Text=text;ForeColor=color;ground=back;Invalidate();}
    protected override void OnPaint(PaintEventArgs e)
    {
        int S(int v)=>Shelf.S(this,v);
        Shelf.Fill(e.Graphics,new RectangleF(0,0,Width-1,Height-1),S(12),ground);
        using var bold=new Font(Font,FontStyle.Bold);
        const TextFormatFlags flags=TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix;
        int wide=Width-S(28),tall=TextRenderer.MeasureText(Text,bold,new Size(wide,0),flags).Height;
        TextRenderer.DrawText(e.Graphics,Text,bold,new Rectangle(S(14),Math.Max(0,(Height-tall)/2),wide,Height),ForeColor,flags|TextFormatFlags.EndEllipsis);
    }
}
