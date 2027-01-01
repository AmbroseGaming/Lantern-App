using System.Drawing.Drawing2D;
using System.Net;

namespace Lantern;

sealed partial class Dashboard
{
    readonly Panel board=new(){Dock=DockStyle.Fill};
    readonly Shelves cards=new(){Dock=DockStyle.Fill};
    CancellationTokenSource? testing;
    string? testingPin;
    Action<bool> arrangeTargets=null!;
    bool compact,showAddresses=true,followMouse=true;
    int ScalePx(int px)=>px*DeviceDpi/96;
    Control BuildBoard()
    {
        board.Controls.Add(cards);
        cards.SizeChanged+=(_,_)=>ArrangeCards();
        Disposed+=(_,_)=>tips.Dispose();
        return board;
    }
    sealed record ViewSettings(bool Compact,bool Addresses,bool PaneCollapsed=false,bool FollowMouse=true,bool ToldHidden=false);
    static string ViewFile=>Path.Combine(Path.GetDirectoryName(Profiles)!,"controller-view.json");
    void LoadView()
    {
        try
        {
            if(File.Exists(ViewFile)&&System.Text.Json.JsonSerializer.Deserialize<ViewSettings>(File.ReadAllText(ViewFile)) is {} v)
            {compact=v.Compact;showAddresses=v.Addresses;pane.Collapsed=v.PaneCollapsed;followMouse=v.FollowMouse;toldHidden=v.ToldHidden;}
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException){}
    }
    void SaveView()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ViewFile)!);
            File.WriteAllText(ViewFile,System.Text.Json.JsonSerializer.Serialize(new ViewSettings(compact,showAddresses,pane.Collapsed,followMouse,toldHidden)));
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){status.Text="Could not save the settings. They apply until Lantern closes.";}
    }
    void BoardSettings()
    {
        using var form=new SettingsDialog(compact,showAddresses,ReadJson<LastBackup>(BackupFile)?.At.ToLocalTime());
        form.Lan=async allow=>{if(await PrivateLan.Ask(form,allow)){status.Text=allow?"Controller LAN access enabled.":"Controller LAN rules removed.";CheckFirewall();}};
        form.Password=OpenClosing;
        form.Save=MakeBackup;
        form.Restore=()=>{RestoreBackup();if(StartAgain)form.Close();};
        if(form.ShowDialog(this)==DialogResult.OK){compact=form.Small.Checked;showAddresses=form.Addresses.Checked;SaveView();Filter();}
    }
    readonly ToolTip tips=new(){AutoPopDelay=20000};
    // The scrolling part. A tile that is clicked or reached with Tab scrolls into view as a whole.
    sealed class Shelves:Panel
    {
        [System.Runtime.InteropServices.DllImport("uxtheme.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)] static extern int SetWindowTheme(nint window,string? app,string? id);
        internal Shelves(){DoubleBuffered=true;AutoScroll=false;HorizontalScroll.Maximum=0;HorizontalScroll.Visible=false;AutoScroll=true;}
        protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);_=SetWindowTheme(Handle,"DarkMode_Explorer",null);}
    }
    enum Shape{Strip,Picture,Storage}
    sealed class Tile:Control
    {
        internal readonly Shape Shape;
        internal bool Hot;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal Rectangle Dots{get;set;} // Opens the menu
        Bitmap? scaled;
        Bitmap? source;
        internal Tile(Shape shape){Shape=shape;DoubleBuffered=true;TabStop=true;Cursor=Cursors.Hand;SetStyle(ControlStyles.StandardDoubleClick|ControlStyles.ResizeRedraw,true);}
        internal bool Cued=>Focused&&ShowFocusCues;
        protected override void OnMouseEnter(EventArgs e){Hot=true;Invalidate();base.OnMouseEnter(e);}
        protected override void OnMouseLeave(EventArgs e){Hot=false;Invalidate();base.OnMouseLeave(e);}
        // Scaling a picture for every small change would be slow with many systems.
        internal Bitmap Scaled(Bitmap picture,Size size)
        {
            if(scaled!=null&&source==picture&&scaled.Size==size)return scaled;
            scaled?.Dispose();source=picture;
            scaled=new Bitmap(size.Width,size.Height);
            using var g=Graphics.FromImage(scaled);
            Wallpaper.Fill(g,picture,new Rectangle(Point.Empty,size));
            return scaled;
        }
        protected override void Dispose(bool disposing){if(disposing)scaled?.Dispose();base.Dispose(disposing);}
    }
    // "Workstations", "Linux" and "Storage", each with its count.
    sealed class Heading:Control
    {
        readonly int count;
        internal Heading(string text,int n){Text=AccessibleName=text;count=n;TabStop=false;DoubleBuffered=true;}
        protected override void OnPaint(PaintEventArgs e)
        {
            using var bold=Shelf.Font(14*Shelf.Dpi(this)/96f,true);using var plain=Shelf.Font(14*Shelf.Dpi(this)/96f);
            int wide=TextRenderer.MeasureText(e.Graphics,Text,bold,Size.Empty,TextFormatFlags.NoPadding).Width;
            Shelf.Text(e.Graphics,Text,bold,ClientRectangle,Color.White);
            Shelf.Text(e.Graphics,count.ToString(),plain,new(wide+10*Shelf.Dpi(this)/96,0,80*Shelf.Dpi(this)/96,Height),Muted);
        }
    }
    void InvalidatePeer(KnownPeer peer)
    {
        if(IsDisposed)return;
        foreach(Control c in cards.Controls)if(c.Tag is Target t&&t.Peer?.Pin==peer.Pin)c.Invalidate();
        MarkUpdates();
    }
    int Shown_=>cards.Controls.OfType<Tile>().Count();
    void DisplayTargets(string query)
    {
        bool Match(Target m)=>m.Local||m.Name.Contains(query,StringComparison.OrdinalIgnoreCase)||m.RealName.Contains(query,StringComparison.OrdinalIgnoreCase)||m.Address.Contains(query,StringComparison.OrdinalIgnoreCase);
        cards.SuspendLayout();
        try
        {
            while(cards.Controls.Count>0)cards.Controls[0].Dispose();
            void Section(string title,Shape shape,Target[] all)
            {
                if(all.Length==0)return;
                if(title!="")cards.Controls.Add(new Heading(title,all.Length));
                foreach(var t in all)cards.Controls.Add(TileFor(t,shape));
            }
            var found=machines.Where(Match).ToArray();
            Section("",Shape.Strip,[..found.Where(m=>m.Local)]);
            Section("Workstations",Shape.Picture,[..found.Where(m=>m.Peer!=null)]);
            Section("Linux",Shape.Picture,[..found.Where(m=>m.Ssh is {Nas:false})]);
            Section("Storage",Shape.Storage,[..found.Where(m=>m.Ssh is {Nas:true})]);
            ArrangeCards();
        }
        finally{cards.ResumeLayout(true);}
        ShowOverview();
    }
    void ShowOverview()
    {
        int others=machines.Count(m=>!m.Local);
        count.Text=targetNote!=""?targetNote:others==0?"No other systems yet. Choose Add or remove a system.":Shown_<=1?"No matching systems. Clear the search to see all of them.":Overview();
        hint.Text=Tips;
        MarkUpdates();
    }
    // The number beside Update PCs.
    void MarkUpdates()
    {
        updatePcs.Badge=machines.Count(m=>m.Peer is {} p&&(Behind(p)||HealthOf(m).State==Health.Outdated));
        updatePcs.Text=updates is {Working:true}?"Updates running…":"Update PCs";
        stagePcs.Text=staging is {Sending:true}?"Staging…":"Stage for Remote Deploy";
    }
    Tile TileFor(Target t,Shape shape)
    {
        var card=new Tile(shape){Tag=t,AccessibleName=t.Name,AccessibleRole=AccessibleRole.PushButton};
        card.Paint+=(_,e)=>{
            e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
            if(shape==Shape.Strip)PaintStrip(card,e.Graphics,t);
            else if(shape==Shape.Storage)PaintStorage(card,e.Graphics,t);
            else PaintPicture(card,e.Graphics,t);
        };
        card.GotFocus+=(_,_)=>card.Invalidate();
        card.LostFocus+=(_,_)=>card.Invalidate();
        card.MouseEnter+=(_,_)=>tips.SetToolTip(card,About(t));
        card.MouseDown+=(_,e)=>{card.Focus();if(e.Button==MouseButtons.Right||card.Dots.Contains(e.Location))MenuFor(t,card,e.Location);};
        card.MouseDoubleClick+=(_,e)=>{if(e.Button==MouseButtons.Left&&!card.Dots.Contains(e.Location))Primary(t);};
        card.KeyDown+=(_,e)=>{
            if(e.KeyCode==Keys.Enter)Primary(t);
            else if(e.KeyCode==Keys.Apps||e.KeyCode==Keys.Space||e.Shift&&e.KeyCode==Keys.F10)MenuFor(t,card,new(card.Dots.Left,card.Dots.Bottom));
            else return;
            e.SuppressKeyPress=true;
        };
        return card;
    }
    const int Side=28,Beyond=8;
    int PictureHeight=>compact?96:pane.Collapsed?156:140;
    int TextHeight=>compact||!showAddresses?60:85;
    // Everything below the search box. Tiles share the width, and what does not fit scrolls.
    void ArrangeCards()
    {
        if(cards.Controls.Count==0)return;
        int S(int v)=>ScalePx(v);
        int Place(int content,bool move)
        {
            var from=cards.AutoScrollPosition;
            void Put(Control c,int x,int y,int w,int h){if(move)c.SetBounds(x+from.X,y+from.Y,w,h);}
            int columns=Math.Max(1,(content+S(24))/S(234)),y=0,column=0,line=0;
            foreach(Control c in cards.Controls)
            {
                if(c is Tile{Shape:Shape.Picture})
                {
                    int left=S(Side)+(content+S(24))*column/columns,right=S(Side)+(content+S(24))*(column+1)/columns-S(24);
                    if(column==0)line=y;
                    Put(c,left-S(Beyond),line-S(Beyond),right-left+S(2*Beyond),S(PictureHeight+TextHeight+2*Beyond));
                    y=line+S(PictureHeight+TextHeight+18);
                    column=(column+1)%columns;
                    continue;
                }
                column=0;
                bool strip=c is Tile{Shape:Shape.Strip};
                if(c is Heading){Put(c,S(Side),y,content,S(22));y+=S(22+18);}
                else if(strip){Put(c,S(Side),y,content,S(92));y+=S(92+18);}
                else{Put(c,S(Side-Beyond),y-S(Beyond),content+S(2*Beyond),S(92+2*Beyond));y+=S(92+18);}
            }
            return y;
        }
        int wide=cards.Width-S(2*Side);
        if(Place(wide,false)>cards.Height)wide-=SystemInformation.VerticalScrollBarWidth;
        cards.SuspendLayout();
        cards.AutoScrollMinSize=new(0,Place(wide,false));
        Place(wide,true);
        cards.ResumeLayout(true);
        // Windows keeps a sideways scroll bar from before the tiles moved.
        if(cards.HorizontalScroll.Visible)cards.PerformLayout();
    }
    // Green, yellow and red were chosen by the owner. Grey is for everything that is none of the three.
    Color CircleOf(Target t,HealthReport health)=>
        t.Peer!=null&&working.TryGetValue(t.Peer.Pin,out var work)&&work.Away?Shelf.Muted:health.State switch{
            Health.Online=>t.Peer!=null&&Behind(t.Peer)?Shelf.Yellow:Shelf.Green,
            Health.Outdated=>Shelf.Yellow,Health.Gone or Health.Silent=>Shelf.Red,_=>Shelf.Muted};
    bool There(HealthReport health)=>health.State is Health.Online or Health.Paused or Health.Outdated;
    // The line under the name, and what stands at its right end.
    (string Text,Color Color,string Side,Color SideColor) StateOf(Target t,HealthReport health)
    {
        string? pin=t.Peer?.Pin;
        var side=pin==null?"":failed.ContainsKey(pin)?"Update failed":health.State==Health.Outdated||health.State==Health.Online&&Behind(t.Peer!)?"Update ready":"";
        // A problem matters more than an update that is ready.
        if(side!="Update failed"&&AlertLine(t) is {Length:>0} alert)side=alert;
        var tint=side is ""or"Update ready"?Shelf.Purple:Shelf.Amber;
        if(pin!=null&&testingPin==pin)return(connecting,Shelf.Purple,"",tint);
        if(pin!=null&&working.TryGetValue(pin,out var work))return(work.Text,Shelf.Purple,"",tint);
        if(t.Peer!=null&&Unread(t.Peer) is >0 and var unread)return(unread==1?"New message":$"{unread} new messages",Shelf.Purple,side,tint);
        string text=health.State==Health.Gone&&health.Seen is {} at?"No answer  •  seen "+Day(at):health.State==Health.Online&&t.Ssh is {} ssh&&GamesLine(ssh) is {} games?games:Describe(t,health);
        return(text,Muted,side,tint);
    }
    // Everything that has no room on the tile.
    string About(Target t)
    {
        var health=HealthOf(t);
        var lines=new List<string>{t.Name};
        if(t.Name!=t.RealName)lines.Add("PC name: "+t.RealName);
        if(t.Local)lines.Add("The Controller, which is this PC");
        else
        {
            var (state,_,side,_)=StateOf(t,health);
            lines.Add(state+(side==""?"":"  •  "+side));
            lines.AddRange(alerts.For(KeyOf(t)).Select(a=>a.Text));
            if(!state.StartsWith(Describe(t,health).Split("  •")[0]))lines.Add(Describe(t,health));
            if(t.Peer is {} p&&failed.TryGetValue(p.Pin,out var why))lines.Add(why);
            lines.Add("Address: "+(t.Ssh==null&&health.Address!=null?health.Address:t.Address));
            lines.Add("Last seen: "+(There(health)?"Now":When(health.Seen)));
            if(t.Peer is {} peer)
            {
                if(versions.TryGetValue(peer.Pin,out var v))lines.Add("Lantern "+v);
                lines.Add("Identity: "+peer.Pin[..12]);
            }
            if(t.Ssh is {} s)
            {
                lines.Add("Sign-in: "+(safe?.Find(s.Address)?.Label??"Not set up"));
                if(storage.GetValueOrDefault(s.Address).Problem is {} problem)lines.Add(problem);
            }
        }
        return string.Join("\n",lines);
    }
    void PaintDots(Tile card,Graphics g,int right,int middle)
    {
        int S(int v)=>ScalePx(v);
        card.Dots=new(right-S(40),middle-S(15),S(40),S(30));
        for(int i=-1;i<2;i++)Shelf.Circle(g,right-S(16)+i*S(5),middle,S(3)/2f,Muted);
    }
    void PaintBack(Tile card,Graphics g,Color? rest)
    {
        var color=card.Hot||card.Focused?Shelf.Lit:rest;
        if(color is {} c)Shelf.Fill(g,new RectangleF(0,0,card.Width-1,card.Height-1),ScalePx(16),c);
        if(!card.Cued)return;
        using var path=Shelf.Round(new RectangleF(1,1,card.Width-3,card.Height-3),ScalePx(15));
        using var pen=new Pen(Purple,2);
        g.DrawPath(pen,path);
    }
    // The wallpaper, or a drawn monitor for a system without one.
    void PaintScreen(Tile card,Graphics g,Rectangle area,Target t,int radius,bool dim)
    {
        int S(int v)=>ScalePx(v);
        using var round=Shelf.Round(new RectangleF(area.X,area.Y,area.Width,area.Height),S(radius));
        if(Looks.Picture(KeyOf(t)) is {} picture)
        {
            using var brush=new TextureBrush(card.Scaled(picture,area.Size));
            brush.TranslateTransform(area.X,area.Y);
            g.FillPath(brush,round);
            // A PC that is not there looks switched off.
            if(dim){using var shade=new SolidBrush(Color.FromArgb(150,17,19,31));g.FillPath(shade,round);}
            return;
        }
        using(var fill=new SolidBrush(Color.FromArgb(29,30,46)))g.FillPath(fill,round);
        int cx=area.X+area.Width/2,cy=area.Y+area.Height/2;
        float by=area.Height<S(90)?0.7f:1;
        float P(int v)=>S(v)*by;
        if(t.Ssh is {Games:true}){Shelf.Glyph(g,GameWindow.Glyph,P(46),area,Purple);return;}
        using var pen=new Pen(t.Local?Shelf.Amber:Purple,P(2));
        using(var screen=Shelf.Round(new RectangleF(cx-P(28),cy-P(23),P(56),P(34)),P(4)))g.DrawPath(pen,screen);
        g.DrawLine(pen,cx,cy+P(11),cx,cy+P(17));g.DrawLine(pen,cx-P(11),cy+P(18),cx+P(11),cy+P(18));
        if(Icon!=null)g.DrawIcon(Icon,Rectangle.Round(new RectangleF(cx-P(10),cy-P(16),P(20),P(20))));
    }
    void PaintStatus(Graphics g,float x,float y,float radius,Color color)
    {
        Shelf.Circle(g,x,y,radius+ScalePx(3),Shelf.Back);
        Shelf.Circle(g,x,y,radius,color);
    }
    void PaintPicture(Tile card,Graphics g,Target t)
    {
        int S(int v)=>ScalePx(v);
        var health=HealthOf(t);
        PaintBack(card,g,null);
        int e=S(Beyond),right=card.Width-e;
        var area=new Rectangle(e,e,right-e,S(PictureHeight));
        PaintScreen(card,g,area,t,12,!There(health));
        PaintStatus(g,right-S(20),e+S(20),S(7),CircleOf(t,health));
        // A second one for a message that nobody has read yet.
        if(t.Peer!=null&&Unread(t.Peer)>0)PaintStatus(g,right-S(44),e+S(20),S(7),Shelf.Blue);
        int x=e+S(4),y=area.Bottom;
        using var bold=Shelf.Font(S(15),true);using var plain=Shelf.Font(S(13));
        PaintDots(card,g,right,y+S(21));
        Shelf.Text(g,t.Name,bold,new(x,y+S(10),card.Dots.Left-x,S(22)),Color.White);
        var (state,color,side,tint)=StateOf(t,health);
        int taken=side==""?0:TextRenderer.MeasureText(g,side,plain,Size.Empty,TextFormatFlags.NoPadding).Width+S(10);
        int end=right-S(8);
        Shelf.Text(g,state,plain,new(x,y+S(38),end-x-taken,S(22)),color);
        if(taken>0)Shelf.Text(g,side,plain,new(end-taken,y+S(38),taken,S(22)),tint,TextFormatFlags.Right);
        if(TextHeight>60)Shelf.Text(g,t.Ssh==null&&health.Address!=null?health.Address:t.Address,plain,new(x,y+S(63),end-x,S(22)),Muted);
    }
    void PaintStrip(Tile card,Graphics g,Target t)
    {
        int S(int v)=>ScalePx(v);
        PaintBack(card,g,Surface);
        var area=new Rectangle(S(12),S(12),S(120),S(68));
        PaintScreen(card,g,area,t,10,false);
        PaintStatus(g,area.Right-S(15),area.Y+S(15),S(6),Shelf.Green);
        using var name=Shelf.Font(S(18),true);using var role=Shelf.Font(S(13),true);using var small=Shelf.Font(S(12));using var value=Shelf.Font(S(14));
        int w=card.Width,x=S(152);
        PaintDots(card,g,w-S(16),S(46));
        string disk=snapshot?.Disk??"Scanning…";
        double? full=FullShare(disk);
        int wide=Math.Max(S(157),TextRenderer.MeasureText(g,disk,value,Size.Empty,TextFormatFlags.NoPadding).Width);
        int apps=w-S(95),drive=apps-S(40)-wide,memory=drive-S(87);
        void Fact(string label,string text,int at,int size,int up)
        {
            Shelf.Text(g,label,small,new(at,S(25-up),size,S(20)),Muted);
            Shelf.Text(g,text,value,new(at,S(45-up),size,S(20)),Color.White);
        }
        Fact("RAM",snapshot?.Memory??"…",memory,S(80),0);
        Fact("Storage",disk,drive,wide+S(4),full==null?0:7);
        Fact("Apps",snapshot?.Apps.Length.ToString()??"…",apps,S(50),0);
        if(full is {} share)
        {
            Shelf.Fill(g,new RectangleF(drive,S(67),wide,S(5)),S(5)/2f,Shelf.Empty);
            Shelf.Fill(g,new RectangleF(drive,S(67),Math.Max(S(5),(float)(wide*share)),S(5)),S(5)/2f,share>=0.97?StorageLook.Bad:Shelf.Amber);
        }
        Shelf.Text(g,"Controller • "+(AlertLine(t) is {Length:>0} alert?alert:"this PC"),role,new(x,S(22),memory-x-S(10),S(20)),Shelf.Amber);
        Shelf.Text(g,t.Name,name,new(x,S(43),memory-x-S(10),S(28)),Color.White);
    }
    // From "484.9 GB free of 1,862 GB", the only form in which an inventory keeps it.
    static double? FullShare(string disk)
    {
        var parts=disk.Split(" GB free of ");
        return parts.Length==2&&double.TryParse(parts[0],out double free)&&double.TryParse(parts[1].Replace(" GB",""),out double all)&&all>0?Math.Clamp(1-free/all,0,1):null;
    }
    void PaintStorage(Tile card,Graphics g,Target t)
    {
        int S(int v)=>ScalePx(v);
        var health=HealthOf(t);
        PaintBack(card,g,null);
        int e=S(Beyond),right=card.Width-e;
        var (reading,problem)=storage.GetValueOrDefault(t.Ssh!.Address);
        bool there=health.State is Health.Online or Health.Checking;
        using var big=Shelf.Font(S(18),true);using var bold=Shelf.Font(S(15),true);using var plain=Shelf.Font(S(13));using var small=Shelf.Font(S(12));using var value=Shelf.Font(S(14));
        var ring=new Rectangle(e,e+S(2),S(88),S(88));
        // Old numbers of a NAS that is off are still true, but shown quietly.
        StorageLook.Ring(g,ring,S(11),reading?.Full??0,there&&reading!=null?StorageLook.For(reading.Full):Muted);
        if(reading!=null)Shelf.Text(g,$"{reading.Full:P0}",big,ring,Color.White,TextFormatFlags.HorizontalCenter);
        else StorageLook.Icon(g,new(ring.X+S(29),ring.Y+S(33),S(30),S(22)),there?Purple:Muted);
        int x=e+S(110),first=e+S(352);
        PaintDots(card,g,right,card.Height/2);
        Shelf.Text(g,t.Name,bold,new(x,e+S(13),first-x-S(10),S(22)),Color.White);
        Shelf.Circle(g,x+S(4),e+S(47),S(4),CircleOf(t,health));
        var (state,color,side,tone)=StateOf(t,health);
        if(side!=""){state+="  •  "+side;color=tone;}
        Shelf.Text(g,state,plain,new(x+S(16),e+S(36),first-x-S(26),S(22)),color);
        if(showAddresses&&!compact)Shelf.Text(g,t.Address,plain,new(x,e+S(58),first-x-S(10),S(22)),Muted);
        if(reading==null)
        {
            string text=readingStorage.Contains(t.Ssh.Address)?"Reading storage…":problem??(safe?.Find(t.Ssh.Address)==null?"Sign in to see the storage":"Storage not read yet");
            TextRenderer.DrawText(g,text,plain,new Rectangle(first,e,card.Dots.Left-first-S(8),S(92)),problem!=null?Shelf.Amber:Muted,
                TextFormatFlags.NoPrefix|TextFormatFlags.WordBreak|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding);
            return;
        }
        (string,string,Color)[] facts=[("Used",StorageReading.Amount(reading.Used),Color.White),("Free",StorageReading.Amount(reading.Free),Color.White),
            ("Total",StorageReading.Amount(reading.Size),Color.White),("Checked",When(reading.At),problem!=null?Shelf.Amber:Color.White)];
        for(int i=0;i<facts.Length;i++)
        {
            var (label,text,tint)=facts[i];
            int at=first+S(89*i),size=i==3?Math.Max(0,card.Dots.Left-at):S(84);
            Shelf.Text(g,label,small,new(at,e+S(25),size,S(20)),Muted);
            Shelf.Text(g,text,value,new(at,e+S(45),size,S(20)),tint);
        }
    }
    void ShowWork(){if(updates is {Working:true})updates.Bring(null);else if(staging is {Working:true})staging.Bring(null);}
    void Primary(Target t){if(t.Peer is KnownPeer p){if(working.ContainsKey(p.Pin))ShowWork();else OpenControl(p);}else if(t.Ssh is {} s){if(s.Games)OpenGames(s);else OpenShell(s);}else SwitchView(View.Software);}
    void MenuFor(Target target,Control anchor,Point point)
    {
        while(actions.Items.Count>0)actions.Items[0].Dispose();
        void Add(string label,Action? run)
        {
            var item=actions.Items.Add(label);
            item.Enabled=run!=null;
            if(run!=null)item.Click+=(_,_)=>run();
        }
        if(target.Peer is KnownPeer peer)
        {
            // While Lantern updates or stages there, only that PC has to wait.
            bool held=working.ContainsKey(peer.Pin);
            Action? Free(Action run)=>held?null:run;
            if(held)Add("Show progress",ShowWork);
            if(testingPin==peer.Pin)Add("End session",()=>testing?.Cancel());
            Add("Remote control",Free(()=>OpenControl(peer)));
            Add("Basic remote control",Free(()=>OpenDesktop(peer,true)));
            Add("View screen",Free(()=>OpenDesktop(peer,false)));
            Add(Unread(peer) is >0 and var unread?$"Chat  •  {unread} new":"Chat…",()=>OpenChat(peer));
            Add("Stage for Remote Deploy…",Free(()=>OpenStage(peer)));
            Add("File transfer…",Free(()=>OpenFiles(peer)));
            Add("Find files…",Free(()=>OpenFiles(peer,true)));
            Add("Diagnostics…",Free(()=>OpenRemoteTools(peer)));
            Add("Health…",()=>OpenHealth(peer.Pin));
            Add("Update Lantern…",Free(()=>OpenUpdate(peer)));
            actions.Items.Add(new ToolStripSeparator());
            Add("Restart Lantern…",Free(()=>RestartOn(peer,false)));
            Add("Restart PC…",Free(()=>RestartOn(peer,true)));
            actions.Items.Add(new ToolStripSeparator());
            Add("Remove from Lantern…",InUse(peer)?null:()=>RemovePc(peer));
        }
        else if(target.Ssh is {} linuxSystem)
        {
            bool saved=safe?.Find(linuxSystem.Address)!=null;
            if(linuxSystem.Games)Add("Game servers",()=>OpenGames(linuxSystem));
            Add("Command line",()=>OpenShell(linuxSystem));
            Add("File transfer…",()=>OpenLinuxFiles(linuxSystem));
            Add("Find files…",()=>OpenLinuxFiles(linuxSystem,true));
            if(linuxSystem.Nas)Add("Storage…",()=>OpenStorage(linuxSystem));
            if(linuxSystem.Nas)Add("Health…",()=>OpenHealth(KeyOf(linuxSystem)));
            actions.Items.Add(new ToolStripSeparator());
            if(!saved)Add("Sign in…",()=>SetSignIn(linuxSystem));
            else
            {
                Add("Change sign-in…",()=>SetSignIn(linuxSystem));
                Add("Forget sign-in",()=>ForgetSignIn(linuxSystem));
            }
            actions.Items.Add(new ToolStripSeparator());
            Add("Check SSH now",()=>_=CheckSsh(linuxSystem));
            Add("Edit…",()=>EditSsh(linuxSystem));
            Add("Remove from Lantern",()=>RemoveSsh(linuxSystem));
        }
        else
        {
            Add("Installed programs",()=>SwitchView(View.Software));
            Add("Running processes",()=>SwitchView(View.Processes));
            Add("Health…",()=>OpenHealth(Looks.Here));
            Add("Refresh inventory",()=>refresh.PerformClick());
        }
        actions.Items.Add(new ToolStripSeparator());
        // A NAS shows its storage instead of a picture.
        if(target.Ssh is not {Nas:true})Add(target.Ssh==null?"Name and picture…":"Picture…",()=>EditLook(target));
        Add("Activity log…",()=>OpenActivity(target.RealName));
        actions.Show(anchor,point);
    }
}

