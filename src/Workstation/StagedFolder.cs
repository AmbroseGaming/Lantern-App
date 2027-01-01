using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Lantern;

// Installers waiting on this PC. Each one has its own folder, named after its SHA-256, so an
// installer never loads files that came with another one. Only the service and administrators
// can write here. Otherwise any user could swap a file that an administrator later approves.
internal sealed class StagedFolder(string home,bool guard,ILaunch launch)
{
    internal static string Default=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"Lantern.Staged");
    bool Ready()
    {
        if(!Directory.Exists(home))return false;
        if(guard)MachineFolder.Verify(home,true);
        return true;
    }
    static FileInfo? Installer(DirectoryInfo folder)=>folder.Name.Length==64&&folder.Name.All(Uri.IsHexDigit)&&(folder.Attributes&FileAttributes.ReparsePoint)==0?
        folder.EnumerateFiles().FirstOrDefault(f=>Staging.Allowed(f.Name)&&(f.Attributes&FileAttributes.ReparsePoint)==0):null;
    FileInfo? Find(string id)
    {
        if(id is not {Length:64}||!id.All(Uri.IsHexDigit)||!Ready())return null;
        var folder=new DirectoryInfo(Path.Combine(home,id.ToUpperInvariant()));
        return folder.Exists?Installer(folder):null;
    }
    StagedItem[] List()=>!Ready()?[]:[..new DirectoryInfo(home).EnumerateDirectories().Select(d=>(Folder:d,File:Installer(d))).Where(x=>x.File!=null)
        .Select(x=>new StagedItem(x.Folder.Name,x.File!.Name,x.File.Length,x.Folder.CreationTimeUtc)).OrderByDescending(x=>x.Added).Take(Staging.MaxItems)];

    // The Controller's side of a staging session. Nothing is opened here.
    internal async Task Receive(Stream stream,Action<string,string> record,CancellationToken ct)
    {
        while(true)
        {
            using var idle=CancellationTokenSource.CreateLinkedTokenSource(ct);
            idle.CancelAfter(TimeSpan.FromMinutes(1));
            var q=await DiagWire.Read<DiagRequest>(stream,idle.Token);
            if(q.Action=="end")return;
            string folder="";
            DiagResult? refusal=null;
            try
            {
                if(q.Action!="offer"||q.File is not {} f)throw new InvalidDataException("Unknown operation.");
                f.Validate(true);
                if(!Staging.Allowed(f.Name))throw new InvalidDataException("Choose an EXE, MSI or MSIX file.");
                if(guard)MachineFolder.Prepare(home,true);else Directory.CreateDirectory(home);
                if(Find(f.Digest)!=null)refusal=new("Already on that PC.",Stamp:Staging.Present);
                else
                {
                    if(new DriveInfo(Path.GetPathRoot(home)!).AvailableFreeSpace<f.Length+1024L*1024*1024)throw new InvalidDataException("Not enough free space on that PC.");
                    folder=Path.Combine(home,f.Digest.ToUpperInvariant());
                    Directory.CreateDirectory(folder);
                    // Left behind if the PC lost power during an earlier copy.
                    foreach(var old in Directory.GetFiles(folder,"*.partial"))File.Delete(old);
                }
            }
            catch(Exception ex)when(ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                refusal=new(ex is InvalidDataException?ex.Message:"That PC could not prepare its staging folder.",false);
            }
            if(refusal!=null){await DiagWire.Write(stream,refusal,ct);continue;}
            var offer=q.File!;
            bool saved=false;
            try
            {
                await DiagWire.Write(stream,new DiagResult("Accepted"),ct);
                await Parcel.Save(stream,offer,Path.Combine(folder,offer.Name),ct,large:true);
                saved=true;
            }
            finally{if(!saved)try{Directory.Delete(folder);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}}
            record("staged",$"{offer.Name} {offer.Digest[..12]}");
            await DiagWire.Write(stream,new DiagResult("Staged."),ct);
        }
    }

    // Requests from the bar of the remote window.
    internal async Task Answer(StageAsk ask,Func<StageReply,Task> reply,Action<string,string> record,CancellationToken ct)
    {
        try
        {
            if(ask.Action==Staging.List){await reply(new(Items:List()));return;}
            if(Find(ask.Id) is not {} file){await reply(new("That installer is no longer on this PC.",List()));return;}
            if(ask.Action==Staging.Remove)
            {
                file.Delete();
                Directory.Delete(file.DirectoryName!);
                record("removed installer",file.Name);
                await reply(new(file.Name+" removed from this PC.",List()));
            }
            else if(ask.Action==Staging.Open)
            {
                using(var check=file.OpenRead())
                    if(!Convert.ToHexString(await SHA256.HashDataAsync(check,ct)).Equals(ask.Id,StringComparison.OrdinalIgnoreCase))
                    {
                        await reply(new(file.Name+" changed after it was staged. Remove it and stage it again."));
                        return;
                    }
                var opened=launch.Console is uint id?launch.Open(id,file.FullName):null;
                if(opened==null){await reply(new("Sign in on this PC first, then run the installer again."));return;}
                record("opened installer",$"{file.Name} {ask.Id[..12]}");
                await reply(new($"Opening {file.Name}. Windows may ask for approval."));
                _=Outcome(opened,file.Name,reply,ct);
            }
        }
        catch(Exception ex)when(ex is InvalidDataException or IOException or UnauthorizedAccessException or Win32Exception&&!ct.IsCancellationRequested)
        {
            await reply(new(ex is InvalidDataException?ex.Message:ask.Action==Staging.Remove?"Close the installer first, then remove it.":"That PC could not open its staged installers."));
        }
    }
    static async Task Outcome(Process opened,string name,Func<StageReply,Task> reply,CancellationToken ct)
    {
        using(opened)
        try
        {
            _=opened.SafeHandle; // Keeps the exit code readable.
            await opened.WaitForExitAsync(ct);
            await reply(new(opened.ExitCode switch{
                OpenInstaller.Started=>$"{name} is open on this PC.",
                OpenInstaller.Declined=>$"{name} was not approved or was canceled.",
                _=>$"Windows could not open {name}."}));
        }
        // The session may end while Windows still waits for an answer.
        catch(Exception ex)when(ex is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException or Win32Exception){}
    }
}

