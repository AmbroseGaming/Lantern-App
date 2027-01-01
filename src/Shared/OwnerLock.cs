using System.Security.Cryptography;

namespace Lantern;

// The Controller's private key is encrypted with a random data key. That key is stored
// twice, once under the owner password and once under the recovery code.
internal sealed record Vault(byte[] Salt,byte[] ByPassword,byte[] RecoverySalt,byte[] ByRecovery);

#if !WORKSTATION
internal sealed class OwnerLockedException():InvalidOperationException("Lantern is locked. Enter the owner password.");

internal static class OwnerLock
{
    const int Rounds=600_000;
    internal const int MinimumLength=10;
    static readonly object sync=new();
    static byte[]? dataKey;
    static long lastUse;
    internal static bool Unlocked{get{lock(sync)return dataKey!=null;}}
    internal static TimeSpan Idle{get{lock(sync)return System.Diagnostics.Stopwatch.GetElapsedTime(lastUse);}}
    internal static void Touch(){lock(sync)lastUse=System.Diagnostics.Stopwatch.GetTimestamp();}
    // Raised on whatever thread locked or unlocked.
    internal static event Action? Changed;
    static void Wipe(){if(dataKey!=null)CryptographicOperations.ZeroMemory(dataKey);dataKey=null;}
    internal static void Lock(){lock(sync)Wipe();Changed?.Invoke();}
    static void Set(byte[] key){lock(sync){Wipe();dataKey=key;Touch();}Changed?.Invoke();}

    internal static byte[] Seal(byte[] key,byte[] plain)
    {
        var output=new byte[28+plain.Length];
        RandomNumberGenerator.Fill(output.AsSpan(0,12));
        using var aes=new AesGcm(key,16);
        aes.Encrypt(output.AsSpan(0,12),plain,output.AsSpan(28),output.AsSpan(12,16));
        return output;
    }
    internal static byte[] Unseal(byte[] key,byte[] box)
    {
        if(box.Length<28)throw new InvalidDataException();
        var plain=new byte[box.Length-28];
        using var aes=new AesGcm(key,16);
        aes.Decrypt(box.AsSpan(0,12),box.AsSpan(28),box.AsSpan(12,16),plain);
        return plain;
    }
    internal static byte[] Open(byte[] box,bool use=true)
    {
        lock(sync)
        {
            if(dataKey==null)throw new OwnerLockedException();
            if(use)Touch();
            return Unseal(dataKey,box);
        }
    }
    // Seals with the owner's key. Returns null when no owner password is in use.
    internal static byte[]? Close(byte[] plain)
    {
        lock(sync)
        {
            if(dataKey==null)return null;
            Touch();
            return Seal(dataKey,plain);
        }
    }
    static byte[] Derive(string secret,byte[] salt)=>
        Rfc2898DeriveBytes.Pbkdf2(secret.Normalize(),salt,Rounds,HashAlgorithmName.SHA256,32);
    static string Clean(string code)=>new(code.ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());

