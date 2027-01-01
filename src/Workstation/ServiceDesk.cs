using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Lantern;

// Windows' own list of services. The tests put a made-up one in its place.
internal interface IServices
{
    ServiceRow[] All();
    ServiceName[] Above(string name); // What runs right now and needs this service directly
    // Both wait for the result and return what went wrong, or null.
    string? Start(string name,TimeSpan wait);
    string? Stop(string name,TimeSpan wait);
}

// Starts, stops and restarts services for the Controller, and never leaves half of it stopped without saying so.
internal sealed class ServiceDesk(IServices windows,Action<string,string> record)
{
    static readonly TimeSpan Each=TimeSpan.FromSeconds(40),All=TimeSpan.FromSeconds(110);
    // Without these a Windows PC cannot be reached over the network, or Lantern cannot run there.
    static readonly HashSet<string> Needed=new(["Dhcp","Dnscache","nsi","NlaSvc","netprofm","Netman","Wcmsvc","WlanSvc","dot3svc","NetSetupSvc","BFE","mpssvc","LanmanWorkstation",
        "RpcSs","RpcEptMapper","DcomLaunch","LSM","SamSs","CryptSvc","KeyIso","CoreMessagingRegistrar","BrokerInfrastructure","SystemEventsBroker","ProfSvc","UserManager","Power","PlugPlay","EventLog","vmicheartbeat"],StringComparer.OrdinalIgnoreCase);
    static readonly SemaphoreSlim one=new(1,1);
    static string RiskOf(string name)=>name.Equals(ServiceMain.Name,StringComparison.OrdinalIgnoreCase)?ServiceRow.Lantern:Needed.Contains(name)?ServiceRow.Network:"";

