using static Lantern.FleetWindow;

namespace Lantern;

internal sealed record StageTarget(KnownPeer Peer,string State);
internal sealed record StageResult(bool Ok,string Text);

// Copies one installer to the chosen PCs, one after another. Nothing is installed from here.
// The copies go on when the window is minimized or closed.
internal sealed class StageWindow : SupportForm
{
    internal delegate Task<StageResult> Copy(KnownPeer peer,FileStream source,Parcel parcel,Action<string> say,CancellationToken ct);
    readonly StageTarget[] targets;
    readonly Func<Form,Task<bool>> allowed;
    readonly Copy copy;
    readonly DataGridView table=new();
    readonly Label file,summary;
    readonly Button browse,stage,close,halt;
    readonly Action<string,bool> ended;
    CancellationTokenSource stop=new();
    FileStream? source;
    Parcel? parcel;
    bool busy;
    internal StageWindow(StageTarget[] pcs,KnownPeer? first,Func<Form,Task<bool>> ready,Copy send,Action<string,bool>? finished=null):base("Stage for Remote Deploy",520)
    {
        targets=pcs;allowed=ready;copy=send;ended=finished??((_,_)=>{});
        Head(Shelf.Stage,"Stage for Remote Deploy","Copies an installer to each PC you choose. Nothing runs yet. When it is there, open Remote control on that PC and choose Run installer at the top.");
        browse=Action("Choose installer…",24,Y,160,(_,_)=>Choose(),false,Shelf.Folder);
        file=Place(new Label{Text="No installer chosen",UseMnemonic=false,AutoEllipsis=true,ForeColor=Shelf.Muted,TextAlign=ContentAlignment.MiddleLeft},196,Y,340,36);
        Y+=36+12;
        Style(table);
        table.AccessibleName="PCs to stage to";
        foreach(var t in targets)table.Rows.Add(t.Peer==first,t.Peer.Title(),t.State);
        table.CurrentCellDirtyStateChanged+=(_,_)=>{if(table.IsCurrentCellDirty)table.CommitEdit(DataGridViewDataErrorContexts.Commit);};
        table.CellValueChanged+=(_,e)=>{if(e.ColumnIndex==0)Refresh_();};
        Block(table,Math.Clamp(34+36*targets.Length,142,250),10);
        summary=Say("",2,8);
        stage=Make("Stage",(_,_)=>Begin(),true);stage.Width=150;
        close=Make("Close",(_,_)=>Close());
        Foot(close,stage);
        halt=Shelf.Danger(Aside("Stop",(_,_)=>{stop.Cancel();halt!.Enabled=false;summary.Text="Stopping…";}));
        halt.Visible=false;
        FormClosing+=(_,e)=>{if(busy&&e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();}};
        Shown+=(_,_)=>table.ClearSelection();
        Refresh_();
    }
    // The list of PCs, also used by the update window.
    internal static void Style(DataGridView table)
    {
        Shelf.Table(table);
        table.MultiSelect=false;
        table.Columns.Add(new DataGridViewCheckBoxColumn{HeaderText="",Width=table.LogicalToDeviceUnits(40),SortMode=DataGridViewColumnSortMode.NotSortable});
        table.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="PC",FillWeight=38,ReadOnly=true,AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill,SortMode=DataGridViewColumnSortMode.NotSortable});
        table.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="Status",FillWeight=62,ReadOnly=true,AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill,SortMode=DataGridViewColumnSortMode.NotSortable});
    }
    int[] Chosen=>[..Enumerable.Range(0,targets.Length).Where(i=>table[0,i].Value is true)];
    void Refresh_()
    {
        int n=Chosen.Length;
        stage.Enabled=!busy&&parcel!=null&&n>0;
        stage.Text=n==0?"Stage":$"Stage on {n} PC{(n==1?"":"s")}";
    }
    void Busy(bool on)
    {
        busy=on;browse.Enabled=table.Enabled=!on;
        halt.Visible=halt.Enabled=on;
        close.Text=on?"Hide":"Close";
        if(on&&stop.IsCancellationRequested)stop=new();
        if(!on){Sending=false;Text="Lantern  •  Stage for Remote Deploy";}
        Refresh_();
    }
    internal bool Sending{get;private set;}
    internal bool Working=>busy;
    internal void Bring(KnownPeer? first)
    {
        Opacity=1;
        Show();
        if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
        Activate();
        if(busy||first==null)return;
        for(int i=0;i<targets.Length;i++)if(targets[i].Peer.Pin==first.Pin)table[0,i].Value=true;
    }
    async void Choose()
    {
        using var pick=new OpenFileDialog{Title="Choose an installer to stage",Filter="Installers|*.exe;*.msi;*.msix;*.msixbundle"};
        if(pick.ShowDialog(this)!=DialogResult.OK)return;
        await Load_(pick.FileName);
    }
    async Task Load_(string path)
    {
        Busy(true);
        source?.Dispose();source=null;parcel=null;
        file.Text="Reading the installer…";
        try
        {
            if(!Staging.Allowed(path))throw new InvalidDataException("Choose an EXE, MSI or MSIX file.");
            // Stays open, so the file cannot change between the fingerprint and the last copy.
            source=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,131072,FileOptions.Asynchronous|FileOptions.SequentialScan);
            if(source.Length==0)throw new InvalidDataException("This file is empty.");
            parcel=await DiagWire.Describe(source,stop.Token,true);
            file.Text=$"{parcel.Name}  •  {Amount(parcel.Length)}";
        }
        catch(Exception ex)when(ex is InvalidDataException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            source?.Dispose();source=null;
            file.Text=ex is InvalidDataException?ex.Message:"Lantern could not read that file.";
        }
        finally{Busy(false);}
    }
    internal static string Amount(long bytes)=>bytes<1048576?$"{Math.Max(1,bytes/1024)} KB":$"{bytes/1048576d:N1} MB";
    async void Begin()
    {
        if(busy||source==null||parcel==null)return;
        var chosen=Chosen;
        Busy(true);
        int done=0;
        try
        {
            if(!await allowed(this)){summary.Text="Nothing was sent.";return;}
            foreach(int i in chosen){table[2,i].Value="Waiting…";table[2,i].Style.ForeColor=Color.Empty;}
            Sending=true;
            int over=0;
            foreach(int i in chosen)
            {
                if(stop.IsCancellationRequested){table[2,i].Value="Not started";continue;}
                Text=$"Lantern  •  {over++} of {chosen.Length} staged";
                summary.Text=$"Staging on {targets[i].Peer.Title()}. You can minimize or close this window, and the copies go on.";
                source.Position=0;
                var result=await copy(targets[i].Peer,source,parcel,text=>{if(!IsDisposed)table[2,i].Value=text;},stop.Token);
                if(IsDisposed)return;
                table[2,i].Value=result.Text;
                table[2,i].Style.ForeColor=result.Ok?Color.FromArgb(106,220,181):Color.FromArgb(255,197,102);
                table[2,i].ToolTipText=result.Text;
                // Done ones are unticked, so Stage again only retries the rest.
                if(result.Ok){done++;table[0,i].Value=false;}
            }
            summary.Text=done==chosen.Length?$"Staged on {done} PC{(done==1?"":"s")}. Open Remote control there and choose Run installer.":
                $"Staged on {done} of {chosen.Length} PCs. The others are still ticked, so you can try again.";
            Busy(false);
            ended(summary.Text,done<chosen.Length);
        }
        catch(OperationCanceledException){}
        finally{if(!IsDisposed&&busy)Busy(false);}
    }
    // The Controller's side of one staging session.
    internal static async Task<StageResult> Send(Stream stream,FileStream source,Parcel parcel,Action<string> say,CancellationToken ct)
    {
        var answer=await DiagWire.Query(stream,new("offer",File:parcel),ct);
        if(!answer.Ok)return new(false,answer.Message);
        if(answer.Stamp!=Staging.Present)
        {
            long shown=-1;
            await DiagWire.Copy(source,stream,parcel.Length,ct,sent=>{
                long percent=sent*100/parcel.Length;
                if(percent!=shown){shown=percent;say(percent==100?"Checking…":$"Copying {percent}%");}
            });
            answer=await DiagWire.Read<DiagResult>(stream,ct);
            if(!answer.Ok)return new(false,answer.Message);
        }
        await DiagWire.Write(stream,new DiagRequest("end"),ct);
        return new(true,answer.Stamp==Staging.Present?"Already staged":"Staged");
    }
    protected override void Dispose(bool disposing){if(disposing){source?.Dispose();stop.Dispose();}base.Dispose(disposing);}
    internal static void CheckUi()
    {
        KnownPeer Pc(char id,string name)=>new(new string(id,64),"192.168.1.20",name);
        var asked=new List<string>();
        using var form=new StageWindow([new(Pc('A',"LAPTOP"),"Online"),new(Pc('B',"WORKSHOP"),"Online"),new(Pc('C',"STUDIO"),"No answer  •  may be off")],Pc('A',"LAPTOP"),
            _=>Task.FromResult(true),(peer,_,_,_,_)=>{asked.Add(peer.Name);return Task.FromResult(new StageResult(peer.Name!="STUDIO",peer.Name=="STUDIO"?"STUDIO did not answer.":"Staged"));})
            {Opacity=0,ShowInTaskbar=false};
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Staging window: "+what);}
        form.Show();
        Require(!form.stage.Enabled,"needs an installer");
        string path=Path.Combine(Directory.CreateTempSubdirectory("LanternStage").FullName,"Example-Setup-1.0-x64.exe");
        try
        {
            File.WriteAllBytes(path,Parcel.Fixture());
            var loading=form.Load_(path);
            while(!loading.IsCompleted)Application.DoEvents();
            Require(form.stage.Enabled&&form.Chosen.Length==1,"starts with the PC it was opened from");
            form.table[0,1].Value=true;form.table[0,2].Value=true;
            form.stage.PerformClick();
            for(int i=0;i<200&&form.busy;i++){Application.DoEvents();Thread.Sleep(5);}
            Require(asked.SequenceEqual(["LAPTOP","WORKSHOP","STUDIO"])&&form.Chosen is [2]&&form.summary.Text.StartsWith("Staged on 2 of 3"),"only the failed PC stays ticked");
            using var shot=new Bitmap(form.Width,form.Height);
            form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
            shot.Save("stage.local.png");
        }
        finally{form.source?.Dispose();Directory.Delete(Path.GetDirectoryName(path)!,true);}
    }
}

