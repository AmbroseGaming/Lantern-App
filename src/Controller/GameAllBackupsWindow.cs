namespace Lantern;

// All folders with world backups on one system. Those of a deleted server can be deleted here.
internal sealed class GameAllBackupsWindow : SupportForm
{
    readonly DarkList list=new(){MultiSelect=false,Tall=34,Dock=DockStyle.None,AccessibleName="All backups"};
    readonly Label status;
    readonly Button delete;
    readonly Func<Task<GameBackupPlace[]>> read;
    readonly Func<GameBackupPlace,Task> forget;
    GameBackupPlace[] all;
    bool busy;
    internal GameAllBackupsWindow(string system,GameBackupPlace[] first,Func<Task<GameBackupPlace[]>> look,Func<GameBackupPlace,Task> remove):base("All backups",480,760)
    {
        all=first;read=look;forget=remove;
        MinimizeBox=false;StartPosition=FormStartPosition.CenterParent;
        Head(Shelf.Save,"All backups on "+system,"World backups that Lantern made, also of servers that are deleted. They are in game-backups in the home folder of this account.");
        list.SetColumns(("Folder",34,false),("Server",24,false),("Backups",10,true),("Newest",20,false),("Size",12,true));
        list.Cell=(i,column)=>i>=all.Length?("",Color.White):column switch{
            0=>(all[i].Place,Color.White),1=>all[i].Owner==""?("not in the list",FileLook.Amber):(all[i].Owner,FileLook.Muted),2=>(all[i].Count.ToString(),FileLook.Muted),
            3=>(all[i].Last.ToString("g"),FileLook.Muted),_=>(StorageReading.Amount(all[i].Size),FileLook.Muted)};
        list.SelectedIndexChanged+=(_,_)=>Offer();
        Block(list,240,12);
        status=Say("",2,6);
        delete=Shelf.Danger(Make("Delete backups…",async(_,_)=>await Delete()));
        var close=Make("Close",(_,_)=>Close());
        Foot(close,delete);CancelButton=close;
        list.SetCount(all.Length);Offer();
    }
    GameBackupPlace? Picked=>list.Chosen is [var i]&&i<all.Length?all[i]:null;
    void Offer()
    {
        delete.Enabled=!busy&&Picked is {Owner:""};
        if(busy)return;
        status.ForeColor=Shelf.Muted;
        status.Text=all.Length==0?"There are no backups.":Picked is not {} p?"Choose a folder. Together they take "+StorageReading.Amount(all.Sum(a=>a.Size))+".":
            p.Owner!=""?$"{p.Owner} is in the list, so these are kept. Its own Backups window sets how many.":"No server in the list uses these any more.";
    }
    async Task Delete()
    {
        if(Picked is not {Owner:""} p||busy)return;
        if(LanternBox.Show(this,$"Delete {(p.Count==1?"this backup":$"these {p.Count} backups")}?\n\n{p.Place}, newest from {p.Last:g}, {StorageReading.Amount(p.Size)}.\n\nIf the server is deleted too, its world is gone for good.","Delete",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        busy=true;Offer();status.Text="Deleting…";
        string? problem=null;
        try{await forget(p);var next=await read();if(IsDisposed)return;all=next;list.SelectedIndices.Clear();list.SetCount(all.Length);}
        catch(Exception ex)when(ex is OperationCanceledException or TimeoutException or InvalidDataException or IOException or ObjectDisposedException or InvalidOperationException or Renci.SshNet.Common.SshException or System.Net.Sockets.SocketException)
        {problem=ex is InvalidDataException?ex.Message:"The server did not answer. Open this window again to see what is left.";}
        busy=false;
        if(IsDisposed)return;
        Offer();
        if(problem!=null)status.ForeColor=Shelf.Amber;
        status.Text=problem??"Deleted. "+status.Text;
    }
    internal string TestSaid=>status.Text;
    internal bool TestBusy=>busy;
    internal GameBackupPlace[] TestRows=>all;
    internal bool TestDelete(int i){list.SelectedIndices.Clear();list.SelectedIndices.Add(i);if(!delete.Enabled)return false;delete.PerformClick();return true;}
    internal static void CheckUi()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("All game backups: "+what);}
        var day=new DateTime(2026,12,31,20,0,0);
        using var form=new GameAllBackupsWindow("Game server",[new("ftb1-8770bb",2,3L<<30,day,""),new("evo2-a1b2c3",1,1L<<30,day,"Evo")],()=>Task.FromResult(Array.Empty<GameBackupPlace>()),_=>Task.CompletedTask){Opacity=0,ShowInTaskbar=false};
        form.Show();Application.DoEvents();
        Require(!form.delete.Enabled,"nothing chosen");
        Require(!form.TestDelete(1)&&form.TestSaid.Contains("Evo is in the list"),"keeps those of a server that is still there");
        form.list.SelectedIndices.Clear();form.list.SelectedIndices.Add(0);
        Require(form.delete.Enabled,"offers those of a deleted server");
    }
}
