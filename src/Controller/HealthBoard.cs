using System.Net.NetworkInformation;

namespace Lantern;

// Health of all systems, and the alerts about it. This also runs while Lantern is locked. A notification then
// does not say which PC it is about, and nothing opens before the owner password.
sealed partial class Dashboard
{
    static string LimitsFile=>Path.Combine(DataFolder,"alert-limits.json");
    AlertBook alerts=new();
    AlertLimits limits=new AlertLimits().Sane();
    readonly Dictionary<string,HealthFacts> facts=[];
    readonly System.Windows.Forms.Timer healthTimer=new(){Interval=30_000},newsTimer=new(){Interval=3_000};
    readonly List<(string Name,Alert Alert)> news=[];
    HealthWindow? healthWindow;
    bool healthTip,everyoneGone; // What the last notification was about
    DateTime lastProbe;
    bool probing;
    void InitHealth()
    {
        alerts=new(Path.Combine(DataFolder,"alerts.json"));
        limits=(ReadJson<AlertLimits>(LimitsFile)??new()).Sane();
        healthTimer.Tick+=(_,_)=>{Watch(DateTime.Now,NetworkInterface.GetIsNetworkAvailable());ProbeHere();};
        newsTimer.Tick+=(_,_)=>TellNews();
        healthTimer.Start();
        Shown+=(_,_)=>ProbeHere();
        Disposed+=(_,_)=>{healthTimer.Dispose();newsTimer.Dispose();};
    }
    async void ProbeHere()
    {
        if(probing||DateTime.Now-lastProbe<TimeSpan.FromMinutes(5))return;
        probing=true;
        try{var here=await Task.Run(HealthProbe.Read);if(!IsDisposed)HearHealth(Looks.Here,here);}
        catch(Exception ex)when(ex is not OutOfMemoryException){}
        finally{probing=false;lastProbe=DateTime.Now;}
    }
    // From the chat connection of a paired PC, or from this PC.
    void HearHealth(string key,HealthFacts now)
    {
        if(IsDisposed||machines.All(m=>KeyOf(m)!=key))return;
        facts[key]=now;
        Report(key,AlertBook.Judge(now,limits,id=>alerts.Has(key,id)),id=>id!=AlertBook.Offline,DateTime.Now);
        ShowHealth();
    }
    void HearStorage(SshSystem system,StorageReading now)
    {
        string key=KeyOf(system);
        Report(key,AlertBook.Judge(now,limits,id=>alerts.Has(key,id)),id=>id!=AlertBook.Offline,DateTime.Now);
        ShowHealth();
    }
    void Report(string key,IReadOnlyCollection<Finding> findings,Func<string,bool> covers,DateTime now)
    {
        if(machines.FirstOrDefault(m=>KeyOf(m)==key) is not {} system)return;
        var (fresh,over)=alerts.Take(key,findings,covers,now);
        foreach(var a in fresh)
        {
            ActivityLog.Add(ActivityLog.Health,system.RealName,a.Short,"",true,a.Text);
            news.Add((system.Name,a));
        }
        foreach(var a in over.Where(a=>!a.Ignored))ActivityLog.Add(ActivityLog.Health,system.RealName,a.Id==AlertBook.Offline?"Answers again":"Over: "+a.Short);
        // Several at once become one notification.
        if(fresh.Length>0&&!newsTimer.Enabled)newsTimer.Start();
        if(fresh.Length+over.Length>0)HealthChanged();
    }
    // What the notification says. Null when there is nothing to say.
    static (string Title,string Text)? Words(IReadOnlyList<(string Name,Alert Alert)> list,bool locked,bool everyone)
    {
        if(list.Count==0)return null;
        if(locked)return ("Something needs attention","Unlock Lantern to see what it is.");
        if(everyone&&list.All(n=>n.Alert.Id==AlertBook.Offline))return ("None of your systems answer","This PC may have lost its network. Check it first.");
        if(list is [var only])return ($"{only.Name}: {only.Alert.Short}",only.Alert.Text);
        return ($"{list.Count} new problems",string.Join("\n",list.Take(4).Select(n=>$"{n.Name}: {n.Alert.Short}"))+(list.Count>4?$"\nand {list.Count-4} more":""));
    }
    void TellNews()
    {
        newsTimer.Stop();
        var words=Words(news,covered,everyoneGone);
        news.Clear();everyoneGone=false;
        if(words is not {} say||!limits.Notify)return;
        healthTip=true;
        tray?.ShowBalloonTip(10_000,say.Title,say.Text,ToolTipIcon.Warning);
    }