// The "Run installer" button on the bar of both remote windows.
internal sealed class StagedMenu : IDisposable
{
    readonly Button button;
    readonly string pc;
    readonly Action<StageAsk> ask;
    readonly Action<string> say;
    readonly ContextMenuStrip menu=Shelf.Dress(new ContextMenuStrip{ShowItemToolTips=false});
    StagedItem[] items=[];
    bool connected,able;
    internal StagedMenu(Button target,string name,Action<StageAsk> send,Action<string> note,Action? closed=null)
    {
        button=target;pc=name;ask=send;say=note;
        button.Text="Run installer";button.Enabled=false;
        button.Click+=(_,_)=>Open();
        menu.Closed+=(_,_)=>closed?.Invoke();
    }
    // An older Workstation does not know staging. It would end the session if asked.
    internal void Connected(bool supported)
    {
        connected=true;able=supported;button.Enabled=true;
        if(able)ask(new(Staging.List));
    }
    internal void Receive(StageReply? reply)
    {
        if(reply==null)throw new InvalidDataException();
        if(reply.Items is {} list)
        {
            if(list.Length>Staging.MaxItems||list.Any(x=>x is not {Name.Length:>0 and <=180,Id.Length:64}))throw new InvalidDataException();
            items=list;
            button.Text=items.Length==0?"Run installer":$"Run installer ({items.Length})";
        }
        if(reply.Note is {Length:>0 and <=600} note)
        {
            say(note);
            // The answer to Run comes in two steps. The second one says whether it opened.
            if(!note.StartsWith("Opening "))Noted(note.Replace("this PC",pc),!note.EndsWith("on this PC.")&&!note.EndsWith("from this PC.")||note.StartsWith("That installer"));
        }
    }
    ActivityRun? entry;
    void Noted(string result,bool problem){entry?.Done(result,problem);entry=null;}
    void Act(string what,string action,StagedItem x)
    {
        Noted("No answer yet",false);
        entry=ActivityLog.Begin(ActivityLog.Install,pc,what+x.Name,"SHA-256 "+x.Id);
        ask(new(action,x.Id));
    }
    internal ToolStripItem[] Build()
    {
        while(menu.Items.Count>0)menu.Items[0].Dispose();
        void Line(string text)=>menu.Items.Add(text).Enabled=false;
        if(!able)Line($"Update Lantern Workstation on {pc} to run staged installers");
        else if(items.Length==0)Line("Nothing is staged here. Use Stage for Remote Deploy in Lantern first.");
        else
        {
            string Label(StagedItem x)=>$"{x.Name}  •  {StageWindow.Amount(x.Size)}".Replace("&","&&");
            foreach(var x in items)menu.Items.Add("Run  "+Label(x)).Click+=(_,_)=>Act("Run staged installer ",Staging.Open,x);
            menu.Items.Add(new ToolStripSeparator());
            foreach(var x in items)menu.Items.Add("Remove from this PC:  "+Label(x)).Click+=(_,_)=>Act("Remove staged installer ",Staging.Remove,x);
        }
        return [..menu.Items.Cast<ToolStripItem>()];
    }
    void Open(){if(!connected)return;Build();menu.Show(button,new Point(0,button.Height));}
    public void Dispose(){Noted("The session ended before the answer",false);menu.Dispose();}
    internal bool Showing=>menu.Visible;
    internal Rectangle Area=>menu.Bounds;
    internal void Close()=>menu.Close();
    internal static void CheckUi()
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Run installer: "+what);}
        var asked=new List<StageAsk>();
        string said="";
        using var button=new Button();
        using var installers=new StagedMenu(button,"LAPTOP",asked.Add,text=>said=text);
        Require(!button.Enabled,"waits for the PC");
        installers.Connected(false);
        Require(asked.Count==0&&installers.Build() is [{Enabled:false}] old&&old[0].Text!.StartsWith("Update Lantern"),"never asks an older Workstation");
        installers.Connected(true);
        Require(asked.Single().Action==Staging.List&&installers.Build() is [{Enabled:false}],"asks for the list");
        installers.Receive(new("",[new(new string('A',64),"R&D-Setup.exe",2097152,DateTime.UtcNow),new(new string('B',64),"Tool.msi",4096,DateTime.UtcNow)]));
        var items=installers.Build();
        Require(button.Text=="Run installer (2)"&&items.Length==5&&items[0].Text!.Contains("R&&D-Setup.exe"),"lists each installer");
        items[1].PerformClick();items[3].PerformClick();
        Require(asked[1]==new StageAsk(Staging.Open,new string('B',64))&&asked[2]==new StageAsk(Staging.Remove,new string('A',64)),"acts on the chosen installer");
        installers.Receive(new("Opened."));
        Require(said=="Opened."&&button.Text=="Run installer (2)","shows the answer");
        try{installers.Receive(new(Items:[new("short","x.exe",1,DateTime.UtcNow)]));throw new InvalidOperationException("Run installer: bad list");}
        catch(InvalidDataException){}
    }
}

