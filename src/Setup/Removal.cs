using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace Lantern;

// Removes one role only. The other role on the same PC keeps working.
// A Sunshine or Moonlight that the owner installed is never looked up, closed or changed.
internal static class Removal
{
    static string Common=>Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    internal static string Local=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Lantern");
    const string UpdateTask="Lantern Workstation update",Service="LanternAgent",RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run",RunValue="Lantern Workstation";
#if WORKSTATION
    static readonly string[] Rules=["Lantern Workstation streaming "];
    static readonly string[] Settings=[@"Pairing\Workstation.bin",@"Pairing\Workstation.bin.lock","Workstation"];
    static readonly bool OwnsKeys=false;
    const string About="pairing for approved sessions and the icon setting";
    static IEnumerable<(string Path,string About)> Shared(string common)=>[
        (Path.Combine(common,"Lantern.Agent"),"pairing, close password, session history and chat"),
        (Path.Combine(common,"Lantern.Staged"),"installers waiting on this PC"),
        (Path.Combine(common,"Lantern.Updates"),"update files")];
#else
    static readonly string[] Rules=["Lantern Controller discovery ","Lantern Controller sessions "];
    static readonly string[] Settings=[@"Pairing\Controller.bin",@"Pairing\Controller.bin.lock",@"Pairing\moonlight","inbox.bin","controller-view.json","controller-systems.json","Pictures",
        "ssh-signins.json","ssh-systems.json","game-servers.json","last-seen.json","pc-versions.json","last-backup.json","alerts.json","alert-limits.json","unfinished-copies.json","Before restore","Chat","Activity","Reports"];
    static readonly bool OwnsKeys=true;
    const string About="pairings, owner password, SSH sign-ins, activity log, chat and settings";
    static IEnumerable<(string Path,string About)> Shared(string common)=>[];
#endif
    static IEnumerable<string> SetupLeftovers(string common)=>Directory.EnumerateDirectories(common,"Lantern.Setup-*");

    // Every folder that an uninstall deletes from.
    internal static string[] Going(bool settings=true,bool copies=true)=>[Role.Installed,..copies?Portable():[],..settings?Shared(Common).Select(s=>s.Path).Append(Local):[]];
    internal static List<SavedKeys.Entry> UnsavedKeys()=>OwnsKeys?SavedKeys.Unsaved(Local):[];
    static string KeyIn(string file)=>$"{file} is an SSH key. Move it somewhere else first.";
    // Files in use are checked once Lantern's own programs are closed, right before anything goes.
    static IEnumerable<string> Keys(string folder)=>SavedKeys.KeyFiles(folder).Where(k=>!k.InUse).Select(k=>KeyIn(k.Path));
    // The part of Blocked that only an administrator can read.
    internal static bool Closed=>!Role.Administrator&&Shared(Common).Any(s=>Directory.Exists(s.Path));
    internal static string[] BlockedShared()=>[..Shared(Common).SelectMany(s=>Keys(s.Path))];
    // What must be settled first, so that no SSH key is lost. Empty when the uninstall may start.
    // Throws when something cannot be read. The caller must not go on then.
    internal static bool Break; // The self-test stands in for a folder that cannot be read.
    internal static IEnumerable<string> Blocked(bool settings=true,bool copies=true,Func<string[]>? shared=null)
    {
        if(Break)throw new UnauthorizedAccessException("made up");
        if(settings&&OwnsKeys)
        {
            foreach(var e in SavedKeys.Unsaved(Local))yield return $"The SSH key for {e} is saved inside Lantern. This may be the only copy.";
            foreach(string file in SavedKeys.Damaged(Local))yield return $"{file} is damaged and may hold an SSH key. Move it somewhere else first.";
        }
        foreach(string folder in new[]{Role.Installed}.Concat(copies?Portable():[]).Concat(settings&&OwnsKeys?[Local]:[]))
            foreach(string line in Keys(folder))yield return line;
        if(settings)foreach(string line in (shared??BlockedShared)())yield return line;
    }
    // Everything that Machine and Account would remove, in plain words.
    internal static IEnumerable<string> Find(bool settings=true,bool copies=true)
    {
        var products=Product.Installed(Role.Families);
        foreach(var p in products)yield return p.ToString();
        if(products.Count==0&&Directory.Exists(Role.Installed))yield return Role.Installed;
        if(ServicePath()!=null)yield return "Remote access service";
        if(HasTask())yield return "Scheduled update task";
        string[] portable=copies?[..Portable()]:[];
        foreach(string folder in portable)yield return folder+" (the copy of Lantern that runs without installation)";
        int rules=OwnRules().Count();
        if(rules>0)yield return $"{rules} firewall rule{(rules==1?"":"s")} of Lantern";
        int links=Links(portable).Count();
        if(links>0)yield return $"{links} shortcut{(links==1?"":"s")} to that copy";
        if(!settings)yield break;
        foreach(var (path,about) in Shared(Common))if(Directory.Exists(path))yield return $"{path} ({about})";
        bool other=OtherHere();
        if(!other&&Directory.Exists(Local))yield return $"{Local} ({About})";
        // Next to the other role, only these.
        if(other)foreach(string path in Items(Local,true))yield return path;
    }

