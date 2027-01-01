#if !WORKSTATION
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Lantern;

// Gets SSH keys out of Lantern into files that the owner chooses, before an uninstall may delete them.
internal sealed class KeyWindow : ToolWindow
{
    readonly string local;
    readonly List<SavedKeys.Entry> entries;
    readonly string[] going;
    readonly TextBox secret,phrase;
    readonly SoftCheck recovery;
    readonly Label status;
    readonly Button save,have,done;
    internal KeyWindow(string local,List<SavedKeys.Entry> entries,string[] going):base("Save your SSH key",506)
    {
        this.local=local;this.entries=entries;this.going=going;
        Heading("Save your SSH key first",Shelf.Key);
        Note("Lantern holds a copy of the key for "+string.Join(", ",entries)+". If you no longer have the original file, this is your only one. The uninstall waits until the key is in a file outside Lantern.",78,66,Shelf.Muted);
        Note("Owner password",152,22,Soft);
        secret=new TextBox{AccessibleName="Owner password",UseSystemPasswordChar=true,MaxLength=200,Bounds=new(37,186,486,18),ForeColor=Color.White};
        Controls.Add(Shelf.Field(secret));
        recovery=new SoftCheck{Text="Use my recovery code instead",Bounds=new(24,226,512,28)};
        recovery.CheckedChanged+=(_,_)=>secret.UseSystemPasswordChar=!recovery.Checked;
        Controls.Add(recovery);
        status=Note("",264,80,Accent);
        phrase=new TextBox{AccessibleName="Key passphrase",ReadOnly=true,Visible=false,Bounds=new(37,360,486,18),ForeColor=Color.White};
        Controls.Add(Shelf.Field(phrase));
        save=Make("Save the key as…",330,404,206,true);
        have=Make("I still have the file…",124,404,194,false);
        done=Make("Cancel",422,450,114,false);
        save.Click+=async(_,_)=>await Go(e=>{
            using var pick=new SaveFileDialog{Title="Save the SSH key for "+e,FileName="ssh-key-"+string.Concat(e.Address.Select(c=>char.IsLetterOrDigit(c)||c=='.'?c:'-')),Filter="All files|*.*",OverwritePrompt=false,
                InitialDirectory=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)};
            return pick.ShowDialog(this)==DialogResult.OK?pick.FileName:null;
        });
        have.Click+=async(_,_)=>await Go(e=>{
            using var pick=new OpenFileDialog{Title="Choose your file with the SSH key for "+e,Filter="All files|*.*",CheckFileExists=true};
            return pick.ShowDialog(this)==DialogResult.OK?pick.FileName:null;
        });
        done.Click+=(_,_)=>DialogResult=entries.Count==0?DialogResult.OK:DialogResult.Cancel;
    }
    async Task Go(Func<SavedKeys.Entry,string?> choose)
    {
        save.Enabled=have.Enabled=done.Enabled=false;
        status.Text="Checking…";
        try
        {
            string text=secret.Text;bool code=recovery.Checked;
            using var opener=await Task.Run(()=>SavedKeys.Opener.With(local,text,code));
            if(opener==null){status.Text=code?"That recovery code does not match.":"That password does not match.";return;}
            var places=new List<string>();
            foreach(var e in entries.ToArray())
            {
                var (key,pass)=opener.Open(e);
                if(choose(e) is not {} path){status.Text="Not saved yet. Nothing was removed.";return;}
                SavedKeys.Keep(e,key,path,going);
                places.Add(path);
                entries.Remove(e);
                if(pass is {Length:>0})
                {
                    phrase.Visible=true;
                    phrase.Text=phrase.TextLength>0?phrase.Text+"    "+pass:pass;
                }
            }
            secret.Clear();
            status.Text="Checked: "+string.Join(", ",places)+" holds the key. Keep a second copy on another drive."+(phrase.Visible?" It needs this passphrase, so write it down:":"");
            done.Text="Continue";
        }
        catch(Exception ex)when(ex is InvalidDataException or IOException or UnauthorizedAccessException or CryptographicException or ArgumentException or NotSupportedException)
        {
            status.Text=ex is CryptographicException?"Windows could not open what Lantern saved for this account. Nothing was removed.":ex.Message;
        }
        finally{done.Enabled=true;save.Enabled=have.Enabled=entries.Count>0;}
    }
    // Drives the real window with a made-up store. Needs a folder from Lantern's own self-test.
    internal static void Check(string home,string password,string recovery,string key,string pass)
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("SSH key: "+what);}
        string local=Path.Combine(home,"Lantern"),outside=Path.Combine(home,"outside");
        Directory.CreateDirectory(outside);
        var entries=SavedKeys.Unsaved(local);
        Require(entries.Count==1&&SavedKeys.Risky(local),"finds the saved key");
        Require(!Removal.CheckClear(local)&&File.Exists(Path.Combine(local,SavedKeys.SignIns))&&File.Exists(Path.Combine(local,@"Pairing\Controller.bin")),"the store and its pairing file stay while the key is unsaved");
        // Without a real message loop, Windows Forms would continue on another thread.
        WindowsFormsSynchronizationContext.AutoInstall=false;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        using var form=new KeyWindow(local,entries,[local]){Opacity=0,ShowInTaskbar=false};
        form.Show();
        void Try(string text,bool code,string? path)
        {
            form.secret.Text=text;form.recovery.Checked=code;
            var task=form.Go(_=>path);
            while(!task.IsCompleted){Application.DoEvents();System.Threading.Thread.Sleep(5);}
            task.GetAwaiter().GetResult();
        }
        string target=Path.Combine(outside,"key");
        Try(password,false,target);
        Require(form.entries.Count==1&&!File.Exists(target)&&form.status.Text.Contains("temporary"),"never saves into the temporary folder");
        SavedKeys.AllowTemp=true; // This test lives in there itself.
        Try("wrong password",false,target);
        Require(form.entries.Count==1&&!File.Exists(target)&&form.status.Text.Contains("does not match"),"a wrong password saves nothing");
        Try(password,false,null);
        Require(form.entries.Count==1&&SavedKeys.Risky(local),"no file, no uninstall");
        Try(password,false,Path.Combine(local,"key"));
        Require(form.entries.Count==1&&!File.Exists(Path.Combine(local,"key")),"never saves into a folder that goes");
        string other=Path.Combine(outside,"other");File.WriteAllText(other,"something else");
        Try(password,false,other);
        Require(form.entries.Count==1&&File.ReadAllText(other)=="something else","never replaces another file");
        Try(recovery,true,target);
        Require(form.entries.Count==0,"the recovery code opens the key: "+form.status.Text);
        Require(File.ReadAllText(target)==key,"the saved file is the same key");
        Require(form.phrase.Text==pass&&form.phrase.Visible,"shows the passphrase once");
        Require(!SavedKeys.Risky(local),"a saved key is safe");
        form.Picture("key.local.png");
        File.WriteAllText(target,key+"x");
        Require(SavedKeys.Risky(local)&&!Removal.CheckClear(local),"a changed file does not count");
        File.Delete(target);
        Require(SavedKeys.Risky(local),"a file that is gone does not count");
        // A copy with other line ends is the same key.
        File.WriteAllText(target,key.Replace("\n","\r\n"));
        form.entries.AddRange(SavedKeys.Unsaved(local));
        Try(password,false,target);
        Require(form.entries.Count==0&&!SavedKeys.Risky(local),"the owner's own file counts when it holds the same key");
        string broken=Path.Combine(local,SavedKeys.SignIns+".unreadable-1");File.WriteAllText(broken,"{");
        Require(SavedKeys.Risky(local)&&!Removal.CheckClear(local),"a damaged store stays");
        File.Delete(broken);
        Require(Removal.CheckClear(local)&&!Directory.Exists(local)&&File.Exists(target),"the uninstall goes on once the key is safe");
        SavedKeys.AllowTemp=false;
    }
}
#endif
