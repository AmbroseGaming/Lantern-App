using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace Lantern;

// What the runner does to the PC. The self-test uses a pretend one.
internal interface IMachine
{
    void Close();                   // Stops the service and Lantern's other programs
    int Install(string package);    // Windows Installer's own result
    int Remove();                   // Whichever Workstation version is installed
    void Start();                   // Starts the service if it is not running
    Task<AgentStatus?> Status();
    void Reopen();                  // Brings back the tray icons that Close ended
    Task Wait(int seconds);
}

// Replaces the Workstation from outside, because the service cannot replace itself. It keeps
// going until the new version works or the earlier one is back.
internal sealed class UpdateRunner(UpdateFiles files,IMachine pc,string key)
{
    const int Busy=1618,Limit=3;
    internal async Task<UpdateOutcome> Run(UpdateJob job,CancellationToken ct=default)
    {
        void Save(UpdateJob next){files.Save(next);job=next;}
        UpdateOutcome Done(string result,string note)
        {
            pc.Reopen();
            var outcome=new UpdateOutcome(job.From,job.Release.Version,result,note,DateTime.UtcNow);
            files.Save(outcome);
            // A PC without a working version tries again after a restart.
            if(result!=Updating.Failed)files.EndJob();
            return outcome;
        }
        if(job.Phase==UpdateJob.Install)
        {
            string why="";
            if(!await files.Intact(job.Release,key,ct))why="The package was damaged on that PC.";
            for(int waits=0;why=="";)
            {
                if(job.Tries>=Limit){why="The installation was interrupted several times.";break;}
                Save(job with{Tries=job.Tries+1});
                pc.Close();
                int code=pc.Install(files.Package(job.Release));
                if(code is 0 or 1641 or 3010){Save(job with{Phase=UpdateJob.Verify});break;}
                // Windows is installing something else. That does not count as a try.
                if(code==Busy&&waits++<20){Save(job with{Tries=job.Tries-1});pc.Start();await pc.Wait(30);continue;}
                why=code==Busy?"Windows was busy installing something else.":$"Windows Installer stopped with error {code}.";
            }
            if(why!="")
            {
                // Windows Installer puts the earlier version back when an installation fails.
                if(await Works(job.From,job.Paired,false,60))return Done(Updating.Kept,why);
                Save(job with{Phase=UpdateJob.Restore,Why=why});
            }
        }
        if(job.Phase==UpdateJob.Verify)
        {
            if(!await Works(job.Release.Version,job.Paired,false,120))
                Save(job with{Phase=UpdateJob.Restore,Why="The new version did not start correctly."});
            // Ten minutes, so that a Controller that was closed for a moment can come back.
            else if(!await Works(job.Release.Version,job.Paired,job.Paired,600))
                Save(job with{Phase=UpdateJob.Restore,Why="The new version could not find the Controller within 10 minutes."});
            else return Done(Updating.Updated,"");
        }
        for(int i=0;i<Limit;i++)
        {
            pc.Close();
            pc.Remove();
            int code=pc.Install(files.Previous);
            if(code==Busy)await pc.Wait(30);
            if(await Works(job.From,job.Paired,false,60))return Done(Updating.Kept,job.Why);
        }
        return Done(Updating.Failed,job.Why+" The earlier version could not be put back either.");
    }
    // The service answers with the right version and still has its pairing.
    async Task<bool> Works(string version,bool paired,bool contact,int seconds)
    {
        for(int i=0;i<=seconds;i+=2)
        {
            var now=await pc.Status();
            if(now!=null&&now.Version==version&&(!paired||now.Controller!=null)&&(!contact||now.Contact))return true;
            if(now==null&&i%10==0)pc.Start();
            await pc.Wait(2);
        }
        return false;
    }

