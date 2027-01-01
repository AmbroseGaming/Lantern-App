using System.ComponentModel;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace Lantern;

// Uninstalls programs that Windows lists on this PC. The Controller only names an entry of that
// list. What runs always comes from this PC's own registry, read again at that moment.
internal sealed class Removals(ILaunch launch,Func<ProgramPlace[]>? places=null)
{
    internal const string Quiet="quiet",Ask="ask",None="none",Self="lantern";
    internal sealed record Way(string Removal,string Program="",string Arguments="",string? Sid=null);
    static readonly TimeSpan QuietLimit=TimeSpan.FromMinutes(30),AskLimit=TimeSpan.FromMinutes(60);
    readonly Func<ProgramPlace[]> places=places??Everyone;
    readonly object sync=new();
    Removing? current;
    bool working;
    internal Removing? Current{get{lock(sync)return current;}}

    // The machine's programs and those of every account whose settings are loaded, so everyone signed in.
    internal static ProgramPlace[] Everyone()
    {
        var found=new List<ProgramPlace>(ProgramPlace.Machine);
        using var users=RegistryKey.OpenBaseKey(RegistryHive.Users,RegistryView.Registry64);
        foreach(string sid in users.GetSubKeyNames())
        {
            if(!sid.StartsWith("S-1-5-21-")&&!sid.StartsWith("S-1-12-1-")||sid.EndsWith("_Classes"))continue;
            string name="Another user";
            try{name=new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value.Split('\\')[^1];}
            catch(Exception ex)when(ex is IdentityNotMappedException or SystemException){}
            found.Add(new(sid,RegistryHive.Users,RegistryView.Registry64,sid+"\\"+ProgramPlace.Uninstall,"User "+name,sid));
        }
        return [..found];
    }
    internal DiagResult List()=>new("Installed desktop programs",Inventory:Snapshot.Read(places(),(place,id,key)=>Plan(place,id,key,false).Removal),
        Removal:Current is {Done:false} running?running:null);
    (Entry App,Way Way)? Find(string key,bool own)=>Find(places(),key,own);
    static (Entry App,Way Way)? Find(ProgramPlace[] places,string key,bool own)
    {
        int cut=key.IndexOf('|');
        if(cut<1||key.IndexOf('\\')>=0||places.FirstOrDefault(p=>p.Id==key[..cut]) is not {} place)return null;
        using var root=RegistryKey.OpenBaseKey(place.Hive,place.View);
        using var item=root.OpenSubKey(place.Path+"\\"+key[(cut+1)..]);
        if(ProgramPlace.Entry(item,place.Scope) is not {} app)return null;
        return (app with{Key=key,Removal=Plan(place,key[(cut+1)..],item!,false).Removal},Plan(place,key[(cut+1)..],item!,own));
    }
    // The uninstaller with its own window, for the helper that runs as the signed-in user.
    internal static (Entry App,Way Way)? Own(string key)=>Find(Everyone(),key,true);

