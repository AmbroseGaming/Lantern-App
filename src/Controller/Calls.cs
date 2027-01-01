using System.Net;

namespace Lantern;

// Several PCs can be connected at once: a session with a window, and updates or staging behind it.
// They share the pairing profile, because it can be open only once. They call one after another,
// because the check-in port serves one PC until that PC has answered.
sealed partial class Dashboard
{
    PairLink? shared;
    int borrowed;
    sealed class Loan(Dashboard owner,PairLink link) : IDisposable
    {
        bool back;
        internal readonly PairLink Link=link;
        public void Dispose()
        {
            if(back)return;
            back=true;
            if(--owner.borrowed>0)return;
            owner.shared?.Dispose();owner.shared=null;
        }
    }
    Loan Borrow(){var link=shared??=new PairLink(Profiles);borrowed++;return new(this,link);}
    // Another part of Lantern may be reading the profile for a moment.
    async Task<Loan> BorrowSoon(CancellationToken ct)
    {
        for(int i=0;;i++)
            try{return Borrow();}
            catch(IOException)when(i<15){await Task.Delay(150,ct);}
    }
    // While the profile is on loan, the dialog could not open it, and there is nothing to ask either.
    bool OwnerReady(IWin32Window form)
    {
        if(borrowed==0||!OwnerLock.Unlocked)return OwnerDialog.Ensure(form,Profiles);
        OwnerLock.Touch();
        return true;
    }

