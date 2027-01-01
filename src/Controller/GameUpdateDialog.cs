namespace Lantern;

// Which version a server should get. Nothing happens on the system before the summary is confirmed.
internal sealed class GameUpdateDialog : SupportForm
{
    internal GameUpdate? Result;
    internal bool Undo;
    readonly SoftChoice? version;
    readonly Label status;
    readonly Button? update,undo;
    bool busy;
    // stop says why nothing can be done now, or is empty. undoing says what an undo brings back, or is empty.
    internal GameUpdateDialog(string name,string installed,string about,(string Shown,Func<Task<(GameUpdate What,string Plan)>> Ask)[] newer,string stop,string undoing):base("Update "+name,520)
    {
        StartPosition=FormStartPosition.CenterParent;MinimizeBox=false;
        Head(GameWindow.Glyph,"Update "+name,"Installed: "+installed);
        if(newer.Length>0)
        {
            Say(newer.Length==1?"A newer version is available":$"{newer.Length} newer versions are available",1,2);
            version=Block(new SoftChoice{AccessibleName="Version"},38,12);
            version.Items.AddRange([..newer.Select(n=>n.Shown)]);version.SelectedIndex=0;
            Say(about,4,8);
        }
        else Say("This is the newest version.",1,8);
        if(undoing!="")Say("The last update can be undone. "+undoing,3,8);
        status=Say("",3,6);
        if(stop!=""){status.ForeColor=Shelf.Amber;status.Text=stop;}
        var close=Make(newer.Length>0?"Cancel":"Close",(_,_)=>DialogResult=DialogResult.Cancel,newer.Length==0);
        var row=new List<Button>{close};
        if(undoing!="")
        {
            undo=Make("Undo last update…",(_,_)=>{
                if(LanternBox.Show(this,$"Undo the last update of {name}?\n\n{undoing}\n\nWhat was built and found since then is not in that world. It is moved aside in the folder of the server, not deleted.","Undo",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                Undo=true;DialogResult=DialogResult.OK;
            });
            undo.Enabled=stop=="";row.Add(undo);
        }
        if(newer.Length>0)
        {
            update=Make("Next",async(_,_)=>{
                if(busy)return;
                busy=true;update!.Enabled=false;status.ForeColor=Shelf.Muted;status.Text="Checking…";
                try
                {
                    var (what,plan)=await newer[Math.Max(0,version!.SelectedIndex)].Ask();
                    if(IsDisposed||DialogResult!=DialogResult.None)return;
                    status.Text="";
                    if(LanternBox.Show(this,$"Update {name}?\n\n{plan}","Update",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                    Result=what;DialogResult=DialogResult.OK;
                }
                catch(InvalidDataException ex){if(!IsDisposed){status.ForeColor=Shelf.Amber;status.Text=ex.Message;}}
                catch(OperationCanceledException){if(!IsDisposed){status.ForeColor=Shelf.Amber;status.Text="The connection has ended.";}}
                finally{busy=false;if(!IsDisposed)update!.Enabled=true;}
            },true);
            update.Enabled=stop=="";row.Add(update);AcceptButton=update;
        }
        Foot([..row]);CancelButton=close;
    }
    internal string TestSaid=>status.Text;
    internal string TestVersions=>version==null?"":string.Join("|",version.Items.Cast<object>());
    internal bool TestReady=>!busy;
    internal bool TestCan=>update is {Enabled:true};
    internal bool TestUndo(){if(undo is not {Enabled:true})return false;undo.PerformClick();return true;}
    internal void Try(int i){version!.SelectedIndex=i;update!.PerformClick();}
    internal static void CheckUi()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Update a server: "+what);}
        int asked=0;
        (string,Func<Task<(GameUpdate,string)>>) Of(string v)=>(v,()=>{asked++;throw new InvalidDataException("No room for "+v);});
        using var form=new GameUpdateDialog("Builders","StoneBlock 1.11.3","The world is backed up first.",[Of("1.11.7"),Of("1.11.5")],"","It goes back to 1.11.1."){Opacity=0,ShowInTaskbar=false};
        form.Show();Application.DoEvents();
        using(var shot=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(shot,new(Point.Empty,shot.Size));shot.Save("game-update.local.png");}
        Require(form.TestVersions=="1.11.7|1.11.5"&&form.TestCan&&form.undo is {Enabled:true},"offers what is newer");
        form.Try(1);Require(asked==1&&form.TestSaid=="No room for 1.11.5"&&form.Result==null&&form.TestCan,"says why it cannot be done: "+form.TestSaid);
        using var on=new GameUpdateDialog("Builders","1.21.1","About",[Of("1.21.11")],"It is running. Stop it first.",""){Opacity=0,ShowInTaskbar=false};
        on.Show();Require(!on.TestCan&&on.TestSaid.Contains("Stop it first")&&!on.TestUndo(),"not while it runs");
        using var none=new GameUpdateDialog("Builders","1.21.11","",[],"",""){Opacity=0,ShowInTaskbar=false};
        none.Show();Require(none.update==null&&none.undo==null&&none.TestVersions=="","nothing newer");
    }
}
