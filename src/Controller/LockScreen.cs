using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Lantern;

// Covers the whole Controller window while Lantern is locked. Everything else is hidden or closed, so there is
// nothing to read or use before the owner password or the recovery code.
internal sealed class LockScreen : Panel
{
    readonly Panel card=new(){Size=new(420,344)};
    readonly TextBox secret=new(){UseSystemPasswordChar=true,MaxLength=200,AccessibleName="Owner password",BorderStyle=BorderStyle.None,ForeColor=Color.White};
    readonly SoftCheck recovery=new(){Text="Use my recovery code instead",ForeColor=Shelf.Muted};
    readonly Label status=new(){ForeColor=Color.FromArgb(255,191,98),UseMnemonic=false};
    readonly Label about=new(){ForeColor=Color.Gainsboro,UseMnemonic=false};
    readonly SoftButton go=new(){Text="Unlock"},restore=new(){Text="Restore a backup…",Visible=false};
    readonly Func<string,bool,Task<string?>> unlock;
    bool busy;
    // Unlock returns what went wrong, or null.
    internal LockScreen(Func<string,bool,Task<string?>> unlock,Action restoring,Icon? icon)
    {
        this.unlock=unlock;
        Dock=DockStyle.Fill;BackColor=Color.FromArgb(17,18,26);Visible=false;
        void Add(Control c,int x,int y,int w,int h){c.SetBounds(x,y,w,h);card.Controls.Add(c);}
        if(icon!=null)Add(new PictureBox{Image=icon.ToBitmap(),SizeMode=PictureBoxSizeMode.CenterImage},186,0,48,48);
        Add(new Label{Text="Lantern is locked",Font=new Font("Segoe UI",18,FontStyle.Bold),ForeColor=Color.White,TextAlign=ContentAlignment.MiddleCenter},0,54,420,40);
        about.TextAlign=ContentAlignment.TopCenter;
        Add(about,0,98,420,48);
        Add(secret,54,160,312,18);
        Shelf.Field(secret,null,40,14);
        Add(recovery,98,200,240,28);
        Add(go,40,240,340,40);
        Shelf.Primary(go).Font=new Font("Segoe UI",10,FontStyle.Bold);
        Add(restore,40,240,340,40);
        status.TextAlign=ContentAlignment.TopCenter;
        Add(status,0,290,420,48);
        Controls.Add(card);
        recovery.CheckedChanged+=(_,_)=>{secret.UseSystemPasswordChar=!recovery.Checked;Shelf.Hint(secret,recovery.Checked?"Recovery code":"Owner password");secret.Focus();};
        secret.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;Try();}};
        go.Click+=(_,_)=>Try();
        restore.Click+=(_,_)=>restoring();
        Resize+=(_,_)=>Center();
    }
    void Center()=>card.Location=new(Math.Max(0,(Width-card.Width)/2),Math.Max(0,(Height-card.Height)/2));
    // A damaged profile can never be unlocked, so only then a backup may take its place from here.
    internal void Display(bool damaged)
    {
        secret.Clear();recovery.Checked=false;status.Text="";
        about.Text=damaged?"The saved pairings cannot be opened with this Windows account. A backup can replace them.":"Enter the owner password to use Lantern.";
        restore.Visible=damaged;
        secret.Visible=recovery.Visible=go.Visible=!damaged;
        Visible=true;BringToFront();Center();
        secret.Focus();
    }
    internal void Type(){if(Visible&&secret.Visible)secret.Focus();}
    async void Try()
    {
        if(busy||secret.TextLength==0)return;
        string text=secret.Text;
        busy=true;go.Enabled=secret.Enabled=recovery.Enabled=false;status.Text="Checking…";
        try
        {
            string? wrong=await unlock(text,recovery.Checked);
            if(!IsDisposed)status.Text=wrong??"";
        }
        finally
        {
            busy=false;
            if(!IsDisposed){go.Enabled=secret.Enabled=recovery.Enabled=true;secret.Clear();secret.Focus();}
        }
    }
    internal static void CheckUi()
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Lock screen: "+what);}
        var asked=new List<(string,bool)>();
        bool restored=false;
        using var form=new Form{Opacity=0,ShowInTaskbar=false,ClientSize=new(900,560),Font=new Font("Segoe UI",10)};
        LockScreen? made=null;
        using var screen=made=new LockScreen((text,code)=>{asked.Add((text,code));if(text=="right one"){made!.Visible=false;return Task.FromResult<string?>(null);}return Task.FromResult<string?>("That password does not match.");},()=>restored=true,SystemIcons.Shield);
        form.Controls.Add(screen);form.Show();
        screen.Display(false);
        Require(screen.secret.UseSystemPasswordChar&&screen.go.Visible&&!screen.restore.Visible,"asks for the password only");
        screen.go.PerformClick();
        Require(asked.Count==0,"needs a password");
        screen.secret.Text="wrong one";screen.go.PerformClick();
        Require(screen.Visible&&screen.status.Text!=""&&screen.secret.Text=="","a wrong password opens nothing");
        using(var shot=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));shot.Save("locked.local.png");}
        screen.recovery.Checked=true;screen.secret.Text="right one";screen.go.PerformClick();
        Require(!screen.Visible&&asked is [("wrong one",false),("right one",true)],"opens");
        screen.Display(true);
        Require(!screen.go.Visible&&screen.restore.Visible,"offers a backup for a damaged profile");
        screen.restore.PerformClick();
        Require(restored,"restores");
    }
}