    internal static Outcome Machine(string account,bool keep)
    {
        // Checked with the rights that can read everything, before anything stops.
        try{if(!keep&&BlockedShared().Length>0||Keys(Role.Installed).Any())return Outcome.KeyAtRisk;}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return Outcome.KeyAtRisk;}
        var result=Outcome.Done;
        // An update that is under way would put Lantern back.
        if(HasTask()){Role.Run("schtasks.exe",$"/end /tn \"{UpdateTask}\"");Role.Run("schtasks.exe",$"/delete /tn \"{UpdateTask}\" /f");}
        try{StopService();}catch(Exception ex)when(ex is InvalidOperationException or System.ServiceProcess.TimeoutException){} // The installer tries again.
        Role.Close([Role.Installed,..Shared(Common).Select(s=>s.Path),..Portable()]);
        // Nothing of Lantern holds a file open now, so whatever still cannot be read counts as a key.
        bool risk;
        try{risk=Going(!keep,false).Where(f=>f!=Local).Any(f=>SavedKeys.KeyFiles(f).Any());}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){risk=true;}
        if(risk)
        {
            if(ServicePath()!=null)Role.Run("sc.exe","start "+Service);
            return Outcome.KeyAtRisk|Outcome.InUse;
        }
        foreach(var product in Product.Installed(Role.Families).Where(p=>p.Machine))result|=Uninstall(product);
        if((result&Outcome.MsiFailed)!=0)return result;
        try{if(!RemoveService())result|=Outcome.SystemLeftovers;}catch(Exception){result|=Outcome.SystemLeftovers;}
        try
        {
            // By name and program together, because the owner's own Sunshine may have a rule with the same name.
            foreach(var (name,program) in OwnRules().Distinct().ToArray())Role.Run("netsh.exe",$"advfirewall firewall delete rule name=\"{name}\" program=\"{program}\"");
            if(OwnRules().Any())result|=Outcome.SystemLeftovers;
        }
        catch(Exception){result|=Outcome.SystemLeftovers;}
        if(!DeleteFolder(Role.Installed))result|=Outcome.SystemLeftovers;
        DeleteEmpty(Path.GetDirectoryName(Role.Installed)!);
        foreach(string path in SetupLeftovers(Common).ToArray())DeleteFolder(path);
        if(!keep)foreach(var (path,_) in Shared(Common))if(!DeleteFolder(path))result|=Outcome.DataLeft;
        if(Elsewhere(account,keep))result|=Outcome.OtherAccount;
        ForgetTemporaryCopy();
        return result;
    }
    internal static Outcome Account(bool keep,string[] portable)
    {
        var result=Outcome.Done;
        foreach(var product in Product.Installed(Role.Families).Where(p=>!p.Machine))result|=Uninstall(product);
        if((result&Outcome.MsiFailed)!=0)return result;
        foreach(string link in Links(portable).ToArray())
            try{File.Delete(link);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){result|=Outcome.DataLeft;}
        // Checked again right before it goes.
        foreach(string folder in portable)if(!Pure(folder)||!DeleteFolder(folder))result|=Outcome.DataLeft;
        if(!keep&&!Clear(Local,OtherHere()))result|=Outcome.DataLeft;
        return result;
    }
    static Outcome Uninstall(Product product)=>Role.Run("msiexec.exe",$"/x {product.Code} /qn /norestart") switch
    {
        0 or 1605=>Outcome.Done, // 1605 means that it is already gone.
        3010 or 1641=>Outcome.Restart,
        _=>Outcome.MsiFailed
    };

    // Whether the other role lives on this PC too. Then only this role's own files go.
    static bool OtherHere()=>!OwnsKeys&&Directory.Exists(Local)&&Directory.EnumerateFiles(Local,SavedKeys.SignIns+"*").Any()||File.Exists(Path.Combine(Local,"Pairing",Role.Other+".bin"))||Directory.Exists(Path.Combine(Path.GetDirectoryName(Role.Installed)!,Role.Other));
    static IEnumerable<string> Items(string local,bool other)
    {
        if(!Directory.Exists(local))return [];
        return other?Settings.Select(s=>Path.Combine(local,s)).Where(p=>File.Exists(p)||Directory.Exists(p)):[local];
    }
    internal static bool CheckClear(string local)=>Clear(local,false);
    static bool Clear(string local,bool other)
    {
        // The saved keys also need the pairing file, so either everything goes or nothing.
        if(OwnsKeys&&SavedKeys.Risky(local))return false;
        bool all=true;
        foreach(string path in Items(local,other).ToArray())
            if(Directory.Exists(path))all&=DeleteFolder(path);
            else try{if(SavedKeys.Risky(path))all=false;else File.Delete(path);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){all=false;}
        DeleteEmpty(Path.Combine(local,"Pairing"));
        DeleteEmpty(local);
        return all;
    }

    static dynamic Policy()=>Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2",true)!)!;
    static List<(string Name,string Program)> AllRules()
    {
        var found=new List<(string,string)>();
        foreach(dynamic rule in Policy().Rules)found.Add(((string?)rule.Name??"",(string?)rule.ApplicationName??""));
        return found;
    }
    // Lantern's rules have its name and its program. Windows may have added rules for programs in the installed folder.
    internal static bool Ours(string name,string program)
    {
#if WORKSTATION
        // A Sunshine of the owner is installed right under Program Files.
        bool mine=program.EndsWith(@"\sunshine\sunshine.exe",StringComparison.OrdinalIgnoreCase)&&
            !Role.Inside(program,[Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Sunshine")]);
#else
        bool mine=program.EndsWith(@"\Lantern.exe",StringComparison.OrdinalIgnoreCase);
#endif
        return mine&&Rules.Any(r=>name.StartsWith(r,StringComparison.OrdinalIgnoreCase))||Role.Inside(program,[Role.Installed])||Stale(name,program,File.Exists);
    }
    // Windows named these after the program when an earlier copy of Lantern first listened. That copy is gone.
    internal static bool Stale(string name,string program,Func<string,bool> exists)
    {
        string file=Path.GetFileName(program);
        return new[]{"Lantern.exe","Lantern.Workstation.exe","sunshine.exe","moonlight.exe"}.Contains(file,StringComparer.OrdinalIgnoreCase)&&
            name.Equals(file,StringComparison.OrdinalIgnoreCase)&&
            (Path.GetDirectoryName(program)??"").Split('\\').Any(p=>p.IndexOf("lantern",StringComparison.OrdinalIgnoreCase)>=0)&&!exists(program);
    }
    static IEnumerable<(string Name,string Program)> OwnRules()
    {
        // A quote cannot be passed on safely, and no rule of Lantern has one.
        try{return [..AllRules().Where(r=>!r.Name.Contains('"')&&!r.Program.Contains('"')&&Ours(r.Name,r.Program))];}
        catch(Exception ex)when(ex is COMException or FileNotFoundException){return [];}
    }

    // Copies of the Controller that ran from a folder have a firewall rule that says where they are.
    internal static IEnumerable<string> Portable()
    {
#if WORKSTATION
        return [];
#else
        try
        {
            return [..AllRules().Where(r=>Rules.Any(x=>r.Name.StartsWith(x,StringComparison.OrdinalIgnoreCase))&&r.Program.EndsWith(@"\Lantern.exe",StringComparison.OrdinalIgnoreCase))
                .Select(r=>Path.GetDirectoryName(r.Program)!).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(f=>!Role.Inside(f+"\\x",[Role.Installed])&&Pure(f))];
        }
        catch(Exception ex)when(ex is COMException or FileNotFoundException){return [];}
#endif
    }
    // Only a folder that holds a published Lantern and nothing else. Source code, keys and anybody's own files keep it from being touched.
    internal static bool Pure(string folder)
    {
        try
        {
            var root=new DirectoryInfo(folder);
            if(!root.Exists||(root.Attributes&FileAttributes.ReparsePoint)!=0||root.Parent==null)return false;
            foreach(string needed in new[]{"Lantern.exe","Lantern.dll","coreclr.dll"})if(!File.Exists(Path.Combine(folder,needed)))return false;
            // After the quick checks, because this reads every file. For a whole drive that takes minutes.
            if(SavedKeys.KeyFiles(folder).Any())return false;
            foreach(var file in root.EnumerateFiles())
                if(!Regex.IsMatch(file.Name,@"^(.+\.dll|Lantern\.exe|createdump\.exe|Lantern\.(deps|runtimeconfig)\.json|SHA256\.txt)$",RegexOptions.IgnoreCase))return false;
            foreach(var sub in root.EnumerateDirectories())
            {
                if((sub.Attributes&FileAttributes.ReparsePoint)!=0)return false;
                bool language=Regex.IsMatch(sub.Name,@"^[a-z]{2}(-[A-Za-z]+)?$");
                var files=sub.EnumerateFiles("*",SearchOption.AllDirectories);
                bool known=sub.Name.ToLowerInvariant() switch
                {
                    "moonlight"=>File.Exists(Path.Combine(sub.FullName,"Moonlight.exe")),
                    "licenses"=>true,
                    "update"=>files.All(f=>f.Name=="release.json"||Regex.IsMatch(f.Name,@"^Lantern-Workstation-[\d.]+-x64\.msi$")),
                    _=>language&&files.All(f=>f.Name.EndsWith(".resources.dll",StringComparison.OrdinalIgnoreCase))
                };
                if(!known||sub.EnumerateDirectories("*",SearchOption.AllDirectories).Any(d=>(d.Attributes&FileAttributes.ReparsePoint)!=0))return false;
            }
            return true;
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException){return false;}
    }
    // Shortcuts on this account's desktop, Start menu and taskbar that lead into those folders.
    static IEnumerable<string> Links(string[] folders)
    {
        if(folders.Length==0)yield break;
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true)!)!;
        string roaming=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach(var (place,depth) in new[]{(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),SearchOption.TopDirectoryOnly),
            (Environment.GetFolderPath(Environment.SpecialFolder.Programs),SearchOption.AllDirectories),
            (Path.Combine(roaming,@"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"),SearchOption.TopDirectoryOnly)})
        {
            string[] files;
            try{files=Directory.Exists(place)?Directory.GetFiles(place,"*.lnk",depth):[];}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){continue;}
            foreach(string file in files)
            {
                string target;
                try{target=(string)shell.CreateShortcut(file).TargetPath;}catch(COMException){continue;}
                if(Role.Inside(target,folders))yield return file;
            }
        }
    }

    // The service's program, but only when it is Lantern's.
    static string? ServicePath()
    {
#if WORKSTATION
        using var service=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+Service);
        return service?.GetValue("ImagePath") is string path&&path.IndexOf(Role.App+".exe",StringComparison.OrdinalIgnoreCase)>=0?path:null;
