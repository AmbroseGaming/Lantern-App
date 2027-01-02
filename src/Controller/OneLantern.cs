using System.Runtime.InteropServices;

namespace Lantern;

// Lantern runs once per signed-in person. It is often open beside the clock already, so starting it again
// brings that window forward. Two at once would compete for the same ports and pairings.
internal sealed class OneLantern : IDisposable
{
    internal const string Quiet="--tray";
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int process);
    readonly EventWaitHandle? call;
    RegisteredWaitHandle? waiting;
    internal bool First{get;}
    internal OneLantern(string name=@"Local\Lantern.Controller.Open")
    {
        try{call=new(false,EventResetMode.AutoReset,name,out bool first);First=first;}
        catch(UnauthorizedAccessException){} // The open one runs as administrator.
    }
    // Asks the open one to show its window. False when it cannot be asked.
    internal bool Call()
    {
        if(call==null)return false;
        AllowSetForegroundWindow(-1); // Windows lets only the program that was just started pass this on.
        return call.Set();
    }
    // A call that came earlier is not lost. The action runs on another thread.
    internal void Listen(Action open)=>waiting??=ThreadPool.RegisterWaitForSingleObject(call!,(_,_)=>open(),null,-1,false);
    public void Dispose(){waiting?.Unregister(null);waiting=null;call?.Dispose();}
    internal static void Check()
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("One Lantern: "+what);}
        string name=@"Local\Lantern.Check."+Guid.NewGuid().ToString("N");
        using var heard=new AutoResetEvent(false);
        using(var one=new OneLantern(name))
        {
            using(var two=new OneLantern(name))
            {
                Require(one.First&&!two.First,"only the first one opens");
                Require(two.Call(),"calls");
            }
            one.Listen(()=>heard.Set());
            Require(heard.WaitOne(5000),"hears a call from before it listened");
            using(var three=new OneLantern(name))Require(!three.First&&three.Call()&&heard.WaitOne(5000),"hears the next one");
        }
        using var again=new OneLantern(name);
        Require(again.First,"opens again after it was closed");
    }
}
