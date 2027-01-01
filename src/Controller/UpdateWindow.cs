using System.Text.Json;

namespace Lantern;

// The Workstation version that came with this Controller, in the update folder beside the program.
internal static class UpdateBundle
{
    static string Folder=>Path.Combine(AppContext.BaseDirectory,"update");
    internal static Release? Find(string? folder=null,string? key=null)
    {
        folder??=Folder;
        try
        {
            string file=Path.Combine(folder,"release.json");
            return File.Exists(file)&&JsonSerializer.Deserialize<Release>(File.ReadAllText(file)) is {} r&&r.Genuine(key??ReleaseKey.Public)&&File.Exists(Path.Combine(folder,r.FileName))?r:null;
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException){return null;}
    }
    internal static bool Whole()
    {
        if(Find() is not {} release)return false;
        using var file=Open(release);
        return file.Length==release.Length&&Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file))==release.Digest;
    }
    internal static string? Stand; // Only a test sends something else.
    internal static FileStream Open(Release release)=>new(Stand??Path.Combine(Folder,release.FileName),FileMode.Open,FileAccess.Read,FileShare.Read,131072,FileOptions.Asynchronous|FileOptions.SequentialScan);
}

internal sealed record UpdateTarget(KnownPeer Peer,string State,string Version);
// Stop means that the version itself failed on a PC, so no other PC should get it.
internal sealed record UpdateResult(bool Ok,string Text,bool Stop=false);

