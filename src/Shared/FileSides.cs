using System.Security.Cryptography;

namespace Lantern;

// One side of a file transfer. This PC and a paired PC work the same way here, and
// another kind of system, such as Linux over SFTP, only needs its own IFileSide.
internal interface IFileSide
{
    // The empty path is the top. On Windows that is the list of drives.
    Task<FileListing> Browse(string path,CancellationToken ct);
    Task MakeFolder(string path,CancellationToken ct);
    Task Rename(string path,string to,CancellationToken ct);
    Task Delete(string path,CancellationToken ct);
    Task<IFileSource> Read(string path,CancellationToken ct);
    // Throws FileTaken when the name is in use and overwrite is off.
    // With a ticket, an interrupted copy leaves its unfinished part there, and the same ticket finds it again.
    Task<IFileTarget> Write(string path,long size,DateTime modified,bool overwrite,CancellationToken ct,string? ticket=null);
    // Deletes such an unfinished part.
    Task Discard(string folder,string ticket,CancellationToken ct);
    // The empty path means every drive of that system.
    Task<IFileSearch> Search(string path,string text,CancellationToken ct);
    string Join(string folder,string name);
    string? Up(string path);
    string NameOf(string path)=>Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
    // Linux rules: upper and lower case differ, and names may hold characters that Windows refuses.
    bool Posix=>false;
}
// Both ends of a copy that continues. They compare what is already there without sending it, and go on from a place that both have.
internal interface IResumable
{
    Task<string> Check(long from,int count,CancellationToken ct); // SHA-256 of that part
    Task Start(long at,CancellationToken ct); // The next piece begins here, and Finish covers only what follows
}
internal interface IFileSource : IAsyncDisposable, IResumable
{
    bool CanResume{get;}
    FileRow Row{get;}
    Task<int> Next(Memory<byte> buffer,CancellationToken ct); // 0 at the end
    Task<string> Finish(CancellationToken ct); // SHA-256 of everything that was read
}
// Nothing appears under the final name until Finish has checked the content.
internal interface IFileTarget : IAsyncDisposable, IResumable
{
    long Kept{get;} // How much an earlier, interrupted copy left here
    bool Keep{set;} // Whether to leave the unfinished part when this one stops too
    Task Next(ReadOnlyMemory<byte> data,CancellationToken ct);
    Task Finish(string digest,CancellationToken ct);
}

internal sealed record FileRow(string Name,bool Folder,long Size,DateTime Modified,FileAttributes Attributes=0,bool Link=false,string? Note=null,string? Rights=null,string? Owner=null);
internal sealed record FileListing(string Path,FileRow[] Rows,bool Partial=false);
internal sealed record FileAsk(string Action,string Path="",string? To=null,int Id=0,int Count=0,long Size=0,DateTime Modified=default,bool Overwrite=false,string? Digest=null,string? Ticket=null,long At=0,bool Keep=false);
internal sealed record FileReply(string? Error=null,FileListing? Listing=null,FileRow? Row=null,int Id=0,int Count=0,string? Digest=null,bool Taken=false,long At=0,bool Resume=false,FoundBatch? Found=null);

internal sealed class FileProblem(string message) : Exception(message);
internal sealed class FileTaken(FileRow existing) : Exception("That name is already in use."){internal FileRow Existing=>existing;}

internal static class Unfinished
{
    internal const long Least=8L*1024*1024; // Smaller ones are quicker to send again.
    internal const int Step=64*1024*1024;
    // The same file going to the same place. A changed original gets another ticket.
    internal static string Ticket(string origin,string source,FileRow row,string target)=>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\n',origin,source,row.Size,row.Modified.Ticks,target))))[..32].ToLowerInvariant();
    internal static bool Good(string ticket)=>ticket.Length==32&&ticket.All(char.IsAsciiHexDigitLower);
    internal static string Named(string ticket)=>Good(ticket)?ticket+".partial":throw new FileProblem("That is not a transfer of Lantern.");
}

internal static class FileText
{
    internal static string Explain(Exception ex)=>ex switch{
        FileProblem or FileTaken=>ex.Message,
        UnauthorizedAccessException=>"Windows denied access.",
        FileNotFoundException or DirectoryNotFoundException=>"It is not there any more. Refresh the folder.",
        OperationCanceledException=>"Canceled.",
        IOException=>ex.Message,
        _=>"That did not work ("+ex.GetType().Name+")."};
}

