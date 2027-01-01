using System.Text;
using System.Text.Json;

namespace Lantern;

// One line of the activity log. End is empty while something still runs.
internal sealed record Activity(string Id,DateTime At,string Kind,string System,string What,string Result="",DateTime? End=null,bool Problem=false,string Detail="");

// What this Controller did, one file a month in %LocalAppData%\Lantern\Activity. Records go after 30 days,
// or sooner when the owner deletes them. Nothing else changes a line.
// Something that takes a while is written when it starts and again, with the same id, when it ends.
// Never pass a password, key, chat text or terminal text to this class.
internal static class ActivityLog
{
    internal const string Session="session",Files="files",Install="install",Access="access",Health="health";
    internal const int KeepDays=30;
    const int MaxText=400,MaxDetail=4000;
    static readonly object sync=new();
    static readonly Dictionary<string,Activity> live=[];
    // Kept until the disk accepts them.
    static readonly List<(string File,string Line)> unsaved=[];
    static string? folder;
    internal static event Action<Activity>? Changed;
    // Records were removed. Read the log again.
    internal static event Action? Removed;
    // Empty when everything is on disk.
    internal static string Trouble{get;private set;}="";

    // Until this is called nothing is recorded, so the self-tests never write to the real log.
    internal static void Open(string path){lock(sync){folder=path;live.Clear();unsaved.Clear();Trouble="";}}
    internal static void Shut(){lock(sync){folder=null;live.Clear();unsaved.Clear();Trouble="";}}

