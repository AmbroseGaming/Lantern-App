using System.Security.Cryptography;
using System.Text.Json;

namespace Lantern;

// What the update runner has to do. It is saved before every step, so the runner can carry on after a power cut.
internal sealed record UpdateJob(Release Release,string From,string Program,bool Paired,string Phase=UpdateJob.Install,int Tries=0,string Why="",string? Key=null)
{
    internal const string Install="install",Verify="verify",Restore="restore";
}

// Files of one update. Only the service and administrators can open the folder.
internal sealed class UpdateFiles(string home,bool guard)
{
    internal static string Default=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"Lantern.Updates");
    internal string Home=>home;
    internal string Runner=>Path.Combine(home,"runner");
    internal string Previous=>Path.Combine(home,"previous.msi");
    internal string Package(Release r)=>Path.Combine(home,r.FileName);
    string JobFile=>Path.Combine(home,"job.json");
    string OutcomeFile=>Path.Combine(home,"outcome.json");
    internal bool Exists()
    {
        if(!Directory.Exists(home))return false;
        if(guard)MachineFolder.Verify(home);
        return true;
    }
    internal void Prepare(){if(guard)MachineFolder.Prepare(home);else Directory.CreateDirectory(home);}
    static T? Read<T>(string file) where T:class
    {
        try
        {
            // The service and the runner share these files, so reading never blocks a replacement.
            using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            return JsonSerializer.Deserialize<T>(input);
        }
        catch(Exception ex)when(ex is JsonException or FileNotFoundException){return null;}
    }
    static void Write<T>(string file,T value)
    {
        using(var output=new FileStream(file+".new",FileMode.Create,FileAccess.Write,FileShare.None))
        {JsonSerializer.Serialize(output,value);output.Flush(true);}
        for(int i=0;;i++)
            try{File.Move(file+".new",file,true);return;}
            catch(Exception ex)when(i<20&&ex is IOException or UnauthorizedAccessException){Thread.Sleep(100);}
    }
    internal UpdateJob? Job()=>Exists()?Read<UpdateJob>(JobFile):null;
    internal UpdateOutcome? Outcome()=>Exists()?Read<UpdateOutcome>(OutcomeFile):null;
    internal void Save(UpdateJob job)=>Write(JobFile,job);
    internal void Save(UpdateOutcome outcome)=>Write(OutcomeFile,outcome);
    internal void EndJob()=>File.Delete(JobFile);
    // Packages and the runner are only needed while there is a job. The runner may still be closing.
    internal void Tidy()
    {
        if(!Exists()||File.Exists(JobFile))return;
        try
        {
            if(Directory.Exists(Runner))Directory.Delete(Runner,true);
            foreach(string pattern in new[]{"*.msi","*.partial","*.new"})foreach(var file in Directory.GetFiles(home,pattern))File.Delete(file);
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
    }
    // Checked when it arrives and again right before it is installed.
    internal async Task<bool> Intact(Release release,string key,CancellationToken ct)
    {
        var file=new FileInfo(Package(release));
        if(!release.Genuine(key)||!file.Exists||file.Length!=release.Length)return false;
        await using var stream=file.OpenRead();
        return Convert.ToHexString(await SHA256.HashDataAsync(stream,ct))==release.Digest;
    }
}

// The service's side of an update session. It takes only a newer Workstation version signed with the release key.
internal sealed class StationUpdates(UpdateFiles files,Action<UpdateJob> begin)
{
    long started=-1;
    // The service is about to be replaced. This never lasts, so a stuck runner cannot shut the Controller out.
    internal bool Leaving=>started>=0&&Environment.TickCount64-started<TimeSpan.FromMinutes(15).TotalMilliseconds&&files.Job()!=null;
    internal UpdateFiles Files=>files;
    internal async Task Receive(Stream stream,string key,Action<string,string> record,CancellationToken ct)
    {
        using var idle=CancellationTokenSource.CreateLinkedTokenSource(ct);
        idle.CancelAfter(TimeSpan.FromMinutes(1));
        var ask=await DiagWire.Read<UpdateAsk>(stream,idle.Token);
        Task Reply(string state,string note="")=>DiagWire.Write(stream,new UpdateReply(state,note),ct);
        if(ask.Action==Updating.Status)
        {
            await DiagWire.Write(stream,new UpdateReply(files.Job()!=null?Updating.Installing:Updating.Known,Last:files.Outcome()),ct);
            return;
        }
        if(ask.Action!=Updating.Offer||ask.Release is not {} release)throw new InvalidDataException("Unknown operation.");
        async Task Refuse(string why){record("refused update",why);await Reply(Updating.Refused,why);}
        if(!release.Genuine(key)){await Refuse("That PC refused the update, because it is not a genuine Lantern release.");return;}
        if(release.Version==Updating.Running){await Reply(Updating.Current);return;}
        if(!Updating.Newer(release.Version,Updating.Running)){await Refuse($"That PC already has the newer version {Updating.Running}.");return;}
        if(files.Job()!=null){await Refuse("That PC is still busy with an earlier update.");return;}
        string package=files.Package(release);
        try
        {
            files.Prepare();
            files.Tidy();
            // Room for the package, a copy of the current version, the runner and the installation itself.
            if(new DriveInfo(Path.GetPathRoot(files.Home)!).AvailableFreeSpace<release.Length*2+2L*1024*1024*1024){await Refuse("Not enough free space on that PC.");return;}
            File.Delete(package);
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException){await Refuse("That PC could not prepare its update folder.");return;}
        await Reply(Updating.Send);
        await Parcel.Save(stream,new(release.FileName,release.Length,release.Digest),package,ct,large:true);
        // The Controller may have stopped while the copy was running.
        ct.ThrowIfCancellationRequested();
        try{begin(new(release,Updating.Running,AppContext.BaseDirectory,true,Key:key));}
        catch(Exception ex)when(ex is not OutOfMemoryException)
        {
            files.EndJob();
            await Refuse(ex is InvalidDataException?ex.Message:$"That PC could not start the update ({ex.GetType().Name}). Nothing was changed.");
            return;
        }
        started=Environment.TickCount64;
        record("installing update",$"{Updating.Running} to {release.Version}");
        await Reply(Updating.Installing);
    }
}
