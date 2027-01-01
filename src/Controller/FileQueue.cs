namespace Lantern;

internal enum JobState{Waiting,Running,Done,Skipped,Failed,Canceled}
internal enum TakenChoice{Overwrite,Skip}

internal sealed class FileJob(IFileSide from,IFileSide to,string source,string folder,string name,bool isFolder,long size,bool upload)
{
    internal readonly IFileSide From=from,To=to;
    internal readonly string Source=source,Folder=folder,Name=name;
    internal readonly bool IsFolder=isFolder,Upload=upload;
    internal string Target=>To.Join(Folder,Name);
    internal string Here=>Upload?Source:Target;
    internal string There=>Upload?Target:Source;
    internal long Size=size,Copied;
    internal JobState State;
    internal string Note="";
    internal FileJob? Within; // The folder that was chosen, for something inside it.
    internal bool Logged;
    internal (string From,string To)? Between; // Two other systems, when neither side is this PC.
    internal DateTime Modified; // Only shown when asking about an existing file.
    internal string Origin=""; // Names the system that the original is on
    internal string? Ticket; // Finds the unfinished part again
    internal long Began; // Where an interrupted copy went on
    internal volatile bool Checking; // Compares what is already there
    internal bool Interrupted; // By something other than the owner
    internal bool Open=>State is JobState.Waiting or JobState.Running||Interrupted||State==JobState.Failed&&!IsFolder;
}

// Copies one file at a time, in order. All members belong to the window's thread. Only the copying itself runs elsewhere.
internal sealed class FileQueue(Func<FileJob,FileRow,Task<(TakenChoice Choice,bool All)>> taken,Action<FileJob?> changed,CancellationToken ended)
{
    internal readonly List<FileJob> Jobs=[];
    internal FileJob? Current{get;private set;}
    internal int Waiting=>Jobs.Count(j=>j.State is JobState.Waiting or JobState.Running);
    internal Task Idle{get;private set;}=Task.CompletedTask;
    CancellationTokenSource? stop;
    TakenChoice? always;

    internal void Add(IEnumerable<FileJob> jobs)
    {
        Jobs.AddRange(jobs);
        changed(null);
        Start();
    }
    void Start(){if(Idle.IsCompleted&&Jobs.Any(j=>j.State==JobState.Waiting))Idle=Run();}
    internal void Cancel(IEnumerable<FileJob> jobs)
    {
        foreach(var job in jobs.ToArray())
        {
            if(job.State==JobState.Waiting)job.State=JobState.Canceled;
            if(job==Current)stop?.Cancel();
        }
        changed(null);
    }
    internal void Retry()
    {
        foreach(var job in Jobs.Where(j=>j.State is JobState.Failed or JobState.Canceled)){job.State=JobState.Waiting;job.Note="";job.Copied=0;job.Began=0;job.Logged=false;job.Interrupted=false;}
        changed(null);
        Start();
    }
    internal void Clear(){Jobs.RemoveAll(j=>j.State is not (JobState.Waiting or JobState.Running));changed(null);}