sealed partial class Dashboard
{
    LockScreen? gate;
    // An owner password exists, so Lantern is either unlocked or closed off.
    bool guarded;
    // Not the panel's Visible, which is also false while the window is in the tray.
    bool covered;
    void InitLock()
    {
        gate=new(Unlock,()=>RestoreBackup(true),Icon);
        Controls.Add(gate);
        void Changed()=>OnWindow(FollowLock);
        OwnerLock.Changed+=Changed;
        Disposed+=(_,_)=>OwnerLock.Changed-=Changed;
        bool damaged=false;
        if(File.Exists(Path.Combine(Profiles,PairLink.Role+".bin")))
        {
            try{using var link=new PairLink(Profiles);guarded=link.Protected;}
            // Another Lantern window has it open. That one is not a reason to show anything here.
            catch(IOException){guarded=true;}
            catch(Exception ex)when(ex is not OutOfMemoryException){guarded=damaged=true;}
        }
        if(guarded)Cover(damaged);
    }
    void Cover(bool damaged=false)
    {
        if(gate==null)return;
        covered=true;
        lockStop.Cancel();lockStop=new();
        content.Visible=false;
        gate.Display(damaged);
        if(lockItem!=null)lockItem.Enabled=false;
    }
    void FollowLock()
    {
        if(gate==null||IsDisposed||StartAgain)return;
        if(!OwnerLock.Unlocked){if(guarded&&!covered){HideWindows();Cover();}return;}
        guarded=true;
        if(lockItem!=null)lockItem.Enabled=true;
        if(!covered)return;
        covered=false;
        gate.Visible=false;
        content.Visible=true;
        SwitchView(View.Targets);
        ReadAllStorage();
        int waiting=machines.Where(m=>m.Peer!=null).Sum(m=>Unread(m.Peer!));
        status.Text="Lantern is unlocked."+(waiting==0?"":waiting==1?" There is a new message.":$" There are {waiting} new messages.");
    }
    async Task<string?> Unlock(string secret,bool code)
    {
        try
        {
            bool right=await Task.Run(async()=>{
                // A session that has just ended may still have the profile open.
                for(int i=0;;i++)
                    try{using var link=new PairLink(Profiles);return link.Unlock(secret,code);}
                    catch(IOException)when(i<20){await Task.Delay(150);}
            });
            Note(Environment.MachineName,right?"Lantern unlocked":"Unlocking Lantern refused",(right?"With the ":"Wrong ")+(code?"recovery code":"owner password"),!right);
            if(right)FollowLock();
            return right?null:code?"That recovery code does not match.":"That password does not match.";
        }
        catch(IOException){return "Lantern's saved pairings are in use. Close other Lantern windows and try again.";}
        catch(Exception ex)when(ex is not OutOfMemoryException){return "The saved pairings cannot be opened right now.";}
    }
    void LockFleet(string why="With the Lock Lantern button")
    {
        if(covered)return;
        if(!guarded&&!OwnerLock.Unlocked){status.Text="There is no owner password yet. Add a system first, and Lantern asks for one.";return;}
        // The recovery code is shown only once. It has to be written down first.
        if(Application.OpenForms.Cast<Form>().Any(f=>f is OwnerDialog.RecoveryDialog))return;
        Note(Environment.MachineName,"Lantern locked",why);
        testing?.Cancel();
        EndLinuxSessions();
        StopStorage();
        OwnerLock.Lock();
        guarded=true;
        HideWindows();
        Cover();
    }