    static Way Plan(ProgramPlace place,string id,RegistryKey key,bool own)
    {
        string Value(string name)=>ProgramPlace.Value(key,name);
        // Removing the service would end this connection and could not report a result.
        if(Value("DisplayName")=="Lantern Workstation")return new(Self);
        if(Value("NoRemove")=="1")return new(None);
        if(Value("WindowsInstaller")=="1"&&Guid.TryParseExact(id,"B",out _))
            return new(own?Ask:Quiet,Path.Combine(Environment.SystemDirectory,"msiexec.exe"),$"/x {id}{(own?"":" /qn /norestart")}",place.Sid);
        string silent=Value("QuietUninstallString"),normal=Value("UninstallString");
        // A user's own entry runs only as that user. Everything else runs with the service's rights,
        // so its program must be one that ordinary users cannot replace, and not a script runner.
        if(!own&&Split(silent) is {} q&&(place.Sid!=null?!silent.Contains('%'):Guarded(q.Program)&&!InWindows(q.Program)))
            return new(Quiet,q.Program,q.Arguments,place.Sid);
        return (Split(normal)??Split(silent)) is {} a?new(Ask,a.Program,a.Arguments,place.Sid):new(None);
    }
    // Takes a registered command apart. Null when its program does not exist.
    internal static (string Program,string Arguments)? Split(string text)
    {
        text=Environment.ExpandEnvironmentVariables(text).Trim();
        if(text=="")return null;
        string program,rest;
        if(text[0]=='"')
        {
            int end=text.IndexOf('"',1);
            if(end<0)return null;
            program=text[1..end];rest=text[(end+1)..];
        }
        else
        {
            // Many entries leave out the quotes around a path with spaces.
            int at=text.IndexOf(' ');
            while(at>0&&!File.Exists(text[..at])&&!File.Exists(text[..at]+".exe"))at=text.IndexOf(' ',at+1);
            if(at<0&&!File.Exists(text)&&!File.Exists(text+".exe"))at=text.IndexOf(' ');
            program=at<0?text:text[..at];rest=at<0?"":text[at..];
        }
        if(program=="")return null;
        // Never the current folder or PATH.
        foreach(string place in Path.IsPathFullyQualified(program)?new[]{program}:program.IndexOfAny(['\\','/',':'])>=0?[]:
            [Path.Combine(Environment.SystemDirectory,program),Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),program)])
        foreach(string file in new[]{place,place+".exe"})
            if(File.Exists(file))return (Path.GetFullPath(file),rest.Trim());
        return null;
    }
    static bool InWindows(string file)=>file.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows)+"\\",StringComparison.OrdinalIgnoreCase);

    const FileSystemRights Replace=FileSystemRights.Delete|FileSystemRights.DeleteSubdirectoriesAndFiles|FileSystemRights.ChangePermissions|FileSystemRights.TakeOwnership
        |(FileSystemRights)0x10000000|(FileSystemRights)0x40000000; // GENERIC_ALL and GENERIC_WRITE
    const FileSystemRights Change=Replace|FileSystemRights.WriteData|FileSystemRights.AppendData;
    static readonly SecurityIdentifier[] Trusted=[new(WellKnownSidType.LocalSystemSid,null),new(WellKnownSidType.BuiltinAdministratorsSid,null),
        new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464")]; // TrustedInstaller
    static bool Safe(FileSystemSecurity acl,FileSystemRights mask)=>acl.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner&&Trusted.Contains(owner)&&
        !acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Any(r=>r.AccessControlType==AccessControlType.Allow&&
            (r.PropagationFlags&PropagationFlags.InheritOnly)==0&&(r.FileSystemRights&mask)!=0&&!Trusted.Contains((SecurityIdentifier)r.IdentityReference));
    // Only administrators can change this program, what lies beside it, or swap a folder above it.
    internal static bool Guarded(string path)
    {
        try
        {
            var file=new FileInfo(path);
            if(path.StartsWith(@"\\")||new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Fixed||
                (file.Attributes&FileAttributes.ReparsePoint)!=0||!Safe(file.GetAccessControl(),Change))return false;
            for(var folder=file.Directory;folder?.Parent!=null;folder=folder.Parent)
                if((folder.Attributes&FileAttributes.ReparsePoint)!=0||!Safe(folder.GetAccessControl(),folder.FullName==file.DirectoryName?Change:Replace))return false;
            return true;
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or SystemException){return false;}
    }

    internal DiagResult Begin(DiagRequest q,Action<string,string> record)
    {
        static DiagResult No(string why)=>new(why,false);
        if(q.Program is not {} wanted)return No("Unknown operation.");
        lock(sync)
        {
            if(working)return No($"{current!.Program} is still being uninstalled. Wait until that is done.");
            if(Find(wanted.Key,q.Action=="uninstall-ask") is not {} found)return No("That program is no longer installed. Refresh the list.");
            if(found.App!=wanted)return No("That program changed since the list was read. Refresh the list.");
            string name=found.App.Name,label=(name+" "+(name.Contains(found.App.Version)?"":found.App.Version)).Trim();
            var way=found.Way;
            if(way.Removal==Self)return No("Lantern Workstation cannot uninstall itself from here. Use Windows Settings on that PC.");
            if(way.Removal==None)return No($"{name} has no working uninstaller on that PC.");
            uint? session=null;
            if(way.Sid!=null)
            {
                session=launch.Users().Where(id=>launch.Sid(id)==way.Sid).Select(id=>(uint?)id).FirstOrDefault();
                if(session==null)return No($"{name} belongs to one user. Sign in as that user on that PC first.");
            }
            try
            {
                if(way.Removal==Ask)
                {
                    session??=launch.Console is uint id&&launch.Users().Contains(id)?id:null;
                    if(session==null||launch.OpenUninstaller(session.Value,wanted.Key) is not {} helper)
                        return No($"{name} asks questions on the screen when it is uninstalled. Sign in on that PC first.");
                    record("opened uninstaller",label);
                    var state=current=new(name,$"The uninstaller of {name} is waiting on that PC. End this session, open Remote control and choose Open there.",Waiting:true);
                    _=Watch(helper,wanted.Key,label,state,record);
                }
                else
                {
                    var run=launch.Run(session,way.Program,way.Arguments)??throw new Win32Exception();
                    working=true;
                    record("uninstalling",label);
                    current=new(name,$"Uninstalling {name}…");
                    _=Finish(run,wanted.Key,name,label,record);
                }
            }
            catch(Win32Exception ex)
            {
                return No(ex.NativeErrorCode==740?$"{name} needs administrator approval. Use “Uninstall with its own window” instead.":$"Windows could not start the uninstaller of {name}.");
            }
            return new(current.Note,Removal:current);
        }
    }
    bool Gone(string key)
    {
        try{return Find(key,false)==null;}
        catch(Exception ex)when(Snapshot.Unavailable(ex)){return false;}
    }
    async Task<bool> GoneWithin(string key,int seconds)
    {
        for(int i=0;;i++)
        {
            if(Gone(key))return true;
            if(i>=seconds*2)return false;
            await Task.Delay(500);
        }
    }
    async Task Finish(Process run,string key,string name,string label,Action<string,string> record)
    {
        Removing end;
        try
        {
            int? code=null;
            using(run)
            using(var limit=new CancellationTokenSource(QuietLimit))
                try{await run.WaitForExitAsync(limit.Token);code=run.ExitCode;}catch(OperationCanceledException){}
            // Some uninstallers continue in a second process after the first one has ended.
            bool gone=await GoneWithin(key,code is 0 or 1641 or 3010?60:3);
            end=gone?new(name,$"{name} was uninstalled.{(code is 1641 or 3010?" Restart that PC to finish.":"")}",true):
                new(name,code switch{
                    null=>$"The uninstaller of {name} has not finished after 30 minutes. It may be waiting for an answer that nobody can see.",
                    0 or 1641 or 3010=>$"The uninstaller of {name} ended, but Windows still lists the program. Refresh the list in a minute.",
                    1602=>$"{name} was not uninstalled. It was canceled on that PC.",
                    1618=>$"{name} was not uninstalled. Windows is busy with another installation on that PC. Try again later.",
                    _=>$"{name} was not uninstalled. Its uninstaller reported error {code}. Close the program there, or try “Uninstall with its own window”."},true,false);
        }
        catch(Exception ex)when(ex is not OutOfMemoryException){end=new(name,$"Lantern lost track of the uninstaller of {name}. Refresh the list.",true,false);}
        lock(sync){working=false;current=end;}
        record(end.Ok?"uninstalled":"uninstall failed",end.Ok?label:label+". "+end.Note);
    }
    // Nobody waits for this one. It only notes how it ended, so another uninstall can start meanwhile.
    async Task Watch(Process helper,string key,string label,Removing state,Action<string,string> record)
    {
        string name=state.Program;
        Removing end=new(name,$"{name} is still installed. Nobody finished its uninstaller.",true,false);
        try
        {
            using(helper)
            {
                bool opened=false;
                for(var clock=Stopwatch.StartNew();clock.Elapsed<AskLimit;await Task.Delay(1000))
                {
                    if(Gone(key)){end=new(name,$"{name} was uninstalled.",true);break;}
                    if(opened||!helper.HasExited)continue;
                    opened=true;
                    if(helper.ExitCode!=OpenUninstaller.Started)
                    {
                        end=new(name,helper.ExitCode==OpenUninstaller.Declined?$"{name} was not uninstalled. It was canceled on that PC.":$"Windows could not open the uninstaller of {name}.",true,false);
                        break;
                    }
                    var next=state with{Note=$"The uninstaller of {name} is open on that PC. Click through it in Remote control."};
                    lock(sync)if(ReferenceEquals(current,state))current=next;
                    state=next;
                }
            }
        }
        catch(Exception ex)when(ex is not OutOfMemoryException){}
        lock(sync)if(ReferenceEquals(current,state))current=end;
        record(end.Ok?"uninstalled":"uninstall failed",end.Ok?label:label+". "+end.Note);
    }

    internal static void Check()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Uninstall: "+what);}
        string system=Environment.SystemDirectory;
        Require(Split("MsiExec.exe /X{A}")==(Path.Combine(system,"msiexec.exe"),"/X{A}")||Split("MsiExec.exe /X{A}") is {Arguments:"/X{A}"},"bare program");
        Require(Split($"\"{system}\\ping.exe\" -n 1") is {Arguments:"-n 1"},"quoted program");
        Require(Split("ping -n 1") is {} bare&&bare.Program.EndsWith("ping.exe",StringComparison.OrdinalIgnoreCase),"missing extension");
        Require(Split(@"C:\No such folder\gone.exe /S")==null&&Split("")==null&&Split(@"..\ping.exe")==null&&Split("\"broken")==null,"missing program");
        var folder=Directory.CreateTempSubdirectory("Lantern uninstall check");
        try
        {
            string file=Path.Combine(folder.FullName,"un install.exe");
            File.WriteAllText(file,"");
            Require(Split(file+" /S --x")==(file,"/S --x"),"spaces without quotes");
            Require(!Guarded(file),"a program that a user can replace never runs as the service");
        }
        finally{folder.Delete(true);}
        Require(Guarded(Path.Combine(system,"msiexec.exe"))&&InWindows(Path.Combine(system,"cmd.exe")),"a protected program");
        // Reads this PC's real list. Starts nothing.
        var apps=Snapshot.Read(Everyone(),(place,id,key)=>Plan(place,id,key,false).Removal).Apps;
        Require(apps.All(a=>a.Removal is Quiet or Ask or None or Self&&Find(Everyone(),a.Key,false)?.App==a),"every entry can be found again");
        File.WriteAllLines("removal.local.log",apps.GroupBy(a=>a.Removal).Select(g=>$"{g.Key} {g.Count()}"));
    }
}