// One click updates the ticked PCs, two at a time, so that one slow PC does not hold up the others.
// The updates go on when the window is minimized or closed.
internal sealed class UpdateWindow : SupportForm
{
    internal delegate Task<UpdateResult> Update_(KnownPeer peer,Action<string> say,CancellationToken ct);
    readonly UpdateTarget[] targets;
    readonly Func<Form,Task<bool>> allowed;
    readonly Update_ update;
    readonly DataGridView table=new();
    readonly Label summary;
    readonly Button go,close,halt;
    readonly Action<string,bool> ended;
    CancellationTokenSource stop=new();
    bool busy;
    internal UpdateWindow(UpdateTarget[] pcs,KnownPeer? only,string version,string since,Func<Form,Task<bool>> ready,Update_ send,Action<string,bool>? finished=null):base("Update PCs",470)
    {
        targets=pcs;allowed=ready;update=send;ended=finished??((_,_)=>{});
        Head("raise","Update Lantern on your PCs",$"Sends Lantern Workstation {version} to each ticked PC and installs it. Nobody has to approve anything there. If it does not work on a PC, that PC goes back to its current version.");
        StageWindow.Style(table);
        table.AccessibleName="PCs to update";
        foreach(var t in targets)
        {
            bool older=t.Version==""||Updating.Newer(version,t.Version),gains=t.Version==""||Updating.Newer(since,t.Version);
            table.Rows.Add(gains&&(only==null||t.Peer.Pin==only.Pin),t.Peer.Title(),t.Version==version?"Up to date":!older?"Newer than this Controller  •  "+t.Version:
                !gains?"Nothing new for this PC  •  "+t.Version:t.State+(t.Version==""?"":"  •  "+t.Version));
        }
        table.CurrentCellDirtyStateChanged+=(_,_)=>{if(table.IsCurrentCellDirty)table.CommitEdit(DataGridViewDataErrorContexts.Commit);};
        table.CellValueChanged+=(_,e)=>{if(e.ColumnIndex==0)Refresh_();};
        Block(table,Math.Clamp(34+36*targets.Length,142,250),10);
        summary=Say("You can minimize this window and use the PCs that are not being updated. Keep Lantern open until each PC says Updated.",3,6);
        go=Make("Update",(_,_)=>Begin(),true);go.Width=150;
        close=Make("Close",(_,_)=>Close());
        Foot(close,go);
        halt=Shelf.Danger(Aside("Stop",(_,_)=>{stop.Cancel();halt!.Enabled=false;summary.Text="Stopping…";}));
        halt.Visible=false;
        FormClosing+=(_,e)=>{if(busy&&e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();}};
        Shown+=(_,_)=>table.ClearSelection();
        Refresh_();
    }
    int[] Chosen=>[..Enumerable.Range(0,targets.Length).Where(i=>table[0,i].Value is true)];
    void Refresh_()
    {
        int n=Chosen.Length;
        go.Enabled=!busy&&n>0;
        go.Text=n==0?"Update":$"Update {n} PC{(n==1?"":"s")}";
    }
    void Busy(bool on)
    {
        busy=on;table.Enabled=!on;
        halt.Visible=halt.Enabled=on;
        close.Text=on?"Hide":"Close";
        if(on&&stop.IsCancellationRequested)stop=new();
        if(!on){Sending=false;Text="Lantern  •  Update PCs";}
        Refresh_();
    }
    // Some PC is still waiting for the update or receiving it, so closing Lantern would end that.
    internal bool Sending{get;private set;}
    internal bool Working=>busy;
    // Back on the screen, wherever it was.
    internal void Bring(KnownPeer? only)
    {
        Opacity=1;
        Show();
        if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
        Activate();
        if(busy||only==null)return;
        for(int i=0;i<targets.Length;i++)if(targets[i].Peer.Pin==only.Pin)table[0,i].Value=true;
    }
    async void Begin()
    {
        if(busy)return;
        var chosen=Chosen;
        Busy(true);
        int done=0;
        bool halted=false;
        string trouble="";
        try
        {
            if(!await allowed(this)){summary.Text="Nothing was sent.";return;}
            foreach(int i in chosen){table[2,i].Value="Waiting…";table[2,i].Style.ForeColor=Color.Empty;table[2,i].ToolTipText="";}
            var left=new Queue<int>(chosen);
            var now=new HashSet<int>();
            int over=0;
            void Progress()
            {
                Sending=left.Count>0||now.Count>0;
                Text=$"Lantern  •  {over} of {chosen.Length} done";
                if(!stop.IsCancellationRequested&&now.Count>0)summary.Text=$"Updating {string.Join(" and ",now.Select(i=>targets[i].Peer.Title()))}. You can minimize or close this window, and the updates go on.";
            }
            async Task Lane()
            {
                while(left.TryDequeue(out int i))
                {
                    if(halted||stop.IsCancellationRequested){table[2,i].Value="Not started";over++;continue;}
                    now.Add(i);Progress();
                    var result=await update(targets[i].Peer,text=>{if(!IsDisposed)table[2,i].Value=text;},stop.Token);
                    now.Remove(i);over++;
                    if(IsDisposed)return;
                    table[2,i].Value=result.Text;
                    table[2,i].Style.ForeColor=result.Ok?Color.FromArgb(106,220,181):Color.FromArgb(255,197,102);
                    table[2,i].ToolTipText=result.Text;
                    if(result.Ok){done++;table[0,i].Value=false;}
                    if(result.Stop&&!halted){halted=true;trouble=$"Stopped at {targets[i].Peer.Title()}. {result.Text}";}
                    Progress();
                }
            }
            await Task.WhenAll(Lane(),Lane());
            if(IsDisposed)return;
            summary.Text=done==chosen.Length?$"Updated {done} PC{(done==1?"":"s")}.":
                halted?trouble:
                $"Updated {done} of {chosen.Length} PCs. The others are still ticked, so you can try again.";
            Busy(false);
            ended(summary.Text,done<chosen.Length);
        }
        finally{if(!IsDisposed&&busy)Busy(false);}
    }
    // Sends the package. The PC says when the installation begins.
    internal static async Task<(string State,string Note)> Send(Stream stream,FileStream source,Release release,Action<string> say,CancellationToken ct)
    {
        await DiagWire.Write(stream,new UpdateAsk(Updating.Offer,release),ct);
        var answer=await DiagWire.Read<UpdateReply>(stream,ct);
        if(answer.State!=Updating.Send)return (answer.State,answer.Note);
        long shown=-1;
        await DiagWire.Copy(source,stream,release.Length,ct,sent=>{
            long percent=sent*100/release.Length;
            if(percent!=shown){shown=percent;say(percent==100?"Checking…":$"Copying {percent}%");}
        });
        answer=await DiagWire.Read<UpdateReply>(stream,ct);
        return (answer.State,answer.Note);
    }
    internal static async Task<UpdateReply> Ask(Stream stream,CancellationToken ct)
    {
        await DiagWire.Write(stream,new UpdateAsk(Updating.Status),ct);
        return await DiagWire.Read<UpdateReply>(stream,ct);
    }
    // What a PC's answer after the restart means. Null while it is still working on it.
    internal static UpdateResult? Judge(string version,UpdateReply reply,string target)
    {
        if(version==target)return new(true,"Updated to "+target);
        if(reply.State==Updating.Installing)return null;
        if(reply.Last is {} last&&last.To==target)return new(false,$"Still {version}. {last.Note}",true);
        return new(false,$"Still {version}. The update did not run.",true);
    }
    protected override void Dispose(bool disposing){if(disposing)stop.Dispose();base.Dispose(disposing);}
    internal static void CheckUi()
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Update window: "+what);}
        KnownPeer Pc(char id,string name)=>new(new string(id,64),"192.168.1.20",name);
        UpdateTarget[] pcs=[new(Pc('A',"LAPTOP"),"Online","0.30.0"),new(Pc('B',"WORKSHOP"),"Online","0.31.0"),new(Pc('C',"STUDIO"),"No answer  •  may be off",""),new(Pc('D',"KITCHEN"),"Online","0.30.0"),new(Pc('E',"ATTIC"),"Online","0.30.0")];
        var asked=new List<string>();
        using var form=new UpdateWindow(pcs,null,"0.31.0","0.31.0",_=>Task.FromResult(true),(peer,_,_)=>{
            asked.Add(peer.Name);
            return Task.FromResult(peer.Name switch{"LAPTOP"=>new UpdateResult(true,"Updated to 0.31.0"),"STUDIO"=>new(false,"STUDIO did not answer."),_=>new(false,"Still 0.30.0. Windows Installer stopped with error 1603.",true)});
        }){Opacity=0,ShowInTaskbar=false};
        form.Show();
        Require(form.Chosen.SequenceEqual([0,2,3,4])&&form.go.Text=="Update 4 PCs","ticks every PC that is behind");
        form.go.PerformClick();
        for(int i=0;i<200&&form.busy;i++){Application.DoEvents();Thread.Sleep(5);}
        Require(asked.SequenceEqual(["LAPTOP","STUDIO","KITCHEN"]),"goes past a PC that is off and stops after a bad update");
        Require(form.Chosen.SequenceEqual([2,3,4])&&form.summary.Text.StartsWith("Stopped at KITCHEN")&&form.summary.Text.EndsWith("1603."),"keeps the rest ticked");
        using(var shot=new Bitmap(form.Width,form.Height))
        {
            form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
            shot.Save("update.local.png");
        }
        using var one=new UpdateWindow(pcs,pcs[3].Peer,"0.31.0","0.31.0",_=>Task.FromResult(true),(_,_,_)=>Task.FromResult(new UpdateResult(true,""))){Opacity=0,ShowInTaskbar=false};
        one.Show();
        Require(one.Chosen is [3],"starts with the PC it was opened from");
        using var ahead=new UpdateWindow([new(Pc('A',"LAPTOP"),"Online","0.32.0")],null,"0.31.0","0.31.0",_=>Task.FromResult(true),(_,_,_)=>Task.FromResult(new UpdateResult(true,""))){Opacity=0,ShowInTaskbar=false};
        ahead.Show();
        Require(ahead.Chosen.Length==0&&ahead.table[2,0].Value is string text&&text.StartsWith("Newer"),"leaves a newer PC alone");
        // A Controller-only release. The PCs with the last Workstation change have nothing to gain.
        using var same=new UpdateWindow(pcs,null,"0.31.5","0.31.0",_=>Task.FromResult(true),(_,_,_)=>Task.FromResult(new UpdateResult(true,""))){Opacity=0,ShowInTaskbar=false};
        same.Show();
        Require(same.Chosen.SequenceEqual([0,2,3,4])&&same.table[2,1].Value is string nothing&&nothing.StartsWith("Nothing new"),"ticks only PCs that gain something");
        // One slow PC, and the window out of the way.
        var slow=new TaskCompletionSource<UpdateResult>();
        asked.Clear();
        string told="";
        using var wide=new UpdateWindow(pcs,null,"0.31.0","0.31.0",_=>Task.FromResult(true),(peer,say,_)=>{
            asked.Add(peer.Name);say("Copying 5%");
            return peer.Name=="LAPTOP"?slow.Task:Task.FromResult(peer.Name=="STUDIO"?new UpdateResult(false,"STUDIO did not answer."):new(true,"Updated to 0.31.0"));
        },(text,problem)=>told=text+problem){Opacity=0,ShowInTaskbar=false};
        wide.Show();
        wide.go.PerformClick();Application.DoEvents();
        Require(asked.SequenceEqual(["LAPTOP","STUDIO","KITCHEN","ATTIC"])&&wide.busy&&wide.Sending,"a slow PC does not hold up the others");
        wide.close.PerformClick();
        Require(!wide.IsDisposed&&!wide.Visible&&wide.busy,"goes on after it was closed");
        slow.SetResult(new(true,"Updated to 0.31.0"));
        for(int i=0;i<200&&wide.busy;i++){Application.DoEvents();Thread.Sleep(5);}
        Require(!wide.busy&&!wide.Sending&&told.StartsWith("Updated 3 of 4")&&told.EndsWith("True"),"says how it ended");
        Require(wide.Chosen is [2],"keeps the one that failed ticked");
        Require(Judge("0.31.0",new(Updating.Installing),"0.31.0") is {Ok:true}&&Judge("0.30.0",new(Updating.Installing),"0.31.0")==null,"waits for the new version");
        Require(Judge("0.30.0",new(Updating.Known,Last:new("0.30.0","0.31.0",Updating.Kept,"Reason.",DateTime.UtcNow)),"0.31.0") is {Ok:false,Stop:true} undone&&undone.Text.EndsWith("Reason."),"explains an update that was undone");
    }
}