    delegate bool EachWindow(nint window,nint data);
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint thread,EachWindow each,nint data);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassNameW(nint window,[Out] char[] name,int size);
    [DllImport("user32.dll")] static extern nint GetDlgItem(nint window,int id);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint window,uint message,nint w,nint l);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint window,int how);
    // Nothing of an open window stays readable. Sessions close their own windows as they end.
    void HideWindows()
    {
        actions.Close();
        // Questions and file pickers of Windows itself. Cancel, or No where there is no Cancel.
        EnumThreadWindows(GetCurrentThreadId(),(w,_)=>{
            var name=new char[16];
            int n=GetClassNameW(w,name,name.Length);
            if(new string(name,0,n)=="#32770"){ShowWindow(w,0);PostMessageW(w,0x111,GetDlgItem(w,7)!=0&&GetDlgItem(w,2)==0?7:2,0);}
            return true;
        },0);
        foreach(var form in Application.OpenForms.Cast<Form>().Where(f=>f!=this).Reverse().ToArray())
        {
            // A window that still has to stop something closes by itself right after that.
            form.Opacity=0;
            // One that is still sending hides and stays.
            if(form.Modal||form.Visible&&form is ChatWindow or ActivityWindow or HealthWindow or UpdateWindow or StageWindow)form.Close();
        }
    }
    [StructLayout(LayoutKind.Sequential)] struct LastInput{public int Size;public uint Time;}
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);
    // Someone is reading or typing in one of Lantern's windows.
    static bool InUse()
    {
        var last=new LastInput{Size=Marshal.SizeOf<LastInput>()};
        return Form.ActiveForm!=null&&GetLastInputInfo(ref last)&&unchecked((uint)Environment.TickCount-last.Time)<60_000;
    }
    // The real window with a throwaway profile. It is never shown, so it asks nothing and listens to nothing.
    internal static void TestStart()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Starting locked: "+what);}
        string root=Directory.CreateTempSubdirectory("LanternStart").FullName;
        sample=Path.Combine(root,"Pairing");
        try
        {
            using(var fresh=new Dashboard(true)){_=fresh.Handle;Require(!fresh.covered&&FirstStart(),"a new Controller is open, so it can be set up or restored");}
            using(var link=new PairLink(sample))link.Protect("throwaway owner");
            OwnerLock.Lock();
            using(var window=new Dashboard(true))
            {
                _=window.Handle;
                Require(window.covered&&!window.lockItem!.Enabled,"covers everything from the start");
                string? Try(string secret){var t=window.Unlock(secret,false);while(!t.IsCompleted){Application.DoEvents();Thread.Sleep(5);}return t.Result;}
                Require(Try("wrong password")!=null&&window.covered&&!OwnerLock.Unlocked,"a wrong password");
                Require(Try("throwaway owner")==null&&!window.covered&&window.lockItem.Enabled&&window.view==View.Targets,"the right password");
                window.Hide();window.LockFleet("Self-test");
                Require(window.covered&&ActivityLog.Read()[^1].What=="Lantern locked","locks from the tray");
            }
            File.WriteAllBytes(Path.Combine(sample,PairLink.Role+".bin"),[1,2,3]);
            using(var broken=new Dashboard(true)){_=broken.Handle;Require(broken.covered,"a damaged profile stays closed");}
        }
        finally{sample=null;OwnerLock.Lock();Looks.Shut();ActivityLog.Shut();Directory.Delete(root,true);}
    }
    internal void TestLock()
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Locking: "+what);}
        gate=new((_,_)=>Task.FromResult<string?>("no"),()=>{},Icon);
        Controls.Add(gate);
        var (_,key,_)=OwnerLock.Create("throwaway owner");
        OwnerLock.Adopt(key);
        FollowLock();
        Require(content.Visible&&!covered&&guarded,"open while unlocked");
        using var chat=new ChatWindow("Sample",_=>null,()=>{}){Opacity=0,ShowInTaskbar=false};
        chat.Show();
        using var asking=new System.Windows.Forms.Timer{Interval=200};
        asking.Tick+=(_,_)=>{asking.Stop();LockFleet("Self-test");};
        asking.Start();
        // From the tray icon, Lantern can lock behind a window that waits for an answer.
        using(var modal=new Form{Opacity=0,ShowInTaskbar=false})Require(modal.ShowDialog(this)==DialogResult.Cancel,"closes a waiting window");
        Require(!OwnerLock.Unlocked&&covered&&!content.Visible&&chat.IsDisposed,"covers everything");
        SwitchView(View.Targets);
        Require(!content.Visible&&covered,"stays covered");
        OwnerLock.Adopt(OwnerLock.Create("throwaway owner").Key);
        FollowLock();
        Require(!covered&&content.Visible,"opens again");
        OwnerLock.Lock();
        gate.Dispose();gate=null;guarded=false;
    }
}
