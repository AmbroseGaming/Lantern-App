namespace Lantern;

// Satisfactory does not save when it is ended, so its own interface has to save first. That needs the admin password of the server.
internal sealed class GameStopDialog : SupportForm
{
    // What was typed. Null stops without saving.
    internal string? Secret;
    readonly TextBox secret;
    readonly Label status;
    readonly Button save,force;
    internal GameStopDialog(string name,string what,string age):base(what+" "+name,480)
    {
        StartPosition=FormStartPosition.CenterParent;MinimizeBox=false;ShowInTaskbar=false;
        Head(Shelf.Warn,$"{what} {name}?","Satisfactory does not save by itself when it stops. Lantern can save first with the admin password that you chose in the game when you claimed this server. "+age,Shelf.Amber,Shelf.DarkAmber);
        secret=Input("Admin password of the server",true);secret.MaxLength=200;
        status=Say("Lantern does not keep the password.",2,6);
        save=Make("Save and "+what.ToLowerInvariant(),(_,_)=>{
            if(secret.TextLength==0){status.ForeColor=Shelf.Amber;status.Text="Type the admin password, or choose Without saving.";return;}
            Secret=secret.Text;secret.Clear();DialogResult=DialogResult.OK;
        },true);
        force=Shelf.Danger(Make("Without saving",(_,_)=>{
            if(LanternBox.Show(this,$"{what} {name} without saving?\n\nEverything since the last save is lost. {age}",what,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes){Secret=null;DialogResult=DialogResult.OK;}
        }));
        var cancel=Make("Cancel",(_,_)=>DialogResult=DialogResult.Cancel);
        Foot(cancel,force,save);AcceptButton=save;CancelButton=cancel;
        Shown+=(_,_)=>secret.Focus();
    }
    internal void Try(string? text){if(text==null)force.PerformClick();else{secret.Text=text;save.PerformClick();}}
    internal static void CheckUi()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Stop a game: "+what);}
        using var form=new GameStopDialog("Factory","Restart","The last save is 4 minutes old."){Opacity=0,ShowInTaskbar=false};
        form.Show();Application.DoEvents();
        form.Try("");Require(form.DialogResult==DialogResult.None&&form.status.Text.Contains("Without saving"),"nothing without a password");
        form.Try("x y");Require(form.DialogResult==DialogResult.OK&&form.Secret=="x y"&&form.secret.Text=="","takes the password once");
    }
}
