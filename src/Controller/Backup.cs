using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lantern;

// Everything a new Controller needs to take the place of this one, in one file that opens with the owner
// password or the recovery code. Chat, the activity log and the update signing key are never in it.
internal static class Backup
{
    internal const string Extension=".lanternbackup",Older="Before restore";
    const string Profile="Controller.bin",SignIns="ssh-signins.json";
    const long MaxFile=512L*1024*1024;
    const int MaxPart=64*1024*1024,MaxParts=2000;
    static readonly byte[] Magic="LANTERN BACKUP 1\n"u8.ToArray();
    // Copied as they are. Pictures come from their folder, and the other two are opened first.
    static readonly string[] Plain=["ssh-systems.json","game-servers.json","controller-systems.json","controller-view.json","last-seen.json","pc-versions.json","alert-limits.json"];
    static readonly Regex Picture=new(@"^[0-9A-F]{32}(\.own)?\.jpg$",RegexOptions.CultureInvariant);

    internal sealed record About(string Lantern,string Computer,DateTime At,string[] Pcs,string[] Linux,int SignIns,string[] Unreadable);
    sealed record Body(About About,Dictionary<string,byte[]> Parts);
    // Opened, checked and not yet in use. Dispose wipes what is secret.
    internal sealed class Opened:IDisposable
    {
        internal required About About;
        internal required byte[] Key;
        internal required Dictionary<string,byte[]> Parts;
        public void Dispose(){CryptographicOperations.ZeroMemory(Key);foreach(var p in Parts.Values)CryptographicOperations.ZeroMemory(p);}
    }
    // The data key also seals the identity, so the file gets a key of its own from it.
    static byte[] FileKey(byte[] key)=>HKDF.DeriveKey(HashAlgorithmName.SHA256,key,32,info:"Lantern.Backup.v1"u8.ToArray());

