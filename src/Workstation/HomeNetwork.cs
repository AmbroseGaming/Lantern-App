using System.Runtime.InteropServices;

namespace Lantern;

// Windows closes fast remote control on networks that it treats as Public. Setup says so and can change it.
internal sealed record HomeNetwork(bool Private,string? Public)
{
    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(nint root,out nint scheme);
    [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(nint root,nint scheme,ref Guid group,ref Guid setting,out uint value);
    [DllImport("kernel32.dll")] static extern nint LocalFree(nint memory);
    static dynamic Manager()=>Activator.CreateInstance(Type.GetTypeFromCLSID(new("DCB00C01-570F-4A9B-8D69-199FDBA5723B"),true)!)!;
    // Connected networks only. A Public network with internet access comes first.
    static List<(dynamic Network,int Category,bool Internet)> Connected()
    {
        var found=new List<(dynamic,int,bool)>();
        foreach(dynamic n in Manager().GetNetworks(1))found.Add((n,(int)n.GetCategory(),(bool)n.IsConnectedToInternet));
        return found;
    }
    static dynamic? PublicOne()=>Connected().Where(n=>n.Category==0).OrderByDescending(n=>n.Internet).Select(n=>n.Network).FirstOrDefault();
    internal static HomeNetwork Read()
    {
        try{return new(Connected().Any(n=>n.Category==1),PublicOne() is {} n?(string)n.GetName():null);}
        catch(Exception ex)when(ex is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException){return new(StreamFirewall.PrivateNetwork,null);}
    }
    // Only the network whose name the person just confirmed.
    internal static bool MakePrivate(string name)
    {
        if(PublicOne() is not {} n||(string)n.GetName()!=name)return false;
        n.SetCategory(1);
        return (int)n.GetCategory()==1;
    }
    // Minutes until this PC sleeps while plugged in, or 0 for never.
    internal static int SleepsAfter()
    {
        Guid group=new("238c9fa8-0aad-41ed-83f4-97be242c8f20"),setting=new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");
        if(PowerGetActiveScheme(0,out nint scheme)!=0)return 0;
        try{return PowerReadACValueIndex(0,scheme,ref group,ref setting,out uint seconds)==0?(int)((seconds+59)/60):0;}
        finally{LocalFree(scheme);}
    }
}
