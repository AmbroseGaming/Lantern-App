namespace Lantern;

// The backups of one server. The work itself runs on the server, so closing this window does not end it.
internal sealed class GameBackupsWindow : SupportForm
{
    const int Broad=720;
    readonly DarkList list=new(){MultiSelect=false,Tall=34,Dock=DockStyle.None,AccessibleName="Backups"};
    readonly Label about,status;
    readonly TextBox number;
    readonly Button backup,restore;
    readonly Func<Task<(GameReading,GameBackupList)>> read;
    readonly Func<GameBackup?,Task> begin;
    readonly Func<int,bool> keep;
    readonly Func<string,ActivityRun> log;
    readonly Func<bool> ended;
    readonly string server;
    readonly bool satisfactory;
    readonly System.Windows.Forms.Timer clock=new(){Interval=1000};
    GameReading now;
    GameBackupList all;
    ActivityRun? entry;
    int kept;
    bool asking,mine;
    internal GameBackupsWindow(string name,int keeps,bool factory,(GameReading Now,GameBackupList All) first,Func<Task<(GameReading,GameBackupList)>> look,Func<GameBackup?,Task> start,Func<int,bool> keepNumber,Func<string,ActivityRun> record,Func<bool> cut):base("Backups of "+name,600,Broad)
    {
        server=name;satisfactory=factory;kept=keeps;(now,all)=first;read=look;begin=start;keep=keepNumber;log=record;ended=cut;
        MinimizeBox=false;StartPosition=FormStartPosition.CenterParent;
        Head(Shelf.Save,"Backups of "+name,(factory?"The saves of this account, with the server settings and blueprints.":"The world with its players. Mods and settings are not part of it.")+
            " They stay on the server itself, outside the folder of the game.");
        about=Say("",2,8);
        list.SetColumns(("Made",46,false),("Version",30,false),("Size",24,true));
        list.Cell=(i,column)=>i>=all.Backups.Length?("",Color.White):column switch{
            0=>(all.Backups[i].At.ToString("g"),Color.White),1=>(all.Backups[i].Version is {Length:>0} v?v:"–",FileLook.Muted),_=>(StorageReading.Amount(all.Backups[i].Size),FileLook.Muted)};
        list.SelectedIndexChanged+=(_,_)=>Offer();
        Block(list,214,12);
        number=Input("How many to keep",false,0,150);number.MaxLength=3;number.Text=kept.ToString();
        var hint=Place(new Label{Text="Newest backups to keep. Older ones are removed after the next good backup.",UseMnemonic=false,ForeColor=Shelf.Muted,TextAlign=ContentAlignment.MiddleLeft},186,Y,Broad-210,38);
        hint.AutoEllipsis=true;Y+=50;
        status=Say("",2,6);
        backup=Make("Back up now",async (_,_)=>await Begin(null),true);
        restore=Make("Restore…",async (_,_)=>{if(Picked is {} b)await Restore(b);});
        var close=Make("Close",(_,_)=>Close());
        Foot(close,restore,backup);CancelButton=close;
        clock.Tick+=async (_,_)=>await Look();
        Shown+=(_,_)=>{if(all.Running)clock.Start();};
        FormClosing+=(_,e)=>{if(e.CloseReason==CloseReason.UserClosing&&!Number())e.Cancel=true;};
        FormClosed+=(_,_)=>{clock.Stop();entry?.Done("Still running on the server when the window was closed");};
        Show(null);
        if(all.Broken)Tell("The last backup or restore was cut off. Lantern has switched the saving of the world on again, in case it was paused. If the world is missing, look for a folder whose name contains before-restore.",true);
    }
    GameBackup? Picked=>list.Chosen is [var i]&&i<all.Backups.Length?all.Backups[i]:null;
    void Tell(string text,bool problem=false){status.ForeColor=problem?Shelf.Amber:Shelf.Muted;status.Text=text;}
    void Offer()
    {
        bool busy=asking||all.Running;
        backup.Enabled=!busy&&GameBackups.NoBackup(now)==null;
        restore.Enabled=!busy&&Picked!=null&&GameBackups.NoRestore(now)==null;
        number.Enabled=!busy;
    }
    void Show(string? pick)
    {
        about.Text=$"{all.Folder}\n{StorageReading.Amount(all.Need)} to back up   •   {StorageReading.Amount(all.Free)} free on this disk";
        list.SelectedIndices.Clear();list.SetCount(all.Backups.Length);
        int at=Array.FindIndex(all.Backups,b=>b.File==pick);
        if(at>=0)list.SelectedIndices.Add(at);
        if(all.Running)Tell((all.State.StartsWith("running ")?all.State[8..]:"Working")+"… You can close this window. The server goes on by itself.");
        else if(status.Text=="")Tell(GameBackups.NoBackup(now) is {} no?"No backup now. "+no:all.Backups.Length==0?"No backups yet.":GameBackups.NoRestore(now) is {} off?"To restore one: "+char.ToLowerInvariant(off[0])+off[1..]:"");
        Offer();
    }
    async Task Look()
    {
        if(asking)return;
        if(ended()){clock.Stop();Close();return;}
        asking=true;
        try
        {
            var (r,l)=await read();
            if(IsDisposed)return;
            string? pick=Picked?.File;
            now=r;all=l;
            asking=false;
            if(!all.Running){clock.Stop();End();}
            Show(pick);
        }
        catch(Exception ex)when(Known(ex)){if(!IsDisposed)Tell(ex is InvalidDataException?ex.Message:"The server did not answer. Lantern asks again.",true);}
        finally{asking=false;}
    }
    void End()
    {
        string said=all.State;
        bool good=said.StartsWith("done ");
        string text=good?said.Contains(".before-restore-")?$"Restored. The world of before is still in the folder of the {(satisfactory?"saves":"server")} as {said[5..]}. Delete it when you no longer need it.":"The backup is done and was read back without errors.":
            said.StartsWith("failed ")?said[7..]:"It was cut off before the end. Try again.";
        Tell(text,!good);
        if(mine)entry?.Done(text,!good);
        entry=null;mine=false;
    }
    static bool Known(Exception ex)=>ex is OperationCanceledException or TimeoutException or InvalidDataException or IOException or ObjectDisposedException or InvalidOperationException or Renci.SshNet.Common.SshException or System.Net.Sockets.SocketException;
    // The number is saved when it is used: before a backup, and when the window closes.
    bool Number()
    {
        if(!int.TryParse(number.Text.Trim(),out int n)||n<1||n>GameBackups.Most){Tell($"Type how many backups to keep, from 1 to {GameBackups.Most}.",true);number.Focus();return false;}
        if(n==kept)return true;
        if(!keep(n)){Tell("The number could not be saved.",true);number.Text=kept.ToString();return false;}
        kept=n;return true;
    }
    async Task Restore(GameBackup b)
    {
        if(LanternBox.Show(this,$"Restore the backup of {b.At:g}?\n\n{(satisfactory?"All saves go back to that moment, also those of other Satisfactory servers of the same account.":"The world and its players go back to that moment.")} What is there now is moved aside, not deleted, so it needs room on the disk."+
            (satisfactory?"":"\n\nThe backup must fit the version of the server. An older server cannot open a newer world."),"Restore",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes)await Begin(b);
    }
    async Task Begin(GameBackup? b)
    {
        if(asking||all.Running||!Number())return;
        asking=true;Offer();Tell(b==null?"Starting the backup…":"Starting the restore…");
        entry=log(b==null?"Back up the world":"Restore the world");mine=true;
        string? problem=null;
        try{await begin(b);}
        catch(Exception ex)when(Known(ex)){problem=ex is InvalidDataException?ex.Message:"The server did not answer. It may still have begun. Open this window again to see.";}
        asking=false;
        if(problem!=null){entry?.Done(problem,true);entry=null;mine=false;if(!IsDisposed){Tell(problem,true);Offer();}return;}
        if(IsDisposed)return;
        clock.Start();
        await Look();
    }
    protected override void Dispose(bool disposing){if(disposing)clock.Dispose();base.Dispose(disposing);}

    internal string TestSaid=>about.Text+"\n"+status.Text;
    internal GameBackup[] TestRows=>all.Backups;
    internal bool TestBusy=>asking||all.Running;
    internal void TestKeep(int n)=>number.Text=n.ToString();
    internal void TestBackup()=>backup.PerformClick();
    internal bool TestRestore(int i){list.SelectedIndices.Clear();list.SelectedIndices.Add(i);if(!restore.Enabled)return false;restore.PerformClick();return true;}
    internal static void CheckUi()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Game backups: "+what);}
        var s=new GameServer("Builders","/home/games/builders","builders","/root/start-builders.sh");
        var on=new GameReading(s,GameState.On,"Modded Minecraft",25565,TimeSpan.FromHours(3),"12.builders","root");
        var day=new DateTime(2026,12,31,20,15,0);
        GameBackupList Of(string state,bool running,params GameBackup[] b)=>new("/root/game-backups/builders-a1b2c3",b,402L<<30,3L<<30,running,false,state);
        GameBackup[] two=[new("20261231-201500_1.21.1.tar.gz",day,"1.21.1",2L<<30),new("20261230-201500.tar.gz",day.AddDays(-1),"",2L<<30)];
        int saved=0;var began=new List<GameBackup?>();
        var next=(on,Of("done "+two[0].File,false,two));
        using var form=new GameBackupsWindow("Builders",5,false,(on,Of("",false,two[1])),()=>Task.FromResult(next),b=>{began.Add(b);return Task.CompletedTask;},n=>{saved=n;return true;},what=>ActivityLog.Begin(ActivityLog.Install,"Check",what),()=>false){Opacity=0,ShowInTaskbar=false};
        form.Show();Application.DoEvents();
        Require(form.TestSaid.Contains("stop the server first")&&form.backup.Enabled&&!form.TestRestore(0),"a running server can be backed up, not restored: "+form.TestSaid);
        form.TestKeep(0);form.TestBackup();Require(began.Count==0&&form.TestSaid.Contains("from 1 to"),"a wrong number");
        form.TestKeep(8);form.TestBackup();Application.DoEvents();
        Require(began is [null]&&saved==8&&form.TestRows.Length==2&&form.TestSaid.Contains("read back without errors"),"a backup: "+form.TestSaid);
        form.list.SelectedIndices.Add(0);Application.DoEvents();
        using(var shot=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(shot,new(Point.Empty,shot.Size));shot.Save("game-backups.local.png");}
        next=(on with{State=GameState.Off,Screen="",Up=null},Of("failed There is not enough free space on the disk.",false,two));
        form.Look().GetAwaiter().GetResult();
        Require(form.restore.Enabled,"a server that is off can be restored");
        next=(next.Item1,Of("running Packing the world",true,two));
        form.TestBackup();Application.DoEvents();
        Require(form.TestSaid.Contains("Packing the world")&&!form.backup.Enabled&&!form.restore.Enabled,"shows how far it is");
        next=(next.Item1,Of("failed There is not enough free space on the disk.",false,two));
        form.Look().GetAwaiter().GetResult();
        Require(form.TestSaid.Contains("not enough free space")&&form.status.ForeColor==Shelf.Amber,"says why it failed");
    }
}
