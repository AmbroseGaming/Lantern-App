using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Lantern;

[Flags]
internal enum Outcome { Done=0, MsiFailed=1, Restart=2, SystemLeftovers=4, DataLeft=8, OtherAccount=16, Canceled=32, Failed=64, KeyAtRisk=128, InUse=256 }

static class Program
{
    const string MachineStep="--machine";
    static string Self=>Application.ExecutablePath;

    [STAThread]
    static int Main(string[] args)
    {
        if(args.Length==1&&args[0]=="--self-test")
        {
            try{Removal.Check();UninstallWindow.CheckUi();return 0;}
            catch(Exception ex){File.WriteAllText("uninstall.local.log",ex.ToString());return 1;}
        }
#if !WORKSTATION
        // A test passes a made-up store that the real Controller code wrote.
        if(args.Length==2&&args[0]=="--key-test")
        {
            try{string[] made=File.ReadAllLines(Path.Combine(args[1],"made-up.txt"));KeyWindow.Check(args[1],made[0],made[1],File.ReadAllText(Path.Combine(args[1],"key.txt")),made[2]);return 0;}
            catch(Exception ex){File.WriteAllText("uninstall.local.log",ex.ToString());return 1;}
        }
#endif
        // Writes down what an uninstall would remove, and changes nothing.
        if(args.Length==2&&args[0]=="--list")
        {
            string[] missing=Removal.Closed?["Not checked: some folders can only be read as administrator."]:[];
            File.WriteAllLines(args[1],missing.Concat(Removal.Blocked(shared:Removal.Closed?()=>[]:null).Select(b=>"FIRST: "+b)).Concat(Removal.Find()));
            return 0;
        }
        bool keep=args.Contains("--keep-settings"),quiet=args.Contains("--quiet");
        if(args.Length>=2&&args[0]==MachineStep)
        {
            if(!Role.Administrator)return (int)Outcome.Failed;
            try{return (int)Removal.Machine(args[1],keep);}catch(Exception){return (int)Outcome.Failed;}
        }
        if(args.Length==3&&args[0]==Helper.Step)return Helper.Serve(args[1],args[2]);
#if WORKSTATION
        // A test starts the window without administrator rights and the helper by itself.
        if(args.Length==3&&args[0]=="--window-test"){File.WriteAllText(args[2],UninstallWindow.Try(args[1]));return 0;}
#endif
        if(args.Any(a=>a!="--quiet"&&a!="--keep-settings"))return 87;
        try{if(MoveOut(args))return 0;}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            if(!quiet)MessageBox.Show("The uninstaller could not start from a temporary folder. Nothing was removed.\n\n"+ex.Message,"Lantern");
            return (int)Outcome.Failed;
        }
        // Nobody can swap this file while Windows asks for administrator approval.
        using var pin=new FileStream(Self,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(quiet)return (int)Run(keep,true);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var window=new UninstallWindow();
        Application.Run(window);
        return (int)window.Result;
    }

