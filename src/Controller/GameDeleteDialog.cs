namespace Lantern;

// The question before a server is deleted for good. The owner password is asked each time, also while Lantern is unlocked.
internal sealed class GameDeleteDialog : SupportForm
{
    readonly Func<string,bool> owner;
    readonly TextBox secret,facts;
    readonly Label status;
    readonly Button delete;
    readonly Button? first;
    readonly SoftCheck? scripts,backups;
    internal bool Scripts=>scripts?.Checked==true;
    internal bool Backups=>backups?.Checked==true;
    // OK deletes, Retry makes a backup first.
    internal GameDeleteDialog(string system,GameReading r,IReadOnlyList<string> also,GameRemovalPlan plan,bool canBackUp,Func<string,bool> isOwner):base("Delete "+r.Server.Name,700,620)
    {
        owner=isOwner;
        StartPosition=FormStartPosition.CenterParent;MinimizeBox=false;ShowInTaskbar=false;
        Head(Shelf.Bin,$"Delete {r.Server.Name} for good?","This deletes the folder below with everything in it. It cannot be undone.",Shelf.Rose,Shelf.DarkRed);
        var lines=new List<string>{"Server:  "+r.Server.Name,"System:  "+system,"Folder:  "+plan.Folder,"Size:  "+(plan.Size<0?"too large to count quickly":StorageReading.Amount(plan.Size))};
        if(plan.Link!="")lines.Insert(3,"Link to it, also deleted:  "+plan.Link);
        lines.Add("Start script:  "+(plan.Scripts.Length==0?"none that Lantern can delete":string.Join(", ",plan.Scripts)));
        if(also.Count>0)lines.Add($"The same folder is also used by {string.Join(" and ",also)}, which {(also.Count==1?"goes":"go")} with it.");
        facts=Lines("What is deleted",also.Count>0||plan.Link!=""?164:136);
        facts.ForeColor=Shelf.Red;facts.Text=string.Join("\r\n",lines);
        Say(GameRemoval.Saves(r)+" Rules in ufw stay.",0,10);
        if(plan.Scripts.Length>0)scripts=Tick(plan.Scripts.Length==1?"Also delete its start script":$"Also delete these {plan.Scripts.Length} start scripts",true);
        if(plan.Backups>0)backups=Tick($"Also delete its {(plan.Backups==1?"backup":plan.Backups+" backups")} ({StorageReading.Amount(plan.BackupSize)})");
        if(canBackUp||plan.Backups>0)Say(plan.Last is {} at?$"Last world backup: {at:g}. Unless you tick them, backups stay in {plan.BackupFolder}":"There is no world backup.",0,10);
        secret=Input("Owner password",true);secret.MaxLength=200;
        status=Say("Enter the owner password to delete.",2,6);
        delete=Shelf.Danger(Make("Delete for good",async(_,_)=>await Begin()));
        var cancel=Make("Cancel",(_,_)=>DialogResult=DialogResult.Cancel);
        if(canBackUp){first=Make("Back up first…",(_,_)=>DialogResult=DialogResult.Retry);Foot(cancel,first,delete);}
        else Foot(cancel,delete);
        CancelButton=cancel;AcceptButton=null;
        Shown+=(_,_)=>secret.Focus();
    }
    async Task Begin()
    {
        if(secret.TextLength==0){status.Text="Enter the owner password to delete.";return;}
        delete.Enabled=secret.Enabled=false;status.Text="Checking…";
        string typed=secret.Text;secret.Clear();
        try
        {
            bool right=await Task.Run(()=>owner(typed));
            if(IsDisposed||DialogResult!=DialogResult.None)return; // Cancelled in the meantime.
            if(right){DialogResult=DialogResult.OK;return;}
            ActivityLog.Add(ActivityLog.Access,Environment.MachineName,"Deleting a game server refused","Wrong owner password",true);
            status.ForeColor=Shelf.Amber;status.Text="That password does not match.";
        }
        catch(Exception ex)when(ex is not OutOfMemoryException){if(!IsDisposed)status.Text="The password could not be checked right now. Try again in a moment.";}
        finally{if(!IsDisposed&&DialogResult==DialogResult.None){delete.Enabled=secret.Enabled=true;secret.Focus();}}
    }
    internal string TestSaid=>facts.Text+"\n"+status.Text;
    internal bool TestReady=>delete.Enabled;
    internal void Try(string password,bool withBackups=false){if(backups!=null)backups.Checked=withBackups;secret.Text=password;delete.PerformClick();}
    internal static void CheckUi()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Delete a game server: "+what);}
        var r=new GameReading(new("Builders","/home/games/builders","builders","/root/start-builders.sh"),GameState.Off,"Modded Minecraft",25565,Real:"/home/games/builders");
        var plan=new GameRemovalPlan("/home/games/builders","",9L<<30,"",["/root/start-builders.sh","/root/start-stone.sh"],3,6L<<30,new(2026,12,31,20,15,0),"/root/game-backups/builders-a1b2c3");
        using var form=new GameDeleteDialog("Game server (192.168.1.30)",r,["Stone"],plan,true,p=>p=="right"){Opacity=0};
        form.Show();Application.DoEvents();
        Require(form.facts.ForeColor==Shelf.Red&&new[]{"Builders","/home/games/builders","/root/start-stone.sh","9","also used by Stone"}.All(form.facts.Text.Contains),"says in red what goes: "+form.facts.Text);
        Require(form.Scripts&&!form.Backups&&form.AcceptButton==null,"backups stay unless ticked, and Enter deletes nothing");
        void Type(string p){form.Try(p);var clock=System.Diagnostics.Stopwatch.StartNew();while(!form.delete.Enabled&&form.DialogResult==DialogResult.None){Require(clock.Elapsed.TotalSeconds<15,"answers");Application.DoEvents();Thread.Sleep(5);}}
        Type("");Require(form.DialogResult==DialogResult.None,"needs a password");
        Type("wrong");Require(form.DialogResult==DialogResult.None&&form.status.Text.Contains("does not match"),"a wrong password");
        Type("right");Require(form.DialogResult==DialogResult.OK,"the right password");
    }
}
