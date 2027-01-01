using System.Text.Json;

namespace Lantern;

// What Lantern calls a problem. Everything here can be changed under Health, Limits.
internal sealed record AlertLimits(int Space=10,int Drive=60,int Heat=90,int Offline=5,bool Notify=true,string[]? Quiet=null)
{
    internal AlertLimits Sane()=>new(Math.Clamp(Space,1,50),Math.Clamp(Drive,30,100),Math.Clamp(Heat,40,120),Math.Clamp(Offline,1,240),Notify,Quiet??[]);
    internal bool Watches(string key)=>Quiet?.Contains(key,StringComparer.OrdinalIgnoreCase)!=true;
}
// One thing that is wrong right now. A higher level is worse. Times is how many readings in a row have to agree.
internal sealed record Finding(string Id,string Short,string Text,int Level=1,int Times=1);
// Told means that the owner has been notified. Ignored ones stay in the list and out of the way.
internal sealed record Alert(string System,string Id,string Short,string Text,int Level,DateTime Since,bool Ignored=false);

// Turns readings into alerts: one message for each problem, not one for each reading.
internal sealed class AlertBook
{
    internal const string Offline="offline",Space="space:",Disk="disk:",Hot="hot:",Heat="heat",Array="array:";
    sealed record Memory(string System,string Id,int Level,DateTime At);
    sealed record Saved(Alert[] Active,Memory[] Told,string[] Ignored);
    // The same problem that goes away and comes back is news again only after this long.
    static readonly TimeSpan Again=TimeSpan.FromHours(12),AgainOffline=TimeSpan.FromHours(1);
    readonly string? file;
    readonly Dictionary<(string,string),Alert> active=[];
    readonly Dictionary<(string,string),int> seen=[];
    readonly Dictionary<(string,string),Memory> told=[];
    readonly HashSet<string> ignored=[];
    static string Name(string system,string id)=>system+"\n"+id;
    internal AlertBook(string? path=null)
    {
        file=path;
        if(path==null||Dashboard.ReadJson<Saved>(path) is not {Active:not null,Told:not null,Ignored:not null} old)return;
        // A closed Lantern does not know whether a PC answered meanwhile, so it starts to watch again.
        foreach(var a in old.Active.Where(a=>a is {System:not null,Id:not null and not Offline,Short:not null,Text:not null}))active[(a.System,a.Id)]=a;
        foreach(var m in old.Told.Where(m=>m is {System:not null,Id:not null}))told[(m.System,m.Id)]=m;
        ignored.UnionWith(old.Ignored);
    }
    internal Alert[] All=>[..active.Values.OrderBy(a=>a.Ignored).ThenByDescending(a=>a.Level).ThenByDescending(a=>a.Since)];
    internal Alert[] For(string system)=>[..All.Where(a=>a.System==system&&!a.Ignored)];
    internal bool Has(string system,string id)=>active.ContainsKey((system,id));
    // The findings of one source, for example "disk:", are complete. What is missing from them is over.
    internal (Alert[] New,Alert[] Over) Take(string system,IReadOnlyCollection<Finding> findings,Func<string,bool> covers,DateTime now)
    {
        var fresh=new List<Alert>();
        var over=new List<Alert>();
        bool changed=false;
        foreach(var f in findings)
        {
            var key=(system,f.Id);
            active.TryGetValue(key,out var old);
            if(old==null)
            {
                int times=seen[key]=seen.GetValueOrDefault(key)+1;
                if(times<f.Times)continue;
            }
            var next=new Alert(system,f.Id,f.Short,f.Text,f.Level,old?.Since??now,ignored.Contains(Name(system,f.Id)));
            if(next!=old){active[key]=next;changed=true;}
            if(old!=null&&f.Level<=old.Level)continue;
            bool news=!told.TryGetValue(key,out var before)||f.Level>before.Level||now-before.At>(f.Id==Offline?AgainOffline:Again);
            if(!news)continue;
            told[key]=new(system,f.Id,f.Level,now);changed=true;
            if(!next.Ignored)fresh.Add(next);
        }
        foreach(var key in seen.Keys.Where(k=>k.Item1==system&&covers(k.Item2)&&findings.All(f=>f.Id!=k.Item2)).ToArray())seen.Remove(key);
        foreach(var a in active.Values.Where(a=>a.System==system&&covers(a.Id)&&findings.All(f=>f.Id!=a.Id)).ToArray())
        {
            active.Remove((a.System,a.Id));over.Add(a);changed=true;
            // It counts from the end, so a problem that comes and goes stays quiet.
            if(told.TryGetValue((a.System,a.Id),out var m))told[(a.System,a.Id)]=m with{At=now};
        }
        if(changed)Save(now);
        return ([..fresh],[..over]);
    }
    internal void Ignore(Alert a,bool yes)
    {
        if(yes)ignored.Add(Name(a.System,a.Id));else ignored.Remove(Name(a.System,a.Id));
        if(active.TryGetValue((a.System,a.Id),out var now))active[(a.System,a.Id)]=now with{Ignored=yes};
        Save(DateTime.Now);
    }
    internal void Keep(IReadOnlySet<string> systems)
    {
        bool changed=false;
        foreach(var key in active.Keys.Where(k=>!systems.Contains(k.Item1)).ToArray())changed|=active.Remove(key);
        foreach(var key in told.Keys.Where(k=>!systems.Contains(k.Item1)).ToArray())changed|=told.Remove(key);
        changed|=ignored.RemoveWhere(i=>!systems.Contains(i.Split('\n')[0]))>0;
        if(changed)Save(DateTime.Now);
    }
    void Save(DateTime now)
    {
        foreach(var key in told.Where(t=>now-t.Value.At>Again&&!active.ContainsKey(t.Key)).Select(t=>t.Key).ToArray())told.Remove(key);
        if(file!=null)Dashboard.Keep(file,new Saved([..active.Values],[..told.Values],[..ignored]));
    }

