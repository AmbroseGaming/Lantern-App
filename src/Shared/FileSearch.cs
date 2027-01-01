using System.IO.Enumeration;

namespace Lantern;

internal sealed record FileFound(string Folder,FileRow Row);
// Looked counts folders. Skipped counts folders that could not be opened.
internal sealed record FoundBatch(FileFound[] Items,bool Done,int Looked=0,int Skipped=0,bool Full=false);
internal interface IFileSearch : IAsyncDisposable
{
    Task<FoundBatch> More(CancellationToken ct); // What was found since the last call. It never waits, because copies use the same connection.
}

// Looks through folders on the side that holds them, so only the results travel. It never follows links.
internal sealed class FileSearch : IFileSearch
{
    internal const int Most=5000,AtOnce=500;
    readonly CancellationTokenSource stop=new();
    readonly List<FileFound> waiting=[];
    readonly Task work;
    int looked,skipped,found;
    bool full;
    // List gives the entries of one folder. Null stands for a folder that cannot be opened.
    internal FileSearch(string[] roots,string text,Func<string,CancellationToken,IEnumerable<FileRow>?> list,Func<string,string,string> join)
    {
        var fits=Matcher(text);
        work=Task.Factory.StartNew(()=>{
            Thread.CurrentThread.Priority=ThreadPriority.BelowNormal;
            // Folder by folder from the top, because what people look for is rarely deep.
            var next=new Queue<string>(roots);
            while(next.TryDequeue(out string? folder))
            {
                stop.Token.ThrowIfCancellationRequested();
                try
                {
                    if(list(folder,stop.Token) is not {} rows){Interlocked.Increment(ref skipped);continue;}
                    foreach(var row in rows)
                    {
                        stop.Token.ThrowIfCancellationRequested();
                        string path=join(folder,row.Name);
                        if(row.Folder&&!row.Link)next.Enqueue(path);
                        if(!fits(row.Name))continue;
                        lock(waiting)
                        {
                            if(++found>Most){full=true;return;}
                            waiting.Add(new(folder,row));
                        }
                    }
                }
                catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or FileProblem){Interlocked.Increment(ref skipped);}
                Interlocked.Increment(ref looked);
            }
        },stop.Token,TaskCreationOptions.LongRunning,TaskScheduler.Default);
    }
    // Every word has to be in the name, in any order. With * or ? the whole name has to fit.
    internal static Func<string,bool> Matcher(string text)
    {
        text=text.Trim();
        if(text==""||text.Length>255)throw new FileProblem("Type part of a name to look for.");
        if(text.IndexOfAny(['*','?'])>=0)return name=>FileSystemName.MatchesSimpleExpression(text.Replace(@"\",@"\\"),name,true);
        var words=text.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        return name=>words.All(w=>name.Contains(w,StringComparison.OrdinalIgnoreCase));
    }
    public Task<FoundBatch> More(CancellationToken ct)
    {
        bool done=work.IsCompleted;
        lock(waiting)
        {
            var items=waiting.Take(AtOnce).ToArray();
            waiting.RemoveRange(0,items.Length);
            if(done&&work.IsFaulted)throw work.Exception!.InnerException!;
            return Task.FromResult(new FoundBatch(items,done&&waiting.Count==0,Volatile.Read(ref looked),Volatile.Read(ref skipped),full));
        }
    }
    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        // A drive that hangs must not hold up whoever closes the window.
        await Task.WhenAny(work,Task.Delay(3000)).ConfigureAwait(false);
    }
}
