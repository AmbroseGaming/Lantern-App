namespace Lantern;

internal sealed class PairWindow : SupportForm
{
    readonly PairLink link;
    readonly ComboBox known;
    readonly SoftCheck same=new(){Text="Test both apps on this PC only"};
    readonly Label number,candidate,countdown;
    readonly bool guided;
    bool finished,stopped;
    readonly Button match;
    readonly Label status;
    readonly Button trust,verify,forget,watch,cancel;
    CancellationTokenSource? operation;
    TaskCompletionSource? decision;
    // The Controller adds its nickname for a PC.
    internal static Func<KnownPeer,string> Called=peer=>peer.Name;
    static readonly TimeSpan SearchLife=TimeSpan.FromMinutes(15);
    static LocalAddress Route(KnownPeer peer)
    {
        var address=System.Net.IPAddress.Parse(peer.Address);
        var choices=LocalAddress.Available().Where(a=>a.Permits(address)).ToArray();
        if(choices.Length!=1)throw new InvalidDataException("No unique local network for this address. Check your connection or pair again.");
        return choices[0];
    }
    public static void OpenFor(Form parent,Action<PairWindow?>? track=null)
    {
        try
        {
            using var link=new PairLink(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Lantern","Pairing"));
            using var dialog=new PairWindow(link);
            track?.Invoke(dialog);
            dialog.ShowDialog(parent);
        }
        catch(Exception){LanternBox.Show(parent,"Pairing is already open or its protected profile is unavailable. No reset was performed.");}
        finally{track?.Invoke(null);}
    }
    // The short window for adding one PC. It searches at once and closes when both PCs agreed.
    internal static bool Guide(Form parent)
    {
        try
        {
            using var link=new PairLink(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Lantern","Pairing"));
            return Guide(parent,link);
        }
        catch(Exception){LanternBox.Show(parent,"Pairing is already open or its protected profile is unavailable. No reset was performed.");return false;}
    }
    internal static bool Guide(Form parent,PairLink link)
    {
        using var dialog=new PairWindow(link,true);
        return dialog.ShowDialog(parent)==DialogResult.OK;
    }
    public PairWindow(PairLink profile,bool guide=false):base(guide?"Pairing":PairLink.Role+" pairing",guide?398:576)
    {
        link=profile;guided=guide;
#if WORKSTATION
        const string what="Find Controller";
        Head(Shelf.Link,"Device pairing",guided?"On your Controller PC, open Lantern and choose Add or remove a system, then Windows PC. This PC finds it by itself. Then compare the six digits.":"On the Controller, choose Add or remove a system, then Windows PC. Then find it here and compare the six digits on both screens.");
#else
        const string what="Start pairing";
        Head(Shelf.Link,"Device pairing",guided?"On the other PC, open Set up Lantern remote access and choose Pair with my Controller. Then compare the six digits.":"Start pairing here, then choose Pair with my Controller in Set up Lantern remote access on the other PC. Confirm only if both screens show the same six digits.");
#endif
        if(!guided){Place(same,24,Y,512,26);Y+=26+10;}else same.Visible=false;
        candidate=Say("No device selected",1,8);candidate.ForeColor=Color.White;candidate.AutoEllipsis=true;
        number=Block(new Digits{AccessibleName="Digits to compare",Text="—  —  —  —  —  —"},74,10);
        countdown=Say("Automatic discovery  •  No code entry needed",1,12);
        trust=Action(what,24,Y,250,(_,_)=>Run(true),true);
        match=Action("Numbers match",24,Y,250,(_,_)=>decision?.TrySetResult(),true,Shelf.Tick);
        match.Visible=false;
        cancel=Action("Cancel",286,Y,250,(_,_)=>{stopped=true;if(guided)Close();else operation?.Cancel();});
        cancel.Enabled=false;
        Y+=36+18;
        int rest=Y;
        Place(new Label{Text="Saved pairings",ForeColor=Shelf.Muted},22,Y,512,22);Y+=26;
        known=Block(new SoftChoice{AccessibleName="Saved peers",FormattingEnabled=true},34,10);
        known.Format+=(_,e)=>{if(e.ListItem is KnownPeer p)e.Value=$"{Called(p)}   ·   {p.Address}   ·   {p.Pin[..12]}   ·   {Lasting.Until(p)}";};
#if WORKSTATION
        verify=Action("Check connection",24,Y,170,(_,_)=>Run(false));
#else
        verify=Action("Wait for check",24,Y,170,(_,_)=>Run(false));
#endif
        watch=Action("Monitor",202,Y,120,(_,_)=>Run(false,true));
        forget=Shelf.Danger(Action("Remove pairing",382,Y,154,(_,_)=>Remove(),false,Shelf.Bin));
        Y+=36+12;
        status=Say("",4,0);
        End();
        Trail(status);
        // The check and the monitor need the same window on the other PC, which went with 0.38.0.
        // Cards show the state now. The pairing tests still run both.
        verify.Visible=watch.Visible=false;
        if(guided)
        {
            // Saved pairings and the live check belong to the full window.
            foreach(Control c in Controls)if(c.Top>=rest&&c!=status)c.Visible=false;
            status.SetBounds(22,rest-4,516,62);
            Y=rest+58;End();
            trust.Text="Try again";
            Shown+=(_,_)=>{if(Opacity>0)Run(true);};
        }
        Reload();
        FormClosing+=(_,_)=>{stopped=true;operation?.Cancel();};
    }
    internal static void CheckUi()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            using var test=new PairLink(dir.FullName);
            using var dialog=new PairWindow(test)
                {Opacity=0,ShowInTaskbar=false};
            dialog.Show();
            Application.DoEvents();
            if(dialog.watch.Enabled||dialog.verify.Enabled||dialog.cancel.Enabled||dialog.forget.Enabled||
                !dialog.trust.Enabled||dialog.same.Checked||dialog.match.Visible)
                throw new InvalidOperationException("Pairing defaults");
            using var shot=new Bitmap(dialog.Width,dialog.Height);
            dialog.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
            shot.Save("pair-"+PairLink.Role+".local.png");
            dialog.Close();
            // The short window with digits on it, without any network.
            using var short_=new PairWindow(test,true){Opacity=0,ShowInTaskbar=false};
            short_.Show();
            using var over=new CancellationTokenSource();
            short_.PerformLayout();
            var other=new TaskCompletionSource();
            var asking=short_.CompareNumbers(new(new string('A',64),"192.168.1.20","STUDIO"),"042917",other.Task,over.Token);
            if(short_.number.Text!="042  917"||short_.match.Enabled)throw new InvalidOperationException("The digits need a moment before they can be confirmed");
            for(long until=Environment.TickCount64+3000;!short_.match.Enabled&&Environment.TickCount64<until;Thread.Sleep(20))Application.DoEvents();
            other.SetResult();
            for(long until=Environment.TickCount64+3000;!short_.countdown.Text.Contains("STUDIO")&&Environment.TickCount64<until;Thread.Sleep(20))Application.DoEvents();
            if(!short_.countdown.Text.Contains("STUDIO"))throw new InvalidOperationException("Says that the other PC confirmed");
            using var small=new Bitmap(short_.Width,short_.Height);
            short_.DrawToBitmap(small,new Rectangle(Point.Empty,small.Size));
            small.Save("pair-guided-"+PairLink.Role+".local.png");
            over.Cancel();
#if !WORKSTATION
            KnownPeer a=new(new string('A',64),"192.168.1.20","STUDIO"),b=new(new string('B',64),"192.168.1.21","DEN"),c=new(new string('C',64),"192.168.1.30","studio");
            if(PairLink.Earlier([a,b],c)!=a||PairLink.Earlier([a,b],a)!=null||!PairLink.With([a,b],c,true).SequenceEqual([b,c])||
                !PairLink.With([a,b],c,false).SequenceEqual([a,b,c])||!PairLink.With([a,b],a with{Address="192.168.1.9"},true).SequenceEqual([b,a with{Address="192.168.1.9"}]))
                throw new InvalidOperationException("Pairing the same PC again");
#endif
            // The message for another version, with the longest PC name.
            short_.status.Text=OlderText(new string('W',15));
            if(TextRenderer.MeasureText(short_.status.Text,short_.status.Font,new Size(short_.status.Width,0),TextFormatFlags.WordBreak).Height>short_.status.Height)throw new InvalidOperationException("The version message does not fit");
            if(TextRenderer.MeasureText(Missing,short_.status.Font,new Size(short_.status.Width,0),TextFormatFlags.WordBreak).Height>short_.status.Height)throw new InvalidOperationException("The search message does not fit");
            using var note=new Bitmap(short_.Width,short_.Height);
            short_.DrawToBitmap(note,new Rectangle(Point.Empty,note.Size));
            note.Save("pair-older-"+PairLink.Role+".local.png");
            for(long until=Environment.TickCount64+3000;!asking.IsCompleted&&Environment.TickCount64<until;Thread.Sleep(5))Application.DoEvents();
            if(!asking.IsCanceled)throw new InvalidOperationException("Canceling ends the comparison");
        }
        finally {dir.Delete(true);}
    }
    void Reload(string? preferred=null)
    {
        string? selected=preferred??(known.SelectedItem as KnownPeer)?.Pin;
        known.Items.Clear();
        known.Items.AddRange(link.Peers);
        int index=Array.FindIndex(link.Peers,p=>p.Pin==selected);
        if(known.Items.Count>0)known.SelectedIndex=index>=0?index:known.Items.Count-1;
        watch.Enabled=verify.Enabled=forget.Enabled=known.Enabled=known.Items.Count>0;
    }
    void Remove()
    {
        if(known.SelectedItem is not KnownPeer peer||operation!=null)return;
        if(LanternBox.Show(this,$"Remove local trust for {Called(peer)}?\n{peer.Pin}\nThe other PC retains its own record.",
            "Remove pairing",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        try{link.Forget(peer);Reload();status.Text="Removed on this PC. Old checks will fail.";}
        catch{status.Text="Could not save removal. Pairing may still exist.";}
    }
    async Task CompareNumbers(KnownPeer peer,string digits,Task other,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // The digits have their own time limit from here on.
        operation?.CancelAfter(Timeout.InfiniteTimeSpan);
        decision=new(TaskCreationOptions.RunContinuationsAsynchronously);
        candidate.Text=$"{peer.Name}  •  {peer.Address}";
#if WORKSTATION
        if(link.Peers.Any(old=>old.Pin!=peer.Pin))
        {
            match.Text="Match and replace";
            status.Text="Matching replaces trust for "+link.Peers.Single().Name+". Cancel if either number differs.";
        }
        else
#else
        if(PairLink.Earlier(link.Peers,peer) is {} old)
        {
            match.Text="Match and replace";
            status.Text=$"{old.Name} was paired before. Matching replaces that entry. Cancel if the digits differ, or if this is another PC with the same name.";
        }
        else
#endif
        status.Text="Check the PC name and the digits on both screens. Choose Cancel if they differ.";
        trust.Visible=false;
        match.Visible=true;
        number.Text=digits[..3]+"  "+digits[3..];
        long shown=Environment.TickCount64;
        void Refresh()
        {
            var left=PairLink.NumberLife-TimeSpan.FromMilliseconds(Environment.TickCount64-shown);
            string time=left.TotalSeconds>90?$"{Math.Ceiling(left.TotalMinutes):N0} minutes":$"{Math.Max(0,left.TotalSeconds):N0} seconds";
            countdown.Text=other.IsCompletedSuccessfully?$"{peer.Name} has confirmed. Confirm here within {time}.":$"These digits stay valid for {time}.";
            // Nobody confirms digits that they had no time to read.
            match.Enabled=Environment.TickCount64-shown>=1500;
        }
        Refresh();
        using var timer=new System.Windows.Forms.Timer{Interval=250};
        timer.Tick+=(_,_)=>Refresh();timer.Start();
        try
        {
            await decision.Task.WaitAsync(ct);
            if(!IsDisposed){match.Enabled=false;countdown.Text=other.IsCompletedSuccessfully?"Finishing…":$"Now confirm on {peer.Name}. This window waits.";}
        }
        finally{timer.Stop();decision=null;}
    }
    static string OlderText(string name)=>
#if WORKSTATION
        $"The Controller {name} has an older Lantern that cannot pair with this one. Install {Application.ProductVersion.Split('+')[0]} there. This window keeps looking.";
#else
        $"{name} has an older Lantern that cannot pair with this one. Install {Application.ProductVersion.Split('+')[0]} there. This window keeps looking.";
#endif
    static readonly string Missing=
#if WORKSTATION
        "Not found yet. Lantern 0.36.0 or newer has to be open on the Controller PC, at Add or remove a system, Windows PC. Both PCs must be on the same network.";
#else
        "Not found yet. The other PC needs Lantern 0.36.0 or newer, open at Pair with my Controller. Both PCs must be on the same network.";
#endif
    // A silent search leaves people guessing.
    async void SayMore(CancellationTokenSource search)
    {
        string before=candidate.Text;
        try{await Task.Delay(20_000,search.Token);}catch(Exception ex)when(ex is OperationCanceledException or ObjectDisposedException){return;}
        if(!IsDisposed&&operation==search&&decision==null&&candidate.Text==before)status.Text=Missing;
    }
    void ShowOlder(KnownPeer peer)
    {
        // Not while digits are on the screen, and not after the search ended.
        if(IsDisposed||operation==null||decision!=null)return;
        candidate.Text=$"{peer.Name}  •  {peer.Address}  •  needs an update";
        status.Text=OlderText(peer.Name);
    }
    async void Run(bool enroll,bool monitor=false)
    {
        if(operation!=null)return;
        stopped=false;
        string? verifiedPin=null;
        using var timeout=new CancellationTokenSource();
        try
        {
            operation=timeout;
            cancel.Enabled=true;
            if(guided)trust.Visible=false;
            trust.Enabled=same.Enabled=known.Enabled=watch.Enabled=verify.Enabled=forget.Enabled=false;
            if(enroll)
            {
#if !WORKSTATION
                if(!same.Checked&&!PrivateLan.Configured()&&!await PrivateLan.Ask(this,true))
                {
                    if(!IsDisposed)status.Text="LAN setup canceled. You can still test both apps on this PC.";
                    return;
                }
#endif
                timeout.CancelAfter(SearchLife);
                candidate.Text="Finding "+PairLink.Other+"…";
                status.Text="Searching for "+PairLink.Other+" on the local network…";
                SayMore(timeout);
                var paired=await link.Discover(same.Checked,CompareNumbers,timeout.Token,
                    ()=>status.Text=guided?"Waiting for the other PC. This window looks for up to 15 minutes.":"Ready. Click Find Controller on Workstation.",
                    older:peer=>{if(!IsDisposed)BeginInvoke(()=>ShowOlder(peer));});
                verifiedPin=paired.Pin;
                finished=true;
                if(!IsDisposed)status.Text=$"Paired with {paired.Name}. You can close this window.";
                return;
            }
            if(known.SelectedItem is not KnownPeer peer)return;
            var local=Route(peer);
            if(monitor)
            {
                await link.Watch(local,peer,report=>{
                    if(IsDisposed||timeout.IsCancellationRequested)return;
                    string seen=report.LastSeen?.ToString("T")??"none";
                    status.Text=report.State switch {
                        LinkState.Online=>$"Online   •   {peer.Name}   •   Last contact {seen}"+Environment.NewLine+
                            $"Read-only   •   Checks {report.Pulses}   •   Reconnects {report.Connections-1}",
                        LinkState.MissingInterface=>$"Waiting for {local} to return. Last contact {seen}." ,
                        LinkState.Interrupted=>$"Unreachable   •   Last contact {seen}   •   Retrying…",
                        _=>$"Waiting for {peer.Name}   •   Start Monitor on the other PC."
                    };
                },timeout.Token);
                return;
            }
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            status.Text="Checking identity…";
            await link.Verify(local,peer,false,timeout.Token,()=>status.Text="Waiting up to 90 seconds. Now connect on the workstation.");
            verifiedPin=peer.Pin;
            if(!IsDisposed){status.Text=$"Verified {peer.Name} at {DateTime.Now:T}. Connection closed.";}
        }
        catch(Exception ex)
        {
            if(!IsDisposed)status.Text=timeout.IsCancellationRequested&&enroll&&!stopped?$"No {PairLink.Other} was found. Check that both PCs are on the same home network and have the same Lantern version.":
                timeout.IsCancellationRequested?"Stopped. No active connection.":
                ex is InvalidDataException?ex.Message:
                ex is OperationCanceledException?$"Timeout during {link.Stage}. Check both PCs.":
                ex is System.Security.Authentication.AuthenticationException?$"Authentication failed during {link.Stage}. Verify fingerprints and clocks.":
                ex is System.Net.Sockets.SocketException socket?$"{link.Stage}: {socket.SocketErrorCode}.":
                $"Failed during {link.Stage} ({ex.GetType().Name}).";
        }
        finally
        {
            operation=null;
            if(!IsDisposed)
            {
                cancel.Enabled=match.Visible=false;
                match.Text="Numbers match";number.Text="—  —  —  —  —  —";
                candidate.Text="No active pairing request";
                countdown.Text="Automatic discovery  •  No code entry needed";
                trust.Visible=trust.Enabled=same.Enabled=true;
                Reload(verifiedPin);
                if(guided)
                {
                    cancel.Enabled=true;
                    countdown.Text="";candidate.Text="";
                    if(finished)DialogResult=DialogResult.OK;
                }
            }
        }
    }
}