sealed partial class Dashboard
{
    StageWindow? staging;
    void OpenStage(KnownPeer? first)
    {
        if(covered)return;
        if(staging is {IsDisposed:false}){staging.Bring(first);return;}
        var pcs=machines.Where(m=>m.Peer!=null).Select(m=>new StageTarget(m.Peer!,Describe(m,HealthOf(m)))).ToArray();
        if(pcs.Length==0){status.Text="Add a Windows PC first.";return;}
        StageWindow? window=null;
        window=staging=new(pcs,first,ConnectionAllowed,async(peer,source,parcel,say,ct)=>{
            var entry=ActivityLog.Begin(ActivityLog.Install,peer.Title(),"Stage "+parcel.Name,$"{source.Name}, {StageWindow.Amount(parcel.Length)}, SHA-256 {parcel.Digest}");
            var result=await StageOn(peer,source,parcel,say,ct);
            entry.Done(result.Text,!result.Ok);
            return result;
        },(text,problem)=>{
            Finished(window!,"Stage for Remote Deploy",text,problem);
            if(!problem&&!window!.Visible)window.Close();
        });
        window.FormClosed+=(_,_)=>{staging=null;window.Dispose();};
        Open(window);
    }
    async Task<bool> ConnectionAllowed(Form form)=>OwnerReady(form)&&await LanAllowed(form);
    static async Task<bool> LanAllowed(Form form)=>sample!=null||PrivateLan.Configured()||await PrivateLan.Ask(form,true);
    async Task<StageResult> StageOn(KnownPeer peer,FileStream source,Parcel parcel,Action<string> say,CancellationToken ct)
    {
        const string locked="Lantern was locked before the copy was complete.";
        if(IsDisposed||covered)return new(false,locked);
        using var c=CancellationTokenSource.CreateLinkedTokenSource(ct,closing.Token,lockStop.Token);
        bool mine=false;
        void Tell(string text){say(text);if(mine)Work(peer,"Staging  •  "+text);}
        var result=new StageResult(false,"The PC did not confirm the copy.");
        try
        {
            await Take(peer,"Staging",say,c.Token);
            mine=true;
            Tell("Connecting…");
            await Visit(peer,Sessions.Stage,c.Token,async(stream,token)=>result=await StageWindow.Send(stream,source,parcel,Tell,token));
            return result;
        }
        // The copy is safe even when the goodbye was lost.
        catch(Exception)when(result.Ok){return result;}
        catch(Exception ex)when(ex is not OutOfMemoryException)
        {
            return new(false,ct.IsCancellationRequested?"Stopped":ex is OwnerLockedException||covered||!OwnerLock.Unlocked?locked:
                ex is VisitFailed or InvalidDataException?ex.Message:"The connection was lost. Try again.");
        }
        finally{if(mine)Work(peer,null);}
    }
}