    async Task Run()
    {
        while(!ended.IsCancellationRequested&&Jobs.FirstOrDefault(j=>j.State==JobState.Waiting) is {} job)
        {
            using var c=CancellationTokenSource.CreateLinkedTokenSource(ended);
            stop=c;Current=job;job.State=JobState.Running;
            changed(null);
            try
            {
                CheckName(job);
                if(job.IsFolder)await Open(job,c.Token);
                else await CopyFile(job,c.Token);
                if(job.State==JobState.Running)job.State=JobState.Done;
            }
            catch(OperationCanceledException)when(!c.IsCancellationRequested){job.State=JobState.Failed;job.Interrupted=true;job.Note="The connection ended";}
            catch(OperationCanceledException){job.State=JobState.Canceled;job.Interrupted=ended.IsCancellationRequested;job.Note=job.Interrupted?"The session ended":"";}
            catch(Exception ex){job.State=JobState.Failed;job.Note=FileText.Explain(ex);}
            finally{stop=null;Current=null;job.Checking=false;}
            changed(job);
        }
        always=null;
    }
    // A name from the other side must stay inside the chosen folder.
    static void CheckName(FileJob job)
    {
        if(job.Name is "" or "." or ".."||job.Name.IndexOfAny(job.To.Posix?['/','\0']:['\\','/',':','\0'])>=0)
            throw new FileProblem(job.To.Posix?"Linux does not allow that name.":"Windows does not allow that name.");
    }
    // A folder becomes its contents, which are copied right after it.
    async Task Open(FileJob job,CancellationToken ct)
    {
        await Task.Run(()=>job.To.MakeFolder(job.Target,ct),ct);
        var list=await Task.Run(()=>job.From.Browse(job.Source,ct),ct);
        var inner=list.Rows.Where(r=>!r.Link).OrderBy(r=>r.Folder).ThenBy(r=>r.Name,StringComparer.OrdinalIgnoreCase)
            .Select(r=>new FileJob(job.From,job.To,job.From.Join(job.Source,r.Name),job.Target,r.Name,r.Folder,r.Size,job.Upload){Modified=r.Modified,Within=job.Within??job,Between=job.Between,Origin=job.Origin});
        Jobs.InsertRange(Jobs.IndexOf(job)+1,inner);
        int links=list.Rows.Count(r=>r.Link);
        if(links>0)job.Note=$"{links} linked folder{(links==1?" was":"s were")} left out";
        if(list.Partial){job.State=JobState.Failed;job.Note=$"Incomplete. Some items could not be read, or there are more than {LocalSide.MaxRows:N0}";}
    }
    async Task CopyFile(FileJob job,CancellationToken ct)
    {
        bool overwrite=always==TakenChoice.Overwrite;
        while(true)
        {
            job.Copied=0;
            try{await Task.Run(()=>Copy(job,overwrite,ct),ct);return;}
            catch(FileTaken found)when(!overwrite)
            {
                var choice=always;
                if(choice==null)
                {
                    var (answer,all)=await taken(job,found.Existing);
                    ct.ThrowIfCancellationRequested();
                    choice=answer;
                    if(all)always=answer;
                }
                if(choice==TakenChoice.Skip){job.State=JobState.Skipped;job.Note="Already there";return;}
                overwrite=true;
            }
        }
    }
    // Reads the next piece while the last one is being written.
    async Task Copy(FileJob job,bool overwrite,CancellationToken ct)
    {
        await using var source=await job.From.Read(job.Source,ct);
        job.Size=source.Row.Size;
        string? ticket=job.Size<Unfinished.Least?null:Unfinished.Ticket(job.Origin,job.Source,source.Row,job.Target);
        // The original changed since the interruption, so what is there belongs to the old one.
        if(job.Ticket is {} old&&old!=ticket)
            try{await job.To.Discard(job.Folder,old,ct);}catch(Exception ex)when(ex is FileProblem or IOException or UnauthorizedAccessException){}
        job.Ticket=ticket;
        await using var target=await job.To.Write(job.Target,source.Row.Size,source.Row.Modified,overwrite,ct,ticket);
        try{await Fill(job,source,target,ct);}
        catch(Exception)
        {
            // Whoever cancels a copy wants nothing left of it. Anything else is an interruption.
            target.Keep=!stale&&(ended.IsCancellationRequested||!ct.IsCancellationRequested);
            throw;
        }
        finally{stale=false;}
    }
    bool stale;
    async Task Fill(FileJob job,IFileSource source,IFileTarget target,CancellationToken ct)
    {
        if(target.Kept>0)
        {
            long at=source.CanResume?await Agree(job,source,target,ct):0;
            try{await target.Start(at,ct);}
            catch(FileProblem)when(at>0){at=0;await target.Start(0,ct);} // Not every server can shorten a file.
            if(source.CanResume)await source.Start(at,ct);
            job.Checking=false;
            job.Began=at;Interlocked.Exchange(ref job.Copied,at);
        }
        byte[] now=new byte[(int)Math.Clamp(job.Size,1,RemoteSide.Piece)],next=job.Size>now.Length?new byte[now.Length]:[];
        int count=await source.Next(now,ct);
        while(count>0)
        {
            var ahead=next.Length==0?Task.FromResult(0):source.Next(next,ct);
            try{await target.Next(now.AsMemory(0,count),ct);}
            finally{await ahead.ContinueWith(_=>{},CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default);}
            Interlocked.Add(ref job.Copied,count);
            ct.ThrowIfCancellationRequested();
            count=await ahead;
            (now,next)=(next,now);
        }
        string digest;
        try{digest=await source.Finish(ct);}
        catch(FileProblem){stale=true;throw;}
        await target.Finish(digest,ct);
    }
    // How much of the unfinished part is the same as the original. Two PCs compare all of it. A Linux system
    // would have to send it all for that, so there the end of it stands for the rest, next to size and date.
    static async Task<long> Agree(FileJob job,IFileSource source,IFileTarget target,CancellationToken ct)
    {
        bool linux=job.From.Posix||job.To.Posix;
        long kept=Math.Min(target.Kept,source.Row.Size),from=linux?Math.Max(0,kept-4*1024*1024):0;
        job.Checking=true;
        while(from<kept)
        {
            int count=(int)Math.Min(Unfinished.Step,kept-from);
            var both=await Task.WhenAll(source.Check(from,count,ct),target.Check(from,count,ct));
            if(both[0]==""||both[0]!=both[1])return linux?0:from;
            from+=count;
            Interlocked.Exchange(ref job.Copied,from);
        }
        return kept;
    }
}
