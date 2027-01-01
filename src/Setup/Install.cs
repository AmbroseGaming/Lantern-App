using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Lantern;

// One file that holds the whole installer. Windows asks for approval once, when it starts.
static class Program
{
    internal static string Version=>Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
    [STAThread]
    static int Main(string[] args)
    {
        if(args.Length==1&&args[0]=="--self-test")
        {
            try{Setup.Check();InstallWindow.CheckUi();return 0;}
            catch(Exception ex){File.WriteAllText("setup.local.log",ex.ToString());return 1;}
        }
        bool quiet=args.Length==1&&args[0]=="--quiet";
        if(args.Length>0&&!quiet)return 87;
        if(quiet)return Setup.Problem() is {}?1:Setup.Install();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var window=new InstallWindow();
        Application.Run(window);
        return window.Result;
    }
}

internal static class Setup
{
    internal static string Log=>Path.Combine(Path.GetTempPath(),$"Lantern-{Role.Name}-setup.log");
    static Stream Open(string name)=>Assembly.GetExecutingAssembly().GetManifestResourceStream(name)??throw new InvalidDataException("This setup file is incomplete.");
    static string Expected{get{using var text=new StreamReader(Open("package.sha256"));return text.ReadToEnd().Trim();}}

    // What keeps Lantern from working here, or null.
    internal static string? Problem()
    {
        using var windows=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        using var machine=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment");
        string? problem=Judge(windows?.GetValue("CurrentMajorVersionNumber") as int?,windows?.GetValue("CurrentBuildNumber") as string,machine?.GetValue("PROCESSOR_ARCHITECTURE") as string);
        if(problem!=null)return problem;
        var newer=Product.Installed(Role.Families.Take(1)).FirstOrDefault(p=>p.Version>new Version(Program.Version));
        if(newer!=null)return $"A newer version is already installed: {newer.Version.ToString(3)}. Uninstall it first if you want this one.";
        var drive=new DriveInfo(Path.GetPathRoot(Role.Installed));
        return drive.AvailableFreeSpace<2L*1024*1024*1024?$"Drive {drive.Name} needs 2 GB of free space.":null;
    }
    internal static string? Judge(int? major,string? build,string? processor)
    {
        if(major==null||!int.TryParse(build,out int number)||number<18362)return "Lantern needs Windows 11, or Windows 10 version 1903 or newer. Run Windows Update first.";
        return processor=="AMD64"?null:"Lantern needs a 64-bit PC with an Intel or AMD processor.";
    }

    // Only administrators can write here, so nobody can swap the package between the check and the installation.
    static DirectoryInfo Folder()
    {
        var rules=new DirectorySecurity();
        rules.SetAccessRuleProtection(true,false);
        foreach(var kind in new[]{WellKnownSidType.LocalSystemSid,WellKnownSidType.BuiltinAdministratorsSid})
        {
            var id=new SecurityIdentifier(kind,null);
            if(kind==WellKnownSidType.BuiltinAdministratorsSid)rules.SetOwner(id);
            rules.AddAccessRule(new(id,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        }
        return Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"Lantern.Setup-"+Guid.NewGuid().ToString("N")),rules);
    }
    // Returns Windows Installer's own result. 0 and 3010 are good.
    internal static int Install()
    {
        var folder=Folder();
        try
        {
            string package=Path.Combine(folder.FullName,$"Lantern-{Role.Name}-{Program.Version}-x64.msi");
            using(var from=Open("package.msi"))
            using(var to=new FileStream(package,FileMode.CreateNew,FileAccess.Write))from.CopyTo(to);
            if(Digest(package)!=Expected)throw new InvalidDataException("This setup file is damaged. Copy it again.");
            // Open programs would keep their files in use. The service is stopped by the installation itself.
            Role.Close([Role.Installed]);
            // The same version again repairs it. Pairing and settings stay either way.
            bool same=Product.Installed(Role.Families.Take(1)).Any(p=>p.Version.ToString(3)==Program.Version);
            return Role.Run("msiexec.exe",$"/i \"{package}\" /qn /norestart /l*v \"{Log}\""+(same?" REINSTALL=ALL REINSTALLMODE=vamus":""));
        }
        finally{try{folder.Delete(true);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}}
    }
    static string Digest(string file)
    {
        using var stream=File.OpenRead(file);
        using var sha=SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
    }
    internal static bool Good(int code)=>code is 0 or 3010 or 1641;
    internal static string Describe(int code)=>code switch
    {
        1618=>"Windows is installing something else. Wait until that is finished, then try again.",
        1602=>"The installation was canceled. Nothing was changed.",
        1625=>"A policy on this PC does not allow installations.",
        _=>$"Windows Installer stopped with error {code}. Nothing was changed. Details: {Log}"
    };
    // The window that finishes the job. It runs with the approval that setup already has.
    internal static void Continue()
    {
        string app=Path.Combine(Role.Installed,Role.App+".exe");
#if WORKSTATION
        using var p=Process.Start(new ProcessStartInfo(app,"--set-up-remote-access"){UseShellExecute=false,WorkingDirectory=Role.Installed});
#else
        // Explorer starts it for the signed-in person, without administrator rights.
        using var p=Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),$"\"{app}\""){UseShellExecute=false});
