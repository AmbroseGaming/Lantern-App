namespace Lantern;

// Sunshine's ports are open only while remote access is on, only to the local subnet, and
// only on networks that Windows treats as Private. Pausing or unpairing removes the rules.
internal static class StreamFirewall
{
    const string Prefix="Lantern Workstation streaming ";
    static dynamic Create(string id)=>Activator.CreateInstance(Type.GetTypeFromProgID(id,true)!)!;
    internal static bool PrivateNetwork
    {
        get{try{return ((int)Create("HNetCfg.FwPolicy2").CurrentProfileTypes&2)!=0;}catch(Exception){return false;}}
    }
    internal static void Close()
    {
        dynamic rules=Create("HNetCfg.FwPolicy2").Rules;
        foreach(string name in new[]{Prefix+"TCP",Prefix+"UDP"})
            try{rules.Remove(name);}catch(Exception ex)when(ex is FileNotFoundException or System.Runtime.InteropServices.COMException){}
    }
    internal static void Open(string exe,int port)
    {
        Close();
        dynamic rules=Create("HNetCfg.FwPolicy2").Rules;
        // HTTPS, HTTP and RTSP, then video, control and audio. The settings page stays closed.
        foreach(var (kind,protocol,ports) in new[]{("TCP",6,$"{port-5},{port},{port+21}"),("UDP",17,$"{port+9}-{port+11}")})
        {
            dynamic rule=Create("HNetCfg.FWRule");
            rule.Name=Prefix+kind;
            rule.ApplicationName=exe;
            rule.Direction=1;
            rule.Protocol=protocol;
            rule.LocalPorts=ports;
            rule.RemoteAddresses="LocalSubnet";
            rule.Profiles=2;
            rule.Action=1;
            rule.EdgeTraversal=false;
            rule.Enabled=true;
            rules.Add(rule);
        }
    }
    internal static int Remove()
    {
        using var me=System.Security.Principal.WindowsIdentity.GetCurrent();
        if(!new System.Security.Principal.WindowsPrincipal(me).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))return 5;
        try{Close();return 0;}catch(Exception){return 7;}
    }
}