sealed partial class Dashboard
{
    // Which Lantern each PC reported in its last session.
    Dictionary<string,string> versions=[];
    static string VersionsFile=>Path.Combine(DataFolder,"pc-versions.json");
    void SawVersion(KnownPeer peer,string version)
    {
        if(version==""||versions.GetValueOrDefault(peer.Pin)==version)return;
        versions[peer.Pin]=version;
        Keep(VersionsFile,versions);
        InvalidatePeer(peer);
    }
    // Only when the PC gains something. Most releases change the Controller alone.
    bool Behind(KnownPeer peer)=>bundle!=null&&versions.TryGetValue(peer.Pin,out var v)&&Updating.Newer(StationChange.Version,v);
    // Why an update or staging did not work, until its window has been read and closed.
    readonly Dictionary<string,string> failed=[];
    UpdateWindow? updates;
    Release? bundle;
    void InitUpdates()
    {
        versions=ReadJson<Dictionary<string,string>>(VersionsFile)??[];
        bundle=UpdateBundle.Find();
    }
    void OpenUpdate(KnownPeer? only)
    {
        if(covered)return;
        if(updates is {IsDisposed:false}){updates.Bring(only);return;}
        bundle=UpdateBundle.Find();
        if(bundle is not {} release){status.Text="This copy of Lantern Controller did not come with a Workstation update.";return;}
        var pcs=machines.Where(m=>m.Peer!=null).Select(m=>new UpdateTarget(m.Peer!,Describe(m,HealthOf(m)),versions.GetValueOrDefault(m.Peer!.Pin,""))).ToArray();
        if(pcs.Length==0){status.Text="Add a Windows PC first.";return;}
        UpdateWindow? window=null;
        window=updates=new(pcs,only,release.Version,StationChange.Version,ConnectionAllowed,async(peer,say,ct)=>{
            var entry=ActivityLog.Begin(ActivityLog.Install,peer.Title(),"Update Lantern to "+release.Version);
            failed.Remove(peer.Pin);
            var result=await UpdateOn(peer,release,say,ct);
            entry.Done(result.Text,!result.Ok);
            if(!result.Ok)failed[peer.Pin]=result.Text;
            if(!IsDisposed)InvalidatePeer(peer);
            return result;
        },(text,problem)=>{
            Finished(window!,"Update PCs",text,problem);
            MarkUpdates();
            if(!problem&&!window!.Visible)window.Close();
        });
        window.FormClosed+=(_,_)=>{
            updates=null;failed.Clear();window.Dispose();
            if(!IsDisposed)HealthChanged();
        };
        Open(window);
    }
    async Task<UpdateResult> UpdateOn(KnownPeer peer,Release release,Action<string> say,CancellationToken ct)
    {
        const string locked="Lantern was locked, so nothing was installed.";
        if(IsDisposed||covered)return new(false,locked);
        using var copying=CancellationTokenSource.CreateLinkedTokenSource(ct,closing.Token,lockStop.Token);
        using var watching=CancellationTokenSource.CreateLinkedTokenSource(ct,closing.Token);
        bool installing=false,mine=false;
        void Tell(string text){say(text);if(mine)Work(peer,"Updating Lantern  •  "+text,installing);}
        try
        {
            await Take(peer,"Updating Lantern",say,copying.Token);
            mine=true;
            Tell("Connecting…");
            var (state,note)=("","");
            string version="";
            try
            {
                await using var source=UpdateBundle.Open(release);
                await Visit(peer,Sessions.Update,copying.Token,async(stream,token)=>(state,note)=await UpdateWindow.Send(stream,source,release,Tell,token),v=>version=v);
            }
            // The PC may restart Lantern before the goodbye arrives.
            catch(Exception)when(state==Updating.Installing){}
            catch(InvalidDataException ex)when(version==""&&ex.Message=="Update Lantern on both PCs."){return new(false,$"Older than 0.30.0. Install {release.Version} there once by hand.");}
            if(state==Updating.Current)return new(true,"Already up to date");
            if(state!=Updating.Installing)return new(false,note==""?"The PC did not start the update.":note);
            installing=true;
            var spent=TimeSpan.Zero;
            var pause=TimeSpan.FromSeconds(3);
            int skipped=0;
            presence.Installing(peer.Pin);
            // Longer than the PC itself waits before it goes back to the version it had.
            while(spent<TimeSpan.FromMinutes(20))
            {
                Tell(OwnerLock.Unlocked?"Installing…":"Installing, checked again after unlocking");
                await Task.Delay(pause,watching.Token);
                if(!OwnerLock.Unlocked)continue;
                spent+=pause;
                // A call to a PC that is away keeps the others waiting. Its check-in says when it is back.
                if(presence.Look(peer.Pin).State is not (Health.Online or Health.Paused)&&++skipped<20)continue;
                skipped=0;
                UpdateReply? reply=null;
                using var round=CancellationTokenSource.CreateLinkedTokenSource(watching.Token,lockStop.Token);
                try{await Visit(peer,Sessions.Update,round.Token,async(stream,token)=>reply=await UpdateWindow.Ask(stream,token),v=>version=v);}
                catch(Exception ex)when(!watching.IsCancellationRequested&&ex is not OutOfMemoryException){} // Not back yet
                if(reply!=null&&UpdateWindow.Judge(version,reply,release.Version) is {} result)return result;
                presence.Installing(peer.Pin);
            }
            return new(false,"The PC did not come back within 20 minutes. Check it.",true);
        }
        catch(Exception ex)when(ex is not OutOfMemoryException)
        {
            if(installing)return new(false,"Stopped watching. The PC finishes the update by itself.",true);
            return new(false,ct.IsCancellationRequested?"Stopped":ex is OwnerLockedException||covered||!OwnerLock.Unlocked?locked:
                ex is VisitFailed or InvalidDataException?ex.Message:ex is IOException?"The connection was lost. Try again.":"The update could not be sent.");
        }
        finally{if(mine)Work(peer,null);}
    }
}
