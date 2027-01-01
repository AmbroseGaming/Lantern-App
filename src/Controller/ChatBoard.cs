using System.Security.Cryptography;

namespace Lantern;

// Chat on the Controller. It needs no session. While Lantern is locked it keeps receiving, but shows nothing.
sealed partial class Dashboard
{
    ChatHost? chat;
    readonly Dictionary<string,ChatWindow> chats=[];
    KnownPeer? lastWriter;
    void InitChat()
    {
        chat=new(Path.Combine(DataFolder,"Chat"),()=>OnWindow(ChatChanged),(peer,line)=>OnWindow(()=>ChatArrived(peer,line)),
            pictured:Looks.Digest,picture:(pin,bytes)=>OnWindow(()=>TakeWallpaper(pin,bytes)),health:(pin,facts)=>OnWindow(()=>HearHealth(pin,facts)));
        Disposed+=(_,_)=>chat.Dispose();
    }
    void OnWindow(Action run)
    {
        try{if(IsHandleCreated&&!IsDisposed)BeginInvoke(run);}
        catch(InvalidOperationException){} // The window is closing.
    }
    // The firewall rule for sessions covers chat. Without it, Windows would offer a rule of its own.
    void ListenForChat(){if(presence.Blocked)chat?.Stop();else chat?.Start();}
    // Called whenever the pairing profile is open anyway.
    void IntroduceChat(PairLink link)
    {
        if(chat is not {Fresh:false}||link.Protected&&!OwnerLock.Unlocked)return;
        try{chat.Follow(link.Pin,link.Peers);chat.Introduce(link.Vouch);}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or CryptographicException or OwnerLockedException){}
    }
    // Chat proves who is there without a session, so a PC that is only switched on renews by itself.
    // Every session renews too. Nothing changes while Lantern is locked.
    readonly HashSet<string> renewed=[];
    KnownPeer[] DuePairings()=>chat==null||covered||!OwnerLock.Unlocked?[]:
        [..machines.Select(m=>m.Peer).OfType<KnownPeer>().Where(p=>!renewed.Contains(p.Pin)&&Lasting.Due(p)&&chat.Online(p.Pin))];
    void RenewPairings(PairLink? open=null)
    {
        if(DuePairings() is not {Length:>0} due)return;
        try
        {
            using var loan=open==null?Borrow():null;
            var link=open??loan!.Link;
            // False means that a session was first, or that the disk is full. Refresh asks again.
            foreach(var p in due){link.Renew(p.Pin);renewed.Add(p.Pin);}
            chat!.Follow(link.Pin,link.Peers);
        }
        catch(Exception ex)when(ex is not OutOfMemoryException){} // In use by the pairing window. The next round tries again.
    }
    // With the real chat of the pairing tests, once locked and once unlocked.
    internal static bool TestRenewal(PairLink link,ChatHost chat)
    {
        // A window makes its thread wait for messages, which nobody pumps in that test.
        Exception? failed=null;
        var thread=new Thread(()=>{
            try
            {
                using var window=new Dashboard(false){chat=chat};
                window.machines.AddRange(link.Peers.Select(p=>new Target(p)));
                window.RenewPairings(link);
            }
            catch(Exception ex){failed=ex;}
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();thread.Join();
        if(failed!=null)throw new InvalidOperationException("Renewal",failed);
        return link.Peers.All(p=>!Lasting.Due(p));
    }
    string ChatState(KnownPeer peer)=>
        chat!.Online(peer.Pin)?"Connected":
        presence.Blocked?"Not connected. In Settings, allow Lantern in Windows Firewall.":
        versions.TryGetValue(peer.Pin,out var v)&&Updating.Newer("0.31.0",v)?$"Update Lantern on {peer.Title()} to chat.":
        "Not connected. Messages are delivered when that PC is on.";
    int Unread(KnownPeer peer)=>letters?.GetValueOrDefault(peer.Pin)??chat?.Unread(peer.Pin)??0;
    void ChatChanged()
    {
        if(IsDisposed)return;
        RenewPairings();
        foreach(var (pin,window) in chats)if(window.Tag is KnownPeer peer)window.Display(chat!.Log(pin).Lines,ChatState(peer));
        if(view==View.Targets)foreach(Control c in cards.Controls)c.Invalidate();
    }
    void ChatArrived(KnownPeer peer,ChatLine line)
    {
        if(IsDisposed||chats.TryGetValue(peer.Pin,out var open)&&Form.ActiveForm==open)return;
        lastWriter=peer;healthTip=false;
        // The message is saved. Until the password is entered, not even its sender shows.
        if(covered){tray?.ShowBalloonTip(8000,"New message","Unlock Lantern to read it.",ToolTipIcon.None);return;}
        tray?.ShowBalloonTip(8000,"Message from "+peer.Title(),ChatWindow.Preview(line.Text),ToolTipIcon.None);
    }
    void OpenChat(KnownPeer peer)
    {
        if(chat==null||covered)return;
        if(chats.TryGetValue(peer.Pin,out var open))
        {
            if(open.WindowState==FormWindowState.Minimized)open.WindowState=FormWindowState.Normal;
            open.Activate();
            return;
        }
        if(!chat.Ready)
        {
            // The identity signs the chat key once. After that, messages also arrive while Lantern is locked.
            if(!OwnerDialog.EnsureIfProtected(this,Profiles))return;
            try{using var loan=Borrow();IntroduceChat(loan.Link);}
            catch(Exception ex)when(ex is not OutOfMemoryException){}
            if(!chat.Ready){status.Text="Chat could not be set up. Close pairing windows and try again.";return;}
        }
        ChatLog log;
        try{log=chat.Log(peer.Pin);}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){status.Text="The saved chat cannot be read right now.";return;}
        var window=new ChatWindow(peer.Title(),log.Say,()=>{
            try{log.MarkRead();}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or CryptographicException){}
        }){Tag=peer};
        chats[peer.Pin]=window;
        window.FormClosed+=(_,_)=>{chats.Remove(peer.Pin);window.Dispose();};
        window.Display(log.Lines,ChatState(peer));
        window.Show();
    }
}
