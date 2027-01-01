using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Lantern;

// How the agent starts helpers. The service crosses into the signed-in session.
// The loopback fixture starts them beside itself.
internal interface ILaunch
{
    uint? Console{get;}
    uint[] Users();
    Process Desktop(uint session,string pipe,bool control);
    // Reads the monitors in that session.
    Process Monitors(uint session,string pipe);
    Process Stream(uint session,string exe,string arguments);
    // Opens or closes the way in for streaming, and says whether this network allows it.
    bool StreamAccess(bool open,string exe,int port);
    Process? Notice(uint session,string kind,string controller);
    // Opens a staged installer as the user of that session, or returns null when nobody is signed in.
    Process? Open(uint session,string installer);
    // The account signed in to that session, or null.
    string? Sid(uint session);
    // Runs a quiet uninstaller, as the service itself or as the user of that session.
    Process? Run(uint? session,string program,string arguments);
    // Starts a program that the Controller chose, as the user of that session. Null when nobody is signed in.
    Process? Start(uint session,string order);
    // Shows the window that opens a program's own uninstaller, as the user of that session.
    Process? OpenUninstaller(uint session,string key);
    // Opens the Lantern icon as the user of that session. A second one closes itself.
    void Tray(uint session);
    // Returns why Windows refused, or null when the PC goes down in a few seconds.
    string? RestartPc(string controller);
    // Ends the service. Windows starts it again after a few seconds.
    void RestartLantern();
}