    sealed class Pretend : IMachine
    {
        internal string Installed="1.0.0";
        internal bool Up=true,Paired=true,Contact=true,NewStarts=true,KeepsPairing=true;
        internal Queue<int> Codes=new();
        internal int Installs,Removals,Closed,Reopened;
        internal Action<Pretend>? Cut;
        public void Close(){Up=false;Closed++;}
        public int Install(string package)
        {
            Installs++;
            Cut?.Invoke(this);
            int code=Codes.Count>0?Codes.Dequeue():0;
            if(code is not (0 or 3010))return code;
            bool old=package.EndsWith("previous.msi");
            Installed=old?"1.0.0":"2.0.0";
            Paired=old||KeepsPairing;
            return code;
        }
        public int Remove(){Removals++;Installed="";return 0;}
        public void Start(){Up=Installed=="1.0.0"||Installed=="2.0.0"&&NewStarts;}
        public Task<AgentStatus?> Status()=>Task.FromResult(Up?new AgentStatus(Paired?"Controller":null,Version:Installed,Contact:Contact):null);
        public void Reopen()=>Reopened++;
        public Task Wait(int seconds)=>Task.CompletedTask;
    }
    internal static async Task Check()
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Update runner: "+what);}
        var dir=Directory.CreateTempSubdirectory("LanternUpdate");
        try
        {
            using var signer=System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
            var q=signer.ExportParameters(false).Q;
            string key=Convert.ToHexString(q.X!)+Convert.ToHexString(q.Y!);
            byte[] bytes=Parcel.Fixture();
            string digest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            string Sign(string version,long length)=>Convert.ToBase64String(signer.SignData(Encoding.UTF8.GetBytes(Release.Text(version,length,digest)),System.Security.Cryptography.HashAlgorithmName.SHA256));
            var release=new Release("2.0.0",bytes.Length,digest,Sign("2.0.0",bytes.Length));
            Require(release.Genuine(key),"accepts a signed release");
            Require(!release.Genuine("")&&!release.Genuine(new string('0',128)),"refuses everything without the right key");
            Require(!(release with{Version="3.0.0"}).Genuine(key)&&!(release with{Length=1}).Genuine(key)&&!(release with{Digest=new string('A',64)}).Genuine(key),"refuses changed details");
            Require(!(release with{Version="2.0",Signature=Sign("2.0",bytes.Length)}).Genuine(key)&&!(release with{Version=@"..\2.0.0",Signature=Sign(@"..\2.0.0",bytes.Length)}).Genuine(key),"refuses an odd version");
            Require(Updating.Newer("0.30.0","0.29.9")&&Updating.Newer("0.100.0","0.30.0")&&!Updating.Newer("0.30.0","0.30.0")&&!Updating.Newer("0.9.0","0.30.0")&&!Updating.Newer("x","0.1.0"),"compares versions");

            async Task<(UpdateOutcome Result,Pretend Pc,UpdateFiles Files)> Try(string name,Action<Pretend> setup,Func<UpdateJob,UpdateJob>? change=null,bool damage=false)
            {
                var files=new UpdateFiles(Path.Combine(dir.FullName,name),false);
                files.Prepare();
                File.WriteAllBytes(files.Package(release),damage?bytes[1..]:bytes);
                var job=new UpdateJob(release,"1.0.0","",true);
                if(change!=null)job=change(job);
                files.Save(job);
                var pc=new Pretend();
                setup(pc);
                return (await new UpdateRunner(files,pc,key).Run(files.Job()!),pc,files);
            }
            var good=await Try("good",_=>{});
            Require(good is {Result.Result:Updating.Updated,Pc:{Installed:"2.0.0",Installs:1,Up:true,Closed:1,Reopened:1}}&&good.Files.Job()==null&&good.Files.Outcome()?.Result==Updating.Updated,"a normal update");
            good.Files.Tidy();
            Require(!File.Exists(good.Files.Package(release)),"cleans up");
            var restart=await Try("restart",p=>p.Codes.Enqueue(3010));
            Require(restart is {Result.Result:Updating.Updated,Pc.Installed:"2.0.0"},"a restart that can wait");
            var refused=await Try("refused",p=>p.Codes.Enqueue(1603));
            Require(refused is {Result.Result:Updating.Kept,Pc:{Installed:"1.0.0",Up:true,Removals:0}}&&refused.Result.Note.Contains("1603"),"a failed installation keeps the old version");
            var busy=await Try("busy",p=>{for(int i=0;i<5;i++)p.Codes.Enqueue(Busy);});
            Require(busy is {Result.Result:Updating.Updated,Pc.Installs:6},"waits for another installation");
            var dead=await Try("dead",p=>p.NewStarts=false);
            Require(dead is {Result.Result:Updating.Kept,Pc:{Installed:"1.0.0",Up:true,Removals:1}},"goes back when the new version does not start");
            var lost=await Try("lost",p=>p.KeepsPairing=false);
            Require(lost is {Result.Result:Updating.Kept,Pc:{Installed:"1.0.0",Paired:true}},"goes back when the pairing is gone");
            var silent=await Try("silent",p=>p.Contact=false);
            Require(silent is {Result.Result:Updating.Kept,Pc:{Installed:"1.0.0",Up:true}}&&silent.Result.Note.Contains("Controller"),"goes back when the Controller stays out of reach");
            var damaged=await Try("damaged",_=>{},damage:true);
            Require(damaged is {Result.Result:Updating.Kept,Pc:{Installed:"1.0.0",Installs:0}},"never installs a damaged package");
            var unsigned=await Try("unsigned",_=>{},j=>j with{Release=release with{Signature=Sign("2.0.1",bytes.Length)}});
            Require(unsigned is {Result.Result:Updating.Kept,Pc.Installs:0},"never installs an unsigned package");
            // Power fails in the middle of an installation, which leaves nothing installed. The runner starts again with Windows.
            var power=new UpdateFiles(Path.Combine(dir.FullName,"power"),false);
            power.Prepare();
            File.WriteAllBytes(power.Package(release),bytes);
            power.Save(new UpdateJob(release,"1.0.0","",true));
            var pc2=new Pretend{Cut=p=>{p.Installed="";throw new IOException("power");}};
            for(int i=0;i<Limit;i++)
                try{await new UpdateRunner(power,pc2,key).Run(power.Job()!);Require(false,"power cut");}catch(IOException){}
            Require(power.Job() is {Tries:Limit,Phase:UpdateJob.Install},"remembers each try");
            pc2.Cut=null;
            var after=await new UpdateRunner(power,pc2,key).Run(power.Job()!);
            Require(after.Result==Updating.Kept&&pc2 is {Installed:"1.0.0",Up:true},"puts the old version back after repeated power cuts");
            var resumed=await Try("resumed",p=>{p.Installed="2.0.0";p.Up=false;},j=>j with{Phase=UpdateJob.Verify});
            Require(resumed is {Result.Result:Updating.Updated,Pc.Installs:0},"finishes the check after a restart");
            var stuck=await Try("stuck",p=>{p.NewStarts=false;for(int i=0;i<9;i++)p.Codes.Enqueue(i==0?0:1603);});
            Require(stuck.Result.Result==Updating.Failed&&stuck.Files.Job()!=null,"keeps the job when nothing could be installed");
            stuck.Pc.Codes.Clear();
            Require((await new UpdateRunner(stuck.Files,stuck.Pc,key).Run(stuck.Files.Job()!)).Result==Updating.Kept&&stuck.Pc.Installed=="1.0.0","repairs it at the next start");
        }
        finally{dir.Delete(true);}
    }
}

