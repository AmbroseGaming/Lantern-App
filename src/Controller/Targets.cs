using System.Net;

namespace Lantern;

sealed partial class Dashboard
{
    readonly Button targets=ActionButton("Systems",false);
    sealed record Target(KnownPeer? Peer,SshSystem? Ssh=null)
    {
        public string RealName=>Peer?.Name??Ssh?.Name??Environment.MachineName;
        public string Name=>Ssh!=null?RealName:Looks.Title(KeyOf(this),RealName);
        public string Address=>Peer?.Address??Ssh?.Address??"This PC";
        public bool Local=>Peer==null&&Ssh==null;
    }
    readonly List<Target> machines=[];
    readonly ContextMenuStrip actions=Shelf.Dress(new ContextMenuStrip());
    readonly CancellationTokenSource closing=new();
    static string? sample; // Only the self-test stands in for the real folder.
    static string Profiles=>sample??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Lantern","Pairing");
    bool useProfiles;
    string targetNote="";
    void ConfigureTargets(bool interactive)
    {
        useProfiles=interactive;
        if(interactive){LoadView();InitLooks();InitActivity();}
        InitOwner(interactive);
        InitPresence(interactive);
        grid.MultiSelect=false;
        FormClosed+=(_,_)=>{
            closing.Cancel();
            actions.Dispose();
            closing.Dispose();
        };
    }
    void LoadTargets()
    {
        if(testing!=null)return;
        machines.Clear();renewed.Clear();
        targetNote="";
        machines.Add(new(null));
        if(useProfiles)machines.AddRange(linux.Select(s=>new Target(null,s)));
        if(!useProfiles||!File.Exists(Path.Combine(Profiles,PairLink.Role+".bin")))return;
        try
        {
            using var loan=Borrow();
            var link=loan.Link;
            machines.InsertRange(1,link.Peers.Select(p=>new Target(p)));
            presence.Follow(link.Pin,link.Peers,seen);
            chat?.Follow(link.Pin,link.Peers);
            IntroduceChat(link);
        }
        catch(Exception){targetNote="Pairing profile busy or unavailable. Close pairing and refresh.";}
        RenewPairings();
    }
    void OpenPairing(bool add)
    {
        if(Busy())return;
        if(!OwnerDialog.Ensure(this,Profiles))return;
        var before=machines.Where(m=>m.Peer!=null).ToArray();
        bool known=targetNote=="";
        // Pairing listens on the same ports as check-ins and chat.
        presence.Stop();
        chat?.Stop();
        bool added=false;
        try{if(add)added=PairWindow.Guide(this);else PairWindow.OpenFor(this);}
        finally{presence.Start();ListenForChat();}
        LoadTargets();
        if(known)NotePairings(before);
        if(view==View.Targets)SwitchView(View.Targets);
        if(added)status.Text=(machines.LastOrDefault(m=>m.Peer!=null)?.Name??"The PC")+" is paired. The setup window there shows when it is ready.";
    }
    bool scales;
    internal void TestScales(){scales=true;TestTargets();}
    void TestTargets()
    {
        SwitchView(View.Targets);
        machines.Add(new(new KnownPeer(new string('A',64),"10.20.30.36","DEN-PC")));
        machines.Add(new(new KnownPeer(new string('B',64),"192.168.1.18","Study-PC")));
        string looks=Directory.CreateTempSubdirectory("LanternLooks").FullName;
        Looks.Open(looks);
        using(var sky=new Bitmap(Wallpaper.Width,Wallpaper.Height))
        {
            using(var g=Graphics.FromImage(sky))
            using(var fill=new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(Point.Empty,sky.Size),Color.MidnightBlue,Color.Coral,70f))g.FillRectangle(fill,0,0,sky.Width,sky.Height);
            Looks.KeepWallpaper(new string('A',64),Wallpaper.Shrink(sky));
            Looks.Set(new string('B',64),new("Study-PC","Media PC",Looks.Own),Wallpaper.Shrink(sky));
        }
        var nas=new SshSystem("Home NAS","192.168.1.40",22,true);
        var empty=new SshSystem("Spare NAS","192.168.1.41",22,true);
        linux.AddRange([nas,empty]);
        linuxHealth[nas]=linuxHealth[empty]=new(Health.Online,DateTime.Now);
        machines.Add(new(null,nas));machines.Add(new(null,empty));
        storage[nas.Address]=(new(StorageReading.Parse(StorageWindow.Sample),DateTime.Now),null);
        presence.Follow("",machines.Where(m=>m.Peer!=null).Select(m=>m.Peer!));
        presence.Met(new string('A',64));
        Filter();
        if(Shown_!=5||cards.Controls.OfType<Heading>().Count()!=2)throw new InvalidOperationException("Target cards");
        search.Text="10.20.30.";
        if(Shown_!=2||cards.Controls.OfType<Tile>().Last().Tag is not Target {Peer.Name:"DEN-PC"})throw new InvalidOperationException("Target filtering");
        search.Clear();
        Application.DoEvents();
        using var shot=new Bitmap(Width,Height);
        DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
        shot.Save("targets.local.png");
        compact=true;Filter();Application.DoEvents();
        DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
        shot.Save("targets-compact.local.png");
        compact=false;Filter();
        search.Text="server";
        if(Shown_!=2)throw new InvalidOperationException("Finds a nickname");
        search.Text="study";
        if(Shown_!=2)throw new InvalidOperationException("Finds the real name");
        search.Clear();
        TestShelf(shot,looks);
        linux.Clear();
        Looks.Shut();
        Directory.Delete(looks,true);
    }
    // Colors, columns, the side pane and a PC that is being updated.
    [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="SendMessageW")] static extern nint SendDpi(nint window,int message,nint dpi,int[] area);
    void TestShelf(Bitmap shot,string looks)
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Main window: "+what);}
        void Shoot(string file)
        {
            Application.DoEvents();
            if(shot.Size!=Size){using var next=new Bitmap(Width,Height);DrawToBitmap(next,new(Point.Empty,next.Size));next.Save(file);return;}
            DrawToBitmap(shot,new(Point.Empty,shot.Size));shot.Save(file);
        }
        Tile Card(string name)=>cards.Controls.OfType<Tile>().Single(t=>((Target)t.Tag!).RealName==name);
        KnownPeer Add(char id,string name){var p=new KnownPeer(new string(id,64),"192.168.1."+(20+id),name);machines.Insert(1,new(p));return p;}
        KnownPeer slow=Add('C',"OLD-LAPTOP"),off=Add('D',"ATTIC-PC"),old=Add('E',"KITCHEN-PC");
        var spare=machines.Single(m=>m.RealName=="Spare NAS");machines.Remove(spare);
        var ready=new HealthReport(Health.Online,DateTime.Now);
        stand=new(){[new('A',64)]=ready,[new('B',64)]=ready,[slow.Pin]=ready,[old.Pin]=ready,[off.Pin]=new(Health.Gone,DateTime.Today.AddHours(-3))};
        bundle=new("99.0.0",1,"","");
        versions=new(){[old.Pin]="0.1.0",[slow.Pin]="0.1.0",[new('A',64)]=StationChange.Version,[new('B',64)]="98.0.0"};
        Target Of(KnownPeer p)=>machines.Single(m=>m.Peer?.Pin==p.Pin);
        Color Seen(Health h,KnownPeer? p=null)=>CircleOf(Of(p??off),new(h));
        Require(Seen(Health.Online)==Shelf.Green&&Seen(Health.Online,old)==Shelf.Yellow&&Seen(Health.Outdated)==Shelf.Yellow,"green and yellow");
        Require(Seen(Health.Gone)==Shelf.Red&&Seen(Health.Silent)==Shelf.Red&&Seen(Health.Gone,old)==Shelf.Red,"red");
        Require(new[]{Health.Paused,Health.Checking,Health.Restarting,Health.Unknown}.All(h=>Seen(h)==Shelf.Muted),"grey for the rest");
        Require(CircleOf(machines.Single(m=>m.Name=="DEN-PC"),ready)==Shelf.Green,"green when an update brings that PC nothing");
        Filter();
        Require(updatePcs.Badge==2,"counts the PCs that gain from an update");
        Require(Shown_==7&&Card("OLD-LAPTOP").Top==Card("ATTIC-PC").Top,"shows every system");
        // Rows of tiles never overlap, at every width and in both states of the pane.
        var before=Size;
        foreach(int wide in new[]{ScalePx(1150),ScalePx(1240),ScalePx(1700)})foreach(bool small in new[]{false,true})
        {
            Width=wide;pane.Collapsed=small;ArrangeCards();Application.DoEvents();
            var all=cards.Controls.Cast<Control>().ToArray();
            Require(all.All(a=>all.All(b=>a==b||!a.Bounds.IntersectsWith(b.Bounds)))&&all.All(a=>a.Left>=0&&a.Right<=cards.ClientSize.Width)&&!cards.HorizontalScroll.Visible,$"no overlap at {wide}");
        }
        Size=before;pane.Collapsed=false;ArrangeCards();
        Require(!cards.HorizontalScroll.Visible,"no sideways scrolling");
        Work(slow,"Updating Lantern  •  Copying 43%");
        failed[old.Pin]="Still 0.1.0. The update did not run.";
        Require(Held(slow)&&!Held(old),"holds back only the PC that is busy");
        Require(StateOf(Of(slow),ready).Text.EndsWith("43%")&&StateOf(Of(old),ready).Side=="Update failed"&&About(Of(old)).Contains("did not run"),"progress and failure on the picture");
        MenuFor(Of(slow),Card("OLD-LAPTOP"),Point.Empty);
        var items=actions.Items.OfType<ToolStripMenuItem>().ToDictionary(i=>i.Text!,i=>i.Enabled);
        actions.Close();
        Require(items["Show progress"]&&items["Chat…"]&&!items["Remote control"]&&!items["Restart PC…"]&&!items["File transfer…"],"the menu of a busy PC");
        Work(slow,"Updating Lantern  •  Installing…",true);
        Require(Seen(Health.Gone,slow)==Shelf.Muted,"grey while it installs");
        Work(slow,"Updating Lantern  •  Copying 43%");
        // The circle does not open the menu, the dots do.
        var tile=Card("KITCHEN-PC");
        letters=new(){[new('B',64)]=2,[old.Pin]=1};
        Require(StateOf(Of(old),ready) is {Text:"New message",Side:"Update failed"},"unread messages");
        Shoot("shelf.local.png");
        Require(tile.Dots.Top>ScalePx(140)&&!tile.Dots.Contains(tile.Width-ScalePx(28),ScalePx(28)),"the dots are beside the name");
        pane.Collapsed=true;ArrangeCards();Shoot("shelf-slim.local.png");
        Require(pane.Controls.OfType<PaneButton>().All(b=>!string.IsNullOrEmpty(b.AccessibleName)),"icons keep their names");
        pane.Collapsed=false;ArrangeCards();
        // The same window on a screen with a scale of 200 and 150 percent.
        foreach(int dpi in new[]{192,144,96})
        {
            var area=new int[]{0,0,before.Width*dpi/96,before.Height*dpi/96};
            SendDpi(Handle,0x02E0,dpi<<16|dpi,area);
            Application.DoEvents();
            if(DeviceDpi!=dpi&&!scales)break; // Only --scale-check has a scale for each screen
            Require(DeviceDpi==dpi&&pane.Width==236*dpi/96&&cards.Controls.OfType<Tile>().First().Height==92*dpi/96&&!cards.HorizontalScroll.Visible,$"scale of {dpi}: {DeviceDpi}, pane {pane.DeviceDpi} {pane.Width}, strip {cards.Controls.OfType<Tile>().First().Bounds}, cards {cards.Bounds}, sideways {cards.HorizontalScroll.Visible}, window {Size}");
            Shoot($"shelf-{dpi}.local.png");
        }
        Size=before;
        SwitchView(View.Software);Shoot("shelf-programs.local.png");
        Require(grid.Visible&&pane.Visible&&targets.Enabled&&targets.Width>ScalePx(60),"a way back from the programs");
        letters=null;Work(slow,null);failed.Clear();stand=null;bundle=null;versions=[];
    }
}