    // What is wrong with the readings of a PC. Something that is already reported has to get clearly better first.
    internal static List<Finding> Judge(HealthFacts facts,AlertLimits limits,Func<string,bool> known)
    {
        var found=new List<Finding>();
        foreach(var d in facts.Drives)Full(found,Space+d.Name,"Drive "+d.Name,d.Size,d.Free,limits,known);
        foreach(var d in facts.Disks)
        {
            string name=d.Model+" (drive "+d.Id+")";
            if(d.Failing==true)found.Add(new(Disk+d.Id,"Drive failing",$"{name} may fail. {d.Note}. Copy what matters from it to another drive soon.",2));
            else if(d.Worn>=100)found.Add(new(Disk+d.Id,"Drive worn out",$"{name} has reached the wear that its maker planned for. It still works. Plan to replace it."));
            // The drive knows best what it can take.
            int limit=d.Limit??limits.Drive;
            if(d.Temperature is {} t&&t>=limit-(known(Hot+d.Id)?4:0))found.Add(new(Hot+d.Id,"Drive too hot",$"{name} is at {t} °C. Its limit is {limit} °C. Check the fans and the dust in that PC.",1,2));
        }
        if(facts.Heat is {} heat&&heat>=limits.Heat-(known(Heat)?5:0))found.Add(new(Heat,"PC too hot",$"Windows reports {heat} °C inside that PC. Your limit is {limits.Heat} °C. Check the fans and the dust in it.",1,2));
        return found;
    }
    internal static List<Finding> Judge(StorageReading reading,AlertLimits limits,Func<string,bool> known)
    {
        var found=new List<Finding>();
        foreach(var v in reading.Volumes)
        {
            Full(found,Space+v.Mount,"Volume "+v.Mount,v.Used+v.Free,v.Free,limits,known);
            if(!string.IsNullOrEmpty(v.Trouble))found.Add(new(Array+v.Mount,"Drive missing",$"Volume {v.Mount} runs without all its drives. {v.Trouble} Open ADM on the NAS and check the drives there.",2));
        }
        if(reading.Heat is {} heat&&heat>=limits.Heat-(known(Heat)?5:0))found.Add(new(Heat,"NAS too hot",$"The NAS reports {heat} °C. Your limit is {limits.Heat} °C. Check its fan and the dust in it.",1,2));
        return found;
    }
    static void Full(List<Finding> found,string id,string what,long size,long free,AlertLimits limits,Func<string,bool> known)
    {
        if(size<=0)return;
        double share=100.0*free/size;
        if(share>=limits.Space+(known(id)?2:0))return;
        bool bad=share<limits.Space/3.0;
        found.Add(new(id,bad?"Almost full":"Low disk space",$"{what} has {StorageReading.Amount(free)} free of {StorageReading.Amount(size)} ({share:0.#}%).",bad?2:1));
    }