internal sealed class ServiceLaunch : ILaunch
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Startup{public int Size;public string? Reserved,Desktop,Title;public int X,Y,XSize,YSize,XChars,YChars,Fill,Flags;public short Show,Reserved2;public nint Reserved3,In,Out,Error;}
    [StructLayout(LayoutKind.Sequential)] struct Created{public nint Process,Thread;public int Pid,Tid;}
    [StructLayout(LayoutKind.Sequential)] struct WtsSession{public uint Id;public nint Name;public int State;}
    [DllImport("kernel32.dll")] static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll")] static extern nint GetCurrentProcess();
    [DllImport("wtsapi32.dll",SetLastError=true)] static extern bool WTSQueryUserToken(uint session,out nint token);
    [DllImport("wtsapi32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern bool WTSEnumerateSessionsW(nint server,int reserved,int version,out nint list,out int count);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(nint memory);
    [DllImport("advapi32.dll",SetLastError=true)] static extern bool OpenProcessToken(nint process,uint access,out nint token);
    [DllImport("advapi32.dll",SetLastError=true)] static extern bool DuplicateTokenEx(nint token,uint access,nint attributes,int level,int type,out nint copy);
    [DllImport("advapi32.dll",SetLastError=true)] static extern bool SetTokenInformation(nint token,int kind,ref uint value,int size);
    [DllImport("userenv.dll",SetLastError=true)] static extern bool CreateEnvironmentBlock(out nint block,nint token,bool inherit);
    [DllImport("userenv.dll")] static extern bool DestroyEnvironmentBlock(nint block);
    [DllImport("advapi32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
    static extern bool CreateProcessAsUserW(nint token,string app,char[] command,nint process,nint thread,bool inherit,uint flags,nint environment,string folder,ref Startup startup,out Created created);

    public uint? Console=>WTSGetActiveConsoleSessionId() is var id&&id!=uint.MaxValue?id:null;
    // Active sessions with a signed-in user. State 0 is WTSActive.
    public uint[] Users()
    {
        if(!WTSEnumerateSessionsW(0,0,1,out nint list,out int count))return [];
        var found=new List<uint>();
        try
        {
            for(int i=0;i<count;i++)
            {
                var s=Marshal.PtrToStructure<WtsSession>(list+i*Marshal.SizeOf<WtsSession>());
                if(s.State!=0||s.Id==0||!WTSQueryUserToken(s.Id,out nint token))continue;
                CloseHandle(token);found.Add(s.Id);
            }
        }
        finally{WTSFreeMemory(list);}
        return [..found];
    }
    static Process Start(nint token,string arguments,string desktop,string? program=null,string? folder=null)
    {
        string exe=program??Environment.ProcessPath!;
        nint block=0;
        try
        {
            if(!CreateEnvironmentBlock(out block,token,false))throw new Win32Exception();
            var startup=new Startup{Size=Marshal.SizeOf<Startup>(),Desktop=desktop};
            // CREATE_UNICODE_ENVIRONMENT and CREATE_NO_WINDOW
            if(!CreateProcessAsUserW(token,exe,($"\"{exe}\" {arguments}\0").ToCharArray(),0,0,false,0x08000400,block,folder??Path.GetDirectoryName(exe)!,ref startup,out var made))
                throw new Win32Exception();
            try{var p=Process.GetProcessById(made.Pid);_=p.SafeHandle;return p;} // The handle keeps the exit code readable, also when it ends at once.
            finally{CloseHandle(made.Thread);CloseHandle(made.Process);}
        }
        finally{if(block!=0)DestroyEnvironmentBlock(block);}
    }
    // The service's own identity placed in the console session. Only this can follow
    // Windows onto the lock screen, the sign-in screen and UAC prompts.
    public Process Desktop(uint session,string pipe,bool control)=>AsService(session,$"--desktop {pipe} {(control?"control":"view")}");
    public Process Monitors(uint session,string pipe)=>AsService(session,$"{MonitorHost.Argument} {pipe}");
    public Process Stream(uint session,string exe,string arguments)=>AsService(session,arguments,exe);
    public bool StreamAccess(bool open,string exe,int port)
    {
        if(open)StreamFirewall.Open(exe,port);else StreamFirewall.Close();
        return StreamFirewall.PrivateNetwork;
    }
    static Process AsService(uint session,string arguments,string? program=null)
    {
        nint own=0,copy=0;
        try
        {
            if(!OpenProcessToken(GetCurrentProcess(),0x000F01FF,out own)||!DuplicateTokenEx(own,0x02000000,0,2,1,out copy)||
                !SetTokenInformation(copy,12,ref session,4))throw new Win32Exception();
            return Start(copy,arguments,@"winsta0\default",program);
        }
        finally{if(own!=0)CloseHandle(own);if(copy!=0)CloseHandle(copy);}
    }
    // Notices run as the signed-in user, never with service rights.
    public Process? Notice(uint session,string kind,string controller)
    {
        if(!WTSQueryUserToken(session,out nint token))return null;
        try{return Start(token,$"--notice {kind} {controller}",@"winsta0\default");}
        finally{CloseHandle(token);}
    }
    public void Tray(uint session){try{Tray(session,Environment.ProcessPath!);}catch(Win32Exception){}}
    // After an update. The program is the installed one, not the runner that starts it.
    internal static void Tray(uint session,string exe)
    {
        if(!WTSQueryUserToken(session,out nint token))return;
        try{using var p=Start(token,"--tray",@"winsta0\default",exe);}
        finally{CloseHandle(token);}
    }
    public Process? Open(uint session,string installer)
    {
        if(!WTSQueryUserToken(session,out nint token))return null;
        try{return Start(token,$"{OpenInstaller.Argument} \"{installer}\"",@"winsta0\default");}
        finally{CloseHandle(token);}
    }
    public string? Sid(uint session)
    {
        if(!WTSQueryUserToken(session,out nint token))return null;
        try{using var user=new System.Security.Principal.WindowsIdentity(token);return user.User?.Value;}
        finally{CloseHandle(token);}
    }
    // Never starts in the program's own folder, because that would keep the folder from being deleted.
    public Process? Run(uint? session,string program,string arguments)
    {
        if(session==null)return Process.Start(new ProcessStartInfo(program,arguments){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory});
        if(!WTSQueryUserToken(session.Value,out nint token))return null;
        try{return Start(token,arguments,@"winsta0\default",program,Environment.SystemDirectory);}
        finally{CloseHandle(token);}
    }
    public string? RestartPc(string controller)
    {
        try
        {
            // The wait lets the answer reach the Controller. Any wait also closes programs that would hold it up.
            var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"shutdown.exe")){UseShellExecute=false,CreateNoWindow=true};
            foreach(string part in new[]{"/r","/t","10","/c",$"{controller} restarts this PC with Lantern."})start.ArgumentList.Add(part);
            using var p=Process.Start(start)!;
            // 1115 and 1190 mean that this PC is going down already.
            return !p.WaitForExit(8000)?"Windows did not answer.":p.ExitCode is 0 or 1115 or 1190?null:$"Windows refused to restart (error {p.ExitCode}).";
        }
        catch(Win32Exception ex){return "Windows refused to restart. "+ex.Message;}
    }
    public void RestartLantern()=>ServiceMain.Again();
    public Process? Start(uint session,string order)
    {
        if(!WTSQueryUserToken(session,out nint token))return null;
        try{return Start(token,$"{ProgramStart.Argument} {order}",@"winsta0\default");}
        finally{CloseHandle(token);}
    }
    public Process? OpenUninstaller(uint session,string key)
    {
        if(!WTSQueryUserToken(session,out nint token))return null;
        try{return Start(token,Lantern.OpenUninstaller.Command(key),@"winsta0\default");}
        finally{CloseHandle(token);}
    }
}

// Windows starts the service again after a crash. Without this it would stay off until the next restart.
internal static class ServiceRecovery
{
    [StructLayout(LayoutKind.Sequential)] struct Step{public int Type,Delay;}
    [StructLayout(LayoutKind.Sequential)] struct Actions{public int Reset;public nint Message,Command;public int Count;public nint Steps;}
    [StructLayout(LayoutKind.Sequential)] struct Flag{public int OnError;}
    [DllImport("advapi32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern nint OpenSCManagerW(string? machine,string? database,uint access);
    [DllImport("advapi32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern nint OpenServiceW(nint manager,string name,uint access);
    [DllImport("advapi32.dll")] static extern bool CloseServiceHandle(nint handle);
    [DllImport("advapi32.dll",SetLastError=true)] static extern bool ChangeServiceConfig2W(nint service,int level,ref Actions info);
    [DllImport("advapi32.dll",SetLastError=true)] static extern bool ChangeServiceConfig2W(nint service,int level,ref Flag info);
    internal static bool Set(string name)
    {
        nint manager=OpenSCManagerW(null,null,1),service=manager==0?0:OpenServiceW(manager,name,0x12); // Change the configuration, start
        int size=Marshal.SizeOf<Step>();
        nint steps=Marshal.AllocHGlobal(size*3);
        try
        {
            if(service==0)return false;
            int[] delays=[5000,30000,120000];
            for(int i=0;i<3;i++)Marshal.StructureToPtr(new Step{Type=1,Delay=delays[i]},steps+i*size,false);
            var actions=new Actions{Reset=3600,Count=3,Steps=steps};
            var flag=new Flag{OnError=1}; // Also when it reports an error instead of crashing
            return ChangeServiceConfig2W(service,2,ref actions)&&ChangeServiceConfig2W(service,4,ref flag);
        }
        finally
        {
            Marshal.FreeHGlobal(steps);
            if(service!=0)CloseServiceHandle(service);
            if(manager!=0)CloseServiceHandle(manager);
        }
    }
}

// Tells Windows how the background service is doing. No extra package needed.
internal static class ServiceMain
{
    internal const string Name="LanternAgent";
    delegate void Entry(int count,nint arguments);
    delegate int Handler(int control,int type,nint data,nint context);
    [StructLayout(LayoutKind.Sequential)] struct Row{public nint Name,Entry;}
    [StructLayout(LayoutKind.Sequential)] struct Status{public int Type,State,Accepts,Exit,Specific,Checkpoint,Wait;}
    [DllImport("advapi32.dll",SetLastError=true)] static extern bool StartServiceCtrlDispatcherW(Row[] table);
    [DllImport("advapi32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern nint RegisterServiceCtrlHandlerExW(string name,Handler handler,nint context);
    [DllImport("advapi32.dll")] static extern bool SetServiceStatus(nint handle,ref Status status);
    static readonly CancellationTokenSource stop=new();
    static readonly Entry entry=Start;
    static readonly Handler handler=Control;
    static nint handle;
    static volatile bool again;
    static string Reopen=>Path.Combine(MachineFolder.Default,"reopen");
    // Windows starts a service again only when it ended with an error, see ServiceRecovery.
    internal static void Again()
    {
        try{File.WriteAllText(Reopen,"1");}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
        again=true;stop.Cancel();
    }
    // A restart also brings back an icon that someone closed or that got stuck and ended.
    static void OpenIcons()
    {
        try
        {
            if(!File.Exists(Reopen))return;
            File.Delete(Reopen);
            var launch=new ServiceLaunch();
            foreach(uint user in launch.Users())launch.Tray(user);
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or Win32Exception){}
    }
    static void Report(int state,int exit=0)
    {
        // Stop and shutdown are accepted only while running.
        var s=new Status{Type=16,State=state,Accepts=state==4?5:0,Exit=exit,Wait=state is 2 or 3?20000:0};
        SetServiceStatus(handle,ref s);
    }
    static int Control(int control,int type,nint data,nint context)
    {
        if(control is 1 or 5){Report(3);stop.Cancel();}
        return control is 1 or 4 or 5?0:120;
    }
    static void Start(int count,nint arguments)
    {
        handle=RegisterServiceCtrlHandlerExW(Name,handler,0);
        if(handle==0)return;
        Report(2);
        ServiceRecovery.Set(Name);
        int exit=0;
        try
        {
            string folder=MachineFolder.Default;
            MachineFolder.Prepare(folder);
            var files=new UpdateFiles(UpdateFiles.Default,true);
            var agent=new Agent(folder,()=>new PairLink(folder,true),new ServiceLaunch(),staged:StagedFolder.Default,
                updates:new(files,job=>UpdateMachine.Begin(files,job)));
            Report(4);
            OpenIcons();
            agent.Run(stop.Token).GetAwaiter().GetResult();
        }
        catch(OperationCanceledException){if(again)exit=1064;}
        catch(Exception ex)
        {
            exit=1064;
            try{EventLog.WriteEntry("Application",$"Lantern service stopped. {ex.GetType().Name}: {ex.Message}",EventLogEntryType.Error);}catch(Exception){}
        }
        Report(1,exit);
    }
    internal static int Run()
    {
        nint name=Marshal.StringToHGlobalUni(Name);
        try{return StartServiceCtrlDispatcherW([new(){Name=name,Entry=Marshal.GetFunctionPointerForDelegate(entry)},default])?0:1;}
        finally{Marshal.FreeHGlobal(name);}
    }
}
