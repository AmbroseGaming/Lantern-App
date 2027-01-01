using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Lantern;

internal static class PrivateLan
{
    static string Exe=>Environment.ProcessPath??throw new InvalidOperationException();
    static string Key=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Exe.ToUpperInvariant())))[..16];
    static readonly (string Name,int Protocol,string Ports)[] Specs=
    [
        ("Lantern Controller discovery "+Key,17,"42867"),
        ("Lantern Controller sessions "+Key,6,"42867-42869")
    ];
    static dynamic Create(string id)=>Activator.CreateInstance(Type.GetTypeFromProgID(id,true)!)!;
    static bool Owns(dynamic rule)=>string.Equals((string)rule.ApplicationName,Exe,StringComparison.OrdinalIgnoreCase);
    public static bool Configured()
    {
        try
        {
            dynamic rules=Create("HNetCfg.FwPolicy2").Rules;
            foreach(var s in Specs)
            {
                dynamic rule=rules.Item(s.Name);
                if(!Owns(rule)||!rule.Enabled||rule.Profiles!=2||rule.Direction!=1||rule.Action!=1||
                    rule.Protocol!=s.Protocol||rule.LocalPorts!=s.Ports||rule.EdgeTraversal||
                    !string.Equals((string)rule.RemoteAddresses,"LocalSubnet",StringComparison.OrdinalIgnoreCase))return false;
            }
            return true;
        }
        catch{return false;}
    }
    // Elevated entry point takes no paths, addresses or port arguments.
    internal static int Configure(bool allow)
    {
        try
        {
            using var user=WindowsIdentity.GetCurrent();
            if(!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))return 5;
            dynamic rules=Create("HNetCfg.FwPolicy2").Rules;
            var existing=new List<string>();
            foreach(dynamic rule in rules)
            {
                string name=rule.Name;
                if(!Specs.Any(s=>s.Name.Equals(name,StringComparison.OrdinalIgnoreCase)))continue;
                if(!Owns(rule))return 6;
                existing.Add(name);
            }
            foreach(string name in existing)rules.Remove(name);
            if(!allow)return 0;
            var added=new List<string>();
            try
            {
                foreach(var spec in Specs)
                {
                    dynamic rule=Create("HNetCfg.FWRule");
                    rule.Name=spec.Name;
                    rule.ApplicationName=Exe;
                    rule.Direction=1;
                    rule.Protocol=spec.Protocol;
                    rule.LocalPorts=spec.Ports;
                    rule.RemoteAddresses="LocalSubnet";
                    rule.Profiles=2;
                    rule.Action=1;
                    rule.EdgeTraversal=false;
                    rule.Enabled=true;
                    rules.Add(rule);
                    added.Add(spec.Name);
                }
                if(!Configured())throw new InvalidOperationException();
                return 0;
            }
            catch
            {
                foreach(var name in added)rules.Remove(name);
                throw;
            }
        }
        catch{return 7;}
    }
    public static async Task<bool> Ask(Form owner,bool enable)
    {
        string action=enable?"Allow":"Remove access for";
        if(LanternBox.Show(owner,$"{action} this Controller on Private networks?\n\nLocal subnet only. UDP 42867 discovers devices. TCP 42867–42869 handles pairing, sessions and chat.\n\n{Exe}\n\nUse Settings to remove access before moving or uninstalling the app.",
            "Controller LAN access",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return false;
        try
        {
            using var helper=Process.Start(new ProcessStartInfo(Exe,enable?"--enable-private-lan":"--remove-private-lan")
                {UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden});
            if(helper!=null)
            {
                await helper.WaitForExitAsync();
                if(helper.ExitCode==0)
                {
                    ActivityLog.Add(ActivityLog.Access,Environment.MachineName,"Windows Firewall access "+(enable?"allowed":"removed"),detail:"Private networks, local subnet only. UDP 42867 and TCP 42867 to 42869.");
                    return true;
                }
            }
        }
        catch(System.ComponentModel.Win32Exception){}
        if(!owner.IsDisposed)LanternBox.Show(owner,"LAN settings were not confirmed. Check Windows Firewall.","Lantern");
        return false;
    }
}