    // It may sit in a folder that is about to go, or on a network drive that administrators do not see.
    static bool MoveOut(string[] args)
    {
        const string prefix="Lantern-Uninstall-";
        string temp=Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\'),here=Path.GetDirectoryName(Self)!;
        if(Path.GetFileName(here).StartsWith(prefix,StringComparison.Ordinal)&&string.Equals(Path.GetDirectoryName(here),temp,StringComparison.OrdinalIgnoreCase))return false;
        string folder=Path.Combine(temp,prefix+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string copy=Path.Combine(folder,Path.GetFileName(Self));
        File.Copy(Self,copy);
        using var p=Process.Start(new ProcessStartInfo(copy,string.Join(" ",args)){UseShellExecute=false,WorkingDirectory=folder})!;
        // A script that starts this waits for the real end. The installed copy cannot wait, because its own file has to go.
        if(args.Contains("--quiet")&&!Role.Inside(Self,[Role.Installed])){p.WaitForExit();Environment.Exit(p.ExitCode);}
        return true;
    }

    // The administrator step runs first. If it is declined, nothing at all has changed.
    internal static Outcome Run(bool keep,bool copies,Helper? helper=null)
    {
        using var me=WindowsIdentity.GetCurrent();
        string account=me.User!.Value;
        // Checked before anything goes. A key has no other way back.
        // What only an administrator can read is checked by the administrator step, which comes first.
        try{if(Removal.Blocked(!keep,copies,Removal.Closed?()=>[]:null).Any())return Outcome.KeyAtRisk;}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return Outcome.KeyAtRisk;}
        // Read before the firewall rules that lead to them are gone.
        string[] portable=copies?[..Removal.Portable()]:[];
        Outcome result;
        if(Role.Administrator)result=Removal.Machine(account,keep);
        else if(helper!=null)result=helper.Remove(keep);
        else
            try
            {
                using var p=Process.Start(new ProcessStartInfo(Self,$"{MachineStep} {account}{(keep?" --keep-settings":"")}"){UseShellExecute=true,Verb="runas"});
                if(p==null)return Outcome.Failed;
                p.WaitForExit();
                if((p.ExitCode&~511)!=0)return Outcome.Failed;
                result=(Outcome)p.ExitCode;
            }
            catch(Win32Exception ex)when(ex.NativeErrorCode==1223){return Outcome.Canceled;}
        if((result&(Outcome.Failed|Outcome.MsiFailed|Outcome.KeyAtRisk))!=0)return result;
        return result|Removal.Account(keep,portable);
    }
}