#else
        return null;
#endif
    }
    static bool HasTask()
    {
#if WORKSTATION
        try{return Role.Run("schtasks.exe",$"/query /tn \"{UpdateTask}\"")==0;}catch(System.ComponentModel.Win32Exception){return false;}
#else
        return false;
#endif
    }
    static void StopService()
    {
        if(ServicePath()==null)return;
        using var control=new ServiceController(Service);
        if(control.Status!=ServiceControllerStatus.Stopped)
        {
            if(control.Status!=ServiceControllerStatus.StopPending)control.Stop();
            control.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(40));
        }
    }
    // The installer normally removes these. This covers an uninstall that stopped halfway.
    static bool RemoveService()
    {
#if WORKSTATION
        using(var run=Registry.LocalMachine.OpenSubKey(RunKey,true))run?.DeleteValue(RunValue,false);
#endif
        if(ServicePath()==null)return true;
        return Role.Run("sc.exe","delete "+Service) is 0 or 1072;
    }

    // Something may still be closing, so a file in use gets a few more seconds.
    static bool DeleteFolder(string path)
    {
        for(int i=0;;i++)
            try
            {
                if(!Directory.Exists(path))return true;
                // A link leads to somebody else's files.
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return false;
                if(SavedKeys.Risky(path))return false;
                foreach(string file in Directory.EnumerateFiles(path))if((File.GetAttributes(file)&FileAttributes.ReadOnly)!=0)File.SetAttributes(file,FileAttributes.Normal);
                Directory.Delete(path,true);
                return true;
            }
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){if(i==8)return false;Thread.Sleep(700);}
    }
    static void DeleteEmpty(string path)
    {
        try{if(Directory.Exists(path)&&!Directory.EnumerateFileSystemEntries(path).Any())Directory.Delete(path);}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
    }
    // Another account's files belong to that person. This only says that they are there.
    static bool Elsewhere(string account,bool keep)
    {
        using var profiles=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        foreach(string sid in profiles?.GetSubKeyNames()??[])
        {
            if(sid==account||!sid.StartsWith("S-1-5-21-",StringComparison.Ordinal))continue;
            using var profile=profiles!.OpenSubKey(sid);
            if(profile?.GetValue("ProfileImagePath") is not string home)continue;
            if(File.Exists(Path.Combine(home,@"AppData\Local\Programs",Role.Name=="Workstation"?"Lantern Workstation Preview":"Lantern Desktop Preview",Role.App+".exe")))return true;
            if(!keep&&File.Exists(Path.Combine(home,@"AppData\Local\Lantern\Pairing",Role.Name+".bin")))return true;
        }
        return false;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool MoveFileExW(string from,string? to,int flags);
    static void ForgetTemporaryCopy()
    {
        string self=System.Windows.Forms.Application.ExecutablePath,folder=Path.GetDirectoryName(self)!;
        if(!Path.GetFileName(folder).StartsWith("Lantern-Uninstall-",StringComparison.Ordinal))return;
        MoveFileExW(self,null,4); // At the next restart.
        MoveFileExW(folder,null,4);
    }

    // Works in a new temporary folder only.
    internal static void Check()
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Uninstall: "+what);}
        string home=Path.Combine(Path.GetTempPath(),"LanternRemovalTest-"+Guid.NewGuid().ToString("N"));
        void Put(string file){string path=Path.Combine(home,file);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path,"x");}
        try
        {
            string local=Path.Combine(home,"Lantern");
            foreach(string item in Settings)Put(Path.Combine("Lantern",item,Path.GetExtension(item)==""?"file.txt":"").TrimEnd('\\'));
            if(OwnsKeys)
            {
                Require(!Clear(local,true)&&Items(local,true).Count()==Settings.Length,"a sign-in file that cannot be read stops everything");
                File.WriteAllText(Path.Combine(local,SavedKeys.SignIns),"{}");
            }
            string other=@"Lantern\Pairing\"+Role.Other+".bin";
            Put(other);Put(@"Lantern\unknown.txt");Put("beside.txt");
            Require(Items(local,true).Count()==Settings.Length,"finds every setting");
            Require(Clear(local,true)&&!Items(local,true).Any(),"removes this role's settings");
            Require(File.Exists(Path.Combine(home,other))&&File.Exists(Path.Combine(local,"unknown.txt")),"keeps the other role");
            Require(Clear(local,false)&&!Directory.Exists(local)&&File.Exists(Path.Combine(home,"beside.txt")),"removes everything when only this role was here");
            Require(Clear(local,false)&&DeleteFolder(local),"nothing left is fine");

            void Publish(string name)
            {
                foreach(string file in new[]{"Lantern.exe","Lantern.dll","coreclr.dll","createdump.exe","Lantern.deps.json","Lantern.runtimeconfig.json",@"de\System.Windows.Forms.resources.dll",@"zh-Hans\a.resources.dll",@"moonlight\Moonlight.exe",@"moonlight\qml\a.qml",@"update\release.json",@"update\Lantern-Workstation-0.36.0-x64.msi"})
                    Put(Path.Combine(name,file));
            }
            string At(string name)=>Path.Combine(home,name);
            Publish("good");
            Require(Pure(At("good")),"recognizes a published copy");
            foreach(string extra in new[]{"notes.docx","lantern-release.key",@".git\config",@"src\a.cs","Lantern.csproj",@"de\holiday.jpg",@"update\other.msi",@"release-key\lantern-release.key",@"moonlight\id_rsa",@"licenses\server.txt"})
            {
                string name="bad"+Guid.NewGuid().ToString("N");
                Publish(name);Put(Path.Combine(name,extra));
                if(extra.StartsWith("moonlight")||extra.StartsWith("licenses"))File.WriteAllText(Path.Combine(home,name,extra),"-----BEGIN OPENSSH PRIVATE KEY-----\nmade up\n");
                Require(!Pure(At(name)),"leaves a folder with "+extra);
            }
            Require(!Pure(home)&&!Pure(At("missing"))&&!Pure(@"C:\"),"leaves other folders");
            Require(DeleteFolder(At("good"))&&!Directory.Exists(At("good")),"deletes a copy");

            // A key file anywhere inside stops the deletion, whatever it is called.
            foreach(string text in new[]{"-----BEGIN OPENSSH PRIVATE KEY-----\nmade up","Bag Attributes\n-----BEGIN RSA PRIVATE KEY-----\nmade up","PuTTY-User-Key-File-3: ssh-ed25519\nmade up"})
            {
                Put(@"holds\deep\er\notes.txt");File.WriteAllText(Path.Combine(home,@"holds\deep\er\notes.txt"),text);
                Require(!DeleteFolder(At("holds"))&&File.ReadAllText(Path.Combine(home,@"holds\deep\er\notes.txt"))==text,"never deletes a key file");
            }
            // A log that a program is writing can be read. A file that it keeps to itself is in use, and stays.
            Put(@"busy\sunshine.log");
            string busy=Path.Combine(home,@"busy\sunshine.log");
            using(new FileStream(busy,FileMode.Open,FileAccess.Write,FileShare.Read))Require(!SavedKeys.KeyFiles(At("busy")).Any()&&!Keys(At("busy")).Any(),"an open log is no key");
            using(new FileStream(busy,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                Require(SavedKeys.KeyFiles(At("busy")).Single().InUse&&!Keys(At("busy")).Any()&&SavedKeys.Risky(At("busy")),"a file in use is not called a key, and still stays");
            File.WriteAllText(busy,"-----BEGIN OPENSSH PRIVATE KEY-----\nmade up");
            using(new FileStream(busy,FileMode.Open,FileAccess.Write,FileShare.Read))Require(Keys(At("busy")).Any()&&!DeleteFolder(At("busy")),"a key in an open file is still found");
            Put(@"Lantern.Agent\stream\key.pem");File.WriteAllText(Path.Combine(home,@"Lantern.Agent\stream\key.pem"),"-----BEGIN PRIVATE KEY-----\nmade up");
            Require(DeleteFolder(At("Lantern.Agent")),"deletes the key that Lantern's own Sunshine made");

            // What cannot be read counts as a key, for the folder itself and for the sign-in file.
            string closed=At("closed"),inner=Path.Combine(closed,"inner"),store=Path.Combine(At("half"),SavedKeys.SignIns);
            Put(@"closed\inner\a.txt");Put(@"half\"+SavedKeys.SignIns);
            using(var me=System.Security.Principal.WindowsIdentity.GetCurrent())
            {
                var deny=new System.Security.AccessControl.FileSystemAccessRule(me.User!,System.Security.AccessControl.FileSystemRights.ReadData,System.Security.AccessControl.AccessControlType.Deny);
                void Set(bool on)
                {
                    var folder=Directory.GetAccessControl(inner);var file=File.GetAccessControl(store);
                    if(on){folder.AddAccessRule(deny);file.AddAccessRule(deny);}else{folder.RemoveAccessRule(deny);file.RemoveAccessRule(deny);}
                    Directory.SetAccessControl(inner,folder);File.SetAccessControl(store,file);
                }
                Set(true);
                try
                {
                    Require(SavedKeys.Risky(closed)&&!DeleteFolder(closed),"a folder that cannot be read stays");
                    bool told=false;
                    try{SavedKeys.Unsaved(At("half"));}catch(UnauthorizedAccessException){told=true;}
                    Require(told&&SavedKeys.Risky(At("half"))&&!DeleteFolder(At("half")),"a sign-in file that cannot be read is never taken for an empty one");
                }
                finally{Set(false);}
            }

            string installed=Role.Installed;
            Require(!Ours("Sunshine",@"C:\Program Files\Sunshine\sunshine.exe")&&!Ours("Moonlight Game Streaming Client",@"C:\Program Files\Moonlight Game Streaming\Moonlight.exe")&&
                !Ours("sunshine.exe",@"C:\Program Files\Sunshine\sunshine.exe")&&!Ours(Rules[0]+"TCP",@"C:\Program Files\Sunshine\sunshine.exe"),"the owner's Sunshine and Moonlight keep their rules");
            Require(Ours("anything",installed+@"\moonlight\Moonlight.exe")&&Ours(Rules[0]+"1",Role.Name=="Workstation"?@"D:\x\sunshine\sunshine.exe":@"D:\x\Lantern.exe"),"Lantern's rules go");
            const string gone=@"D:\Lantern\obj\sunshine\sunshine.exe";
            Require(Stale("sunshine.exe",gone,_=>false)&&!Stale("sunshine.exe",gone,_=>true)&&!Stale("Sunshine",gone,_=>false)&&
                !Stale("sunshine.exe",@"D:\Games\sunshine.exe",_=>false)&&!Stale("sunshine.exe",@"C:\Program Files\Sunshine\sunshine.exe",_=>false),"only rules of deleted Lantern copies go");
        }
        finally{if(Directory.Exists(home))Directory.Delete(home,true);}
    }
}
