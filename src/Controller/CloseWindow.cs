namespace Lantern;

// Sets the password that people need to close the Lantern icon on the other PCs.
internal sealed class CloseWindow : SupportForm
{
    readonly UpdateTarget[] targets;
    readonly Func<Form,Task<bool>> allowed;
    readonly Func<string?,Task<string?>> save;
    readonly Func<KnownPeer,CancellationToken,Task<UpdateResult>> send;
    readonly TextBox first,second;
    readonly DataGridView table=new();
    readonly Label summary;
    readonly Button set,remove,close;
    readonly CancellationTokenSource stop=new();
    bool busy;
    // Save returns what went wrong, or null.
    internal CloseWindow(UpdateTarget[] pcs,bool? needed,Func<Form,Task<bool>> ready,Func<string?,Task<string?>> keep,Func<KnownPeer,CancellationToken,Task<UpdateResult>> tell):base("Close password",520)
    {
        targets=pcs;allowed=ready;save=keep;send=tell;
        StartPosition=FormStartPosition.CenterParent;MinimizeBox=false;
        Head(Shelf.Lock,"Password for closing Lantern","People at your other PCs then need this password to close the Lantern icon there. You can reach a PC either way. The password itself is never saved or sent.");
        first=Input(needed==true?"New password":"Password",true,0,250);second=Input("Type it again",true,262,250);
        first.MaxLength=second.MaxLength=CloseRule.MaximumLength;
        StageWindow.Style(table);
        table.Columns[0].Visible=false;
        table.AccessibleName="PCs that get the password";
        foreach(var t in targets)table.Rows.Add(true,t.Peer.Title(),t.State);
        Block(table,Math.Clamp(34+36*targets.Length,106,214),10);
        summary=Say(needed switch{true=>"A password is set.",false=>"No password is needed right now.",_=>"The pairing profile is busy right now."},2,8);
        set=Make("Set password",(_,_)=>Begin(true),true);
        remove=Make("Remove password",(_,_)=>Begin(false));
        remove.Enabled=needed!=false;
        close=Make("Close",(_,_)=>Close());
        Foot(close,remove,set);
        FormClosing+=(_,e)=>{if(busy){e.Cancel=true;stop.Cancel();summary.Text="Stopping…";}};
        Shown+=(_,_)=>{table.ClearSelection();first.Focus();};
        AcceptButton=set;
    }
    void Busy(bool on)
    {
        busy=on;
        set.Enabled=remove.Enabled=first.Enabled=second.Enabled=!on;
        close.Text=on?"Stop":"Close";
        if(!on&&stop.IsCancellationRequested&&!IsDisposed)Close();
    }
    async void Begin(bool setting)
    {
        if(busy)return;
        if(setting&&first.Text!=second.Text){summary.Text="The passwords do not match.";return;}
        if(setting&&first.TextLength<CloseRule.MinimumLength){summary.Text=$"Use at least {CloseRule.MinimumLength} characters.";return;}
        Busy(true);
        bool saved=false;
        try
        {
            if(!await allowed(this)){summary.Text="Nothing was changed.";return;}
            summary.Text="Saving…";
            if(await save(setting?first.Text:null) is {} problem){summary.Text=problem;return;}
            saved=true;
            first.Clear();second.Clear();
            int done=0;
            for(int i=0;i<targets.Length;i++)
            {
                if(stop.IsCancellationRequested){table[2,i].Value="Gets it the next time you connect";continue;}
                summary.Text=$"Telling {targets[i].Peer.Title()}…";
                table[2,i].Value="Connecting…";
                var result=await send(targets[i].Peer,stop.Token);
                table[2,i].Value=table[2,i].ToolTipText=result.Text;
                table[2,i].Style.ForeColor=result.Ok?Color.FromArgb(106,220,181):Color.FromArgb(255,197,102);
                if(result.Ok)done++;
            }
            summary.Text=(setting?"The password is set.":"The password is removed.")+(done==targets.Length?"":$" {done} of {targets.Length} PCs have the change. The others get it the next time you connect to them.");
        }
        finally
        {
            if(!IsDisposed){Busy(false);if(saved&&!IsDisposed)remove.Enabled=setting;}
        }
    }
    protected override void Dispose(bool disposing){if(disposing)stop.Dispose();base.Dispose(disposing);}
    internal static void CheckUi()
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Close password: "+what);}
        UpdateTarget[] pcs=[new(new(new('A',64),"192.168.1.20","LAPTOP"),"Online",""),new(new(new('B',64),"192.168.1.21","STUDIO"),"No answer  •  may be off","")];
        var kept=new List<string?>();
        int told=0;
        using var form=new CloseWindow(pcs,false,_=>Task.FromResult(true),password=>{kept.Add(password);return Task.FromResult<string?>(null);},
            (peer,_)=>{told++;return Task.FromResult(peer.Name=="LAPTOP"?new UpdateResult(true,"Done"):new(false,"Gets it the next time you connect"));}){Opacity=0,ShowInTaskbar=false};
        form.Show();
        Require(!form.remove.Enabled&&form.first.UseSystemPasswordChar&&form.second.UseSystemPasswordChar,"starts without one");
        form.first.Text="long enough";form.second.Text="long enougH";form.set.PerformClick();
        Require(kept.Count==0&&form.summary.Text.Contains("do not match"),"both entries must match");
        form.first.Text=form.second.Text="short";form.set.PerformClick();
        Require(kept.Count==0,"length");
        form.first.Text=form.second.Text="long enough";form.set.PerformClick();
        Require(kept.SequenceEqual(["long enough"])&&told==2&&form.first.Text==""&&form.second.Text==""&&form.remove.Enabled&&form.summary.Text.Contains("1 of 2"),"tells every PC and forgets the password");
        using(var shot=new Bitmap(form.Width,form.Height))
        {
            form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
            shot.Save("close-password.local.png");
        }
        form.remove.PerformClick();
        Require(kept.Count==2&&kept[1]==null&&!form.remove.Enabled,"removes it");
    }
}