    // Returns null when the password does not fit. The file is read again before this returns.
    internal static About? Create(string data,string password,string target)
    {
        target=Path.GetFullPath(target);
        if(Inside(target,data))throw new InvalidDataException("That is Lantern's own folder, which an uninstall removes. Choose another place.");
        Vault vault;byte[] key,profile;About about;
        var parts=new Dictionary<string,byte[]>();
        try
        {
            using(var link=new PairLink(Path.Combine(data,"Pairing")))
            {
                vault=link.OwnerVault??throw new InvalidDataException("Set the owner password first.");
                if(OwnerLock.KeyFor(vault,password) is not {} fits)return null;
                key=fits;
                profile=link.Carry();
                about=new(Updating.Running,Environment.MachineName,DateTime.UtcNow,[..link.Peers.Select(p=>p.Name)],[],0,[]);
            }
            parts[Profile]=profile;
            foreach(string name in Plain)if(File.Exists(Path.Combine(data,name)))parts[name]=File.ReadAllBytes(Path.Combine(data,name));
            string pictures=Path.Combine(data,"Pictures");
            if(Directory.Exists(pictures))foreach(string file in Directory.GetFiles(pictures))
                if(Picture.IsMatch(Path.GetFileName(file)))parts["Pictures/"+Path.GetFileName(file)]=File.ReadAllBytes(file);
            if(File.Exists(Path.Combine(data,SignIns)))
            {
                var (carried,lost)=SshSafe.Carry(Path.Combine(data,SignIns));
                parts[SignIns]=JsonSerializer.SerializeToUtf8Bytes(carried);
                about=about with{SignIns=carried.Count,Unreadable=lost};
            }
            if(parts.TryGetValue("ssh-systems.json",out var list))about=about with{Linux=[..(JsonSerializer.Deserialize<SshSystem[]>(list)??[]).Select(s=>s.Name)]};
            byte[] text=[],box=[],own=FileKey(key);
            try
            {
                using var packed=new MemoryStream();
                using(var zip=new GZipStream(packed,CompressionLevel.Optimal,true))JsonSerializer.Serialize(zip,new Body(about,parts));
                text=packed.ToArray();
                box=OwnerLock.Seal(own,text);
            }
            finally{CryptographicOperations.ZeroMemory(own);CryptographicOperations.ZeroMemory(text);}
            string next=target+".new";
            try
            {
                using(var output=new FileStream(next,FileMode.Create,FileAccess.Write,FileShare.None))
                {
                    output.Write(Magic);
                    output.Write(JsonSerializer.SerializeToUtf8Bytes(vault));output.WriteByte((byte)'\n');
                    output.Write(box);
                    output.Flush(true);
                }
                // A backup that does not open is worse than none. An earlier file stays until this one is proven.
                using(var again=Open(next,password))
                    if(again==null||again.Parts.Count!=parts.Count||parts.Any(p=>!again.Parts.TryGetValue(p.Key,out var b)||!b.AsSpan().SequenceEqual(p.Value)))
                        throw new IOException("The backup could not be read back correctly. Choose another place.");
                File.Move(next,target,true);
            }
            finally{File.Delete(next);}
            CryptographicOperations.ZeroMemory(key);
            return about;
        }
        catch(JsonException){throw new InvalidDataException("One of Lantern's own files is damaged, so no backup was made.");}
        finally{foreach(var p in parts.Values)CryptographicOperations.ZeroMemory(p);}
    }
    static bool Inside(string path,string folder)=>path.StartsWith(Path.GetFullPath(folder).TrimEnd('\\')+@"\",StringComparison.OrdinalIgnoreCase);

    const string NotOne="This is not a Lantern backup, or it is damaged.";
    // Returns null when the password or recovery code does not fit.
    internal static Opened? Open(string file,string secret,bool recovery=false)
    {
        if(new FileInfo(file).Length>MaxFile)throw new InvalidDataException(NotOne);
        var bytes=File.ReadAllBytes(file);
        if(!bytes.AsSpan().StartsWith(Magic))throw new InvalidDataException(NotOne);
        int end=Array.IndexOf(bytes,(byte)'\n',Magic.Length);
        if(end is <0 or >8192)throw new InvalidDataException(NotOne);
        byte[]? key=null;byte[] text=[],own=[];
        bool given=false;
        try
        {
            var vault=JsonSerializer.Deserialize<Vault>(bytes.AsSpan(Magic.Length..end));
            if(vault is not {Salt:not null,ByPassword:not null,RecoverySalt:not null,ByRecovery:not null})throw new InvalidDataException(NotOne);
            key=OwnerLock.KeyFor(vault,secret,recovery);
            if(key==null)return null;
            own=FileKey(key);
            text=OwnerLock.Unseal(own,bytes[(end+1)..]);
            using var zip=new GZipStream(new MemoryStream(text),CompressionMode.Decompress);
            using var whole=new MemoryStream();
            var block=new byte[81920];
            for(int n;(n=zip.Read(block))>0;){whole.Write(block,0,n);if(whole.Length>MaxFile*2)throw new InvalidDataException(NotOne);}
            var body=JsonSerializer.Deserialize<Body>(whole.GetBuffer().AsSpan(0,(int)whole.Length));
            CryptographicOperations.ZeroMemory(whole.GetBuffer());
            if(body is not {About:{Computer:not null,Lantern:not null,Pcs:not null,Linux:not null,Unreadable:not null},Parts:{Count:<=MaxParts} parts}||!parts.ContainsKey(Profile)||
                parts.Any(p=>p.Value==null||p.Value.Length>MaxPart||!Known(p.Key)))throw new InvalidDataException(NotOne);
            given=true;
            return new(){About=body.About,Key=key,Parts=parts};
        }
        catch(Exception ex)when(ex is CryptographicException or JsonException or InvalidDataException or ArgumentException){throw new InvalidDataException(NotOne);}
        finally{CryptographicOperations.ZeroMemory(own);CryptographicOperations.ZeroMemory(text);if(!given&&key!=null)CryptographicOperations.ZeroMemory(key);}
    }
    // Names in the file decide where something is written, so nothing else is accepted.
    static bool Known(string name)=>name is Profile or SignIns||Plain.Contains(name)||name.StartsWith("Pictures/")&&Picture.IsMatch(name["Pictures/".Length..]);

    // Puts the backup in place. What was there before moves to its own folder, so nothing is lost. Returns that
    // folder, or null when this Controller was new. After an error everything is as it was.
    internal static string? Restore(Opened backup,string data)
    {
        Directory.CreateDirectory(data);
        string stamp=Path.Combine(data,Older,DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss")),fresh=stamp+" new";
        if(Directory.Exists(stamp)||Directory.Exists(fresh))throw new IOException("Wait a second and try again.");
        var undo=new List<(string From,string To)>();
        try
        {
            Directory.CreateDirectory(Path.Combine(fresh,"Pairing"));
            foreach(var (name,bytes) in backup.Parts)
            {
                string to=Path.Combine(fresh,name.Replace('/','\\'));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                if(name==Profile)PairLink.Accept(Path.Combine(fresh,"Pairing"),bytes,backup.Key);
                else if(name==SignIns)SshSafe.Accept(to,bytes);
                else File.WriteAllBytes(to,bytes);
            }
            // The profile's own lock file belongs to whoever has it open, so only the profile itself moves.
            using var guard=new FileStream(Path.Combine(Directory.CreateDirectory(Path.Combine(data,"Pairing")).FullName,Profile+".lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            string[] items=[@"Pairing\"+Profile,SignIns,"Pictures",..Plain];
            void Move(string from,string to)
            {
                if(!File.Exists(from)&&!Directory.Exists(from))return;
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                Directory.Move(from,to); // Also moves a file.
                undo.Add((from,to));
            }
            foreach(string item in items)Move(Path.Combine(data,item),Path.Combine(stamp,item));
            foreach(string item in items)Move(Path.Combine(fresh,item),Path.Combine(data,item));
            undo.Clear();
            return Directory.Exists(stamp)?stamp:null;
        }
        catch(Exception ex)when(ex is JsonException or CryptographicException){throw new InvalidDataException(NotOne);}
        finally
        {
            foreach(var (from,to) in Enumerable.Reverse(undo))Directory.Move(to,from);
            if(Directory.Exists(fresh))Directory.Delete(fresh,true);
            if(undo.Count>0&&Directory.Exists(stamp))Directory.Delete(stamp,true);
            string older=Path.Combine(data,Older);
            if(Directory.Exists(older)&&!Directory.EnumerateFileSystemEntries(older).Any())Directory.Delete(older);
        }
    }

    internal static void Check()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Backup: "+what);}
        static bool Fails(Action run){try{run();return false;}catch(Exception ex)when(ex is InvalidDataException or IOException or UnauthorizedAccessException){return true;}}
        const string password="throwaway owner";
        string root=Directory.CreateTempSubdirectory("LanternBackup").FullName,old=Path.Combine(root,"old"),fresh=Path.Combine(root,"new"),file=Path.Combine(root,"test"+Extension);
        try
        {
            var systems=new[]{new SshSystem("Server","192.0.2.7"),new SshSystem("Offsite","server.example",2222)};
            string pin,code;
            using(var link=new PairLink(Path.Combine(old,"Pairing")))
            {
                Require(Fails(()=>Create(old,password,file)),"a profile in use is left alone");
                pin=link.Pin;code="";
            }
            Require(Fails(()=>Create(old,password,file))&&!File.Exists(file),"needs an owner password");
            using(var link=new PairLink(Path.Combine(old,"Pairing"))){code=link.Protect(password);link.SetClosing("close it please");}
            Looks.Open(old);
            byte[] picture;
            using(var b=new Bitmap(32,18)){using(var g=Graphics.FromImage(b))g.Clear(Color.Teal);picture=Wallpaper.Shrink(b);}
            string hall=new('A',64);
            Require(Looks.Set(hall,new("DESKTOP-1","Hall PC",Looks.Own),picture),"sample look");
            Looks.Shut();
            Dashboard.Keep(Path.Combine(old,"ssh-systems.json"),systems);
            GameServer game=new("World","/srv/world","world","/root/start-world.sh");
            Dashboard.KeepGames(Path.Combine(old,"game-servers.json"),"server.example",[game]);
            var safe=new SshSafe(Path.Combine(old,SignIns));
            var secret=new SshSecret(null,"made-up key text","made-up phrase");
            safe.Set("192.0.2.7",SshSafe.Pack("root",secret,"ssh-ed25519 SHA256:abc"));
            OwnerLock.Lock();
            safe.Set("server.example:2222",SshSafe.Pack("robin",new("made-up password"),null));
            safe.Set("broken.example",new("x",false,null,false,[1,2,3]));
            Directory.CreateDirectory(Path.Combine(old,"Chat"));File.WriteAllText(Path.Combine(old,"Chat","x.bin"),"private");

            Require(Create(old,"wrong password",file)==null&&!File.Exists(file)&&!OwnerLock.Unlocked,"wrong password");
            Require(Fails(()=>Create(old,password,Path.Combine(old,"inside"+Extension))),"not into Lantern's own folder");
            var about=Create(old,password,file);
            Require(about is {SignIns:2,Linux.Length:2,Unreadable:["broken.example"]}&&!OwnerLock.Unlocked&&!File.Exists(file+".new"),"creates one and stays locked");
            string raw=System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(file));
            Require(!new[]{"made-up","root","Hall PC","server.example","Offsite",Environment.MachineName,pin}.Any(raw.Contains),"nothing readable in the file");

            Require(Open(file,"wrong password")==null&&Fails(()=>Open(Path.Combine(old,"ssh-systems.json"),password)),"refuses a wrong password and other files");
            var bytes=File.ReadAllBytes(file);bytes[^20]^=1;
            string bad=Path.Combine(root,"bad"+Extension);File.WriteAllBytes(bad,bytes);
            Require(Fails(()=>Open(bad,password)),"notices a changed file");
            File.WriteAllBytes(bad,bytes[..^500]);
            Require(Fails(()=>Open(bad,password)),"notices a cut file");
            using(var byCode=Open(file,code,true))Require(byCode!=null,"opens with the recovery code");
            using var opened=Open(file,password)!;
            Require(opened.Parts.Keys.All(Known)&&!opened.Parts.Keys.Any(k=>k.Contains("Chat"))&&!Known(@"Pictures/..\x.jpg")&&!Known("../x")&&!Known("Pictures/x.exe"),"only known names");

            void Same(string data)
            {
                using(var link=new PairLink(Path.Combine(data,"Pairing")))
                {
                    Require(link.Pin==pin&&link.Protected&&!link.Unlock("wrong password")&&link.Unlock(password)&&link.Closing is {Needed:true},"same identity, password and close password");
                    link.Vouch(new('0',64));
                }
                var again=new SshSafe(Path.Combine(data,SignIns));
                Require(SshSafe.Unpack(again.Find("192.0.2.7")!)==secret&&again.Find("192.0.2.7")!.HostKey!=null&&SshSafe.Unpack(again.Find("server.example:2222")!).Password=="made-up password"&&again.Find("broken.example")==null,"sign-ins");
                OwnerLock.Lock();
                Require(Fails(()=>{try{SshSafe.Unpack(again.Find("192.0.2.7")!);}catch(OwnerLockedException){throw new InvalidDataException();}}),"a restored key still needs the owner password");
                Looks.Open(data);
                Require(Looks.Of(hall).Nick=="Hall PC"&&Looks.Picture(hall)!=null,"nickname and picture");
                Looks.Shut();
                Require(Dashboard.GamesOf(Path.Combine(data,"game-servers.json"),"SERVER.example") is [var kept]&&kept==game,"game servers");
                Require(Dashboard.ReadJson<SshSystem[]>(Path.Combine(data,"ssh-systems.json"))!.SequenceEqual(systems)&&!Directory.Exists(Path.Combine(data,"Chat")),"Linux systems, and no chat");
            }
            Require(Restore(opened,fresh)==null,"onto a new Controller");
            Same(fresh);
            Require(!Directory.Exists(Path.Combine(fresh,Older)),"leaves nothing behind");

            // Over another Controller, first with a file in use, then for real.
            string other=Path.Combine(root,"other"),otherPin;
            using(var link=new PairLink(Path.Combine(other,"Pairing"))){otherPin=link.Pin;Require(Fails(()=>Restore(opened,other)),"not while the profile is in use");}
            Dashboard.Keep(Path.Combine(other,"pc-versions.json"),new Dictionary<string,string>{["x"]="0.1.0"});
            using(new FileStream(Path.Combine(other,"pc-versions.json"),FileMode.Open,FileAccess.Read,FileShare.None))Require(Fails(()=>Restore(opened,other)),"a file in use stops it");
            using(var link=new PairLink(Path.Combine(other,"Pairing")))Require(link.Pin==otherPin&&File.Exists(Path.Combine(other,"pc-versions.json"))&&!Directory.Exists(Path.Combine(other,Older)),"puts everything back after an error");
            string? kept=Restore(opened,other);
            Same(other);
            using(var link=new PairLink(Path.Combine(kept!,"Pairing")))Require(link.Pin==otherPin&&File.Exists(Path.Combine(kept!,"pc-versions.json")),"keeps what was there before");
        }
        finally{Looks.Shut();OwnerLock.Lock();Directory.Delete(root,true);}
    }
}

internal sealed partial class PairLink
{
    internal Vault? OwnerVault=>data.Vault;
    // The profile without the protection of this Windows account. The identity in it stays sealed with the owner's key.
    internal byte[] Carry()=>JsonSerializer.SerializeToUtf8Bytes(data);
    // Protects a carried profile for this account, after proving that it is whole and that the key fits.
    internal static void Accept(string folder,byte[] carried,byte[] key)
    {
        if(JsonSerializer.Deserialize<Profile>(carried) is not {Key:not null,Peers:not null,Vault:not null,Pin.Length:64} next)throw new InvalidDataException();
        byte[] identity=OwnerLock.Unseal(key,next.Key);
        try
        {
            using var cert=new X509Certificate2(identity);
            if(!cert.HasPrivateKey||cert.GetCertHashString(HashAlgorithmName.SHA256)!=next.Pin)throw new InvalidDataException();
        }
        finally{CryptographicOperations.ZeroMemory(identity);}
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder,Role+".bin"),ProtectedData.Protect(carried,System.Text.Encoding.UTF8.GetBytes("Lantern.Pair.v1."+Role),DataProtectionScope.CurrentUser));
        using(new PairLink(folder)){} // Throws when it would not open later.
        File.Delete(Path.Combine(folder,Role+".bin.lock"));
    }
}

