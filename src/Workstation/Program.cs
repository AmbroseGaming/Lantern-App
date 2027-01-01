namespace Lantern;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if(args is ["--service"])return ServiceMain.Run();
        if(args is [UpdateMachine.Argument])return UpdateMachine.Go();
        if(args is ["--remove-streaming-access"])return StreamFirewall.Remove();
        if(args is ["--desktop",var channel,var mode]&&channel.StartsWith("Lantern.Desktop.")&&mode is "control" or "view")
            return DesktopHost.Run(args[1],args[2]=="control");
        if(args is [MonitorHost.Argument,var reader]&&reader.StartsWith(MonitorHost.Pipe))return MonitorHost.Run(reader);
        ApplicationConfiguration.Initialize();
        if(args is ["--pair-fixture",var id,var stage])
        {
            try{return PairFixture.Run(id,stage).GetAwaiter().GetResult();}
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
        if(args is [AgentSetup.Argument])return AgentSetup.Run();
        if(args is [OpenInstaller.Argument,var installer])return OpenInstaller.Run(installer);
        if(args is [OpenUninstaller.Argument,var program])return OpenUninstaller.Run(program);
        if(args is [ProgramStart.Argument,var order])return ProgramStart.Run(order);
        if(args is ["--after-install"])return AfterInstall.Run();
        if(args is ["--notice",var kind,var controller]&&Sessions.Known(kind))
        {
            using var notice=new SessionNotice(kind,controller);
            Application.Run(notice);
            return 0;
        }
        if (args is ["--self-test"])
        {
            SupportForm.Misfits=[];
            Parcel.Check().GetAwaiter().GetResult();
            UpdateRunner.Check().GetAwaiter().GetResult();
            ChatWindow.CheckUi("chat-station.local.png");
            PairLink.CheckOlder().GetAwaiter().GetResult();
            PairLink.CheckRenewal();
            PairWindow.CheckUi();
            AgentSetup.CheckUi();
            AfterInstall.CheckUi();
            OpenInstaller.CheckUi();
            CloseRule.Check();
            StopButton.CheckUi();
            MonitorHost.Check();
            ClosePrompt.CheckUi();
            Removals.Check();
            HealthProbe.Check();
            ServiceDesk.Check();
            Wallpaper.Check();
            OpenUninstaller.CheckUi();
            var folder=Directory.CreateTempSubdirectory();
            try
            {
                using (var f=new Station(folder.FullName,false))
                {
                    f.Opacity=0;
                    f.ShowInTaskbar=false;
                    f.Show();
                    f.Test();
                }
                using var reopened=new Station(folder.FullName,false);
                SupportForm.CheckFit();
                return reopened.Mint ? 0 : 2;
            }
            finally { folder.Delete(true); }
        }
        using var single=new Mutex(true,@"Local\Lantern.Workstation",out bool first);
        if(!first&&args is ["--tray"])return 0;
        if (!first) { LanternBox.Show("Open Lantern Workstation from the system tray."); return 0; }
        using var station=new Station(Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData),"Lantern","Workstation"),true);
        if(args is ["--tray"])
        {
            station.Opacity=0;
            station.Shown+=(_,_)=>station.BeginInvoke(()=>{station.Hide();station.Opacity=1;});
        }
        Application.Run(station);
        return 0;
    }
}

sealed partial class Station : SupportForm
{
    readonly NotifyIcon tray=new();
    readonly ContextMenuStrip menu=new();
    readonly Label access,status;
    readonly RowButton setup,history,chatButton;
    readonly StationCard card;
    readonly string mintPath;
    readonly Icon amber, mint;
    bool exiting;
    public bool Mint {get;private set;}

    public Station(string folder,bool interactive) : base("Workstation",480)
    {
        Directory.CreateDirectory(folder);
        mintPath=Path.Combine(folder,"mint");
        Mint=File.Exists(mintPath);
        amber=Icon!;
        using var stream=typeof(Station).Assembly.GetManifestResourceStream("PrismMint.ico")!;
        mint=new Icon(stream);
        card=Block(new StationCard(),112);
        // Kept for screen readers and the tests. The card draws it.
        access=new Label();access.TextChanged+=(_,_)=>card.State=access.Text;
        Say("Your Controller can view and control this PC. Windows shows a notice when a session begins. To end remote control, move the mouse to the top center of the screen and click the round X.");
        RowButton Row(string icon,string text,EventHandler click)
        {
            var b=Block(new RowButton(icon,text),56,8);
            b.Click+=click;
            return b;
        }
        chatButton=Row(Shelf.Chat,"Chat",(_,_)=>OpenChat());
        history=Row(Shelf.Log,"Session history",(_,_)=>ShowHistory());history.About="When your Controller connected to this PC";
        setup=Row(Shelf.Shield,"Set up remote access",(_,_)=>AgentSetup.OpenElevated(this));setup.About="Needs an administrator";
        status=Say("",1,0);
        End();
        InitChat(interactive);
        InitAgent(interactive);
        menu.Items.Add("Open Lantern",null,(_,_)=>Open());
        menu.Items.Add("Change tray icon",null,(_,_)=>ChangeIcon());
        menu.Items.Add("Exit",null,(_,_)=>CloseIcon());
        Shelf.Dress(menu);
        tray.ContextMenuStrip=menu;
        tray.DoubleClick+=(_,_)=>Open();
        UpdateState();
        tray.Visible=interactive;
        FormClosing+=(_,e)=>{
            if (interactive && !exiting && e.CloseReason==CloseReason.UserClosing)
            { e.Cancel=true; Hide(); }
        };
    }