sealed partial class Dashboard
{
    void OpenClosing()
    {
        if(Busy())return;
        var pcs=machines.Where(m=>m.Peer!=null).Select(m=>new UpdateTarget(m.Peer!,Describe(m,HealthOf(m)),"")).ToArray();
        if(pcs.Length==0){status.Text="Add a Windows PC first.";return;}
        bool? needed=null;
        try{using var link=new PairLink(Profiles);needed=link.Closing is {Needed:true};}catch(Exception ex)when(ex is not OutOfMemoryException){}
        using var form=new CloseWindow(pcs,needed,ConnectionAllowed,KeepClosing,TellClosing);
        form.ShowDialog(this);
    }
    static async Task<string?> KeepClosing(string? password)
    {
        try{await Task.Run(()=>{using var link=new PairLink(Profiles);link.SetClosing(password);});Note(Environment.MachineName,"Close password "+(password==null?"removed":"set"));return null;}
        catch(InvalidDataException ex){return ex.Message;}
        catch(Exception ex)when(ex is not OutOfMemoryException){return "The pairing profile is busy. Close other pairing windows and try again.";}
    }
    async Task<UpdateResult> TellClosing(KnownPeer peer,CancellationToken ct)
    {
        const string later="Gets it the next time you connect";
        if(testing!=null||working.ContainsKey(peer.Pin)||IsDisposed)return new(false,later);
        using var c=CancellationTokenSource.CreateLinkedTokenSource(ct,closing.Token);
        testing=c;testingPin=peer.Pin;connecting="Changing a setting";InvalidatePeer(peer);
        try
        {
            // The first message of every session carries it, so there is nothing more to say.
            await Visit(peer,Sessions.Settings,c.Token,(_,_)=>Task.CompletedTask);
            return new(true,"Done");
        }
        catch(InvalidDataException ex)when(ex.Message=="Update Lantern on both PCs."){return new(false,"Update Lantern on that PC first");}
        catch(Exception ex)when(ex is not OutOfMemoryException){return new(false,later);}
        finally
        {
            testing=null;testingPin=null;connecting="";
            if(!IsDisposed)InvalidatePeer(peer);
        }
    }
}