// The drives of the PC this runs on, with the rights of the account it runs as.
internal sealed class LocalSide(bool network,bool recycle) : IFileSide
{
    internal const int MaxRows=20000;
    // Path.Combine would let a name such as C:\x replace the folder. The other side chooses the name.
    public string Join(string folder,string name)=>folder==""?name:Path.EndsInDirectorySeparator(folder)?folder+name:folder+"\\"+name;
    public string? Up(string path)=>path==""?null:Path.GetDirectoryName(path)??"";

    // Windows quietly drops a final dot or space, so "report." would mean the file "report".
    // Anything that touches a file therefore needs the exact path. Typed folder paths may be loose.
    string Full(string path,bool exact=true)
    {
        path=path.Trim() is {Length:2} drive&&drive[1]==':'?drive+"\\":path;
        if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\?\")||path.StartsWith(@"\\.\"))throw new FileProblem(@"Use a full path, such as C:\Users.");
        string full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if(full.StartsWith(@"\\")&&!network)throw new FileProblem("Only the drives of that PC can be opened.");
        if(full.AsSpan(2).Contains(':'))throw new FileProblem("That name is not supported.");
        if(exact&&!full.Equals(Path.TrimEndingDirectorySeparator(path),StringComparison.Ordinal))throw new FileProblem("Windows cannot open that name safely.");
        return full;
    }
    static void NotRoot(string full){if(Path.GetDirectoryName(full)==null)throw new FileProblem("That does not work on a whole drive.");}
    static void GoodName(string full)
    {
        NotRoot(full);
        string name=Path.GetFileName(full);
        if(string.IsNullOrWhiteSpace(name)||name.Length>255||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||name.EndsWith('.')||name!=name.Trim())
            throw new FileProblem("Windows does not allow that name.");
    }
    static bool IsLink(FileSystemInfo f)
    {
        if((f.Attributes&FileAttributes.ReparsePoint)==0)return false;
        // OneDrive folders are also reparse points, but they are not links.
        try{return f.LinkTarget!=null;}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return true;}
    }
    static FileRow Row(FileSystemInfo f)
    {
        bool folder=(f.Attributes&FileAttributes.Directory)!=0;
        return new(f.Name,folder,f is FileInfo file?file.Length:0,f.LastWriteTimeUtc,f.Attributes,folder&&IsLink(f));
    }
    static FileListing Drives()
    {
        var rows=new List<FileRow>();
        foreach(var d in DriveInfo.GetDrives())
            try
            {
                if(!d.IsReady)continue;
                rows.Add(new(d.Name,true,d.TotalSize,default,Note:$"{(d.VolumeLabel==""?d.DriveType switch{DriveType.Removable=>"Removable drive",DriveType.Network=>"Network drive",DriveType.CDRom=>"Disc",_=>"Local disk"}:d.VolumeLabel)}, {d.AvailableFreeSpace/1073741824d:N1} GB free"));
            }
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
        return new("",[..rows]);
    }
    public Task<FileListing> Browse(string path,CancellationToken ct)=>Task.Run(()=>{
        if(path.Trim()=="")return Drives();
        string full=Full(path,false);
        if(File.Exists(full))throw new FileProblem("That is a file, not a folder.");
        var rows=new List<FileRow>();
        bool partial=false;
        foreach(var f in new DirectoryInfo(full).EnumerateFileSystemInfos())
        {
            ct.ThrowIfCancellationRequested();
            if(rows.Count>=MaxRows){partial=true;break;}
            try{rows.Add(Row(f));}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){partial=true;}
        }
        return new FileListing(full,[..rows],partial);
    },ct);
    public Task MakeFolder(string path,CancellationToken ct)=>Task.Run(()=>{
        string full=Full(path);GoodName(full);
        if(File.Exists(full))throw new FileProblem("A file already has that name.");
        Directory.CreateDirectory(full);
    },ct);
    public Task Rename(string path,string to,CancellationToken ct)=>Task.Run(()=>{
        string from=Full(path),next=Full(to);
        NotRoot(from);GoodName(next);
        bool sameItem=from.Equals(next,StringComparison.OrdinalIgnoreCase);
        if(!sameItem&&(File.Exists(next)||Directory.Exists(next)))throw new FileProblem("That name is already in use.");
        if(Directory.Exists(from))Directory.Move(from,next);else File.Move(from,next,false);
    },ct);
    public Task Delete(string path,CancellationToken ct)=>Task.Run(()=>{
        string full=Full(path);NotRoot(full);
        bool folder=Directory.Exists(full);
        if(!folder&&!File.Exists(full))throw new FileNotFoundException();
        if(recycle)
        {
            const Microsoft.VisualBasic.FileIO.UIOption quiet=Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs;
            const Microsoft.VisualBasic.FileIO.RecycleOption bin=Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin;
            if(folder)Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(full,quiet,bin);
            else Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(full,quiet,bin);
        }
        else Remove(folder?new DirectoryInfo(full):new FileInfo(full),ct);
    },ct);
    // Removes a link itself and never what it points to.
    static void Remove(FileSystemInfo item,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(item is DirectoryInfo dir&&!IsLink(dir))foreach(var inner in dir.GetFileSystemInfos())Remove(inner,ct);
        if((item.Attributes&FileAttributes.ReadOnly)!=0)item.Attributes&=~FileAttributes.ReadOnly;
        item.Delete();
    }
    public Task<IFileSource> Read(string path,CancellationToken ct)=>Task.Run<IFileSource>(()=>{
        string full=Full(path);
        if(Directory.Exists(full))throw new FileProblem("That is a folder.");
        var info=new FileInfo(full);
        // Shared fully, so files that a program has open can be copied where Windows allows it.
        var file=new FileStream(full,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,1,FileOptions.Asynchronous|FileOptions.SequentialScan);
        return new Source(file,Row(info)with{Size=file.Length},full);
    },ct);
    public Task<IFileTarget> Write(string path,long size,DateTime modified,bool overwrite,CancellationToken ct,string? ticket=null)=>Task.Run<IFileTarget>(()=>{
        string full=Full(path);GoodName(full);
        if(Directory.Exists(full))throw new FileProblem("A folder already has that name.");
        if(!overwrite&&File.Exists(full))throw new FileTaken(Row(new FileInfo(full)));
        string folder=Path.GetDirectoryName(full)!;
        if(size<Unfinished.Least)ticket=null;
        string temp=Path.Combine(folder,ticket==null?Guid.NewGuid()+".partial":Unfinished.Named(ticket));
        var file=ticket==null?null:Reopen(temp,size,out ticket);
        try
        {
            try
            {
                if(size<0||new DriveInfo(Path.GetPathRoot(full)!).AvailableFreeSpace<size-(file?.Length??0))throw new FileProblem("There is not enough free space on that drive.");
            }
            catch(ArgumentException){} // A network share without a drive letter cannot say.
            if(file==null)
            {
                if(ticket==null)temp=Path.Combine(folder,Guid.NewGuid()+".partial");
                file=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,1,true);
            }
        }
        catch{file?.Dispose();throw;}
        return new Target(file,temp,full,size,modified,overwrite,ticket!=null);
    },ct);
    public Task Discard(string folder,string ticket,CancellationToken ct)=>Task.Run(()=>File.Delete(Path.Combine(Full(folder),Unfinished.Named(ticket))),ct);

    [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)] static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file,[System.Runtime.InteropServices.Out] uint[] about);
    // The unfinished part of an earlier copy. The service writes with full rights into folders that others can
    // write to, so it only goes on with a plain file that it made itself. Otherwise the copy starts with a new one.
    FileStream? Reopen(string temp,long size,out string? ticket)
    {
        ticket=Path.GetFileNameWithoutExtension(temp);
        if(!File.Exists(temp))return null;
        FileStream? file=null;
        try
        {
            if((File.GetAttributes(temp)&(FileAttributes.ReparsePoint|FileAttributes.ReadOnly))==0)
            {
                file=new FileStream(temp,FileMode.Open,FileAccess.ReadWrite,FileShare.None,1,true);
                var about=new uint[13];
                // Attributes first, number of links at 10. Looked up on the open file, so nobody can swap it.
                bool plain=GetFileInformationByHandle(file.SafeFileHandle,about)&&(about[0]&(uint)FileAttributes.ReparsePoint)==0&&about[10]==1;
                if(plain&&file.Length<=size&&(recycle||Mine(file)))return file;
            }
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or System.Security.Principal.IdentityNotMappedException){}
        file?.Dispose();
        ticket=null;
        return null;
    }
    static bool Mine(FileStream file)
    {
        using var me=System.Security.Principal.WindowsIdentity.GetCurrent();
        return file.GetAccessControl().GetOwner(typeof(System.Security.Principal.SecurityIdentifier)) is {} owner&&(owner.Equals(me.Owner)||owner.Equals(me.User));
    }
    public Task<IFileSearch> Search(string path,string text,CancellationToken ct)=>Task.Run<IFileSearch>(()=>{
        string[] roots;
        if(path.Trim()!="")
        {
            string full=Full(path,false);
            if(!Directory.Exists(full))throw new DirectoryNotFoundException();
            roots=[full];
        }
        else roots=[..DriveInfo.GetDrives().Where(d=>d.DriveType is DriveType.Fixed or DriveType.Removable&&d.IsReady).Select(d=>d.Name)];
        return new FileSearch(roots,text,List,Join);
        static IEnumerable<FileRow>? List(string folder,CancellationToken ct)
        {
            var dir=new DirectoryInfo(folder);
            // One entry that cannot be read does not hide the others.
            foreach(var f in dir.EnumerateFileSystemInfos())
            {
                FileRow row;
                try{row=Row(f);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){continue;}
                yield return row;
            }
        }
    },ct);
    static async Task<string> Hash(FileStream file,long from,int count,CancellationToken ct)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] data=new byte[(int)Math.Min(1<<20,count)];
        file.Position=from;
        while(count>0)
        {
            int n=Math.Min(count,data.Length);
            if(await file.ReadAtLeastAsync(data.AsMemory(0,n),n,false,ct)<n)throw new FileProblem("The file became shorter while it was copied.");
            hash.AppendData(data,0,n);
            count-=n;
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    sealed class Source(FileStream file,FileRow row,string path) : IFileSource
    {
        bool continued;
        public bool CanResume=>true;
        public Task<string> Check(long from,int count,CancellationToken ct)=>Hash(file,from,count,ct);
        public Task Start(long at,CancellationToken ct){if(at>row.Size)throw new FileProblem("The original changed while it was copied. Copy it again.");file.Position=at;left=row.Size-at;continued=at>0;return Task.CompletedTask;}
        readonly IncrementalHash hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long left=row.Size;
        public FileRow Row=>row;
        public async Task<int> Next(Memory<byte> buffer,CancellationToken ct)
        {
            int want=(int)Math.Min(buffer.Length,left);
            if(want==0)return 0;
            if(await file.ReadAtLeastAsync(buffer[..want],want,false,ct)<want)throw new FileProblem("The file became shorter while it was copied.");
            hash.AppendData(buffer.Span[..want]);
            left-=want;
            return want;
        }
        public Task<string> Finish(CancellationToken ct)
        {
            if(left!=0)throw new FileProblem("The file was not read to its end.");
            // The first part was read at another time, so the two must belong together.
            if(continued&&(file.Length!=row.Size||File.GetLastWriteTimeUtc(path)!=row.Modified))throw new FileProblem("The original changed while it was copied. Copy it again.");
            return Task.FromResult(Convert.ToHexString(hash.GetHashAndReset()));
        }
        public ValueTask DisposeAsync(){hash.Dispose();return file.DisposeAsync();}
    }
    sealed class Target(FileStream file,string temp,string path,long size,DateTime modified,bool overwrite,bool ticket) : IFileTarget
    {
        // A service whose connection is lost gets no word about it, so it keeps the part by default.
        bool keep=ticket,spoiled;
        long have=file.Length;
        public long Kept{get;}=file.Length;
        public bool Keep{set=>keep=value&&ticket&&!spoiled;}
        public Task<string> Check(long from,int count,CancellationToken ct)=>Hash(file,from,count,ct);
        public Task Start(long at,CancellationToken ct){if(at>file.Length)throw new FileProblem("The unfinished part is gone.");file.SetLength(at);file.Position=at;written=have=at;return Task.CompletedTask;}
        readonly IncrementalHash hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long written;
        bool moved;
        public async Task Next(ReadOnlyMemory<byte> data,CancellationToken ct)
        {
            if(written+data.Length>size)throw new FileProblem("The file became longer while it was copied.");
            await file.WriteAsync(data,ct);
            hash.AppendData(data.Span);
            written+=data.Length;have=written;
        }
        public async Task Finish(string digest,CancellationToken ct)
        {
            if(written!=size||!Convert.ToHexString(hash.GetHashAndReset()).Equals(digest,StringComparison.OrdinalIgnoreCase))
            {
                keep=false;spoiled=true;
                throw new FileProblem("The copy did not match the original, so it was discarded.");
            }
            await Task.Run(()=>{file.Flush(true);file.Dispose();},ct);
            // Drives that cannot hold the Windows download marker still get the file.
            try{await File.WriteAllTextAsync(temp+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n",ct);}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException){}
            if(modified.Year>1601)File.SetLastWriteTimeUtc(temp,modified);
            ct.ThrowIfCancellationRequested();
            if(overwrite&&File.Exists(path))
            {
                // Replace keeps the permissions of the old file.
                try{File.Replace(temp,path,null,true);}
                catch(Exception ex)when(ex is IOException or PlatformNotSupportedException&&File.Exists(path)&&File.Exists(temp)){File.Move(temp,path,true);}
            }
            else File.Move(temp,path,false);
            moved=true;
        }
        public async ValueTask DisposeAsync()
        {
            hash.Dispose();
            await file.DisposeAsync();
            if(moved||keep&&have>=Unfinished.Least)return;
            try{File.Delete(temp);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
        }
    }
}

// The other end of a Lantern session. One question at a time travels over the connection, and
// file content travels in pieces, so folders still open while a large file is being copied.
internal sealed class RemoteSide(Stream stream,string name,CancellationTokenSource session) : IFileSide
{
    internal const int Piece=2*1024*1024;
    internal static async Task<RemoteSide> Greet(Stream stream,string name,CancellationTokenSource session,CancellationToken ct)
    {
        var header=new byte[4];
        await stream.ReadExactlyAsync(header,ct);
        if(!header.AsSpan().SequenceEqual("LDG1"u8))throw new InvalidDataException("Update Lantern on both PCs.");
        return new(stream,name,session);
    }
    readonly SemaphoreSlim gate=new(1,1);
    public string Join(string folder,string child)=>folder==""?child:Path.Combine(folder,child);
    public string? Up(string path)=>path==""?null:Path.GetDirectoryName(path)??"";

    async Task<FileReply> Ask(FileAsk ask,CancellationToken ct,ReadOnlyMemory<byte> body=default,Memory<byte> into=default,int minutes=3)
    {
        await gate.WaitAsync(ct);
        FileReply? reply;
        try
        {
            // Stopping halfway through a message would leave the connection unusable, so only the session's end does that.
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(session.Token);
            limit.CancelAfter(TimeSpan.FromMinutes(minutes));
            await DiagWire.Write(stream,new DiagRequest("disk",Disk:ask),limit.Token);
            if(body.Length>0)await stream.WriteAsync(body,limit.Token);
            reply=(await DiagWire.Read<DiagResult>(stream,limit.Token)).Disk;
            if(reply is {Count:>0})
            {
                if(reply.Count>into.Length)throw new InvalidDataException();
                await stream.ReadExactlyAsync(into[..reply.Count],limit.Token);
            }
        }
        catch(Exception)
        {
            End();
            throw new OperationCanceledException("The session ended.");
        }
        finally{gate.Release();}
        if(reply==null)throw new FileProblem($"{name} has an older Lantern. Install this version of Lantern Workstation there to use file transfer.");
        if(reply.Taken&&reply.Row!=null)throw new FileTaken(reply.Row);
        return reply.Error==null?reply:throw new FileProblem(reply.Error);
    }
    void End(){try{session.Cancel();}catch(ObjectDisposedException){}}
    // The service ends a session that stays silent for a minute.
    internal async Task KeepAlive()
    {
        if(!gate.Wait(0))return;
        try
        {
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(session.Token);
            limit.CancelAfter(TimeSpan.FromSeconds(12));
            await DiagWire.Query(stream,new("ping"),limit.Token);
        }
        catch(Exception){End();}
        finally{gate.Release();}
    }
    // Only meaningful while no answer is on its way.
    internal bool Closed(Func<bool> poll)
    {
        if(!gate.Wait(0))return false;
        try{return poll();}finally{gate.Release();}
    }
    public async Task<FileListing> Browse(string path,CancellationToken ct)=>(await Ask(new("browse",path),ct)).Listing??throw new FileProblem("The other PC sent no listing.");
    public Task MakeFolder(string path,CancellationToken ct)=>Ask(new("folder",path),ct);
    public Task Rename(string path,string to,CancellationToken ct)=>Ask(new("rename",path,to),ct);
    public Task Delete(string path,CancellationToken ct)=>Ask(new("delete",path),ct,minutes:60);
    public async Task<IFileSource> Read(string path,CancellationToken ct)
    {
        var reply=await Ask(new("read-open",path),ct);
        return new Source(this,reply.Id,reply.Row??throw new FileProblem("The other PC sent no file details."),reply.Resume);
    }
    public async Task<IFileTarget> Write(string path,long size,DateTime modified,bool overwrite,CancellationToken ct,string? ticket=null)
    {
        var reply=await Ask(new("write-open",path,Size:size,Modified:modified,Overwrite:overwrite,Ticket:ticket),ct);
        return new Target(this,reply.Id,reply.At);
    }
    public Task Discard(string folder,string ticket,CancellationToken ct)=>Ask(new("discard",folder,Ticket:ticket),ct);
    public async Task<IFileSearch> Search(string path,string text,CancellationToken ct)=>new Search_(this,(await Ask(new("search-open",path,text),ct)).Id);
    sealed class Search_(RemoteSide side,int id) : IFileSearch
    {
        public async Task<FoundBatch> More(CancellationToken ct)=>(await side.Ask(new("search",Id:id),ct)).Found??throw new FileProblem("The other PC sent no results.");
        public ValueTask DisposeAsync()=>side.Close(id);
    }

    async ValueTask Close(int id,bool keep=false)
    {
        try{await Ask(new("close",Id:id,Keep:keep),session.Token);}
        catch(Exception ex)when(ex is OperationCanceledException or FileProblem or ObjectDisposedException){}
    }
    sealed class Source(RemoteSide side,int id,FileRow row,bool resume) : IFileSource
    {
        public bool CanResume=>resume;
        public Task<string> Check(long from,int count,CancellationToken ct)=>side.Check(id,from,count,ct);
        public async Task Start(long at,CancellationToken ct){await side.Ask(new("start",Id:id,At:at),ct);left=row.Size-at;}
        long left=row.Size;
        public FileRow Row=>row;
        public async Task<int> Next(Memory<byte> buffer,CancellationToken ct)
        {
            int want=(int)Math.Min(Math.Min(buffer.Length,Piece),left);
            if(want==0)return 0;
            if((await side.Ask(new("read",Id:id,Count:want),ct,default,buffer[..want])).Count!=want)throw new FileProblem("The other PC sent too little.");
            left-=want;
            return want;
        }
        public async Task<string> Finish(CancellationToken ct)=>(await side.Ask(new("read-end",Id:id),ct)).Digest??"";
        public ValueTask DisposeAsync()=>side.Close(id);
    }
    async Task<string> Check(int id,long from,int count,CancellationToken ct)=>(await Ask(new("check",Id:id,Count:count,At:from),ct,minutes:10)).Digest??"";
    sealed class Target(RemoteSide side,int id,long kept) : IFileTarget
    {
        bool keep;
        public long Kept=>kept;
        public bool Keep{set=>keep=value;}
        public Task<string> Check(long from,int count,CancellationToken ct)=>side.Check(id,from,count,ct);
        public Task Start(long at,CancellationToken ct)=>side.Ask(new("start",Id:id,At:at),ct);
        public Task Next(ReadOnlyMemory<byte> data,CancellationToken ct)=>side.Ask(new("write",Id:id,Count:data.Length),ct,data);
        public Task Finish(string digest,CancellationToken ct)=>side.Ask(new("write-end",Id:id,Digest:digest),ct,minutes:30);
        public ValueTask DisposeAsync()=>side.Close(id,keep);
    }
}

// Answers a RemoteSide on the PC that holds the files. Every change is written to the session history.
internal sealed class FileDesk(Action<string,string> record) : IAsyncDisposable
{
    readonly LocalSide side=new(network:false,recycle:false);
    readonly Dictionary<int,(string Path,IAsyncDisposable Item)> open=[];
    int last;
    internal async Task Answer(Stream stream,FileAsk ask,CancellationToken ct)
    {
        byte[] data=[];
        if(ask.Action is "read" or "write")
        {
            if(ask.Count is <1 or >RemoteSide.Piece)throw new InvalidDataException();
            data=new byte[ask.Count];
        }
        if(ask.Action=="write")
        {
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromMinutes(3));
            await stream.ReadExactlyAsync(data,limit.Token);
        }
        FileReply reply;
        try{reply=await Do(ask,data,ct);}
        catch(FileTaken taken){reply=new(Taken:true,Row:taken.Existing);}
        catch(Exception ex)when(!ct.IsCancellationRequested){reply=new(FileText.Explain(ex));}
        try{await DiagWire.Write(stream,new DiagResult(Disk:reply),ct);}
        catch(InvalidDataException){reply=new("That folder is too large to list.");await DiagWire.Write(stream,new DiagResult(Disk:reply),ct);}
        if(reply.Count>0)await stream.WriteAsync(data.AsMemory(0,reply.Count),ct);
    }
    T Item<T>(int id)=>open.TryGetValue(id,out var found)&&found.Item is T item?item:throw new FileProblem("That transfer is not open any more.");
    int Keep(string path,IAsyncDisposable item){open[++last]=(path,item);return last;}
    async Task<FileReply> Do(FileAsk ask,byte[] data,CancellationToken ct)
    {
        if(ask.Action.EndsWith("-open")&&open.Count>=8)throw new FileProblem("Too many transfers are open.");
        switch(ask.Action)
        {
            case "browse":return new(Listing:await side.Browse(ask.Path,ct));
            case "folder":
                bool there=Directory.Exists(ask.Path);
                await side.MakeFolder(ask.Path,ct);
                if(!there)record("created folder",ask.Path);
                return new();
            case "rename":
                await side.Rename(ask.Path,ask.To??"",ct);
                record("renamed",ask.Path+" to "+ask.To);
                return new();
            case "delete":
                try{await side.Delete(ask.Path,ct);}
                catch(Exception ex){record("delete stopped",ask.Path+", "+FileText.Explain(ex));throw;}
                record("deleted",ask.Path);
                return new();
            case "read-open":
                var source=await side.Read(ask.Path,ct);
                return new(Id:Keep(ask.Path,source),Row:source.Row,Resume:true);
            case "read":return new(Count:await Item<IFileSource>(ask.Id).Next(data,ct));
            case "read-end":
                string digest=await Item<IFileSource>(ask.Id).Finish(ct);
                record("sent",open[ask.Id].Path);
                return new(Digest:digest);
            case "write-open":
                var target=await side.Write(ask.Path,ask.Size,ask.Modified,ask.Overwrite,ct,ask.Ticket);
                return new(Id:Keep(ask.Path,target),At:target.Kept);
            case "check":
                if(ask.At<0||ask.Count is <1 or >Unfinished.Step)throw new FileProblem("Update Lantern on both PCs.");
                return new(Digest:await Item<IResumable>(ask.Id).Check(ask.At,ask.Count,ct));
            case "start":await Item<IResumable>(ask.Id).Start(Math.Max(0,ask.At),ct);return new();
            case "discard":await side.Discard(ask.Path,ask.Ticket??"",ct);return new();
            case "search-open":
                var search=await side.Search(ask.Path,ask.To??"",ct);
                record("searched",(ask.Path==""?"all drives":ask.Path)+" for "+ask.To);
                return new(Id:Keep(ask.Path,search));
            case "search":return new(Found:await Item<IFileSearch>(ask.Id).More(ct));
            case "write":await Item<IFileTarget>(ask.Id).Next(data,ct);return new();
            case "write-end":
                await Item<IFileTarget>(ask.Id).Finish(ask.Digest??"",ct);
                record("received",open[ask.Id].Path);
                return new();
            case "close":
                if(open.Remove(ask.Id,out var done))
                {
                    if(done.Item is IFileTarget stopped)stopped.Keep=ask.Keep;
                    await done.Item.DisposeAsync();
                }
                return new();
            default:return new("Update Lantern on both PCs.");
        }
    }
    // The connection is gone. A copy with a ticket keeps what it has, any other leaves nothing behind.
    public async ValueTask DisposeAsync()
    {
        foreach(var (_,item) in open.Values)
            try{await item.DisposeAsync();}catch(Exception ex)when(ex is IOException or ObjectDisposedException){}
        open.Clear();
    }
}