    internal DiagResult List(string message="",bool ok=true)
    {
        var rows=windows.All();
        for(int i=0;i<rows.Length;i++)
        {
            if(rows[i].State!=ServiceRow.Running)continue;
            var also=Dependents(rows[i].Name);
            // The worst of what would stop.
            var risks=also.Select(a=>RiskOf(a.Name)).Append(RiskOf(rows[i].Name)).ToArray();
            rows[i]=rows[i] with{Also=also,Risk=risks.Contains(ServiceRow.Lantern)?ServiceRow.Lantern:risks.Contains(ServiceRow.Network)?ServiceRow.Network:""};
        }
        return new(message==""?$"{rows.Count(r=>r.State==ServiceRow.Running)} of {rows.Length} services run":message,ok,Services:rows);
    }
    // In the order in which they have to stop: whatever needs another one goes first.
    ServiceName[] Dependents(string name)
    {
        var found=new List<ServiceName>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase){name};
        void Look(string at){foreach(var a in windows.Above(at))if(seen.Add(a.Name)){Look(a.Name);found.Add(a);}}
        Look(name);
        // One can be reached in two ways, so sort until every one comes after those that need it.
        var order=new List<ServiceName>();
        var needs=found.ToDictionary(f=>f.Name,f=>windows.Above(f.Name).Select(a=>a.Name).ToArray(),StringComparer.OrdinalIgnoreCase);
        while(found.Count>0)
        {
            var next=found.FirstOrDefault(f=>needs[f.Name].All(n=>found.All(o=>!o.Name.Equals(n,StringComparison.OrdinalIgnoreCase))))??found[0];
            found.Remove(next);order.Add(next);
        }
        return [..order];
    }
    internal DiagResult Do(DiagRequest q)
    {
        if(!one.Wait(0))return new("Another service is being changed there. Try again in a moment.",false);
        try{return Act(q);}finally{one.Release();}
    }
    DiagResult Act(DiagRequest q)
    {
        if(windows.All().FirstOrDefault(s=>s.Name.Equals(q.Name,StringComparison.OrdinalIgnoreCase)) is not {} s)return new("That service is not there any more. Refresh first.",false);
        var clock=System.Diagnostics.Stopwatch.StartNew();
        TimeSpan Left()=>clock.Elapsed>All?TimeSpan.Zero:All-clock.Elapsed<Each?All-clock.Elapsed:Each;
        if(q.Action=="service-start")
        {
            if(s.State==ServiceRow.Running)return List($"{s.Title} is already running.");
            if(s.Startup==ServiceRow.Disabled)return new($"{s.Title} is disabled in Windows, so it cannot start.",false);
            string? wrong=windows.Start(s.Name,Left());
            record(wrong==null?"started service":"could not start service",s.Title);
            return wrong==null?List($"{s.Title} is running."):new($"{s.Title} did not start. {wrong}",false);
        }
        bool again=q.Action=="service-restart";
        if(s.State!=ServiceRow.Running)return new($"{s.Title} is not running.",false);
        var also=Dependents(s.Name);
        if(also.Select(a=>a.Name).Append(s.Name).Any(n=>RiskOf(n)==ServiceRow.Lantern))return new("That would stop Lantern on this PC, and nobody could reach it any more. To restart Lantern, right-click the PC and choose Restart Lantern….",false);
        if(!s.CanStop)return new($"Windows does not allow {s.Title} to be stopped.",false);
        // Only what the owner has seen and agreed to.
        if(also.Any(a=>q.Also?.Contains(a.Name,StringComparer.OrdinalIgnoreCase)!=true))return new("Other services that need it have started since. Refresh and look again.",false);
        // Written first, because the connection may not survive this.
        record(again?"restarting service":"stopping service",s.Title+(also.Length>0?", with "+string.Join(", ",also.Select(a=>a.Title)):""));
        var stopped=new List<ServiceName>();
        string? problem=null;
        foreach(var next in also.Append(new(s.Name,s.Title)))
        {
            problem=windows.Stop(next.Name,Left());
            if(problem!=null){problem=$"{next.Title} did not stop. {problem}";break;}
            stopped.Add(next);
        }
        var failed=new List<string>();
        if(again||problem!=null)
            foreach(var next in Enumerable.Reverse(stopped))
                // Starting gets its own time. Leaving something off is worse than taking long.
                if(windows.Start(next.Name,TimeSpan.FromSeconds(30)) is {} wrong)failed.Add($"{next.Title} did not start again. {wrong}");
        if(problem!=null||failed.Count>0)
        {
            string text=string.Join(" ",new[]{problem}.Concat(failed).Where(t=>t!=null));
            record("service problem",text);
            return new(text,false);
        }
        return List(again?$"{s.Title} was restarted.":also.Length==0?$"{s.Title} is stopped.":$"{s.Title} and {also.Length} that need it are stopped.");
    }

    // A made-up set: web needs database and network, shop needs web.
    internal sealed class Sample : IServices
    {
        internal readonly Dictionary<string,(bool On,string[] Needs)> Set=new(){["db"]=(true,[]),["web"]=(true,["db","Dhcp"]),["shop"]=(true,["web","db"]),["Dhcp"]=(true,[]),["idle"]=(false,[]),["off"]=(false,[]),["fixed"]=(true,[]),["core"]=(true,[]),[ServiceMain.Name]=(true,["core"])};
        internal readonly List<string> Did=[];
        internal string Stuck="",Broken="";
        public ServiceRow[] All()=>[..Set.Select(s=>new ServiceRow(s.Key,"Title "+s.Key,s.Value.On?ServiceRow.Running:"Stopped",s.Key=="off"?ServiceRow.Disabled:"Automatic",s.Value.On&&s.Key!="fixed"))];
        public ServiceName[] Above(string name)=>[..Set.Where(s=>s.Value.On&&s.Value.Needs.Contains(name)).Select(s=>new ServiceName(s.Key,"Title "+s.Key))];
        public string? Start(string name,TimeSpan wait){if(name==Broken)return "Error 2.";Did.Add("+"+name);Set[name]=Set[name] with{On=true};return null;}
        public string? Stop(string name,TimeSpan wait){if(Above(name).Length>0)throw new InvalidOperationException("Stopped too early: "+name);if(name==Stuck)return "It is still stopping.";Did.Add("-"+name);Set[name]=Set[name] with{On=false};return null;}
    }
    internal static void Check()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Services: "+what);}
        var set=new Sample();
        var said=new List<string>();
        var desk=new ServiceDesk(set,(what,detail)=>said.Add(what+" "+detail));
        DiagResult Ask(string action,string name,params string[] also)=>desk.Do(new("service-"+action,Name:name,Also:also));
        string Did(){string all=string.Join(" ",set.Did);set.Did.Clear();return all;}
        ServiceRow Row(string name)=>desk.List().Services!.Single(s=>s.Name==name);
        Require(Row("db") is {Risk:"",Also:[{Name:"shop"},{Name:"web"}]}&&Row("Dhcp").Risk==ServiceRow.Network&&Row("core").Risk==ServiceRow.Lantern&&Row("idle").Also==null,"what stops along, and the risk");
        Require(!Ask("stop","db").Ok&&!Ask("stop","db","web").Ok&&Did()=="","nothing stops that was not agreed to");
        Require(Ask("restart","db","web","shop").Ok&&Did()=="-shop -web -db +db +web +shop","restarts in the right order");
        Require(Ask("stop","web","shop").Ok&&Did()=="-shop -web"&&!set.Set["web"].On,"stops");
        Require(Ask("start","web").Ok&&Ask("start","shop").Ok&&Did()=="+web +shop","starts");
        set.Stuck="db";
        Require(Ask("restart","db","web","shop") is {Ok:false,Message:var stuck}&&stuck.Contains("Title db did not stop")&&Did()=="-shop -web +web +shop"&&set.Set["shop"].On,"brings the others back when one does not stop");
        set.Stuck="";set.Broken="web";
        Require(Ask("restart","web","shop") is {Ok:false,Message:var broken}&&broken.Contains("Title web did not start again"),"says what stayed off");
        set.Broken="";
        Require(!Ask("stop","core",ServiceMain.Name).Ok&&!Ask("stop",ServiceMain.Name).Ok&&!Ask("restart",ServiceMain.Name).Ok&&set.Set[ServiceMain.Name].On,"never stops Lantern");
        Require(!Ask("stop","fixed").Ok&&!Ask("start","off").Ok&&!Ask("stop","nothing").Ok&&!Ask("stop","idle").Ok&&Ask("start","idle").Ok,"what Windows does not allow");
        Require(said.Any(t=>t=="restarting service Title db, with Title shop, Title web")&&said.Contains("started service Title idle"),"history");
        // Only reading.
        var real=new ServiceDesk(new WindowsServices(),(_,_)=>{}).List().Services!;
        Require(real.Length>50&&real.Single(s=>s.Name=="nsi") is {State:ServiceRow.Running,Risk:not "",Also.Length:>3}&&real.All(s=>s.Title!=""),"the services of this PC");
    }
}