    internal static (Vault Vault,byte[] Key,string Recovery) Create(string password)
    {
        if(password.Length<MinimumLength)throw new InvalidDataException($"Use at least {MinimumLength} characters.");
        const string letters="ABCDEFGHJKMNPQRSTVWXYZ23456789";
        // 30 symbols, 25 places, about 122 bits.
        string recovery=string.Join('-',Enumerable.Range(0,5).Select(_=>RandomNumberGenerator.GetString(letters,5)));
        var key=RandomNumberGenerator.GetBytes(32);
        byte[] a=RandomNumberGenerator.GetBytes(16),b=RandomNumberGenerator.GetBytes(16);
        return (new(a,Seal(Derive(password,a),key),b,Seal(Derive(Clean(recovery),b),key)),key,recovery);
    }
    internal static bool Unlock(Vault vault,string secret,bool recovery=false)
    {
        if(KeyFor(vault,secret,recovery) is not {} key)return false;
        Set(key);
        return true;
    }
    // The data key itself, for a backup. Returns null when the password or code does not fit.
    internal static byte[]? KeyFor(Vault vault,string secret,bool recovery=false)
    {
        var wrap=recovery?Derive(Clean(secret),vault.RecoverySalt):Derive(secret,vault.Salt);
        try{return Unseal(wrap,recovery?vault.ByRecovery:vault.ByPassword);}
        catch(CryptographicException){return null;}
        finally{CryptographicOperations.ZeroMemory(wrap);}
    }
    // Only checks the password. Lantern stays locked or unlocked as it was.
    internal static bool Fits(Vault vault,string secret)
    {
        if(KeyFor(vault,secret) is not {} key)return false;
        CryptographicOperations.ZeroMemory(key);
        return true;
    }
    internal static Vault Rewrap(Vault vault,string password)
    {
        if(password.Length<MinimumLength)throw new InvalidDataException($"Use at least {MinimumLength} characters.");
        lock(sync)
        {
            if(dataKey==null)throw new OwnerLockedException();
            var salt=RandomNumberGenerator.GetBytes(16);
            return vault with{Salt=salt,ByPassword=Seal(Derive(password,salt),dataKey)};
        }
    }
    internal static void Adopt(byte[] key)=>Set(key);
}

internal sealed partial class PairLink
{
    internal bool Protected=>data.Vault!=null;
    // Encrypts the existing identity in place, so saved pairings stay valid.
    internal string Protect(string password)
    {
        if(data.Vault!=null)throw new InvalidDataException("An owner password is already set.");
        var (vault,key,recovery)=OwnerLock.Create(password);
        Store(data with{Key=OwnerLock.Seal(key,data.Key),Vault=vault});
        OwnerLock.Adopt(key);
        return recovery;
    }
    internal bool Unlock(string secret,bool recovery=false)=>data.Vault is {} v&&OwnerLock.Unlock(v,secret,recovery);
    internal bool IsOwner(string secret)=>data.Vault is {} v&&OwnerLock.Fits(v,secret);
    internal void ChangePassword(string password)=>Store(data with{Vault=OwnerLock.Rewrap(data.Vault??throw new InvalidDataException(),password)});
}

