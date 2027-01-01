namespace Lantern;

// Only the Controller removes one PC beside sessions with others, which share this link and may renew on another thread.
internal sealed partial class PairLink
{
    internal void Remove(string pin){lock(saving)Save([..Peers.Where(p=>p.Pin!=pin)]);}
    internal void Pretend(params KnownPeer[] peers)=>Save(peers); // Only for the self-test
}

// Takes a paired PC off the list. Nothing is sent to it, so this also works for one that is off or gone for good.
sealed partial class Dashboard
{
    bool InUse(KnownPeer peer)=>testingPin==peer.Pin||joined.Contains(peer.Pin)||working.ContainsKey(peer.Pin);
    void RemovePc(KnownPeer peer)
    {
        if(!OwnerAllows())return;
        string name=peer.Title(),real=name==peer.Name?"":$" ({peer.Name})";
        if(LanternBox.Show(this,$"Remove {name}{real} from Lantern?\n\nThis also works if the PC is off or no longer exists. Its nickname and picture go too.\n\nLantern stays installed on that PC. To reach it from here again, you have to pair it again.","Remove PC",
            MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        // Lantern may have been locked, or an update may have reached that PC, while the question was open.
        if(covered||IsDisposed)return;
        if(InUse(peer)){status.Text=$"Lantern is busy with {name}. Remove it when that is done.";return;}
        status.Text=DropPc(peer)?name+" removed.":$"Could not remove {name}. Close pairing windows and try again.";
    }
    bool DropPc(KnownPeer peer)
    {
        try
        {
            using var loan=Borrow();
            loan.Link.Remove(peer.Pin);
            presence.Follow(loan.Link.Pin,loan.Link.Peers);
            chat?.Follow(loan.Link.Pin,loan.Link.Peers);
        }
        catch(Exception ex)when(ex is not OutOfMemoryException){return false;}
        machines.RemoveAll(m=>m.Peer?.Pin==peer.Pin);
        if(chats.TryGetValue(peer.Pin,out var open))open.Close();
        Looks.Forget(peer.Pin);
        seen.Remove(peer.Pin);facts.Remove(peer.Pin);failed.Remove(peer.Pin);
        if(versions.Remove(peer.Pin))Keep(VersionsFile,versions);
        alerts.Keep(machines.Select(KeyOf).ToHashSet());
        Note(peer.Name,"Pairing removed from this Controller");
        ShowHealth();
        if(view==View.Targets)Filter();
        return true;
    }
    internal static void CheckRemoval()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Removing a PC: "+what);}
        string root=Directory.CreateTempSubdirectory("LanternRemove").FullName;
        sample=Path.Combine(root,"Pairing");
        try
        {
            KnownPeer gone=new(new('1',64),"192.0.2.21","OLD-VM"),stays=new(new('2',64),"192.0.2.22","STUDIO");
            using(var link=new PairLink(sample))link.Pretend(gone,stays);
            using(var window=new Dashboard(true))
            {
                _=window.Handle;
                window.LoadTargets();window.SwitchView(View.Targets);
                Require(window.machines.Count==3&&window.Shown_==3,"starts with both");
                Looks.Set(gone.Pin,new(gone.Name,"Test VM"));
                window.SawVersion(gone,"0.1.0");window.SawVersion(stays,"0.1.0");
                window.HearHealth(gone.Pin,new(DateTimeOffset.Now,[new("C:",100L<<30,2L<<30)],[]));
                window.news.Clear();window.newsTimer.Stop();
                Require(window.healthPane.Badge==1,"has a problem to forget");
                ToolStripMenuItem Item()
                {
                    var tile=window.cards.Controls.OfType<Tile>().Single(t=>((Target)t.Tag!).Peer?.Pin==gone.Pin);
                    window.MenuFor((Target)tile.Tag!,tile,Point.Empty);
                    var found=window.actions.Items.OfType<ToolStripMenuItem>().Single(i=>i.Text=="Remove from Lantern…");
                    window.actions.Close();
                    return found;
                }
                Require(Item().Enabled,"is in the menu of a PC that is off");
                window.working[gone.Pin]=("Copying",false);
                Require(!Item().Enabled,"waits for an update there");
                window.working.Clear();window.joined.Add(gone.Pin);
                Require(!Item().Enabled,"waits for a file transfer with it");
                window.joined.Clear();
                using(new PairLink(sample))Require(!window.DropPc(gone)&&window.machines.Count==3&&Looks.Of(gone.Pin).Nick!="","changes nothing while the pairings are in use");
                // Beside a session with another PC, which has the profile open.
                using(var session=window.Borrow())
                {
                    Require(window.DropPc(gone)&&session.Link.Peers is [{Name:"STUDIO"}],"beside a session");
                    Require(!session.Link.Renew(gone.Pin),"does not come back by renewing");
                }
                Require(window.machines.Count==2&&window.Shown_==2&&window.healthPane.Badge==0&&Looks.Of(gone.Pin).Nick==""&&!window.facts.ContainsKey(gone.Pin),"leaves nothing in the window");
                Require(ReadJson<Dictionary<string,string>>(VersionsFile) is {Count:1} kept&&kept.ContainsKey(stays.Pin),"keeps what belongs to the other PC");
                Require(ActivityLog.Read()[^1] is {System:"OLD-VM",What:"Pairing removed from this Controller"},"is in the activity log");
                window.SaveSeen();
                Require(ReadJson<Dictionary<string,DateTime>>(SeenFile)?.ContainsKey(gone.Pin)!=true,"is not saved again on closing");
                window.LoadTargets();
                Require(window.machines.Count==2,"stays removed after Refresh");
            }
            using(var link=new PairLink(sample))Require(link.Peers is [{Name:"STUDIO"}],"stays removed after a restart");
        }
        finally{sample=null;OwnerLock.Lock();Looks.Shut();ActivityLog.Shut();Directory.Delete(root,true);}
    }
}