internal sealed class BackupDialog : SupportForm
{
    readonly TextBox password;
    readonly Label status;
    readonly Button save;
    internal Backup.About? Made;
    internal BackupDialog(string data,DateTime? last,Func<string?>? choose=null):base("Back up this Controller",400)
    {
        MinimizeBox=false;StartPosition=FormStartPosition.CenterParent;ShowInTaskbar=false;
        choose??=()=>{
            using var pick=new SaveFileDialog{Title="Save the backup somewhere else than this PC",FileName=$"Lantern {DateTime.Now:yyyy-MM-dd}{Backup.Extension}",Filter="Lantern backup|*"+Backup.Extension,AddExtension=true};
            return pick.ShowDialog(this)==DialogResult.OK?pick.FileName:null;
        };
        Head(Shelf.Save,"Back up this Controller","With this file, a new or reinstalled PC can take over as your Controller. No PC has to be paired again.");
        Say("In it: paired PCs, owner and close passwords, Linux systems with their passwords and SSH keys, nicknames, pictures and settings.\n\nNot in it: chat, the activity log and the update signing key.");
        password=Input("Owner password",true);password.MaxLength=200;
        Say("The backup opens with this password or your recovery code. "+(last is {} at?$"Last backup: {at:g}.":"No backup has been made yet."),0,8);
        status=Say("",2,6);status.ForeColor=Shelf.Amber;
        save=Make("Save backup…",async(_,_)=>{
            if(password.Text==""){status.Text="Enter the owner password.";return;}
            if(choose() is not {} file)return;
            string secret=password.Text;
            save!.Enabled=false;status.Text="Saving and checking the file…";
            try
            {
                Made=await Task.Run(()=>Backup.Create(data,secret,file));
                if(IsDisposed)return;
                if(Made!=null){Saved=file;DialogResult=DialogResult.OK;return;}
                status.Text="That password does not match.";
                password.SelectAll();password.Focus();
            }
            catch(InvalidDataException ex){status.Text=ex.Message;}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or CryptographicException){status.Text="Could not save the backup. "+(ex is CryptographicException?"Lantern's data cannot be read.":ex.Message);}
            finally{if(!IsDisposed)save.Enabled=true;}
        },true);
        var cancel=Make("Cancel",(_,_)=>DialogResult=DialogResult.Cancel);
        Foot(cancel,save);
        CancelButton=cancel;AcceptButton=save;
    }
    internal string Saved="";
    internal static void CheckUi()
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Backup window: "+what);}
        static void Wait(Func<bool> done){for(int i=0;i<1000&&!done();i++){Application.DoEvents();Thread.Sleep(10);}}
        static void Shot(Form form,string name){using var shot=new Bitmap(form.Width,form.Height);form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));shot.Save(name);}
        string root=Directory.CreateTempSubdirectory("LanternBackup").FullName,data=Path.Combine(root,"data"),file=Path.Combine(root,"x"+Backup.Extension);
        try
        {
            using(var link=new PairLink(Path.Combine(data,"Pairing")))link.Protect("throwaway owner");
            OwnerLock.Lock();
            using var form=new BackupDialog(data,null,()=>file){Opacity=0};
            form.Show();
            form.password.Text="wrong password";form.save.PerformClick();
            Wait(()=>form.save.Enabled);
            Require(form.DialogResult==DialogResult.None&&form.status.Text.Contains("does not match"),"refuses a wrong password");
            Shot(form,"backup.local.png");
            form.password.Text="throwaway owner";form.save.PerformClick();
            Wait(()=>form.DialogResult!=DialogResult.None);
            Require(form is {DialogResult:DialogResult.OK,Made:not null}&&form.Saved==file&&File.Exists(file),"saves");
            using var back=new RestoreDialog(()=>file){Opacity=0};
            back.Show();
            back.go.PerformClick();
            Require(back.Result==null&&back.status.Text!="","needs a file");
            back.pick.PerformClick();
            Shot(back,"restore.local.png");
            back.secret.Text="throwaway owner";back.go.PerformClick();
            Wait(()=>back.DialogResult!=DialogResult.None);
            Require(back is {DialogResult:DialogResult.OK,Result:not null},"opens a backup");
            back.Result!.Dispose();
        }
        finally{OwnerLock.Lock();Directory.Delete(root,true);}
    }
}