// Through the service manager of Windows. No extra package needed.
internal sealed class WindowsServices : IServices
{
    [StructLayout(LayoutKind.Sequential)] struct Status{public int Type,State,Accepts,Exit,Specific,Checkpoint,Wait;}
    [StructLayout(LayoutKind.Sequential)] struct Full{public Status Status;public int Pid,Flags;}
    [StructLayout(LayoutKind.Sequential)] struct Listed{public nint Name,Title;public Full Status;}
    [StructLayout(LayoutKind.Sequential)] struct Needing{public nint Name,Title;public Status Status;}
    [DllImport("advapi32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern nint OpenSCManagerW(string? machine,string? database,uint access);
    [DllImport("advapi32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern nint OpenServiceW(nint manager,string name,uint access);
    [DllImport("advapi32.dll")] static extern bool CloseServiceHandle(nint handle);
    [DllImport("advapi32.dll",SetLastError=true)] static extern bool EnumServicesStatusExW(nint manager,int level,int type,int state,nint buffer,int size,out int needed,out int count,ref int resume,nint group);
    [DllImport("advapi32.dll",SetLastError=true)] static extern bool EnumDependentServicesW(nint service,int state,nint buffer,int size,out int needed,out int count);
    [DllImport("advapi32.dll",SetLastError=true)] static extern bool QueryServiceConfigW(nint service,nint buffer,int size,out int needed);
    [DllImport("advapi32.dll",SetLastError=true)] static extern bool QueryServiceStatus(nint service,out Status status);
    [DllImport("advapi32.dll",SetLastError=true)] static extern bool ControlService(nint service,int control,out Status status);
    [DllImport("advapi32.dll",SetLastError=true)] static extern bool StartServiceW(nint service,int count,nint arguments);

    static T With<T>(string? name,uint access,Func<nint,T> work,Func<int,T> failed)
    {
        nint manager=OpenSCManagerW(null,null,5); // Connect and list
        if(manager==0)return failed(Marshal.GetLastWin32Error());
        nint service=0;
        try
        {
            if(name==null)return work(manager);
            service=OpenServiceW(manager,name,access);
            return service==0?failed(Marshal.GetLastWin32Error()):work(service);
        }
        finally{if(service!=0)CloseServiceHandle(service);CloseServiceHandle(manager);}
    }
    static string StateText(int state)=>state switch{1=>"Stopped",2=>"Starting",3=>"Stopping",4=>ServiceRow.Running,5=>"Resuming",6=>"Pausing",7=>"Paused",_=>"Unknown"};
    public ServiceRow[] All()=>With<ServiceRow[]>(null,0,manager=>{
        const int size=256*1024; // The most that Windows accepts. The rest comes with the next call.
        var rows=new List<ServiceRow>();
        nint buffer=Marshal.AllocHGlobal(size);
        try
        {
            int resume=0;
            for(bool more=true;more;)
            {
                more=!EnumServicesStatusExW(manager,0,0x30,3,buffer,size,out _,out int count,ref resume,0);
                if(more&&Marshal.GetLastWin32Error() is not 234 and var error)throw new Win32Exception(error);
                for(int i=0;i<count;i++)
                {
                    var s=Marshal.PtrToStructure<Listed>(buffer+i*Marshal.SizeOf<Listed>());
                    string name=Marshal.PtrToStringUni(s.Name)??"",title=Marshal.PtrToStringUni(s.Title)??"";
                    rows.Add(new(name,title==""?name:title,StateText(s.Status.Status.State),Startup(name),(s.Status.Status.Accepts&1)!=0));
                }
            }
            return [..rows.OrderBy(r=>r.Title,StringComparer.CurrentCultureIgnoreCase)];
        }
        finally{Marshal.FreeHGlobal(buffer);}
    },error=>throw new Win32Exception(error));
    static string Startup(string name)=>With(name,1,service=>{
        nint buffer=Marshal.AllocHGlobal(8192); // The most that Windows returns here
        try{return QueryServiceConfigW(service,buffer,8192,out _)?Marshal.ReadInt32(buffer,4) switch{0 or 1 or 2=>"Automatic",3=>"Manual",4=>ServiceRow.Disabled,_=>""}:"";}
        finally{Marshal.FreeHGlobal(buffer);}
    },_=>"");
    public ServiceName[] Above(string name)=>With<ServiceName[]>(name,8,service=>{
        if(EnumDependentServicesW(service,1,0,0,out int size,out _)||size==0)return [];
        size+=4096;
        nint buffer=Marshal.AllocHGlobal(size);
        try
        {
            if(!EnumDependentServicesW(service,1,buffer,size,out _,out int count))return [];
            return [..Enumerable.Range(0,count).Select(i=>Marshal.PtrToStructure<Needing>(buffer+i*Marshal.SizeOf<Needing>())).Select(s=>new ServiceName(Marshal.PtrToStringUni(s.Name)??"",Marshal.PtrToStringUni(s.Title)??""))];
        }
        finally{Marshal.FreeHGlobal(buffer);}
    },_=>[]);
    static string Explain(int error)=>error switch{
        5=>"Windows denied access.",1051=>"Other services still need it.",1052=>"It does not accept that right now.",1053=>"It did not answer in time.",1058=>"It is disabled, or has no device to work with.",
        1060=>"It is not there any more.",1061=>"It cannot be changed at this moment.",1068=>"Something that it needs did not start.",1069=>"Its account could not sign in.",_=>new Win32Exception(error).Message.TrimEnd('.')+"."};
    static string? Until(nint service,int wanted,TimeSpan wait)
    {
        var clock=System.Diagnostics.Stopwatch.StartNew();
        while(true)
        {
            if(!QueryServiceStatus(service,out var now))return Explain(Marshal.GetLastWin32Error());
            if(now.State==wanted)return null;
            // Some end at once, because they have nothing to do or something is wrong.
            if(wanted==4&&now.State==1)return now.Exit is 0 or 1077?"It ended again by itself.":now.Exit==1066?$"It reported its own error {now.Specific}.":Explain(now.Exit);
            if(clock.Elapsed>=wait)return now.State==3?"It is still stopping.":now.State==2?"It is still starting.":"It did not react in time.";
            Thread.Sleep(200);
        }
    }
    public string? Start(string name,TimeSpan wait)=>With<string?>(name,0x14,service=>
        StartServiceW(service,0,0)||Marshal.GetLastWin32Error()==1056?Until(service,4,wait):Explain(Marshal.GetLastWin32Error()),Explain);
    public string? Stop(string name,TimeSpan wait)=>With<string?>(name,0x24,service=>
        ControlService(service,1,out _)||Marshal.GetLastWin32Error()==1062?Until(service,1,wait):Explain(Marshal.GetLastWin32Error()),Explain);
}