    // Who stopped answering. Only a system that answered since Lantern started counts, so a PC that is simply off says nothing.
    readonly HashSet<string> answered=[];
    readonly Dictionary<string,DateTime> goneSince=[];
    readonly Dictionary<string,int> sshMisses=[];
    DateTime lastWatch;
    void Watch(DateTime now,bool network)
    {
        if(IsDisposed||testing!=null&&machines.Count==0)return;
        // This PC slept, or has no network itself. Everyone gets the full time again.
        if(!network||now-lastWatch>TimeSpan.FromMinutes(2))goneSince.Clear();
        lastWatch=now;
        if(!network)return;
        if(useProfiles&&targetNote==""&&machines.Count>0)alerts.Keep(machines.Select(KeyOf).ToHashSet());
        var due=new List<(Target System,DateTime Since,Health State)>();
        int watched=0;
        foreach(var m in machines.Where(m=>!m.Local).ToArray())
        {
            string key=KeyOf(m);
            var health=HealthOf(m);
            // An SSH that turned this PC away still answers.
            if(There(health)||m.Ssh!=null&&health.State==Health.Silent)
            {
                answered.Add(key);goneSince.Remove(key);watched++;
                Report(key,[],id=>id==AlertBook.Offline,now);
                continue;
            }
            // Lantern itself restarts it or installs something there.
            if(health.State==Health.Restarting||m.Peer!=null&&working.TryGetValue(m.Peer.Pin,out var work)&&work.Away){goneSince.Remove(key);continue;}
            if(!limits.Watches(key)){Report(key,[],id=>id==AlertBook.Offline,now);continue;}
            if(!answered.Contains(key))continue;
            watched++;
            if(health.State is not (Health.Gone or Health.Silent))continue;
            goneSince.TryAdd(key,now);
            if(now-goneSince[key]<TimeSpan.FromMinutes(limits.Offline))continue;
            // These are looked at only every five minutes. One lost ping is not enough.
            if(m.Ssh is {} s&&sshMisses.GetValueOrDefault(s.Address)<2){_=CheckSsh(s);continue;}
            due.Add((m,goneSince[key],health.State));
        }
        everyoneGone|=due.Count>1&&due.Count==watched&&due.All(d=>!alerts.Has(KeyOf(d.System),AlertBook.Offline));
        foreach(var (m,since,state) in due)
            Report(KeyOf(m),[new(AlertBook.Offline,state==Health.Silent?"Lantern not answering":"No answer",
                state==Health.Silent?$"{m.Name} is on, but Lantern there has not answered since {since:t}. Restarting that PC usually helps.":$"{m.Name} has not answered since {since:t}. It may be off or without a network.")],id=>id==AlertBook.Offline,now);
        ShowHealth();
    }