    internal static void Check()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Alerts: "+what);}
        string dir=Directory.CreateTempSubdirectory("LanternAlerts").FullName;
        try
        {
            string path=Path.Combine(dir,"alerts.json");
            var limits=new AlertLimits().Sane();
            var book=new AlertBook(path);
            var at=new DateTime(2026,1,5,12,0,0);
            const long GB=1L<<30;
            HealthFacts Pc(long free,int heat=40,bool failing=false)=>new(default,[new("C:",100*GB,free*GB)],[new("0","Test drive",failing,failing?"It said so":"",heat,55)]);
            (Alert[] New,Alert[] Over) Hear(HealthFacts f,double hours=0){at=at.AddHours(hours);return book.Take("A",Judge(f,limits,id=>book.Has("A",id)),id=>id!=Offline,at);}
            Require(Hear(Pc(50)) is {New:[],Over:[]}&&book.All.Length==0,"a healthy PC");
            Require(Hear(Pc(9)) is {New:[{Id:"space:C:",Level:1}]}&&book.For("A").Length==1&&book.For("B").Length==0,"low space");
            Require(Hear(Pc(8)).New.Length==0&&Hear(Pc(9)).New.Length==0&&Hear(Pc(11)) is {New:[],Over:[]},"says it once, and a little more space is not the end of it");
            Require(book.All[0].Text.Contains("11.0 GB free")&&book.All[0].Since<=at,"keeps the text up to date: "+book.All[0].Text);
            Require(Hear(Pc(2)) is {New:[{Level:2}]}&&Hear(Pc(9)).New.Length==0&&Hear(Pc(2)).New.Length==0,"says once more when it gets much worse");
            Require(Hear(Pc(30)) is {New:[],Over:[{Id:"space:C:"}]}&&book.All.Length==0,"over");
            Require(Hear(Pc(9),1).New.Length==0&&book.All.Length==1,"back after an hour: in the list, without a message");
            Hear(Pc(30));Require(Hear(Pc(9),13).New.Length==1,"back after half a day: news");
            Hear(Pc(30));
            Require(Hear(Pc(50,56)).New.Length==0&&Hear(Pc(50,40)).New.Length==0&&Hear(Pc(50,56)).New.Length==0&&Hear(Pc(50,57)) is {New:[{Id:"hot:0"}]},"one hot reading is not a problem yet");
            Require(Hear(Pc(50,52)).Over.Length==0&&Hear(Pc(50,45)).Over.Length==1,"cools down clearly before it is over");
            Require(Judge(new HealthFacts(default,[],[new("0","x",false,"",61)]),limits,_=>false) is [{Id:"hot:0"}]&&Judge(new HealthFacts(default,[],[new("0","x",null,"",59)]),limits,_=>false).Count==0,"your limit for a drive without its own");
            Require(Hear(Pc(50,40,true)) is {New:[{Level:2,Short:"Drive failing"}]},"a failing drive");
            book.Ignore(book.All[0],true);
            Require(book.For("A").Length==0&&book.All is [{Ignored:true}],"ignored");
            var later=new AlertBook(path);
            Require(later.All is [{Ignored:true,Id:"disk:0"}]&&later.Take("A",Judge(Pc(50,40,true),limits,_=>true),id=>id!=Offline,at.AddDays(2)).New.Length==0,"remembers it after a restart");
            Finding[] away=[new(Offline,"No answer","x")];
            Require(later.Take("A",away,id=>id==Offline,at).New.Length==1&&later.All.Length==2,"other sources stay as they are");
            Require(new AlertBook(path).All.Length==1,"a closed Lantern does not know who is away");
            later.Take("A",[],id=>id==Offline,at);
            Require(later.Take("A",away,id=>id==Offline,at.AddMinutes(30)).New.Length==0,"a PC that comes and goes stays quiet");
            later.Take("A",[],id=>id==Offline,at.AddMinutes(31));
            Require(later.Take("A",away,id=>id==Offline,at.AddHours(3)).New.Length==1,"and is news again later");
            later.Keep(new HashSet<string>());
            Require(later.All.Length==0&&new AlertBook(path).All.Length==0,"a removed system takes its alerts along");
            File.WriteAllText(path,"{broken");
            Require(new AlertBook(path).All.Length==0,"a damaged file is no obstacle");
            Require(new AlertLimits(0,500,0,0).Sane() is {Space:1,Drive:100,Heat:40,Offline:1}&&!new AlertLimits(Quiet:["a"]).Watches("A"),"limits stay sensible");
        }
        finally{Directory.Delete(dir,true);}
    }
}