internal sealed class RestoreDialog : SupportForm
{
    internal readonly TextBox secret;
    internal readonly Label status;
    internal readonly Button go,pick;
    internal Backup.Opened? Result;
    string file="";
    internal RestoreDialog(Func<string?>? choose=null):base("Restore a backup",360)
    {
        MinimizeBox=false;StartPosition=FormStartPosition.CenterParent;ShowInTaskbar=false;
        choose??=()=>{
            using var open=new OpenFileDialog{Title="Choose a Lantern backup",Filter="Lantern backup|*"+Backup.Extension};
            return open.ShowDialog(this)==DialogResult.OK?open.FileName:null;
        };
        Head(Shelf.Box,"Restore a backup","This PC takes over as your Controller. Do not use Lantern on the old Controller at the same time.");
        var shown=new Label{Text="No backup chosen",UseMnemonic=false,AutoEllipsis=true,ForeColor=Shelf.Muted,TextAlign=ContentAlignment.MiddleLeft};
        pick=Action("Choose a backup…",24,Y,150,(_,_)=>{if(choose() is {} chosen){file=chosen;shown.Text=Path.GetFileName(chosen);secret!.Focus();}});
        Place(shown,186,Y,350,36);
        Y+=36+14;
        secret=Input("Owner password from the time of the backup",true);secret.MaxLength=200;
        var recovery=Tick("Use my recovery code instead");
        recovery.CheckedChanged+=(_,_)=>secret.UseSystemPasswordChar=!recovery.Checked;
        status=Say("",2,6);status.ForeColor=Shelf.Amber;
        go=Make("Continue",async(_,_)=>{
            if(file==""){status.Text="Choose the backup file first.";return;}
            string text=secret.Text;bool byCode=recovery.Checked;
            go!.Enabled=pick.Enabled=false;status.Text="Opening…";
            try
            {
                var opened=await Task.Run(()=>Backup.Open(file,text,byCode));
                if(IsDisposed){opened?.Dispose();return;}
                if(opened!=null){Result=opened;DialogResult=DialogResult.OK;return;}
                status.Text=byCode?"That recovery code does not match.":"That password does not match.";
                secret.SelectAll();secret.Focus();
            }
            catch(Exception ex)when(ex is InvalidDataException or IOException or UnauthorizedAccessException){status.Text=ex.Message;}
            finally{if(!IsDisposed)go.Enabled=pick.Enabled=true;}
        },true);
        var cancel=Make("Cancel",(_,_)=>DialogResult=DialogResult.Cancel);
        Foot(cancel,go);
        CancelButton=cancel;AcceptButton=go;
    }
    internal static string Question(Backup.About a,bool replaces)
    {
        static string Count(int n,string one,string many)=>$"{n} {(n==1?one:many)}";
        return $"Backup from {a.Computer}, made {a.At.ToLocalTime():g}\n\n{Count(a.Pcs.Length,"paired PC","paired PCs")}{(a.Pcs.Length>0?": "+string.Join(", ",a.Pcs.Take(12)):"")}\n"+
            $"{Count(a.Linux.Length,"Linux system","Linux systems")}, {Count(a.SignIns,"saved sign-in","saved sign-ins")}\n\n"+
            (replaces?"It replaces the pairings, sign-ins and settings of this Controller. Lantern keeps those in a folder of their own.\n\n":"")+
            "Lantern then opens again. Restore it now?";
    }
}