    void Open() { Show(); WindowState=FormWindowState.Normal; Activate(); }

    void UpdateState()
    {
        Icon=tray.Icon=Mint ? mint : amber;
        tray.Text="Lantern • Workstation";
    }

    static bool SetFlag(string file,bool enabled)
    {
        try { if (enabled) File.WriteAllText(file,"1"); else File.Delete(file); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    void ChangeIcon()
    {
        if (SetFlag(mintPath,!Mint)) { Mint=!Mint; UpdateState(); }
        else status.Text="Could not save the icon setting.";
    }

    internal void Test()
    {
        using var image=new Bitmap(Width,Height);
        DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));
        image.Save("station.local.png");
        Fits();
        if(access.Text.Length==0||card.State!=access.Text||chatButton.Bottom>history.Top||history.Bottom>setup.Top||setup.Bottom>status.Top||chatButton.Enabled)
            throw new InvalidOperationException("Main window layout");
        ChangeIcon();
        if(!Mint)throw new InvalidOperationException("Icon setting");
        // Nothing on this PC may keep its Controller out.
        IEnumerable<string> Words(ToolStripItemCollection items)=>items.Cast<ToolStripItem>().SelectMany(i=>i is ToolStripMenuItem m?Words(m.DropDownItems).Append(m.Text??""):[]);
        if(Words(menu.Items).Concat(Controls.OfType<Button>().Select(b=>b.Text)).Any(t=>t.Contains("ause")||t.Contains("isconnect")||t.Contains("approval")))throw new InvalidOperationException("Local disconnect");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { agentTimer.Dispose(); tray.Dispose(); menu.Dispose(); mint.Dispose(); amber.Dispose(); }
        base.Dispose(disposing);
    }
}

// This PC with its wallpaper, name and whether the Controller can reach it.
internal sealed class StationCard : Control
{
    string state="";
    bool on;
    Bitmap? picture;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string State{get=>state;set{state=AccessibleName=value;Invalidate();}}
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool On{get=>on;set{on=value;Invalidate();}}
    internal StationCard()
    {
        DoubleBuffered=true;TabStop=false;
        SetStyle(ControlStyles.ResizeRedraw,true);
        VisibleChanged+=async(_,_)=>{
            if(!Visible)return;
            var bytes=await Task.Run(Wallpaper.Read);
            if(IsDisposed||bytes==null)return;
            var old=picture;picture=Wallpaper.Open(bytes,2_000_000);old?.Dispose();
            Invalidate();
        };
    }
    protected override void Dispose(bool disposing){if(disposing)picture?.Dispose();base.Dispose(disposing);}
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        int S(int v)=>Shelf.S(this,v);
        g.Clear(Shelf.Behind(this));
        Shelf.Fill(g,new RectangleF(0,0,Width-1,Height-1),S(14),Shelf.Strip);
        var r=new Rectangle(S(14),S(14),S(148),Height-S(28));
        using(var path=Shelf.Round(r,S(10)))
        {
            Shelf.Fill(g,r,S(10),Shelf.Badge);
            if(picture!=null)
            {
                // A brush keeps the round corners smooth, which clipping does not.
                using var fitted=new Bitmap(r.Width,r.Height);
                using(var small=Graphics.FromImage(fitted))Wallpaper.Fill(small,picture,new Rectangle(Point.Empty,fitted.Size));
                using var brush=new TextureBrush(fitted);
                brush.TranslateTransform(r.X,r.Y);
                g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.FillPath(brush,path);
            }
            else Shelf.Glyph(g,Shelf.Screen,S(30),r,Shelf.Purple);
        }
        g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        Shelf.Circle(g,r.Right-S(15),r.Y+S(15),S(9),Color.FromArgb(200,17,18,26));
        Shelf.Circle(g,r.Right-S(15),r.Y+S(15),S(6),on?Shelf.Green:Shelf.Yellow);
        int x=r.Right+S(18),wide=Width-x-S(12),y=Height/2;
        using var tiny=Shelf.Font(S(12),true);using var big=Shelf.Font(S(19),true);using var plain=Shelf.Font(S(13));
        Shelf.Text(g,"Workstation  •  this PC",tiny,new(x,y-S(38),wide,S(18)),Shelf.Amber);
        Shelf.Text(g,Environment.MachineName,big,new(x,y-S(18),wide,S(28)),Color.White);
        Shelf.Text(g,state,plain,new(x,y+S(14),wide,S(20)),Shelf.Muted);
    }
}