internal sealed class UninstallWindow : ToolWindow
{
    readonly TextBox found;
    readonly Label status;
    readonly CheckBox keep,copies;
    readonly Button remove,close;
    bool busy;
    Helper? helper;
    string? testPipe=null;
    string[]? shared;
    internal Outcome Result {get;private set;}=Outcome.Canceled;
    internal UninstallWindow():base("Uninstall "+Role.Name,586)
    {
        Heading("Uninstall Lantern "+Role.Name,Shelf.Bin,true);
        Note("This closes Lantern and removes all of this from this PC. It cannot be undone:",78,24,Shelf.Muted);
        found=new TextBox{AccessibleName="What will be removed",Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,ForeColor=Shelf.Muted,Bounds=new(37,121,486,168),TabStop=false};
        Controls.Add(Shelf.Field(found,Shelf.Strip,38,13,false));
        Note(
#if WORKSTATION
            "Your own Sunshine and Moonlight stay. So do files that were sent to this PC. A connection through Lantern ends now, and the uninstall finishes by itself.",
#else
            "Your own Sunshine and Moonlight stay, so remote access through them keeps working. The release key and files you sent or received stay too.",
#endif
            312,48,Soft);
        keep=new SoftCheck{Text="Keep pairing and settings, because I will install Lantern again",Bounds=new(24,366,512,28)};
        copies=new SoftCheck{Text="Also delete the copy of Lantern that runs from its own folder",Checked=true,Bounds=new(24,398,512,28)};
        Controls.Add(keep);Controls.Add(copies);
        status=Note("",436,84,Accent);
        remove=Shelf.Danger(Make("Uninstall",330,528,206,true));
        close=Make("Cancel",202,528,114,false);
        keep.CheckedChanged+=(_,_)=>ShowFound();
        copies.CheckedChanged+=(_,_)=>ShowFound();
        remove.Click+=async(_,_)=>{if(Removal.Closed&&helper==null)await Ask();else await Start();};
        Shown+=async(_,_)=>{if(Removal.Closed&&Opacity>0)await Ask();};
        Disposed+=(_,_)=>helper?.Dispose();
        close.Click+=(_,_)=>Close();
        FormClosing+=(_,e)=>{if(busy)e.Cancel=true;};
        bool more=Removal.Portable().Any();
        copies.Visible=more;
        if(!more)
        {
            foreach(Control c in new Control[]{status,remove,close})c.Top-=32;
            ClientSize=new(ClientSize.Width,ClientSize.Height-32);
        }
        ShowFound();
    }
    // One approval, before the list. The helper then answers for the closed folders and does the administrator step.
    async Task Ask()
    {
        busy=true;remove.Enabled=close.Enabled=keep.Enabled=copies.Enabled=false;
        status.Text="Windows asks for administrator approval, because only administrators can read some of Lantern's folders.";
        string problem="";
        try
        {
            string? pipe=testPipe;
            var (made,lines)=await Task.Run(()=>{var h=Helper.Start(pipe);try{return (h,h.Look());}catch{h.Dispose();throw;}});
            helper=made;shared=lines;
        }
        catch(Win32Exception ex)when(ex.NativeErrorCode==1223){problem="Windows did not get administrator approval. Nothing was changed.";}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or Win32Exception or TimeoutException or InvalidOperationException){problem="The list could not be read as administrator. Nothing was changed.";}
        busy=false;
        close.Enabled=keep.Enabled=copies.Enabled=true;
        remove.Text=helper==null?"Ask again":"Uninstall";
        status.Text=problem;
        ShowFound();
    }
    void ShowFound()
    {
        // Nothing can be uninstalled from a list that is not complete.
        if(Removal.Closed&&shared==null)
        {
            found.Lines=["The list appears here after administrator approval."];
            remove.Enabled=!busy;
            return;
        }
        string[] items;
        bool whole=true;
        try{items=[..Removal.Blocked(!keep.Checked,copies.Checked,shared==null?null:()=>shared).Select(b=>"FIRST: "+b),..Removal.Find(!keep.Checked,copies.Checked)];}catch(Exception ex){whole=false;items=["The list could not be read, so nothing can be removed: "+ex.Message];}
        remove.Enabled=whole&&!busy;
        found.Lines=items.Length==0?["Nothing of Lantern "+Role.Name+" was found for this Windows account."]:items;
    }
    async Task Start()
    {
#if !WORKSTATION
        // The uninstall itself takes a second click, so there is time to try the saved file.
        bool unsaved;
        try{unsaved=!keep.Checked&&Removal.UnsavedKeys().Count>0;}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){status.Text="A saved sign-in could not be read. Nothing was removed. "+ex.Message;ShowFound();return;}
        if(unsaved)
        {
            using var save=new KeyWindow(Removal.Local,Removal.UnsavedKeys(),Removal.Going());
            bool saved=save.ShowDialog(this)==DialogResult.OK&&Removal.UnsavedKeys().Count==0;
            status.Text=saved?"The SSH key is saved and checked. Try signing in to the server with that file. Then choose Uninstall again.":"Nothing was removed. The SSH key stays in Lantern.";
            ShowFound();
            return;
        }