#endif
    }
    internal static void Check()
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Setup: "+what);}
        using(var package=Open("package.msi"))
        using(var sha=SHA256.Create())
            Require(package.Length>1024*1024&&BitConverter.ToString(sha.ComputeHash(package)).Replace("-","")==Expected,"holds the whole package");
        Require(Judge(10,"18362","AMD64")==null&&Judge(10,"19045","AMD64")==null&&Judge(10,"26100","AMD64")==null&&Judge(12,"30000","AMD64")==null,"Windows 10 and 11");
        Require(Judge(null,"9600","AMD64")!=null&&Judge(10,"17763","AMD64")!=null&&Judge(10,"26100","ARM64")!=null&&Judge(10,null,"AMD64")!=null,"explains an unsuitable PC");
        Require(Good(0)&&Good(3010)&&!Good(1603)&&Describe(1603).Contains("1603"),"results");
        string[] ours=[@"C:\Program Files\Lantern\Controller"];
        Require(Role.Inside(@"c:\program files\lantern\controller\moonlight\Moonlight.exe",ours)&&!Role.Inside(@"C:\Program Files\Lantern\Controller2\a.exe",ours)&&
            !Role.Inside(@"C:\Program Files\Moonlight Game Streaming\Moonlight.exe",ours)&&!Role.Inside(@"C:\Program Files\Sunshine\sunshine.exe",ours),"only Lantern's own programs are closed");
    }
}

internal sealed class InstallWindow : ToolWindow
{
    readonly Label status;
    readonly Button go,close;
    readonly WorkBar bar;
    bool busy;
    internal int Result {get;private set;}=1602;
    internal InstallWindow():base($"Install {Role.Name}",346)
    {
        Heading($"Install Lantern {Role.Name} {Program.Version}",Shelf.Down);
        Note(
#if WORKSTATION
            "This lets your own Controller reach this PC. After the installation, a setup window pairs the two and checks that everything works.\n\nOpen Lantern on your Controller PC now, so that both are ready.",
#else
            "Install this on the PC that you control the others from. Lantern opens afterwards and asks for an owner password.\n\nEverything Lantern needs is in this file. Nothing is downloaded.",
#endif
            80,104,Shelf.Muted);
        bar=new WorkBar{Bounds=new(24,196,512,7),Visible=false};
        Controls.Add(bar);
        status=Note("",212,64,Accent);
        go=Make("Install",330,288,206,true);
        close=Make("Cancel",202,288,114,false);
        go.Click+=async(_,_)=>await Start();
        close.Click+=(_,_)=>Close();
        FormClosing+=(_,e)=>{if(busy)e.Cancel=true;};
        AcceptButton=go;
    }
    async Task Start()
    {
        busy=true;go.Enabled=close.Enabled=false;bar.Visible=true;
        status.Text="Installing. This can take a few minutes…";
        string? problem=null;
        try
        {
            problem=await Task.Run(Setup.Problem);
            if(problem==null)Result=await Task.Run(Setup.Install);
        }
        catch(Exception ex){problem=ex is InvalidDataException?ex.Message:"The installation could not start. "+ex.Message;}
        busy=false;bar.Visible=false;
        if(problem==null&&!Setup.Good(Result))problem=Setup.Describe(Result);
        if(problem!=null){status.Text=problem;go.Text="Try again";go.Enabled=close.Enabled=true;return;}
        // 1641 and 3010 mean that Windows replaces some files at the next restart.
        if(Result!=0){MessageBox.Show(this,"Lantern is installed. Restart this PC to finish, then open Lantern"+(Role.Name=="Workstation"?" remote access setup":"")+" from the Start menu.","Lantern");Close();return;}
        try{Setup.Continue();}
        catch(Win32Exception){MessageBox.Show(this,"Lantern is installed. Open it from the Start menu.","Lantern");}
        Close();
    }
    internal static void CheckUi()
    {
        using var form=new InstallWindow{Opacity=0,ShowInTaskbar=false};
        form.Show();
        form.Picture("setup.local.png");
    }
}