    // What needs attention on one system, for its picture. A system that is away says so already.
    string AlertLine(Target t)=>alerts.For(KeyOf(t)).Where(a=>a.Id!=AlertBook.Offline).ToArray() is {Length:>0} found?found.Length==1?found[0].Short:$"{found.Length} problems":"";
    void ShowHealth()
    {
        healthPane.Badge=alerts.All.Count(a=>!a.Ignored);
        if(healthWindow is {IsDisposed:false} open)open.Display(alerts.All,HealthRows(),"PCs report every 5 minutes and the NAS every 15. Lantern only reads, and changes nothing there.");
    }
    void OpenHealth(string? key=null)
    {
        if(covered||IsDisposed)return;
        if(healthWindow is {IsDisposed:false} open)
        {
            if(open.WindowState==FormWindowState.Minimized)open.WindowState=FormWindowState.Normal;
            open.Activate();
        }
        else
        {
            healthWindow=new((a,yes)=>{alerts.Ignore(a,yes);HealthChanged();ShowHealth();},ChangeLimits);
            healthWindow.FormClosed+=(_,_)=>healthWindow=null;
            ShowHealth();
            Open(healthWindow);
        }
        if(key!=null)healthWindow?.Point(key);
    }
    void ChangeLimits()
    {
        using var form=new LimitsDialog(limits,[..machines.Where(m=>!m.Local).Select(m=>(KeyOf(m),m.Name))]);
        if(form.ShowDialog((IWin32Window?)healthWindow??this)!=DialogResult.OK||form.Result is not {} next)return;
        if(!Keep(LimitsFile,next)){status.Text="Could not save the limits. They apply until Lantern closes.";}
        limits=next;
        Note(Environment.MachineName,"Alert limits changed");
        foreach(var (key,now) in facts.ToArray())HearHealth(key,now);
        foreach(var s in linux.Where(s=>s.Nas).ToArray())if(storage.GetValueOrDefault(s.Address).Reading is {} reading)HearStorage(s,reading);
        Watch(DateTime.Now,NetworkInterface.GetIsNetworkAvailable());
    }
    HealthRow[] HealthRows()=>[..machines.Select(m=>{
        string key=KeyOf(m);
        (string,Color) none=("",FileLook.Muted),unsaid=("Not reported",FileLook.Muted);
        Color Tint(string prefix)=>alerts.For(key).Where(a=>a.Id.StartsWith(prefix)).Select(a=>a.Level).DefaultIfEmpty().Max() switch{0=>Color.White,1=>FileLook.Amber,_=>FileLook.Bad};
        (string,Color) Least(IEnumerable<(string Name,long Size,long Free)> all)=>all.Where(d=>d.Size>0).OrderBy(d=>(double)d.Free/d.Size).ToArray() is [var d,..]?($"{d.Name}  {StorageReading.Amount(d.Free)} ({100.0*d.Free/d.Size:0.#}%)",Tint(AlertBook.Space)):unsaid;
        string away=!m.Local&&!There(HealthOf(m))?$"{Describe(m,HealthOf(m))}. Last seen: {When(HealthOf(m).Seen)}.\n":"";
        if(m.Ssh is {Nas:true} nas)
        {
            if(storage.GetValueOrDefault(nas.Address) is not {Reading:{} r} known)return new HealthRow(key,m.Name,none,none,none,"",away+(storage.GetValueOrDefault(nas.Address).Problem??"Not read yet. Lantern needs a saved sign-in for it."));
            return new(key,m.Name,Least(r.Volumes.Select(v=>(v.Mount,v.Used+v.Free,v.Free))),
                r.Volumes.Any(v=>!string.IsNullOrEmpty(v.Trouble))?("Drive missing",FileLook.Bad):r.Volumes.All(v=>v.Trouble=="")?("All present",Color.White):unsaid,r.Heat is {} h?($"{h} °C",Tint(AlertBook.Heat)):unsaid,When(r.At),
                away+(known.Problem is {} wrong?wrong+"\n":"")+string.Join("\n",r.Volumes.Select(v=>$"{v.Mount}: {StorageReading.Amount(v.Free)} free of {StorageReading.Amount(v.Used+v.Free)}. {v.Trouble}"))+
                "\nThe wear and health of each single drive needs an administrator on the NAS, so Lantern cannot show it. ADM does.");
        }
        if(m.Ssh!=null)return new(key,m.Name,none,none,none,"",away+"Lantern only checks whether this system answers.");
        if(!facts.TryGetValue(key,out var f))
            return new(key,m.Name,none,none,none,"",away+(m.Peer is {} p&&(!versions.TryGetValue(p.Pin,out var v)||Updating.Newer("0.44.0",v))?"This needs Lantern 0.44.0 or newer on that PC. Choose Update Lantern… for it.":"No reading yet."));
        int bad=f.Disks.Count(d=>d.Failing==true),good=f.Disks.Count(d=>d.Failing==false);
        var warm=f.Disks.Where(d=>d.Temperature!=null).Select(d=>d.Temperature!.Value).ToArray();
        string heat=string.Join(", ",new[]{warm.Length>0?$"Drive {warm.Max()} °C":"",f.Heat is {} t?$"PC {t} °C":""}.Where(x=>x!=""));
        var lines=f.Drives.Select(d=>$"Drive {d.Name} {StorageReading.Amount(d.Free)} free of {StorageReading.Amount(d.Size)}")
            .Concat(f.Disks.Select(d=>$"{d.Model}: "+(d.Failing switch{true=>d.Note,false=>"good",_=>"does not report its health"})+(d.Temperature is {} c?$", {c} °C"+(d.Limit is {} l?$" (limit {l} °C)":""):"")+(d.Worn is {} w?$", {w}% worn":"")))
            .Append(f.Heat==null?"Windows does not report a processor temperature on this PC.":$"Windows reports {f.Heat} °C inside this PC.");
        return new(key,m.Name,Least(f.Drives.Select(d=>(d.Name,d.Size,d.Free))),bad>0?($"{bad} failing",FileLook.Bad):good>0?($"{good} good"+(good<f.Disks.Length?$", {f.Disks.Length-good} unknown":""),Tint(AlertBook.Disk)):unsaid,
            heat==""?unsaid:(heat,alerts.For(key).Any(a=>a.Id.StartsWith(AlertBook.Hot)||a.Id==AlertBook.Heat)?FileLook.Amber:Color.White),When(f.At.LocalDateTime),away+string.Join("\n",lines));
    })];