    internal static void Add(string kind,string system,string what,string result="",bool problem=false,string detail="")
    {
        var now=DateTime.UtcNow;
        Record(new(NewId(),now,kind,Looks.Real(system),what,result,now,problem,detail));
    }
    internal static ActivityRun Begin(string kind,string system,string what,string detail="")
    {
        var start=new Activity(NewId(),DateTime.UtcNow,kind,Looks.Real(system),what,Detail:detail);
        Record(start);
        return new(start.Id);
    }
    internal static void Finish(string id,string result,bool problem)
    {
        Activity? start;
        lock(sync)if(!live.TryGetValue(id,out start))return;
        Record(start with{Result=result,Problem=problem,End=DateTime.UtcNow});
    }
    // When Lantern closes, nothing is left to report the end of these.
    internal static void FinishAll(string result)
    {
        string[] open;
        lock(sync)open=[..live.Keys];
        foreach(string id in open)Finish(id,result,false);
    }
    internal static bool Running(string id){lock(sync)return live.ContainsKey(id);}
    static string NewId()=>Guid.NewGuid().ToString("N")[..16];
    static string Clean(string text,int most)
    {
        text=string.Concat(text.Select(c=>char.IsControl(c)?' ':c)).Trim();
        return text.Length<=most?text:text[..(most-1)]+"…";
    }
    static void Record(Activity a)
    {
        lock(sync)
        {
            if(folder==null)return;
            a=a with{System=Clean(a.System,100),What=Clean(a.What,MaxText),Result=Clean(a.Result,MaxText),Detail=Clean(a.Detail,MaxDetail)};
            if(a.End==null)live[a.Id]=a;else live.Remove(a.Id);
            // The month of the start, so that both lines of one id are in the same file.
            unsaved.Add((Path.Combine(folder,$"activity-{a.At:yyyy-MM}.jsonl"),JsonSerializer.Serialize(a)));
            Save();
        }
        Changed?.Invoke(a);
    }
    // A full disk or a locked file must never stop the action itself.
    static void Save()
    {
        try
        {
            Directory.CreateDirectory(folder!);
            while(unsaved.Count>0)
            {
                string path=unsaved[0].File;
                int count=unsaved.TakeWhile(u=>u.File==path).Count();
                using(var file=new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.ReadWrite))
                {
                    // A power cut can leave half a line. Do not continue on it.
                    bool torn=false;
                    if(file.Length>0){file.Seek(-1,SeekOrigin.End);torn=file.ReadByte()!='\n';}
                    file.Seek(0,SeekOrigin.End);
                    file.Write(Encoding.UTF8.GetBytes((torn?"\n":"")+string.Concat(unsaved.Take(count).Select(u=>u.Line+"\n"))));
                }
                unsaved.RemoveRange(0,count);
            }
            Trouble="";
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException)
        {
            Trouble="Lantern could not save the newest lines. It tries again with the next one.";
        }
    }
    // Removes what ended more than 30 days ago. A file in use is tried again the next time.
    internal static int Expire(DateTime now)
    {
        var limit=now.AddDays(-KeepDays);
        int count=0;
        try{lock(sync)Sweep(a=>(a.End??a.At)<limit,limit,ref count);}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
        if(count>0)Removed?.Invoke();
        return count;
    }
    // Only for the owner, after the password. What still runs stays, and one new line says that records were deleted.
    internal static int Delete(IReadOnlySet<string> ids)
    {
        int count=0;
        try
        {
            lock(sync)
            {
                if(folder==null)return 0;
                Save();
                if(unsaved.Count>0)throw new IOException(Trouble);
                Sweep(a=>ids.Contains(a.Id),null,ref count);
            }
        }
        finally
        {
            if(count>0)
            {
                Add(Access,Environment.MachineName,"Activity records deleted",$"{count:N0} {(count==1?"record":"records")}, with the owner password");
                Removed?.Invoke();
            }
        }
        return count;
    }
    // Counts as it goes, because a later file can fail after an earlier one was changed.
    static void Sweep(Func<Activity,bool> unwanted,DateTime? limit,ref int count)
    {
        if(folder==null||!Directory.Exists(folder))return;
        foreach(string path in Directory.GetFiles(folder,"activity-????-??.jsonl").Order(StringComparer.Ordinal))
        {
            var lines=new List<(string Id,string Line)>();
            var last=new Dictionary<string,Activity>();
            foreach(string line in File.ReadLines(path))if(Parse(line) is {} a){lines.Add((a.Id,line));last[a.Id]=a;}
            var gone=last.Values.Where(a=>!live.ContainsKey(a.Id)&&unwanted(a)).Select(a=>a.Id).ToHashSet();
            var kept=lines.Where(l=>!gone.Contains(l.Id)).Select(l=>l.Line+"\n").ToArray();
            // An old month can also hold nothing but damaged lines.
            bool old=limit is {} t&&string.CompareOrdinal(Path.GetFileName(path),$"activity-{t:yyyy-MM}.jsonl")<0;
            if(gone.Count==0&&!(old&&kept.Length==0))continue;
            if(kept.Length==0)File.Delete(path);
            else
            {
                // The old file stays whole until the new one is on disk.
                string next=path+".new";
                try
                {
                    using(var file=new FileStream(next,FileMode.Create,FileAccess.Write,FileShare.None)){file.Write(Encoding.UTF8.GetBytes(string.Concat(kept)));file.Flush(true);}
                    File.Move(next,path,true);
                }
                finally{File.Delete(next);}
            }
            count+=gone.Count;
        }
    }
    static Activity? Parse(string line)
    {
        try{return JsonSerializer.Deserialize<Activity>(line) is {Id:not null,Kind:not null,System:not null,What:not null,Result:not null,Detail:not null} a?a:null;}
        catch(JsonException){return null;}
    }
    // Everything on record, oldest first. Damaged lines are left out.
    internal static List<Activity> Read()
    {
        lock(sync)
        {
            var found=new Dictionary<string,Activity>();
            if(folder==null)return [];
            void Take(string line){if(Parse(line) is {} a)found[a.Id]=a;}
            if(Directory.Exists(folder))foreach(string path in Directory.GetFiles(folder,"activity-????-??.jsonl").Order(StringComparer.Ordinal))
            {
                using var text=new StreamReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite));
                while(text.ReadLine() is {} line)Take(line);
            }
            foreach(var (_,line) in unsaved)Take(line);
            return [..found.Values.OrderBy(a=>a.At)];
        }
    }

    internal static void Check()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Activity log: "+what);}
        Add(Session,"PC","Nothing is open");
        Require(Read().Count==0,"records only when it is open");
        string dir=Directory.CreateTempSubdirectory("LanternActivity").FullName;
        try
        {
            Open(dir);
            var run=Begin(Session,"LAPTOP","Remote control");
            Require(Running(run.Id)&&Read() is [{End:null}],"a session is on disk while it runs");
            run.Done("Ended");run.Done("Something else",true);
            Require(Read() is [{Result:"Ended",Problem:false,End:not null}],"one line per session, first result counts");
            Add(Files,"LAPTOP","Uploaded a\r\nb"+new string('x',900),detail:new string('y',9000));
            Require(Read()[1] is {What.Length:MaxText,Detail.Length:MaxDetail} b&&!b.What.Contains('\n'),"long and broken text");
            string file=Directory.GetFiles(dir).Single();
            File.AppendAllText(file,"{\"Id\":\"half");
            Add(Access,"This PC","After a power cut");
            Require(Read().Count==3&&Read()[2].What=="After a power cut","continues after half a line");
            using(new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.None))Add(Access,"This PC","While the file is locked");
            Require(Trouble!=""&&Read().Count==4,"a locked file loses nothing");
            Add(Access,"This PC","After that");
            Require(Trouble==""&&File.ReadAllLines(file).Length==7,"saves the rest later");
            Begin(Install,"LAPTOP","Update");
            FinishAll("Lantern was closed");
            Require(Read()[^1] is {Result:"Lantern was closed",End:not null},"closing ends what is open");
            Begin(Install,"LAPTOP","Interrupted");
            Open(dir);
            Require(Read()[^1] is {End:null} lost&&!Running(lost.Id),"an old line without an end is not running");
            CheckRemoval(Path.Combine(dir,"removal"));
        }
        finally{Shut();Directory.Delete(dir,true);}
    }
    static void CheckRemoval(string dir)
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Activity log removal: "+what);}
        Open(dir);
        var now=DateTime.UtcNow;
        string Put(double days,double? ended)
        {
            var a=new Activity(NewId(),now.AddDays(-days),Files,"LAPTOP","Upload",End:ended is {} e?now.AddDays(-e):null);
            Record(a with{End=null});
            if(a.End!=null)Record(a);else live.Remove(a.Id);
            return a.Id;
        }
        bool Kept(string id)=>Read().Any(a=>a.Id==id);
        string old=Put(31,31),edge=Put(29.9,29.9),late=Put(70,2),lost=Put(40,null),recent=Put(0.001,0);
        var runs=new Activity(NewId(),now.AddDays(-45),Session,"LAPTOP","Remote control");
        Record(runs);
        string broken=Path.Combine(dir,"activity-2020-01.jsonl");
        File.WriteAllText(broken,"{\"Id\":\"half");
        int told=0;
        void Tell()=>told++;
        Removed+=Tell;
        try
        {
            Require(Expire(now)==2&&!Kept(old)&&!Kept(lost)&&told==1,"30 days");
            Require(Kept(edge)&&Kept(late)&&Kept(recent),"keeps what ended within 30 days");
            Require(Kept(runs.Id)&&Running(runs.Id),"keeps what still runs");
            Require(!File.Exists(broken)&&Expire(now)==0&&told==1,"old damaged files go, and nothing goes twice");
            string file=Path.Combine(dir,$"activity-{now.AddDays(-0.001):yyyy-MM}.jsonl");
            bool refused=false;
            using(new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
                try{Delete(new HashSet<string>{recent});}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){refused=true;}
            Require(refused&&Kept(recent),"a file in use keeps its records");
            Require(Delete(new HashSet<string>{recent,runs.Id,"unknown"})==1&&!Kept(recent)&&Kept(edge)&&Running(runs.Id),"deletes only what was chosen and is over");
            Require(Read()[^1] is {What:"Activity records deleted",Result:"1 record, with the owner password"}&&told==2,"leaves a line");
            Finish(runs.Id,"Ended",false);
            Delete(Read().Select(a=>a.Id).ToHashSet());
            Require(Read() is [{What:"Activity records deleted"}]&&Directory.GetFiles(dir).Length==1,"deletes everything but its own line");
        }
        finally{Removed-=Tell;}
    }
}

// Something that takes a while. Only the first result counts.
internal sealed class ActivityRun(string id)
{
    internal string Id=>id;
    internal void Done(string result,bool problem=false)=>ActivityLog.Finish(id,result,problem);
}
