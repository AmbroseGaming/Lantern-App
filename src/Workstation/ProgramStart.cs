using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Lantern;

// Starts a program on the screen of whoever is signed in, with that person's rights and never with those of the service.
internal sealed class ProgramStart(ILaunch launch,Action<string,string> record)
{
    internal const string Argument="--start-program";
    sealed record Order(string Path,string Arguments);
    uint? Who(){var users=launch.Users();return launch.Console is {} here&&users.Contains(here)?here:users.Length>0?users[0]:null;}
    // The Start menu, for everyone and for that person.
    internal DiagResult List()
    {
        if(Who() is not {} user)return new("Nobody is signed in on that PC, so no program can start there.",false);
        var folders=new List<string>{Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)};
        if(launch.Sid(user) is {} sid)
        {
            using var profile=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\"+sid);
            if(profile?.GetValue("ProfileImagePath") is string home)folders.Add(Path.Combine(home,@"AppData\Roaming\Microsoft\Windows\Start Menu\Programs"));
        }
        var found=new List<StartItem>();
        foreach(string folder in folders.Where(Directory.Exists))
            foreach(string file in Directory.EnumerateFiles(folder,"*.lnk",new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=true,MaxRecursionDepth=6}).Take(3000))
                if(!Path.GetFileName(file).Contains("uninstall",StringComparison.OrdinalIgnoreCase))found.Add(new(Path.GetFileNameWithoutExtension(file),file));
        return new($"{found.Count} in the Start menu",Starts:[..found.DistinctBy(f=>f.Name,StringComparer.OrdinalIgnoreCase).OrderBy(f=>f.Name,StringComparer.CurrentCultureIgnoreCase)]);
    }
    internal DiagResult Start(DiagRequest q)
    {
        string path=(q.Name??"").Trim().Trim('"'),arguments=(q.Extra??"").Trim();
        if(path==""||path.Length>1000||arguments.Length>4000||path.Any(char.IsControl)||arguments.Any(char.IsControl))return new("Enter a program first.",false);
        if(Who() is not {} user)return new("Nobody is signed in on that PC, so no program can start there.",false);
        string name=Path.GetFileNameWithoutExtension(path) is {Length:>0} n?n:path;
        string order=Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new Order(path,arguments)));
        using var helper=launch.Start(user,order);
        if(helper==null)return new("Nobody is signed in on that PC, so no program can start there.",false);
        // Without the arguments, which can hold passwords.
        record("started program",path);
        if(!helper.WaitForExit(20_000))return new($"{name} waits on the screen of that PC, probably because Windows asks for permission. Open remote control to answer.");
        return helper.ExitCode switch{
            0=>new($"{name} was started."),
            2 or 3=>new($"{name} was not found on that PC.",false),
            5=>new($"Windows denied access to {name}.",false),
            1155=>new("No program on that PC opens this kind of file.",false),
            1223=>new($"{name} did not start. Someone answered No to Windows' question there.",false),
            var error=>new($"{name} did not start. {new Win32Exception(error).Message}",false)};
    }
    // The helper, as the signed-in person.
    internal static int Run(string text)
    {
        try
        {
            var order=JsonSerializer.Deserialize<Order>(Convert.FromBase64String(text))!;
            string? folder=Path.IsPathFullyQualified(order.Path)?Path.GetDirectoryName(order.Path):null;
            using var p=Process.Start(new ProcessStartInfo(order.Path,order.Arguments){UseShellExecute=true,WorkingDirectory=Directory.Exists(folder)?folder!:Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)});
            return 0;
        }
        catch(Win32Exception ex){return ex.NativeErrorCode==0?31:ex.NativeErrorCode;}
        catch(Exception ex)when(ex is FormatException or JsonException or InvalidOperationException or FileNotFoundException){return 2;}
    }
}
