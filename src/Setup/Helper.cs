using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace Lantern;

// The uninstaller's administrator half. The window stays in the signed-in account, whose settings it removes,
// so one approval covers both the list and the uninstall. The helper knows three requests and ends with the window.
internal sealed class Helper:IDisposable
{
    internal const string Step="--helper";
    readonly NamedPipeServerStream pipe;
    readonly StreamReader reader;
    readonly StreamWriter writer;
    Helper(NamedPipeServerStream pipe){this.pipe=pipe;reader=new(pipe);writer=new(pipe){AutoFlush=true};}

    // A test names the pipe and starts the other half itself.
    internal static Helper Start(string? known=null)
    {
        string name=known??"Lantern.Uninstall."+Guid.NewGuid().ToString("N");
        var pipe=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous);
        try
        {
            var arrival=pipe.WaitForConnectionAsync();
            if(known==null)
            {
                using var me=WindowsIdentity.GetCurrent();
                using var p=Process.Start(new ProcessStartInfo(Application.ExecutablePath,$"{Step} {me.User!.Value} {name}"){UseShellExecute=true,Verb="runas"})
                    ??throw new InvalidOperationException("The helper did not start.");
            }
            if(!arrival.Wait(TimeSpan.FromSeconds(30)))throw new TimeoutException();
            return new(pipe);
        }
        catch{pipe.Dispose();throw;}
    }
    List<string> Request(string what)
    {
        writer.WriteLine(what);
        var lines=new List<string>();
        while(true)
        {
            string line=reader.ReadLine()??throw new IOException("The administrator step ended early.");
            if(line==".")return lines;
            if(line=="!")throw new IOException("The administrator step could not read everything.");
            lines.Add(line);
        }
    }
    internal string[] Look()=>[..Request("look")];
    internal Outcome Remove(bool keep)
    {
        try{return int.TryParse(Request(keep?"remove-keep":"remove").Single(),out int code)?(Outcome)code:Outcome.Failed;}
        catch(Exception ex)when(ex is IOException or InvalidOperationException){return Outcome.Failed;}
    }
    public void Dispose()=>pipe.Dispose();

    internal static int Serve(string account,string name)
    {
        if(!Role.Administrator||!account.StartsWith("S-1-",StringComparison.Ordinal)||name.Any(c=>!char.IsLetterOrDigit(c)&&c!='.'))return (int)Outcome.Failed;
        try
        {
            using var pipe=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.None,TokenImpersonationLevel.Anonymous);
            pipe.Connect(15000);
            using var reader=new StreamReader(pipe);
            var writer=new StreamWriter(pipe){AutoFlush=true};
            while(reader.ReadLine() is {} what)
            {
                string[] answer;
                try
                {
                    answer=what switch
                    {
                        "look"=>Removal.BlockedShared(),
                        "remove" or "remove-keep"=>[((int)Removal.Machine(account,what=="remove-keep")).ToString()],
                        _=>throw new InvalidOperationException()
                    };
                }
                catch(Exception){writer.WriteLine("!");continue;}
                foreach(string line in answer)writer.WriteLine(line);
                writer.WriteLine(".");
            }
            return 0;
        }
        catch(Exception ex)when(ex is IOException or TimeoutException or UnauthorizedAccessException){return (int)Outcome.Failed;}
    }
}