// Opens a program's own uninstaller as the signed-in user, never with the service's rights. It
// waits for a click, because Windows' approval prompt goes away by itself after two minutes.
internal sealed class OpenUninstaller : SupportForm
{
    internal const string Argument="--open-uninstaller";
    internal const int Started=0,Declined=2,Failed=3;
    internal static string Command(string key)=>Argument+" "+Convert.ToHexString(Encoding.UTF8.GetBytes(key));
    readonly System.Windows.Forms.Timer limit=new(){Interval=60*60*1000};
    readonly string key;
    int result=Declined;
    OpenUninstaller(string key,string program):base("Uninstall",212)
    {
        this.key=key;
        TopMost=true;MinimizeBox=false;
        Head(Shelf.Bin,"Uninstall a program","Your Controller asked for this. The program's own uninstaller opens next.");
        var what=Say(program,1);what.ForeColor=Color.White;what.AutoEllipsis=true;
        var cancel=Make("Cancel",(_,_)=>Close());
        Foot(cancel,Make("Open",(_,_)=>Launch(),true));
        CancelButton=cancel;
        limit.Tick+=(_,_)=>Close();
        limit.Start();
    }
    void Launch()
    {
        TopMost=false; // Windows' own prompts have to appear above this window.
        result=Failed;
        try
        {
            if(Removals.Own(key) is {Way:{Removal:Removals.Ask} way})
            {
                using var p=Process.Start(new ProcessStartInfo(way.Program,way.Arguments){UseShellExecute=true,WorkingDirectory=Path.GetTempPath(),ErrorDialog=true,ErrorDialogParentHandle=Handle});
                result=Started;
            }
        }
        catch(Win32Exception ex){if(ex.NativeErrorCode==1223)result=Declined;}
        catch(Exception ex)when(Snapshot.Unavailable(ex)){}
        Close();
    }
    internal static int Run(string text)
    {
        string key;
        try{key=Encoding.UTF8.GetString(Convert.FromHexString(text));}catch(FormatException){return Failed;}
        if(Removals.Own(key) is not {} found)return Failed;
        using var form=new OpenUninstaller(key,found.App.Name+"  "+found.App.Version);
        Application.Run(form);
        return form.result;
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)limit.Dispose();
        base.Dispose(disposing);
    }
    internal static void CheckUi()
    {
        using var form=new OpenUninstaller("","Example Studio  1.7"){Opacity=0,ShowInTaskbar=false,TopMost=false};
        form.Show();
        using var shot=new Bitmap(form.Width,form.Height);
        form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
        shot.Save("open-uninstaller.local.png");
    }
}