    internal static void CheckHealth()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Health of all systems: "+what);}
        using var window=new Dashboard(false);
        KnownPeer one=new(new('1',64),"192.168.1.21","ONE"),two=new(new('2',64),"192.168.1.22","TWO");
        var nas=new SshSystem("NAS","192.168.1.40",22,true);
        window.linux.Add(nas);
        window.machines.Clear();
        window.machines.AddRange([new(null),new(one),new(two),new(null,nas)]);
        void Set(Health a,Health b,Health c=Health.Online){window.stand=new(){[one.Pin]=new(a,DateTime.Now),[two.Pin]=new(b,DateTime.Now)};window.linuxHealth[nas]=new(c,DateTime.Now);}
        var at=new DateTime(2026,1,5,12,0,0);
        // Half a minute between two looks, as in use.
        int Pass(double minutes,bool network=true){for(double m=0;m<minutes;m+=0.5){at=at.AddMinutes(0.5);window.Watch(at,network);}int n=window.news.Count;return n;}
        void Clear(){window.news.Clear();window.newsTimer.Stop();window.everyoneGone=false;}
        Set(Health.Online,Health.Gone);
        Require(Pass(20)==0,"a PC that was off all along");
        Set(Health.Online,Health.Online);Pass(1);
        Set(Health.Online,Health.Gone);
        Require(Pass(4)==0&&Pass(2)==1&&Pass(120)==1,"one message, after five minutes");
        Require(Words(window.news,false,false) is {Title:"TWO: No answer"}&&Words(window.news,true,false) is {} hidden&&!(hidden.Title+hidden.Text).Contains("TWO")&&!(hidden.Title+hidden.Text).Contains("PC"),"a locked Lantern keeps the details to itself");
        Clear();Set(Health.Online,Health.Online);Pass(1);
        Require(window.alerts.All.Length==0,"over when it answers");
        Set(Health.Restarting,Health.Online);Require(Pass(9)==0,"a restart by Lantern");
        Set(Health.Gone,Health.Online);window.working[one.Pin]=("Installing…",true);
        Require(Pass(30)==0,"an update by Lantern");
        window.working.Clear();Set(Health.Online,Health.Online);Pass(1);
        at=at.AddHours(8);Set(Health.Gone,Health.Gone);
        Require(Pass(4)==0,"after this PC slept, everyone gets the full time");
        Require(Pass(30,false)==0,"no network here says nothing about the others");
        window.sshMisses[nas.Address]=2;Set(Health.Gone,Health.Gone,Health.Gone);
        Require(Pass(6)==3&&window.everyoneGone&&Words(window.news,false,window.everyoneGone) is {Title:"None of your systems answer"},"everyone at once is one message");
        Clear();Set(Health.Online,Health.Online,Health.Silent);Pass(1);
        Require(window.alerts.All.Length==0,"a NAS that turns SSH away is still there");
        window.limits=window.limits with{Quiet=[one.Pin]};Set(Health.Gone,Health.Online);at=at.AddHours(2);
        Require(Pass(20)==0,"a PC that is not watched");
        window.HearHealth(one.Pin,new(DateTimeOffset.Now,[new("C:",100L<<30,2L<<30)],[new("0","Drive",false)]));
        window.HearHealth("unknown",new(DateTimeOffset.Now,[],[]));
        Require(window.news.Count==1&&window.AlertLine(window.machines[1])=="Almost full"&&window.facts.Count==1&&window.healthPane.Badge==1,"a full drive on a PC");
        window.HearStorage(nas,new([new("/volume1",1000L<<30,300L<<30,700L<<30,"1 of 2 drives work.")],DateTime.Now));
        Require(window.news.Count==2&&Words(window.news,false,false) is {Title:"2 new problems"},"a NAS without one of its drives");
        Require(window.HealthRows() is [_,{Space.Text:"C:  2.00 GB (2%)",Drives.Text:"1 good"},{Detail:var old},_]&&old.Contains("0.44.0"),"the list of all systems");
        window.covered=true;window.OpenHealth();
        Require(window.healthWindow==null,"stays closed while locked");
        Clear();
    }
}