internal sealed class SettingsDialog : SupportForm
{
    internal readonly SoftCheck Small,Addresses;
    internal Action<bool> Lan=_=>{};
    internal Action Password=()=>{},Save=()=>{},Restore=()=>{};
    internal SettingsDialog(bool small,bool addresses,DateTime? backup):base("Settings",480)
    {
        MinimizeBox=false;ShowInTaskbar=false;StartPosition=FormStartPosition.CenterParent;
        Head(Shelf.Settings,"Settings");
        Small=Tick("Small pictures",small,true,"Without addresses, so more systems fit");
        Addresses=Tick("Show addresses",addresses,true,"On the card of each system");
        Place(new Panel{BackColor=Shelf.Line},24,Y+2,512,1);Y+=18;
        void Row(string title,string about,params Button[] buttons)
        {
            int x=536;
            foreach(var b in buttons.Reverse()){int w=Wide(b);x-=w;Place(b,x,Y+4,w,36);x-=8;}
            Place(new Label{Text=title,ForeColor=Color.White},22,Y+2,x-22,21);
            Place(new Label{Text=about,ForeColor=Shelf.Muted,Font=new Font("Segoe UI",9),AutoEllipsis=true},22,Y+23,x-22,20);
            Y+=54;
        }
        Row("Windows Firewall","Access on Private networks only",Make("Remove…",(_,_)=>Lan(false)),Make("Allow…",(_,_)=>Lan(true)));
        Row("Close password","For closing Lantern on the other PCs",Make("Change…",(_,_)=>Password()));
        Row("Backup of this Controller",backup is {} at?$"Last backup: {at:g}":"No backup yet",Make("Restore…",(_,_)=>Restore()),Make("Back up…",(_,_)=>Save()));
        Button cancel=Make("Cancel",(_,_)=>DialogResult=DialogResult.Cancel),done=Make("Save",(_,_)=>DialogResult=DialogResult.OK,true);
        Foot(cancel,done);
        AcceptButton=done;CancelButton=cancel;
    }
    internal static void CheckUi()
    {
        using var form=new SettingsDialog(false,true,null){Opacity=0};
        form.Show();Application.DoEvents();
        form.Fits();
        if(form.Small.Checked||!form.Addresses.Checked)throw new InvalidOperationException("Settings");
        using var shot=new Bitmap(form.Width,form.Height);
        form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
        shot.Save("settings.local.png");
    }
}
