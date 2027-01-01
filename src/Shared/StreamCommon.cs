using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Lantern;

// Remote control through the bundled Sunshine and Moonlight. These messages travel inside
// the pinned Lantern session, so neither side has to trust Sunshine's own pairing alone.
internal sealed record StreamState(string Stage,string Note="",int Port=0,string Cert="",string Client="",StageReply? Staged=null,DesktopScreens? Monitors=null);
internal sealed record StreamGo(string Step,string Pin="",string Client="",StageAsk? Stage=null);

internal static class StreamStage
{
    internal const string Wait="wait",Ready="ready",Pairing="pairing",Go="go",None="none",Pair="pair",Confirm="confirm",Saved="saved",Staging="stage",Staged="staged",Monitors="monitors";
    internal static string Fingerprint(string pem)
    {
        try
        {
            using var cert=X509Certificate2.CreateFromPem(pem);
            return Convert.ToHexString(SHA256.HashData(cert.RawData));
        }
        catch(CryptographicException){return "";}
    }
}

// Everything in the job ends when Lantern does, even after a crash.
internal sealed class ProcessJob : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Limits
    {
        public long ProcessTime,JobTime;public int Flags;public nuint Min,Max;public int Active;public nuint Affinity;public int Priority,Scheduling;
        public ulong A,B,C,D,E,F;public nuint ProcessMemory,JobMemory,PeakProcess,PeakJob;
    }
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern nint CreateJobObjectW(nint attributes,string? name);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetInformationJobObject(nint job,int kind,ref Limits limits,int size);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool AssignProcessToJobObject(nint job,nint process);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
    nint job;
    internal ProcessJob()
    {
        job=CreateJobObjectW(0,null);
        var limits=new Limits{Flags=0x2000}; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if(job==0||!SetInformationJobObject(job,9,ref limits,Marshal.SizeOf<Limits>()))throw new Win32Exception();
    }
    internal void Add(Process process){if(!AssignProcessToJobObject(job,process.Handle))throw new Win32Exception();}
    public void Dispose(){if(job!=0){CloseHandle(job);job=0;}}
}