sealed partial class Dashboard
{
    static string BackupFile=>Path.Combine(DataFolder,"last-backup.json");
    sealed record LastBackup(DateTime At);
    // The program starts again after a restore, so that every part reads the new files.
    internal bool StartAgain{get;private set;}
    void MakeBackup()
    {
        if(Busy())return;
        if(!OwnerDialog.Ensure(this,Profiles))return;
        SaveSeen();
        using var form=new BackupDialog(DataFolder,ReadJson<LastBackup>(BackupFile)?.At.ToLocalTime());
        if(form.ShowDialog(this)!=DialogResult.OK||form.Made is not {} made)return;
        Keep(BackupFile,new LastBackup(made.At));
        Note(Environment.MachineName,"Controller backup saved",form.Saved);
        status.Text="Backup saved and checked.";
        string missing=made.Unreadable.Length==0?"":$"\n\nThe sign-in for {string.Join(", ",made.Unreadable)} could not be read and is not in the backup.";
        LanternBox.Show(this,$"The backup is saved and was read back without errors.\n\n{form.Saved}\n\nKeep it somewhere else than this PC. Make a new one after you pair a PC, add a Linux system or change the owner password.{missing}",
            "Backup saved",MessageBoxButtons.OK,missing==""?MessageBoxIcon.Information:MessageBoxIcon.Warning);
    }
    // First is true on a Controller that has nothing yet.
    void RestoreBackup(bool first=false)
    {
        if(Busy())return;
        if(linuxSessions.Count>0){status.Text="End the open sessions first.";return;}
        // Replacing an existing Controller is up to its owner.
        if(!first&&!OwnerDialog.EnsureIfProtected(this,Profiles,true))return;
        using var form=new RestoreDialog();
        if(form.ShowDialog(this)!=DialogResult.OK||form.Result is not {} opened)return;
        using(opened)
        {
            if(LanternBox.Show(this,RestoreDialog.Question(opened.About,!first),"Restore this backup",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            presence.Stop();chat?.Stop();
            string? kept;
            try{kept=Backup.Restore(opened,DataFolder);}
            catch(Exception ex)when(ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                presence.Start();ListenForChat();
                status.Text="The backup was not restored. Nothing was changed.";
                LanternBox.Show(this,"The backup was not restored, and nothing was changed.\n\n"+ex.Message,"Restore a backup",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                return;
            }
            Note(Environment.MachineName,"Controller restored from a backup",$"From {opened.About.Computer}, {opened.About.At.ToLocalTime():g}"+(kept==null?"":". Earlier data: "+kept));
        }
        OwnerLock.Lock();
        StartAgain=true;
        BeginInvoke(Close); // The settings window that asked for this closes first.
    }
}
