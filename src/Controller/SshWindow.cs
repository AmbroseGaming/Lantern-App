using Renci.SshNet;

namespace Lantern;

internal sealed class SshSignInDialog : SupportForm
{
    readonly SshSystem system;
    string? accepted;
    readonly CancellationTokenSource closing=new();
    readonly TextBox user,password,phrase;
    readonly RadioButton byKey,byPassword;
    readonly Label keyName,status;
    readonly Button choose,ok;
    string? key;
    internal SshSignIn? Result;
    internal string About="";
    // A NAS tells its storage over the same connection, so that signing in stays one sign-in.
    internal StorageReading? Reading;
    internal SshProblem? Problem;
    internal SshSignInDialog(SshSystem system,SshSignIn? old):base("Sign in to "+system.Name,424)
    {
        this.system=system;
        accepted=old?.HostKey;
        MinimizeBox=false;
        Head(Shelf.Key,"Sign in to "+system.Name,system.Address+". Lantern signs in once now, and saves this only if it works. It is encrypted for your Windows account on this PC.");
        user=Input("User name, for example root");user.Text=old?.User??"";user.MaxLength=64;
        byKey=Place(new SoftRadio{Text="SSH key"},24,Y,120,36);
        byPassword=Place(new SoftRadio{Text="Password"},152,Y,120,36);
        Y+=36+12;
        int top=Y;
        choose=Action("Import key file…",24,Y,150,(_,_)=>Choose(),false,Shelf.Page);
        keyName=Place(new Label{Text="No key chosen",UseMnemonic=false,AutoEllipsis=true,ForeColor=Shelf.Muted,TextAlign=ContentAlignment.MiddleLeft},186,Y,350,36);
        Y+=36+12;
        phrase=Input("Key passphrase, if it has one",true);phrase.MaxLength=1000;
        int end=Y;Y=top;
        password=Input("Password",true);password.MaxLength=1000;
        Y=end;
        status=Say("",3,6);
        ok=Make("Sign in",async(_,_)=>await SignIn(),true);
        var cancel=Make("Cancel",(_,_)=>DialogResult=DialogResult.Cancel);
        Foot(cancel,ok);
        AcceptButton=ok;
        CancelButton=cancel;
        byKey.CheckedChanged+=(_,_)=>Arrange();
        byKey.Checked=old?.ByKey!=false;byPassword.Checked=!byKey.Checked;
        Arrange();
        FormClosed+=(_,_)=>closing.Cancel();
        Disposed+=(_,_)=>closing.Dispose();
    }
    void Arrange()
    {
        choose.Visible=keyName.Visible=phrase.Visible=byKey.Checked;
        password.Visible=!byKey.Checked;
    }
    void Choose()
    {
        using var pick=new OpenFileDialog{Title="Choose the private key",Filter="All files|*.*",CheckFileExists=true,DereferenceLinks=true};
        string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".ssh");
        if(Directory.Exists(folder))pick.InitialDirectory=folder;
        if(pick.ShowDialog(this)==DialogResult.OK)Import(pick.FileName);
    }
    internal void Import(string path)
    {
        try
        {
            key=SshAccess.ReadKeyFile(path);
            keyName.Text=Path.GetFileName(path);
            status.Text="The key file itself stays where it is, unchanged.";
        }
        catch(SshProblem ex){status.Text=ex.Message;}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){status.Text="Could not read that file.";}
    }
    async Task SignIn()
    {
        var ct=closing.Token; // The window may be gone when the server answers.
        var fields=new Control[]{ok,user,password,phrase,byKey,byPassword,choose};
        try
        {
            string name=SshAccess.CheckUser(user.Text);
            SshSecret secret;
            if(byKey.Checked)
            {
                if(key==null)throw new SshProblem("Import a private key file first.");
                secret=new(null,key,phrase.TextLength==0?null:phrase.Text);
                SshAccess.CheckKey(key,secret.Phrase);
            }
            else
            {
                if(password.TextLength==0)throw new SshProblem("Enter the password.");
                secret=new(password.Text);
            }
            foreach(var f in fields)f.Enabled=false;
            status.Text="Signing in…";
            var (client,hostKey)=await Connect(this,system,name,secret,accepted,true,info=>new SshClient(info),ct,trusted=>accepted=trusted);
            Problem=null;
            using(client)
            {
                About=await SshAccess.Describe(client,ct);
                if(system.Nas)try{Reading=await StorageReading.Read(client,ct);}catch(SshProblem ex){Problem=ex;}
                Result=SshSafe.Pack(name,secret,hostKey);
            }
            DialogResult=DialogResult.OK;
        }
        catch(SshProblem ex)
        {
            Problem=ex;
            if(ex is SshBlocked or SshRefused)ActivityLog.Add(ActivityLog.Session,system.Name,"Sign in as "+user.Text.Trim(),ex.Message,true,ex.Why);
            if(!IsDisposed)status.Text=ex.Message;
        }
        catch(OperationCanceledException){}
        finally{if(!IsDisposed)foreach(var f in fields)f.Enabled=true;}
    }
    // The checks answer this question themselves.
    static Func<IWin32Window,string,bool,bool> Trust=(owner,text,changed)=>LanternBox.Show(owner,text,"Lantern  •  Check the server",
        MessageBoxButtons.YesNo,changed?MessageBoxIcon.Warning:MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    // Signs in, and asks first when the server's key is new. Used by this window and by the saved sign-in.
    internal static async Task<(T Client,string HostKey)> Connect<T>(IWin32Window owner,SshSystem system,string user,SshSecret secret,
        string? accepted,bool mayReplace,Func<ConnectionInfo,T> create,CancellationToken ct,Action<string>? trusted=null) where T:BaseClient
    {
        // The connection waits for the answer. Hanging up and calling again looks like an attack to some servers.
        bool Ask(string found,bool changed)
        {
            if(changed&&!mayReplace)return false;
            string text=changed?
                $"The key of {system.Name} has CHANGED.\n\nThis is normal after reinstalling the server. Otherwise another machine may be pretending to be it.\n\nAccepted before:\n{accepted}\n\nNow:\n{found}\n\nTrust the new key and sign in?":
                $"First connection to {system.Name} ({system.Address}).\n\nThe server's key is:\n{found}\n\nCompare it with what the server or your other SSH program shows. Lantern will refuse to sign in if it ever changes.\n\nTrust this server and sign in?";
            bool yes=false;
            try{((Control)owner).Invoke(()=>{if(!ct.IsCancellationRequested)yes=Trust(owner,text,changed);});}
            catch(InvalidOperationException){} // The window is gone.
            if(!yes)return false;
            accepted=found;
            trusted?.Invoke(found);
            ActivityLog.Add(ActivityLog.Access,system.Name,changed?"Changed server key trusted":"Server key trusted",detail:found);
            return true;
        }
        try{return (await SshAccess.Open(system,user,secret,accepted,create,ct,Ask),accepted!);}
        catch(SshHostKeyException ex)
        {
            ct.ThrowIfCancellationRequested();
            throw new SshProblem(ex.Changed&&!mayReplace?"The server's key has changed, so Lantern did not sign in. If you reinstalled it, right-click it and choose Change sign-in.":
                "Nothing was sent, because the server's key was not trusted.");
        }
    }
    // Signs in through the real window. Returns what it saved, or its message.
    internal static (SshSignIn? Saved,string Said,string Asked) TryWindow(SshSystem system,SshSignIn? old,string name,string? keyFile,string secret,bool trust)
    {
        string asked="";
        var ask=Trust;
        Trust=(_,text,_)=>{asked=text;return trust;};
        try
        {
            using var form=new SshSignInDialog(system,old){Opacity=0,ShowInTaskbar=false};
            form.Show();
            form.user.Text=name;
            form.byKey.Checked=keyFile!=null;form.byPassword.Checked=keyFile==null;
            if(keyFile!=null){form.Import(keyFile);form.phrase.Text=secret;}else form.password.Text=secret;
            form.ok.PerformClick();
            var clock=System.Diagnostics.Stopwatch.StartNew();
            while(!form.ok.Enabled&&clock.ElapsedMilliseconds<20_000){Application.DoEvents();Thread.Sleep(10);}
            if(system.Nas)
            {
                if(form.Result!=null&&form.Reading==null)throw new InvalidOperationException("The storage comes with the sign-in");
                if(form.Result==null){using var shot=new Bitmap(form.Width,form.Height);form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));shot.Save("nas-refused.local.png");}
            }
            return (form.Result,form.status.Text+form.About,asked);
        }
        finally{Trust=ask;}
    }
    internal static void CheckUi()
    {
        using var form=new SshSignInDialog(new("Example","vps.example.net"),null){Opacity=0,ShowInTaskbar=false};
        form.Show();
        if(!form.byKey.Checked||form.password.Visible||!form.phrase.UseSystemPasswordChar||!form.password.UseSystemPasswordChar)throw new InvalidOperationException("SSH sign-in fields");
        void Refused(string what){form.ok.PerformClick();if(form.Result!=null||form.status.Text.Length==0||!form.ok.Enabled)throw new InvalidOperationException(what);form.status.Text="";}
        void Shot(string name)
        {
            using var shot=new Bitmap(form.Width,form.Height);
            form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
            shot.Save(name);
        }
        Refused("Missing user name");
        form.user.Text="root";
        Refused("Missing key");
        Shot("ssh-key.local.png");
        form.byPassword.Checked=true;
        if(form.phrase.Visible||!form.password.Visible)throw new InvalidOperationException("SSH password field");
        Refused("Missing password");
        Shot("ssh-password.local.png");
    }
}
