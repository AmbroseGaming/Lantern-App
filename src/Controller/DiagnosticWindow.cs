using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Lantern;

internal sealed class DiagnosticWindow : Form
{
    static Label Caption(string text,int height)=>new(){Dock=DockStyle.Top,Height=height,Text=text,
        TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false,AutoEllipsis=true};
    sealed class SmoothList:ListView{internal SmoothList()=>DoubleBuffered=true;}
    Button Add(string title,Action action,string icon="")
    {
        var b=FileLook.Button(title,action,icon);
        b.Margin=new(0,S(3),S(8),0);
        tools.Controls.Add(b);
        return b;
    }
    int S(int v)=>v*DeviceDpi/96;
    readonly Panel nav=new(){Dock=DockStyle.Left,BackColor=Shelf.Pane};
    readonly List<PaneButton> pages=[];
    readonly FlowLayoutPanel tools=new(){Dock=DockStyle.Top,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink};
    readonly Label info=Caption("",38),path=Caption("",32),title,link=Caption("Waiting…",20);
    readonly ListView table=new SmoothList{Dock=DockStyle.Fill,View=System.Windows.Forms.View.Details,MultiSelect=false};
    readonly TextBox filter=new(){ForeColor=Color.White,AccessibleName="Filter rows"};
    readonly TextBox text=Shelf.DarkBars(new TextBox{Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Both,WordWrap=false,
        Font=new Font("Consolas",10),BackColor=Shelf.Pane,ForeColor=Color.Gainsboro,BorderStyle=BorderStyle.None});
    readonly PictureBox picture=new(){Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom};
    readonly SplitContainer panes=new(){Dock=DockStyle.Fill,SplitterWidth=12,Panel2Collapsed=true};
    readonly SoftCheck auto=new(){Text="Refresh by itself",Checked=true,AutoSize=true};
    readonly System.Windows.Forms.Timer timer=new(){Interval=5000},presence=new(){Interval=300};
    readonly string pc;
    readonly ContextMenuStrip menu=Shelf.Dress(new ContextMenuStrip());
    readonly ToolStripMenuItem uninstall=new("Uninstall…"){ForeColor=Color.White},serviceStart=new("Start"){ForeColor=Color.White},serviceStop=new("Stop…"){ForeColor=Color.White},serviceAgain=new("Restart…"){ForeColor=Color.White},uninstallAsk=new("Uninstall with its own window…"){ForeColor=Color.White};
    bool removing,stale,turn; // An uninstall runs there, its list changed, and polling takes turns with refreshing
    string notice="",place="";
    ActivityRun? uninstalling;
    readonly Button folder,remove,launch,start,stop,again;
    readonly Button upload,download,preview,tail,up,root,close;
    readonly CancellationTokenSource session;
    readonly List<(object Tag,string[] Cells)> rows=[];
    Stream? connection;
    bool busy;
    string page="hardware";
    string? wanted; // Chosen while an answer was still on its way
    long stamp;
    SharedItem? following;
    DateTime refreshed;
    int sort=-1;
    bool reverse;
    object? Selected=>table.SelectedItems.Count==1?table.SelectedItems[0].Tag:null;
    internal DiagnosticWindow(string name,CancellationTokenSource c,Func<bool>? closed=null)
    {
        session=c;pc=name;
        Text="Lantern  •  Diagnostics";
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font=new Font("Segoe UI",10);
        ForeColor=Color.White;BackColor=Shelf.Back;
        StartPosition=FormStartPosition.CenterScreen;
        MinimumSize=new(S(860),S(480));ClientSize=new(S(1230),S(690));
        FileLook.DarkTitle(this);
        // The pages on the left, in place of a row of tabs.
        nav.Width=S(204);
        PaneButton Option(string icon,string label,Action run)
        {
            var b=new PaneButton(icon,label);
            b.Click+=(_,_)=>run();
            nav.Controls.Add(b);
            return b;
        }
        foreach(var (id,label,icon) in new[]{("hardware","Hardware",Shelf.Screen),("apps","Programs",Shelf.Apps),("processes","Processes",Shelf.Pulse),("services","Services",Shelf.Parts),("files","Files & logs",Shelf.Folder)})
        {
            var b=Option(icon,label,()=>Switch(id));
            b.Tag=id;pages.Add(b);
        }
        PaneButton log=Option(Shelf.Log,"Session history",()=>Execute(new("history"))),end=Option(Shelf.Close,"End session",()=>session.Cancel());
        end.Tint=Shelf.Rose;
        var who=Caption(name,26);who.Font=new Font("Segoe UI",11,FontStyle.Bold);who.Dock=link.Dock=DockStyle.None;
        link.Font=new Font("Segoe UI",9);link.ForeColor=Shelf.Muted;
        nav.Controls.Add(who);nav.Controls.Add(link);
        nav.Layout+=(_,_)=>{
            int wide=nav.Width-S(16);
            who.SetBounds(S(17),S(14),nav.Width-S(24),S(26));link.SetBounds(S(34),S(40),nav.Width-S(42),S(20));
            for(int i=0;i<pages.Count;i++)pages[i].SetBounds(S(8),S(76+44*i),wide,S(42));
            log.SetBounds(S(8),nav.Height-S(98),wide,S(42));end.SetBounds(S(8),nav.Height-S(54),wide,S(42));
        };
        nav.Paint+=(_,e)=>{e.Graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;Shelf.Circle(e.Graphics,S(24),S(50),S(4),connection!=null?Shelf.Green:Shelf.Amber);};

        var body=new Panel{Dock=DockStyle.Fill,Padding=new(S(20),S(12),S(20),S(6))};
        title=Caption("Hardware",S(44));title.Font=new Font("Segoe UI",14.5f,FontStyle.Bold);
        var again_=FileLook.Mark(Shelf.Refresh,"Refresh",()=>Execute(new(page=="files"?"list":page)));
        auto.Font=Font;title.Controls.Add(auto);title.Controls.Add(again_);
        title.Layout+=(_,_)=>{again_.Location=new(title.Width-again_.Width,S(4));auto.Location=new(again_.Left-auto.Width-S(10),S(4)+(again_.Height-auto.Height)/2);};
        tools.Padding=new(0,0,0,S(8));path.Height=S(26);info.Height=S(34);
        Shelf.List(table,(item,column)=>item.Tag is ServiceRow s&&column==1?(s.State==ServiceRow.Running?Shelf.Green:Shelf.Faint,Color.White):
            (null,page=="hardware"?column==0?Shelf.Muted:Color.White:column==0||page=="processes"&&column is 2 or 3?Color.White:Shelf.Muted));
        panes.Panel1.Controls.Add(table);
        panes.Panel2.Controls.Add(text);panes.Panel2.Controls.Add(picture);
        panes.Panel2.BackColor=Shelf.Pane;panes.Panel2.Padding=new(S(12),S(10),S(4),S(6));
        info.Dock=DockStyle.Bottom;info.ForeColor=path.ForeColor=Shelf.Muted;
        path.Font=new Font("Segoe UI",9);
        body.Controls.AddRange([panes,info,path,tools,title]);
        Controls.AddRange([body,nav]);
        tools.Controls.Add(new SearchBox(filter){Hint="Filter rows",Size=new(S(170),S(34)),Margin=new(0,S(5),S(8),0)});
        root=Add("Root",()=>Execute(new("root")),Shelf.Disk);
        up=Add("Up",()=>Execute(new("up")),Shelf.Up);
        preview=Add("Open",OpenItem);
        tail=Add("Follow",Follow);
        download=Add("Download",Download,Shelf.Down);
        upload=Add("Upload…",Upload);
        folder=Add("New folder…",NewFolder);
        close=Shelf.Danger(Add("End process…",EndProcess));
        remove=Shelf.Danger(Add("Uninstall…",()=>Uninstall(false),Shelf.Bin));
        launch=Add("Start program…",StartProgram,Shelf.Play);
        start=Add("Start",()=>Service("service-start"),Shelf.Play);
        stop=Add("Stop…",()=>Service("service-stop"),Shelf.Stop);
        again=Add("Restart…",()=>Service("service-restart"),Shelf.Refresh);
        serviceStart.Click+=(_,_)=>Service("service-start");
        serviceStop.Click+=(_,_)=>Service("service-stop");
        serviceAgain.Click+=(_,_)=>Service("service-restart");
        menu.Items.AddRange([uninstall,uninstallAsk,serviceStart,serviceStop,serviceAgain]);
        uninstall.Click+=(_,_)=>Uninstall(false);
        uninstallAsk.Click+=(_,_)=>Uninstall(true);
        menu.Opening+=(_,e)=>{
            bool runs=Selected is ServiceRow {State:ServiceRow.Running},service=Selected is ServiceRow;
            e.Cancel=!(page=="apps"&&Selected is Entry)&&!(page=="services"&&service);
            uninstall.Visible=!service;serviceStart.Visible=service&&!runs;serviceStop.Visible=serviceAgain.Visible=runs;
            // Only for programs that would otherwise go without a question.
            uninstallAsk.Visible=Selected is Entry {Removal:"quiet"};
        };
        table.ContextMenuStrip=menu;
        // End at once when the other PC ends the session, without waiting for the next request.
        presence.Tick+=(_,_)=>{if(!busy&&connection!=null&&closed?.Invoke()==true)session.Cancel();};
        table.ColumnClick+=(_,e)=>{
            if(busy)return;
            reverse=sort==e.Column?!reverse:page=="processes"&&e.Column is 2 or 3;
            sort=e.Column; Render();
        };
        table.DoubleClick+=(_,_)=>OpenItem();
        table.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter){e.Handled=true;OpenItem();}};
        table.SelectedIndexChanged+=(_,_)=>{
            if(!busy&&page=="files"&&following!=null&&!Equals(Selected,following))StopFollow();
        };
        table.Resize+=(_,_)=>Fit();
        filter.TextChanged+=(_,_)=>Render();
        timer.Tick+=(_,_)=>{
            if(busy||connection==null)return;
            if(following!=null)Execute(new("tail",following.Id,stamp));
            else if(removing&&(turn=!turn))
                WithConnection(async(s,t)=>{
                    var r=await DiagWire.Query(s,new("removal"),t);
                    if(r.Removal is {} now&&!IsDisposed)Track(now);
                    return r;
                },true);
            else if(stale&&page=="apps")Execute(new(page));
            else if(auto.Checked&&page!="files"&&(DateTime.UtcNow-refreshed).TotalSeconds>=(page=="apps"?60:page=="services"?15:0))
                Execute(new(page));
            else WithConnection((s,t)=>DiagWire.Query(s,new("ping"),t),true);
        };
        FormClosing+=(_,_)=>session.Cancel();
        nav.Enabled=tools.Enabled=false;
        path.Text="Waiting for the Lantern service on "+name+"…";
        info.Text="No one needs to approve anything there.";
        SetTools();
    }
    internal async Task Run(Stream stream,CancellationToken ct)
    {
        var header=new byte[4];
        await stream.ReadExactlyAsync(header,ct);
        if(!header.AsSpan().SequenceEqual("LDG1"u8))throw new InvalidDataException();
        connection=stream;link.Text="Connected";nav.Invalidate();presence.Start();
        Switch("hardware");
        timer.Start();
        try{await Task.Delay(Timeout.Infinite,ct);}
        finally{timer.Stop();presence.Stop();connection=null;}
    }
    void SetTools()
    {
        bool files=page=="files";
        upload.Visible=download.Visible=preview.Visible=tail.Visible=up.Visible=root.Visible=files;
        folder.Visible=files;root.Text="All drives";
        launch.Visible=page is "apps" or "processes";foreach(var tool in new[]{start,stop,again})tool.Visible=page=="services"; // One by one, or Windows Forms turns their order around
        close.Visible=page=="processes";remove.Visible=page=="apps";auto.Visible=!files;
        foreach(var b in pages)
        {
            b.Picked=(string?)b.Tag==page;
            if(b.Picked)title.Text=b.Text;
        }
    }
    void Switch(string id)
    {
        if(busy){wanted=id;return;}
        if(!removing)notice="";
        page=id;sort=-1;reverse=false;
        ClearPreview();filter.Clear();rows.Clear();table.Clear();path.Text="";
        SetTools();
        var columns=page switch{
            "apps"=>new[]{"Program","Version","Publisher","Scope"},
            "processes"=>new[]{"Process","PID","CPU","Working set","Session","Action"},
            "services"=>new[]{"Service","State","Startup","Name"},
            "files"=>new[]{"Item","Size","Modified (local)"},
            _=>new[]{"Hardware","Value"}};
        foreach(var title in columns)table.Columns.Add(title);
        Execute(new(page=="files"?"root":page));
    }
    void ClearPreview()
    {
        StopFollow();
        panes.Panel2Collapsed=true;
        text.Clear();
        var old=picture.Image;picture.Image=null;old?.Dispose();
    }
    void StopFollow(){following=null;tail.Text="Follow";}
    void Render()
    {
        var selected=Selected;
        int first=table.TopItem?.Index??0;
        table.BeginUpdate();
        try{
            table.Items.Clear();
            object Key((object Tag,string[] Cells) r)=>r.Tag switch {
                DiagProcess p when sort==1=>p.Pid,
                DiagProcess p when sort==2=>p.Cpu??-1d,
                DiagProcess p when sort==3=>p.Memory,
                DiagProcess p when sort==4=>p.Session,
                SharedItem f when sort==1=>f.Size,
                SharedItem f when sort==2=>f.Modified,
                _=>r.Cells[sort]
            };
            IEnumerable<(object Tag,string[] Cells)> ordered=rows;
            if(sort>=0)ordered=reverse?rows.OrderByDescending(Key):rows.OrderBy(Key);
            foreach(var row in ordered)
            {
                if(!row.Cells.Any(v=>v.Contains(filter.Text.Trim(),StringComparison.OrdinalIgnoreCase)))continue;
                var item=new ListViewItem(row.Cells){Tag=row.Tag};
                table.Items.Add(item);
                if(Equals(row.Tag,selected)||(row.Tag is DiagProcess p&&selected is DiagProcess old&&
                    p.Pid==old.Pid&&p.Started==old.Started&&p.Name==old.Name)||(row.Tag is Entry {Key:not ""} a&&selected is Entry was&&a.Key==was.Key)||(row.Tag is ServiceRow s&&selected is ServiceRow before&&s.Name==before.Name))item.Selected=true;
            }
            if(table.Items.Count>first)table.TopItem=table.Items[first];
            Fit();
        }finally{table.EndUpdate();}
    }
    void Fit()
    {
        int[] proportions=page switch{"apps"=>[36,18,30,16],"files"=>[43,20,37],"services"=>[46,14,14,26],"processes"=>[28,10,10,18,12,22],_=>[28,72]};
        for(int i=0;i<Math.Min(table.Columns.Count,proportions.Length);i++)
            table.Columns[i].Width=Math.Max(74,(table.ClientSize.Width-22)*proportions[i]/100);
    }
    void Display(DiagResult r)
    {
        info.Text=r.Message;info.ForeColor=r.Ok?Shelf.Muted:Shelf.Amber;
        if(!r.Ok){if(page=="services"&&r.Message=="Unknown operation.")info.Text=TooOld("show services");StopFollow();return;}
        if(r.History!=null)r=r with{Text=r.History.Length==0?"No sessions yet.":string.Join("\r\n",r.History)};
        if(r.Text!=null||r.Pixels!=null)
        {
            if(panes.Panel2Collapsed){panes.Panel2Collapsed=false;panes.SplitterDistance=panes.Width/2;Fit();}
            picture.Visible=r.Pixels!=null;text.Visible=!picture.Visible;
            var old=picture.Image;picture.Image=null;old?.Dispose();
            if(r.Pixels is byte[] pixels)
            {
                if(pixels.Length!=DiagWire.W*DiagWire.H*3)throw new InvalidDataException();
                var bmp=new Bitmap(DiagWire.W,DiagWire.H,PixelFormat.Format24bppRgb);
                var bits=bmp.LockBits(new(0,0,bmp.Width,bmp.Height),ImageLockMode.WriteOnly,bmp.PixelFormat);
                try{Marshal.Copy(pixels,0,bits.Scan0,pixels.Length);}finally{bmp.UnlockBits(bits);}
                picture.Image=bmp;
                StopFollow();
            }
            else{
                text.Text=r.Text;
                if(following!=null){text.SelectionStart=text.TextLength;text.ScrollToCaret();info.Text="Following "+following.Name+"   •   "+r.Message;}
            }
            return;
        }
        if(r.Processes==null&&r.Inventory==null&&r.Hardware==null&&r.Files==null&&r.Services==null)return;
        rows.Clear();
        refreshed=DateTime.UtcNow;
        if(r.Hardware!=null)foreach(var m in r.Hardware)rows.Add((m.Name,[m.Name,m.Value]));
        if(r.Processes!=null)foreach(var p in r.Processes)rows.Add((p,[p.Name,p.Pid.ToString(),p.Cpu.HasValue?$"{p.Cpu:N1}%":"—",$"{p.Memory/1048576d:N1} MiB",p.Session.ToString(),p.CanClose?"End process":"Read only"]));
        if(r.Inventory is Snapshot apps)
        {
            foreach(var a in apps.Apps)rows.Add((a,[a.Name,a.Version,a.Publisher,a.Scope]));
            info.Text=apps.Apps.Length+" registrations  •  Machine and current user  •  "+string.Join(" ",apps.Warnings);
            info.Text=apps.Apps.Length+" programs  •  Right-click one to uninstall it  •  "+string.Join(" ",apps.Warnings);
            stale=false;
            if(r.Removal is {} now)Track(now);
            else if(notice!="")info.Text=notice;
        }
        if(r.Services!=null)foreach(var s in r.Services)rows.Add((s,[s.Title,s.State,s.Startup,s.Name]));
        if(r.Files!=null){
            stamp=r.Stamp;place=r.Folder??"";
            foreach(var f in r.Files)rows.Add((f,[f.Folder?"▸  "+f.Name:f.Name,f.Folder?f.Name.EndsWith('\\')?$"{f.Size/1073741824d:N1} GiB drive":"Folder":$"{f.Size:N0} B",f.Modified.ToLocalTime().ToString("g")]));
        }
        path.Text=$"{r.Folder??"Live inventory"}   /   {rows.Count:N0} rows   •   Updated {DateTime.Now:T}"+
            (page=="files"?"":page=="apps"?"   •   Auto every minute":page=="services"?"   •   Auto every 15 seconds":"   •   Auto every 5 seconds");
        Render();
    }
    void Execute(DiagRequest q)
    {
        if(busy)return;
        if(q.Action is "list" or "root" or "enter" or "up"){ClearPreview();table.Items.Clear();rows.Clear();path.Text="Opening…";}
        WithConnection((s,t)=>DiagWire.Query(s,q,t));
    }
    async void WithConnection(Func<Stream,CancellationToken,Task<DiagResult>> operation,bool ping=false,bool transfer=false)
    {
        if(busy||connection==null||session.IsCancellationRequested)return;
        busy=true;
        // A disabled list turns white and unreadable. Every handler already checks busy.
        if(!ping)tools.Enabled=false;
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(session.Token);
            timeout.CancelAfter(ping?TimeSpan.FromSeconds(12):transfer?TimeSpan.FromHours(24):TimeSpan.FromMinutes(3));
            if(!ping)info.Text="Waiting for Workstation…";
            var result=await operation(connection,timeout.Token);
            if(!ping&&!IsDisposed&&!session.IsCancellationRequested)Display(result);
        }
        catch(Exception){if(!IsDisposed)session.Cancel();}
        finally
        {
            busy=false;
            if(!IsDisposed){nav.Enabled=tools.Enabled=true;if(wanted is {} next){wanted=null;Switch(next);}}
        }
    }
    // Something that changes the other PC, with its line in the activity log.
    void Change(string kind,string what,string detail,Func<Stream,CancellationToken,Task<DiagResult>> operation,bool transfer=false)=>WithConnection(async(s,t)=>{
        var entry=ActivityLog.Begin(kind,pc,what,detail);
        try
        {
            var r=await operation(s,t);
            entry.Done(r.Ok&&r.Message==""?"Done":r.Message,!r.Ok);
            return r;
        }
        finally{entry.Done("The session ended before the answer",true);}
    },transfer:transfer);
    void OpenItem()
    {
        if(busy||Selected is not SharedItem item)return;
        ClearPreview();
        Execute(new(item.Folder?"enter":"preview",item.Id,stamp));
    }
    void Follow()
    {
        if(busy)return;
        if(following!=null){StopFollow();info.Text="Follow paused.";return;}
        if(Selected is not SharedItem {Folder:false} f){info.Text="Select a log file first.";return;}
        following=f;tail.Text="Pause";Execute(new("tail",f.Id,stamp));
    }
    void NewFolder()
    {
        if(busy)return;
        if(FilePrompt.Ask(this,"New folder","Folder name","",180) is {} name)
            Change(ActivityLog.Files,"Create folder "+name,"In "+place,(s,t)=>DiagWire.Query(s,new("folder",Name:name),t));
    }
    string TooOld(string what)=>$"Update Lantern on {pc} first. Its version cannot {what}.";
    // What stops, what stops with it and what that can break.
    static string Question(ServiceRow s,string pc,bool again)
    {
        var also=s.Also??[];
        return $"{(again?"Restart":"Stop")} {s.Title} on {pc}?"+
            (also.Length==0?"":$"\n\n{(also.Length==1?"This service needs it and":$"These {also.Length} services need it and")} {(again?"restart":"stop")} too:\n"+string.Join("\n",also.Take(12).Select(a=>"    "+a.Title))+(also.Length>12?$"\n    and {also.Length-12} more":""))+
            (s.Risk==ServiceRow.Network?$"\n\nWARNING: Windows needs this for its network or to run properly. Lantern can lose {pc}, and then someone has to restart that PC by hand.":"")+
            (again?"":"\n\nIt stays off until you start it, or until Windows does.");
    }
    async void Service(string action)
    {
        if(Selected is not ServiceRow s){info.Text="Choose a service first.";return;}
        bool runs=s.State==ServiceRow.Running,again=action=="service-restart",on=action=="service-start";
        if(on&&runs){info.Text=s.Title+" is already running.";return;}
        if(!on&&!runs){info.Text=s.Title+" is not running.";return;}
        if(!on&&s.Risk==ServiceRow.Lantern){Say($"That would stop Lantern on {pc}, and nobody could reach it any more. To restart Lantern, right-click the PC in the main window and choose Restart Lantern….",true,"Services");return;}
        if(!on&&!s.CanStop){Say($"Windows does not allow {s.Title} to be stopped.",true,"Services");return;}
        if(!on&&LanternBox.Show(this,Question(s,pc,again),again?"Restart service":"Stop service",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        while(busy&&!IsDisposed)await Task.Delay(50);
        if(IsDisposed||connection==null)return;
        Change(ActivityLog.Install,(on?"Start":again?"Restart":"Stop")+" service "+s.Title,s.Also is {Length:>0} also&&!on?"With "+string.Join(", ",also.Select(a=>a.Title)):"",async(c,t)=>{
            info.Text=$"{(on?"Starting":again?"Restarting":"Stopping")} {s.Title} on {pc}…";
            var r=await DiagWire.Query(c,new(action,Name:s.Name,Also:s.Also?.Select(a=>a.Name).ToArray()),t);
            if(r.Ok)return r;
            Say(r.Message,true,"Services");
            // Some of it may have changed.
            var now=await DiagWire.Query(c,new("services"),t);
            if(now.Ok&&!IsDisposed&&page=="services")Display(now);
            return r;
        },transfer:true);
    }
    void StartProgram()
    {
        if(busy)return;
        WithConnection(async(s,t)=>{
            var r=await DiagWire.Query(s,new("starts"),t);
            if(r.Starts is {} found)BeginInvoke(()=>{if(!IsDisposed&&!session.IsCancellationRequested)Choose(found);});
            return r.Message=="Unknown operation."?new(TooOld("start programs"),false):r;
        });
    }
    async void Choose(StartItem[] found)
    {
        using var ask=new StartProgram(pc,found);
        if(ask.ShowDialog(this)!=DialogResult.OK||IsDisposed)return;
        string target=ask.Target,extra=ask.Extra,shown=ask.Chosen;
        while(busy&&!IsDisposed)await Task.Delay(50);
        if(IsDisposed||connection==null)return;
        // Arguments can hold passwords, so the log only says that there were some.
        Change(ActivityLog.Install,"Start program "+shown,extra==""?"":"With arguments",async(s,t)=>{
            var r=await DiagWire.Query(s,new("start-program",Name:target,Extra:extra),t);
            notice=r.Message;
            if(!r.Ok)Say(r.Message,true,"Start program");
            return r;
        });
    }
    void EndProcess()
    {
        if(Selected is not DiagProcess {CanClose:true} p){info.Text="Choose an app from a signed-in session.";return;}
        timer.Stop();
        if(LanternBox.Show(this,$"End {p.Name} (PID {p.Pid}) now? Unsaved work in it is lost.",
            "End process",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
            Change(ActivityLog.Install,$"End process {p.Name} (PID {p.Pid})","",(s,t)=>DiagWire.Query(s,new("end-process",p.Pid,p.Started),t));
        if(!IsDisposed)timer.Start();
    }
    // What the owner agrees to. Names the program and the PC.
    static string Question(Entry a,string pc,bool ask)=>
        $"Uninstall {a.Name} from {pc}?\n\nVersion    {(a.Version==""?"Unknown":a.Version)}\nPublisher    {(a.Publisher==""?"Unknown":a.Publisher)}\nInstalled for    {(a.Scope=="Machine"?"Everyone on that PC":a.Scope)}\n\n"+
        (ask?$"Its uninstaller asks questions on the screen of {pc}. It waits there until you end this session, open Remote control and choose Open."
            :$"It is removed without any question on {pc}. If the program is open there, unsaved work in it can be lost.");
    async void Uninstall(bool ask)
    {
        if(Selected is not Entry a){info.Text="Choose a program first.";return;}
        if(a.Key==""){Say($"Update Lantern on {pc} first. Its version cannot uninstall programs.",true);return;}
        ask|=a.Removal=="ask";
        // The other PC explains why it cannot remove these two kinds, so there is nothing to confirm.
        if(a.Removal is "quiet" or "ask"&&LanternBox.Show(this,Question(a,pc,ask),"Uninstall program",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        // The list may be refreshing at this moment.
        while(busy&&!IsDisposed)await Task.Delay(50);
        if(IsDisposed||connection==null)return;
        notice="";
        WithConnection(async(s,t)=>{
            var entry=ActivityLog.Begin(ActivityLog.Install,pc,$"Uninstall {a.Name}{(a.Name.Contains(a.Version)?"":" "+a.Version)}{(ask?" with its own window":"")}",a.Publisher==""?"":"Publisher "+a.Publisher);
            DiagResult r;
            try{r=await DiagWire.Query(s,new(ask?"uninstall-ask":"uninstall",Program:a),t);}
            catch(Exception){entry.Done("The session ended before the answer",true);throw;}
            if(!r.Ok)entry.Done(r.Message,true);
            else if(IsDisposed)entry.Done(Unfinished);
            else uninstalling=entry;
            if(IsDisposed)return r;
            if(r.Removal is {} now){Track(now);if(now.Waiting)Say(now.Note,false);}
            else if(!r.Ok)Say(r.Message,true);
            return r;
        });
    }
    string Unfinished=>"Not finished when the session ended. The result is in the session history of "+pc+".";
    void Track(Removing now)
    {
        bool ended=removing&&now.Done;
        removing=!now.Done;
        info.Text=notice=now.Note;
        if(now.Done&&uninstalling!=null){uninstalling.Done(now.Note,!now.Ok);uninstalling=null;}
        // Begun in an earlier session.
        else if(ended)ActivityLog.Add(ActivityLog.Install,pc,"Uninstall "+now.Program,now.Note,!now.Ok);
        if(!ended)return;
        stale=true;
        if(!now.Ok)Say(now.Note,true);
    }
    // In front of the user, but not in the way of the connection that is being used.
    void Say(string what,bool problem,string? title=null)
    {
        if(Opacity==0)return; // The self-test
        BeginInvoke(()=>{if(!IsDisposed)LanternBox.Show(this,what,title??(problem?"Not uninstalled":"Uninstall program"),MessageBoxButtons.OK,problem?MessageBoxIcon.Warning:MessageBoxIcon.Information);});
    }
    void Progress(long done,long size)
    {
        if(!IsDisposed)info.Text=$"{100*done/Math.Max(1,size)}%   •   {done:N0} / {size:N0} bytes   •   End session to cancel";
    }
    void Download()
    {
        if(busy)return;
        if(Selected is not SharedItem {Folder:false} f){info.Text="Select a file to download.";return;}
        if(f.Name.IndexOfAny(Path.GetInvalidFileNameChars())>=0){info.Text="Unsupported name.";return;}
        StopFollow();
        using var dialog=new SaveFileDialog{Title="Save to a new name on local NTFS",FileName=f.Name,RestoreDirectory=true,AddExtension=false};
        if(dialog.ShowDialog(this)!=DialogResult.OK||IsDisposed)return;
        string target=dialog.FileName;
        if(File.Exists(target)){info.Text="Choose an unused destination.";return;}
        Change(ActivityLog.Files,"Download "+f.Name,$"From {place} to {target}",(s,t)=>DiagWire.Download(s,f,stamp,target,t,n=>Progress(n,f.Size),true),transfer:true);
    }
    void Upload()
    {
        StopFollow();
        if(busy)return;
        using var dialog=new OpenFileDialog{Title="Offer a file to Workstation",RestoreDirectory=true};
        if(dialog.ShowDialog(this)!=DialogResult.OK||IsDisposed)return;
        string file=dialog.FileName;
        Change(ActivityLog.Files,"Upload "+Path.GetFileName(file),$"From {file} to {(place==""?"the place chosen there":place)}",async(s,t)=>{
            bool sent=false;
            try{
                await using var source=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,65536,true);
                var offer=await DiagWire.Describe(source,t,true);
                sent=true;
                info.Text="Sending to this folder…";
                return await DiagWire.Upload(s,source,offer,t,n=>Progress(n,offer.Length));
            }catch(Exception)when(!sent){return new("Choose a readable file.",false);}
        },transfer:true);
    }
    internal static void CheckUi()
    {
        using var c=new CancellationTokenSource();
        using var form=new DiagnosticWindow("Sample workstation",c){Opacity=0,ShowInTaskbar=false};
        form.Show();
        form.nav.Enabled=form.tools.Enabled=true;
        form.Switch("files");
        form.Display(new("3 visible items",Files:[new(0,"Logs",true,0,DateTime.UtcNow),new(1,"service.log",false,830,DateTime.UtcNow),new(2,"settings.json",false,254,DateTime.UtcNow)],Folder:"Support",Stamp:1));
        form.Display(new("Log preview",Text:"Service started.\r\nReady."));
        Application.DoEvents();
        using var image=new Bitmap(form.Width,form.Height);
        form.DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));
        image.Save("diagnostics.local.png");
        form.filter.Text="service";
        if(form.table.Items.Count!=1||form.panes.Panel2Collapsed||!form.upload.Visible)throw new InvalidOperationException();
        form.Switch("processes");
        form.filter.Clear();
        form.Display(new(Processes:[new("Sample",10,123,20000,1,true,4.5),new("Test",5,234,100000,1,false,1.2)]));
        form.sort=2;form.reverse=true;form.Render();
        if(form.table.Items[0].Text!="Sample")throw new InvalidOperationException("CPU sort");
        if(form.upload.Visible||!form.close.Visible||!form.panes.Panel2Collapsed)throw new InvalidOperationException();
        CheckPrograms();
        CheckServices();
        Lantern.StartProgram.Check();
    }
    static void CheckServices()
    {
        using var c=new CancellationTokenSource();
        using var form=new DiagnosticWindow("PC-7",c){Opacity=0,ShowInTaskbar=false};
        form.Show();
        form.nav.Enabled=form.tools.Enabled=true;
        form.Switch("services");
        ServiceRow web=new("web","Example web server",ServiceRow.Running,"Automatic",true,[new("shop","Example shop")]),dhcp=new("Dhcp","DHCP Client",ServiceRow.Running,"Automatic",true,null,ServiceRow.Network),
            off=new("spare","Spare parts","Stopped","Manual",false),self=new("LanternAgent","Lantern remote access",ServiceRow.Running,"Automatic",true,null,ServiceRow.Lantern);
        form.Display(new("3 of 4 services run",Services:[dhcp,web,self,off]));
        form.table.Items[1].Selected=true;
        void Is(bool ok,string what){if(!ok)throw new InvalidOperationException("Services: "+what);}
        Is(form.start.Visible&&form.stop.Visible&&!form.launch.Visible&&!form.remove.Visible&&form.table.Items.Count==4,"list");
        using(var image=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));image.Save("services.local.png");}
        form.Display(new("",Services:[off,web with{State="Stopped"},dhcp,self]));
        Is(form.Selected is ServiceRow {Name:"web",State:"Stopped"},"keeps the marked one");
        string ask=Question(web,"PC-7",true);
        Is(ask.Contains("PC-7")&&ask.Contains("Example shop")&&!ask.Contains("WARNING")&&Question(dhcp,"PC-7",false).Contains("WARNING"),"question");
        form.Display(new("Unknown operation.",false));
        Is(form.info.Text.StartsWith("Update Lantern on PC-7"),"older version");
        form.Switch("processes");
        Is(form.launch.Visible&&!form.stop.Visible,"buttons");
    }
    static void CheckPrograms()
    {
        using var c=new CancellationTokenSource();
        using var form=new DiagnosticWindow("Sample workstation",c){Opacity=0,ShowInTaskbar=false};
        form.Show();
        form.nav.Enabled=form.tools.Enabled=true;
        form.Switch("apps");
        Entry one=new("Example Studio","1.7","Studio","Machine","m64|a","quiet"),two=new("Old tool","","","User Sample","u|b","ask");
        DiagResult List(params Entry[] apps)=>new(Inventory:new("PC","","","","",DateTimeOffset.Now,apps,[]));
        form.Display(List(one,two));
        form.table.Items[0].Selected=true;
        string log=Directory.CreateTempSubdirectory("LanternActivity").FullName;
        ActivityLog.Open(log);
        form.uninstalling=ActivityLog.Begin(ActivityLog.Install,form.pc,"Uninstall Example Studio 1.7");
        form.Track(new(one.Name,"Uninstalling Example Studio…"));
        form.Display(List(one with{Version="1.8"},two));
        if(!form.remove.Visible||!form.removing||form.info.Text!=form.notice||(form.Selected as Entry)?.Version!="1.8")throw new InvalidOperationException("Uninstall progress");
        using(var image=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));image.Save("programs.local.png");}
        form.Track(new(one.Name,"Example Studio was uninstalled.",true));
        if(form.removing||!form.stale)throw new InvalidOperationException("Uninstall result");
        form.Track(new(two.Name,"Uninstalling Old tool…"));
        form.Track(new(two.Name,"Old tool is still installed.",true,false));
        if(ActivityLog.Read() is not [{Result:"Example Studio was uninstalled.",Problem:false},{What:"Uninstall Old tool",Problem:true}])throw new InvalidOperationException("Uninstall in the activity log");
        ActivityLog.Shut();Directory.Delete(log,true);
        form.notice="Example Studio was uninstalled.";
        form.Display(List(two));
        if(form.stale||form.table.Items.Count!=1||form.info.Text!="Example Studio was uninstalled.")throw new InvalidOperationException("Uninstall refresh");
        if(!Question(one,"PC-7",false).Contains("PC-7")||!Question(two,"PC-7",true).Contains("Remote control"))throw new InvalidOperationException("Uninstall question");
    }
    protected override void Dispose(bool disposing)
    {
        // An uninstall goes on without this session.
        if(disposing){uninstalling?.Done(Unfinished);timer.Dispose();presence.Dispose();menu.Dispose();picture.Image?.Dispose();}
        base.Dispose(disposing);
    }
}