internal sealed class OwnerDialog : SupportForm
{
    readonly Label status;
    OwnerDialog(PairLink link,bool create,bool restore=false):base(create?"Set the owner password":"Owner sign-in",400)
    {
        Head(create?Shelf.Shield:Shelf.Lock,create?"Set the owner password":"Owner sign-in",
            create?"Lantern asks for this password before it can reach your other PCs. It protects this Controller's identity, so a copy of the file or an unlocked desktop is not enough.":
            "Enter the owner password to connect to your PCs.");
        var first=Input("Owner password",true);first.MaxLength=200;
        TextBox? second=null;
        CheckBox? recovery=null;
        if(create){second=Input("Type it again",true);second.MaxLength=200;}
        else
        {
            recovery=Tick("Use my recovery code instead");
            recovery.CheckedChanged+=(_,_)=>first.UseSystemPasswordChar=!recovery.Checked;
        }
        status=Say(create?$"At least {OwnerLock.MinimumLength} characters.":"",create?2:1,8);
        var ok=Make(create?"Set password":"Unlock",async(sender,_)=>{
            var button=(Button)sender!;
            string secret=first.Text;
            if(create&&secret!=second!.Text){status.Text="The passwords do not match.";return;}
            button.Enabled=false;status.Text="Checking…";
            try
            {
                if(create)
                {
                    string code=await Task.Run(()=>link.Protect(secret));
                    ActivityLog.Add(ActivityLog.Access,Environment.MachineName,"Owner password set");
                    ShowRecovery(code);
                    DialogResult=DialogResult.OK;
                    return;
                }
                bool byCode=recovery!.Checked;
                bool right=await Task.Run(()=>link.Unlock(secret,byCode));
                ActivityLog.Add(ActivityLog.Access,Environment.MachineName,right?"Lantern unlocked":"Unlocking Lantern refused",(right?"With the ":"Wrong ")+(byCode?"recovery code":"owner password"),!right);
                if(right){DialogResult=DialogResult.OK;return;}
                status.Text=byCode?"That recovery code does not match.":"That password does not match.";
                first.SelectAll();first.Focus();
            }
            catch(InvalidDataException ex){status.Text=ex.Message;}
            catch(Exception){status.Text="Could not update the pairing profile.";}
            finally{if(!IsDisposed)button.Enabled=true;}
        },true);
        var cancel=Make("Cancel",(_,_)=>DialogResult=DialogResult.Cancel);
        Foot(cancel,ok);
        if(restore)Aside("Restore a backup…",(_,_)=>DialogResult=DialogResult.Retry);
        AcceptButton=ok;CancelButton=cancel;
    }
    void ShowRecovery(string code)
    {
        using var form=new RecoveryDialog(code);
        form.ShowDialog(this);
    }
    internal sealed class RecoveryDialog:SupportForm
    {
        internal RecoveryDialog(string code):base("Recovery code",300)
        {
            Head(Shelf.Key,"Write down your recovery code","It is the only way back in if you forget the owner password. Lantern shows it once. Without either one, every PC must be paired again.");
            Y+=6;
            var box=Input("Recovery code");
            box.ReadOnly=true;box.Font=new Font("Consolas",13);box.Text=code;box.TextAlign=HorizontalAlignment.Center;
            Y+=4;
            var saved=Tick("I have written it down");
            var done=Make("Done",(_,_)=>DialogResult=DialogResult.OK,true);
            Foot(done);
            done.Enabled=false;
            saved.CheckedChanged+=(_,_)=>done.Enabled=saved.Checked;
            FormClosing+=(_,e)=>{if(!saved.Checked&&e.CloseReason==CloseReason.UserClosing)e.Cancel=true;};
        }
    }
    // Returns true once the owner password is set and unlocked.
    internal static bool Ensure(IWin32Window owner,string profiles)=>Ensure(owner,profiles,out _,false);
    // Offers to restore a backup instead, for a Controller that is just starting.
    internal static bool Ensure(IWin32Window owner,string profiles,out bool restore,bool offer=true)
    {
        restore=false;
        try
        {
            using var link=new PairLink(profiles);
            if(link.Protected&&OwnerLock.Unlocked){OwnerLock.Touch();return true;}
            using var dialog=new OwnerDialog(link,!link.Protected,offer&&!link.Protected);
            var answer=dialog.ShowDialog(owner);
            restore=answer==DialogResult.Retry;
            return answer==DialogResult.OK&&OwnerLock.Unlocked;
        }
        catch(Exception)
        {
            LanternBox.Show(owner,"The pairing profile is busy or unavailable. Close other pairing windows and try again.","Lantern");
            return false;
        }
    }
    // Attended features also need the identity once a password exists.
    // Strict is for deleting and replacing, where a profile that cannot be read means no.
    internal static bool EnsureIfProtected(IWin32Window owner,string profiles,bool strict=false)
    {
        if(!File.Exists(Path.Combine(profiles,PairLink.Role+".bin")))return true;
        try{using var link=new PairLink(profiles);if(!link.Protected)return true;}
        catch(Exception)when(!strict){return true;} // The caller reports a busy profile itself.
        catch(Exception){return OwnerLock.Unlocked||Ensure(owner,profiles);}
        return Ensure(owner,profiles);
    }
    internal static void CheckUi()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            using var link=new PairLink(dir.FullName);
            foreach(bool create in new[]{true,false})
            {
                using var form=new OwnerDialog(link,create,create){Opacity=0,ShowInTaskbar=false};
                form.Show();
                using var shot=new Bitmap(form.Width,form.Height);
                form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
                shot.Save(create?"owner-create.local.png":"owner-unlock.local.png");
                if(form.Controls.OfType<TextBox>().Any(t=>!t.UseSystemPasswordChar))throw new InvalidOperationException("Password display");
            }
        }
        finally{dir.Delete(true);}
    }
}
#endif