#endif
        busy=true;remove.Enabled=close.Enabled=keep.Enabled=copies.Enabled=false;
        status.Text="Removing Lantern. This can take a few minutes…";
        bool keeping=keep.Checked,folders=copies.Checked;
        try{Result=await Task.Run(()=>Program.Run(keeping,folders,helper));}catch(Exception){Result=Outcome.Failed;}
        busy=false;
        close.Enabled=true;
        status.Text=Describe(Result,keeping);
        // After a stop, the closed folders are looked at again.
        if(helper!=null)try{shared=await Task.Run(helper.Look);}catch(Exception ex)when(ex is IOException or InvalidOperationException){}
        ShowFound();
        if((Result&(Outcome.Canceled|Outcome.Failed|Outcome.MsiFailed|Outcome.KeyAtRisk))!=0){keep.Enabled=copies.Enabled=true;return;}
        close.Text="Close";
        remove.Visible=false;
    }
    internal static string Describe(Outcome result,bool keeping)
    {
        if((result&Outcome.Canceled)!=0)return "Windows did not get administrator approval. Nothing was changed.";
        if((result&Outcome.InUse)!=0)return "Nothing was removed. Another program has a file of Lantern in use, so it could not be checked for an SSH key. Restart this PC and try again.";
        if((result&Outcome.KeyAtRisk)!=0)return "Nothing was removed, because an SSH key could be lost. See the list above.";
        if((result&Outcome.Failed)!=0)return "The uninstall stopped before it finished. Try again.";
        if((result&Outcome.MsiFailed)!=0)return "Windows could not remove the program. Pairing and settings were kept. Restart this PC and try again.";
        var lines=new List<string>{$"Lantern {Role.Name} is removed."+(keeping?" Pairing and settings were kept.":"")};
        if((result&Outcome.Restart)!=0)lines.Add("Restart this PC to finish.");
        if((result&(Outcome.SystemLeftovers|Outcome.DataLeft))!=0)lines.Add("What is still listed above could not be removed. Restart this PC and run this again.");
        if((result&Outcome.OtherAccount)!=0)lines.Add("Another Windows account on this PC has Lantern settings of its own. Sign in there and run this again.");
        return string.Join(" ",lines);
    }
#if WORKSTATION
    // Uses the real window, and the helper that the test starts. Reports what a person would see.
    internal static string Try(string pipe)
    {
        WindowsFormsSynchronizationContext.AutoInstall=false;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        void Finish(Task task){while(!task.IsCompleted){Application.DoEvents();System.Threading.Thread.Sleep(10);}task.GetAwaiter().GetResult();}
        using var form=new UninstallWindow{Opacity=0,ShowInTaskbar=false,testPipe=pipe};
        form.Show();
        var log=new List<string>{"admin="+Role.Administrator,"closed="+Removal.Closed,"before="+string.Join("|",form.found.Lines)};
        // Without the helper, the uninstall itself must refuse as well.
        log.Add("reads="+(Removal.Closed&&Throws(()=>Removal.Blocked().ToArray())?"denied":"allowed"));
        Finish(form.Ask());
        log.Add("ready="+(form.remove.Enabled&&form.remove.Text=="Uninstall"));
        log.Add("list="+string.Join("|",form.found.Lines));
        if(form.remove.Enabled)Finish(form.Start());
        log.Add("result="+(int)form.Result);
        log.Add("status="+form.status.Text);
        return string.Join("\r\n",log);
    }
    static bool Throws(Action a){try{a();return false;}catch(UnauthorizedAccessException){return true;}}
#endif
    internal static void CheckUi()
    {
        using var form=new UninstallWindow{Opacity=0,ShowInTaskbar=false};
        form.Show();
        // A list that cannot be read must leave Uninstall off.
        form.shared=null;
        if(!Removal.Closed)
        {
            Removal.Break=true;form.ShowFound();bool off=!form.remove.Enabled;Removal.Break=false;form.ShowFound();
            if(!off||!form.remove.Enabled)throw new InvalidOperationException("Uninstall stays off without a list");
        }
        if(form.keep.Checked||!form.found.ReadOnly)throw new InvalidOperationException("Uninstall window defaults");
#if WORKSTATION
        form.found.Lines=["Lantern Workstation 0.36.0, installed for everyone on this PC","Remote access service",@"C:\ProgramData\Lantern.Agent (pairing, close password, session history and chat)"];
#else
        form.found.Lines=["Lantern Controller 0.36.0, installed for everyone on this PC","Firewall rules of Lantern",@"C:\Users\Sample\AppData\Local\Lantern (pairings, owner password, SSH sign-ins, activity log, chat and settings)"];
#endif
        form.Picture("uninstall.local.png");
        if(!Describe(Outcome.Done,true).Contains("kept")||Describe(Outcome.Done,false).Contains("kept")||!Describe(Outcome.Canceled,false).Contains("Nothing"))throw new InvalidOperationException("Uninstall results");
    }
}