// The real PC. The runner is a copy of this program in the protected update folder. Windows runs
// it as a scheduled task, so it outlives the service and starts again after a power cut.
internal sealed class UpdateMachine(UpdateFiles files,string program) : IMachine
{
    internal const string Argument="--update-runner";
    const string TaskName="Lantern Workstation update",UpgradeCode="{0D1C53E2-6B0B-4C53-9F1D-6E9B6A0E7A41}";
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiEnumRelatedProductsW(string upgrade,int reserved,int index,StringBuilder product);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiGetProductInfoW(string product,string property,StringBuilder value,ref int size);
    static string Exe=>Path.GetFileName(Environment.ProcessPath!);
    static string System32(string name)=>Path.Combine(Environment.SystemDirectory,name);
    static string? Product()
    {
        var code=new StringBuilder(39);
        return MsiEnumRelatedProductsW(UpgradeCode,0,0,code)==0?code.ToString():null;
    }
    static string About(string product,string property)
    {
        int size=1024;
        var value=new StringBuilder(size);
        return MsiGetProductInfoW(product,property,value,ref size)==0?value.ToString():"";
    }
    static dynamic Tasks()
    {
        dynamic service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true)!)!;
        service.Connect();
        return service;
    }

    // Called by the service. Nothing on the PC changes until the task runs.
    internal static void Begin(UpdateFiles files,UpdateJob job)
    {
        // Windows Installer keeps the whole package of every installed program. That is the way back.
        string product=Product()??throw new InvalidDataException("Lantern on that PC was not installed with its setup package.");
        string cached=About(product,"LocalPackage");
        if(About(product,"VersionString")!=job.From||!File.Exists(cached)||new FileInfo(cached).Length<20*1024*1024)
            throw new InvalidDataException("That PC has no copy of its current version to go back to. Install the update there by hand.");
        File.Copy(cached,files.Previous,true);
        Copy(AppContext.BaseDirectory,files.Runner,true);
        files.Save(job);
        try
        {
            dynamic service=Tasks();
            dynamic task=service.NewTask(0);
            task.RegistrationInfo.Description="Installs a Lantern update and puts the earlier version back if it does not work. Removes itself afterwards.";
            task.Settings.DisallowStartIfOnBatteries=false;
            task.Settings.StopIfGoingOnBatteries=false;
            task.Settings.StartWhenAvailable=true;
            task.Settings.ExecutionTimeLimit="PT3H";
            task.Settings.Priority=5;
            task.Settings.MultipleInstances=2; // Ignore a second start
            task.Principal.UserId="S-1-5-18";
            task.Principal.LogonType=5;
            task.Principal.RunLevel=1;
            task.Triggers.Create(8); // When Windows starts
            dynamic run=task.Actions.Create(0);
            run.Path=Path.Combine(files.Runner,Exe);
            run.Arguments=Argument;
            run.WorkingDirectory=files.Runner;
            service.GetFolder("\\").RegisterTaskDefinition(TaskName,task,6,null,null,5,null).Run(null);
        }
        catch{Unregister();throw;}
    }
    static void Copy(string from,string to,bool top)
    {
        if(top&&Directory.Exists(to))Directory.Delete(to,true);
        Directory.CreateDirectory(to);
        foreach(var file in Directory.GetFiles(from))File.Copy(file,Path.Combine(to,Path.GetFileName(file)));
        foreach(var folder in Directory.GetDirectories(from))
            if(!top||Path.GetFileName(folder).ToLowerInvariant() is not ("sunshine" or "licenses"))Copy(folder,Path.Combine(to,Path.GetFileName(folder)),false);
    }
    static void Unregister()
    {
        try{Tasks().GetFolder("\\").DeleteTask(TaskName,0);}
        catch(Exception ex)when(ex is IOException or COMException or UnauthorizedAccessException){}
    }
    internal static int Go()
    {
        using var me=WindowsIdentity.GetCurrent();
        var files=new UpdateFiles(UpdateFiles.Default,true);
        if(!me.IsSystem||!AppContext.BaseDirectory.TrimEnd('\\').Equals(files.Runner,StringComparison.OrdinalIgnoreCase))return 5;
        try
        {
            if(files.Job() is not {} job){Unregister();return 0;}
            // The service still has to tell the Controller that the update begins.
            Thread.Sleep(4000);
            var outcome=new UpdateRunner(files,new UpdateMachine(files,job.Program),job.Key??ReleaseKey.Public).Run(job).GetAwaiter().GetResult();
            if(outcome.Result!=Updating.Failed)Unregister();
            return outcome.Result==Updating.Updated?0:1;
        }
        catch(Exception ex)
        {
            // The job and its task are still there, so the next start of Windows continues.
            try{EventLog.WriteEntry("Application",$"Lantern update stopped. {ex.GetType().Name}: {ex.Message}",EventLogEntryType.Error);}catch(Exception){}
            return 2;
        }
    }

    readonly HashSet<uint> trays=[];
    static int Run(string exe,string arguments)
    {
        using var p=Process.Start(new ProcessStartInfo(exe,arguments){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory})!;
        // Never cut an installation short. Windows Installer has its own limits.
        p.WaitForExit();
        return p.ExitCode;
    }
    Process[] Ours()=>[..Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Exe)).Where(p=>{
        try{return p.Id!=Environment.ProcessId&&p.MainModule?.FileName.StartsWith(program,StringComparison.OrdinalIgnoreCase)==true;}
        catch(Exception ex)when(ex is Win32Exception or InvalidOperationException){return false;}
    })];
    public void Close()
    {
        foreach(var p in Ours())using(p)
            try{if(p.SessionId!=0)trays.Add((uint)p.SessionId);}catch(InvalidOperationException){}
        Run(System32("sc.exe"),"stop "+ServiceMain.Name);
        // The service closes streaming first. What is left after that is ended here, or the files stay in use.
        for(int i=0;i<40&&Ours().Any(p=>p.SessionId==0);i++)Thread.Sleep(500);
        foreach(var p in Ours())using(p)
            try{p.Kill();p.WaitForExit(5000);}catch(Exception ex)when(ex is Win32Exception or InvalidOperationException){}
    }
    public int Install(string package)=>Run(System32("msiexec.exe"),$"/i \"{package}\" /qn /norestart /l*v \"{Path.Combine(files.Home,"install.log")}\"");
    public int Remove()=>Product() is {} product?Run(System32("msiexec.exe"),$"/x {product} /qn /norestart /l*v \"{Path.Combine(files.Home,"remove.log")}\""):0;
    public void Start()=>Run(System32("sc.exe"),"start "+ServiceMain.Name);
    public Task<AgentStatus?> Status()=>Agent.Ask("status");
    public Task Wait(int seconds)=>Task.Delay(seconds*1000);
    public void Reopen()
    {
        try{foreach(uint id in new ServiceLaunch().Users().Where(trays.Contains))ServiceLaunch.Tray(id,Path.Combine(program,Exe));}
        catch(Exception ex)when(ex is Win32Exception or ArgumentException or InvalidOperationException){} // It opens again at the next sign-in.
        trays.Clear();
    }
}