    readonly SemaphoreSlim calling=new(1);
    sealed class Dialed
    {
        internal bool Reached;
        internal bool? Heard;
        internal string Version="";
    }
    // One session, from the first call to its end. Dialed says how far it came.
    async Task Call(Dialed d,PairLink link,KnownPeer peer,string kind,CancellationToken ct,Func<Stream,CancellationToken,Task> session,Action<IPAddress>? located=null)
    {
        await calling.WaitAsync(ct);
        bool mine=true;
        void Free()
        {
            if(!mine)return;
            mine=false;
            if(!IsDisposed)presence.Start();
            calling.Release();
        }
        using var wait=CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            presence.Stop();
            wait.CancelAfter(AnswerTime);
            await link.Unattended(peer,kind,wait.Token,async(stream,token)=>{
                d.Reached=true;
                wait.CancelAfter(Timeout.InfiniteTimeSpan);
                Free();presence.Met(peer.Pin);
                d.Version=link.About(peer.Pin).Version;
                SawVersion(peer,d.Version);
                await session(stream,token);
            },null,located,ours=>d.Heard=d.Heard==true||ours);
        }
        finally
        {
            Free();
            d.Version=link.About(peer.Pin).Version;
            if(!IsDisposed)SawVersion(peer,d.Version);
        }
    }

    sealed class VisitFailed(string why):Exception(why);
    // One short session without a window. Returns the PC's Lantern version.
    async Task<string> Visit(KnownPeer peer,string kind,CancellationToken ct,Func<Stream,CancellationToken,Task> session,Action<string>? seen=null)
    {
        var d=new Dialed();
        using var loan=await BorrowSoon(ct);
        IntroduceChat(loan.Link);
        try{await Call(d,loan.Link,peer,kind,ct,session);}
        catch(Exception ex)when(!d.Reached&&!ct.IsCancellationRequested&&ex is not (OutOfMemoryException or InvalidDataException or OwnerLockedException))
        {
            throw new VisitFailed(NoAnswer(peer.Title(),d.Heard).Split('\n')[0]);
        }
        finally{seen?.Invoke(d.Version);}
        return d.Version;
    }

    // What Lantern does on a PC without a session window. Only that PC is held back meanwhile.
    // Away means that it installs something and may not answer.
    readonly Dictionary<string,(string Text,bool Away)> working=[];
    // PCs on the left side of a file transfer window.
    readonly HashSet<string> joined=[];
    // Locking ends every copy. An installation that has begun goes on by itself, and Lantern looks again after unlocking.
    CancellationTokenSource lockStop=new();
    void Work(KnownPeer peer,string? text,bool away=false)
    {
        if(text==null)working.Remove(peer.Pin);else working[peer.Pin]=(text,away);
        InvalidatePeer(peer);
        if(!IsDisposed)MarkUpdates();
    }
    // One thing at a time on each PC, and an open session goes first.
    async Task Take(KnownPeer peer,string what,Action<string> say,CancellationToken ct)
    {
        while(testingPin==peer.Pin||joined.Contains(peer.Pin)||working.ContainsKey(peer.Pin))
        {
            say(working.ContainsKey(peer.Pin)?"Waiting for other work there…":"Waiting for your session there to end…");
            await Task.Delay(400,ct);
        }
        Work(peer,what);
    }
    string? HeldBack(KnownPeer peer)=>working.ContainsKey(peer.Pin)?$"Lantern is busy on {peer.Title()}. That PC can be used again when it is done.":null;
    bool Held(KnownPeer peer)
    {
        if(HeldBack(peer) is not {} why)return false;
        status.Text=why;
        return true;
    }
    // For settings that concern every PC.
    bool Busy()
    {
        if(testing!=null){status.Text="Finish the current connection first.";return true;}
        if(working.Count==0)return false;
        status.Text="Wait until Lantern has finished on the other PCs, or stop it there first.";
        return true;
    }
    bool ConfirmClosing()
    {
        if(StartAgain||updates is not {Sending:true}&&staging is not {Sending:true})return true;
        return LanternBox.Show(this,"Lantern is still sending to other PCs.\n\nIf you close it now, the PCs that are not finished stay as they are. A PC that is already installing finishes by itself.\n\nClose Lantern anyway?",
            "Close Lantern",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    }
    // A window for work that goes on without it.
    T Open<T>(T window) where T:Form
    {
        window.StartPosition=FormStartPosition.Manual;
        var on=WindowState==FormWindowState.Minimized||!Visible?Screen.PrimaryScreen!.WorkingArea:Bounds;
        window.Location=new(Math.Max(0,on.X+(on.Width-window.Width)/2),Math.Max(0,on.Y+(on.Height-window.Height)/2));
        window.Show();
        return window;
    }
    // Says how it ended when its window is not on the screen.
    void Finished(Form window,string what,string result,bool problem)
    {
        if(IsDisposed)return;
        status.Text=result;
        if(covered||window.Visible&&window.WindowState!=FormWindowState.Minimized)return;
        healthTip=false;
        tray?.ShowBalloonTip(8000,what,result,problem?ToolTipIcon.Warning:ToolTipIcon.None);
    }

    // Test: two real workstation agents and throwaway pairings, on loopback only. The first one gets
    // an update while the second one is used, and Lantern is locked and unlocked in between.
    internal static async Task TestBusy(string folder,Action ready)
    {
        Exception? wrong=null;
        var done=new TaskCompletionSource();
        var thread=new Thread(()=>{
            try
            {
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                sample=folder;
                using var window=new Dashboard(false){Opacity=0,ShowInTaskbar=false};
                window.Shown+=async(_,_)=>{
                    try{await window.CheckBusy(folder,ready);}
                    catch(Exception ex){wrong=ex;}
                    window.Close();
                };
                Application.Run(window);
            }
            catch(Exception ex){wrong=ex;}
            finally{done.SetResult();}
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task;
        if(wrong!=null)throw new InvalidOperationException(wrong.ToString());
    }
    async Task CheckBusy(string folder,Action ready)
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Working beside a session: "+what);}
        static void Say(string text){Console.WriteLine(text);Console.Out.Flush();}
        const string password="correct horse battery";
        KnownPeer one,two;
        using(var link=new PairLink(folder)){link.Protect(password);(one,two)=(link.Peers[0],link.Peers[1]);}
        foreach(var p in new[]{one,two})machines.Add(new(p));
        presence=new(()=>{},loopback:true);
        presence.Follow(new string('0',64),[]);
        using(var loan=Borrow())presence.Follow(loan.Link.Pin,loan.Link.Peers);
        gate=new(Unlock,()=>{},Icon);Controls.Add(gate);guarded=true;
        // Large and empty, so that the copy takes a few seconds.
        string big=Path.Combine(folder,"big.exe");
        using(var file=new FileStream(big,FileMode.CreateNew))file.SetLength(900L*1024*1024);
        string digest;
        using(var file=File.OpenRead(big))digest=Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(file));
        using var signer=System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var point=signer.ExportParameters(false).Q;
        long length=new FileInfo(big).Length;
        var release=new Release("99.0.0",length,digest,Convert.ToBase64String(signer.SignData(System.Text.Encoding.UTF8.GetBytes(Release.Text("99.0.0",length,digest)),System.Security.Cryptography.HashAlgorithmName.SHA256)));
        UpdateBundle.Stand=big;
        File.WriteAllText(Path.Combine(folder,"release.new"),Convert.ToHexString(point.X!)+Convert.ToHexString(point.Y!));
        File.Move(Path.Combine(folder,"release.new"),Path.Combine(folder,"release.test"));
        ready();
        presence.Start();
        async Task Until(Func<bool> met,string what,int seconds=25)
        {
            var clock=System.Diagnostics.Stopwatch.StartNew();
            while(!met()){Require(clock.Elapsed.TotalSeconds<seconds,what);await Task.Delay(20);}
        }
        await Until(()=>presence.Look(one.Pin).State==Health.Online&&presence.Look(two.Pin).State==Health.Online,"both PCs check in");
        async Task<TimeSpan> Use(KnownPeer peer,Func<Task>? during=null)
        {
            var clock=System.Diagnostics.Stopwatch.StartNew();
            TimeSpan? open=null;
            await Connect(peer,Sessions.Files,(c,_)=>(new Form{Opacity=0,ShowInTaskbar=false},async(s,t)=>{
                IFileSide side=await RemoteSide.Greet(s,peer.Name,c,t);
                Require((await side.Browse("",t)).Rows.Length>0,"files of the other PC");
                open=clock.Elapsed;
                if(during!=null)await during();
            }));
            Require(open!=null,"a session with the other PC: "+status.Text);
            return open!.Value;
        }
        string said="",staged="";
        var update=UpdateOn(one,release,text=>said=text,CancellationToken.None);
        await Until(()=>said.StartsWith("Copying "),"the update starts copying, but says: "+said);
        Require(Held(one)&&!Held(two),"only that PC is held back");
        await Connect(one,Sessions.Files,(_,_)=>throw new InvalidOperationException("Opened a PC that is being updated"));
        // A session with the second PC while the first one is still receiving. Staging to the second one waits for its end.
        using var parcel=new FileStream(big,FileMode.Open,FileAccess.Read,FileShare.Read,131072,FileOptions.Asynchronous);
        Task<StageResult>? stage=null;
        var opened=await Use(two,async()=>{
            Require(said.StartsWith("Copying "),"the copy still runs, but says: "+said);
            stage=StageOn(two,parcel,new Parcel("big.exe",length,digest),text=>staged=text,CancellationToken.None);
            await Task.Delay(500);
            Require(staged.StartsWith("Waiting for your session"),"staging waits for the session");
        });
        Say($"SESSION beside a copy {opened.TotalMilliseconds:N0} ms");
        await Until(()=>staged.StartsWith("Copying "),"staging starts after the session, but says: "+staged);
        // Locking ends the copy to the second PC. The first one may be at either step.
        await Until(()=>said.StartsWith("Installing"),"the PC installs, but says: "+said,40);
        if(!stage!.IsCompleted){LockFleet("Self-test");Require((await stage) is {Ok:false} cut&&cut.Text.StartsWith("Lantern was locked"),"locking ends a copy");}
        else LockFleet("Self-test");
        Require(covered&&borrowed==0,"locked, and the profile is free again");
        File.WriteAllText(Path.Combine(folder,"finish.test"),"");
        await Task.Delay(7000);
        Require(!update.IsCompleted&&said.Contains("after unlocking"),"waits while Lantern is locked, but says: "+said);
        Require((await UpdateOn(two,release,_=>{},CancellationToken.None)).Text.StartsWith("Lantern was locked"),"starts nothing while locked");
        Require(await Unlock(password,false)==null&&!covered,"unlocks beside a running update");
        opened=await Use(two);
        Say($"SESSION beside an installation {opened.TotalMilliseconds:N0} ms");
        Require(opened<TimeSpan.FromSeconds(8),"an installation does not hold up other PCs");
        await Until(()=>update.IsCompleted,"looks again after unlocking, but says: "+said,40);
        Require((await update) is {Ok:false,Stop:true} end&&end.Text.Contains("Test failure."),"reports how it ended: "+(await update).Text);
        Require(working.Count==0&&borrowed==0&&calling.CurrentCount==1,"nothing is left open");
        OwnerLock.Lock();
    }
}