// Opens one staged installer as the signed-in user, never with the service's rights. Windows
// asks for administrator approval as usual. That prompt can open unseen behind other windows
// unless this window is in front, so it continues by itself only when it is.
internal sealed class OpenInstaller : SupportForm
{
    internal const string Argument="--open-staged";
    internal const int Started=0,Declined=2,Failed=3;
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    readonly string path;
    int result=Declined;
    bool busy;
    OpenInstaller(string file,bool automatic):base("Run installer",190)
    {
        path=file;TopMost=true;MinimizeBox=false;
        Head(Shelf.Box,"Run staged installer","Windows may ask for administrator approval next.");
        var name=Say(Path.GetFileName(file),1);name.ForeColor=Color.White;name.AutoEllipsis=true;
        Button cancel=Make("Cancel",(_,_)=>Close()),open=Make("Open",(_,_)=>Launch(),true);
        Foot(cancel,open);
        AcceptButton=open;CancelButton=cancel;
        if(automatic)Shown+=async(_,_)=>{
            Activate();
            await Task.Delay(400);
            if(!IsDisposed&&GetForegroundWindow()==Handle)Launch();
        };
    }
    void Launch()
    {
        if(busy)return;
        busy=true;
        TopMost=false; // Windows' own prompts have to appear above this window.
        try
        {
            using var p=Process.Start(new ProcessStartInfo(path){UseShellExecute=true,WorkingDirectory=Path.GetTempPath(),ErrorDialog=true,ErrorDialogParentHandle=Handle});
            result=Started;
        }
        catch(Win32Exception ex){result=ex.NativeErrorCode==1223?Declined:Failed;}
        Close();
    }
    internal static int Run(string file)
    {
        using var form=new OpenInstaller(file,true);
        Application.Run(form);
        return form.result;
    }
    internal static void CheckUi()
    {
        using var form=new OpenInstaller(@"C:\Sample\Example-Setup-1.0-x64.exe",false){Opacity=0,ShowInTaskbar=false,TopMost=false};
        form.Show();
        using var shot=new Bitmap(form.Width,form.Height);
        form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
        shot.Save("open-installer.local.png");
    }
}
