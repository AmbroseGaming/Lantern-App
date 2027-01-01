using System.Net.Sockets;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace Lantern;

// The files of a Linux system over SFTP, with the rights of the account that signed in.
//
// SSH.NET follows a link before it deletes, renames or looks at a path, so asking it to delete a link would
// delete what the link points to. Entries from a folder listing do not have that problem. Everything here
// that changes an existing item therefore finds it in its folder first.
internal sealed class SftpSide : IFileSide
{
    readonly SftpClient client;
    readonly string home;
    readonly Lazy<(Dictionary<int,string> Users,Dictionary<int,string> Groups)> names;
    internal SftpSide(SftpClient client)
    {
        this.client=client;
        client.OperationTimeout=TimeSpan.FromMinutes(2);
        home=client.WorkingDirectory is {Length:>0} start&&start[0]=='/'?start:"/";
        names=new(()=>(Names("/etc/passwd"),Names("/etc/group")));
    }
    public bool Posix=>true;
    internal bool Connected=>client.IsConnected;
    public string Join(string folder,string name)=>folder.EndsWith('/')?folder+name:folder+"/"+name;
    public string? Up(string path)=>path is "" or "/"?null:path.LastIndexOf('/') is >0 and var at?path[..at]:"/";
    public string NameOf(string path)=>path[(path.LastIndexOf('/')+1)..];

    static string Full(string path)
    {
        if(!path.StartsWith('/')||path.Contains('\0'))throw new FileProblem("Use a full path, such as /home.");
        var parts=new List<string>();
        foreach(string part in path.Split('/',StringSplitOptions.RemoveEmptyEntries))
        {
            if(part=="..") {if(parts.Count>0)parts.RemoveAt(parts.Count-1);}
            else if(part!=".")parts.Add(part);
        }
        return "/"+string.Join('/',parts);
    }
    static string Item(string path)
    {
        string full=Full(path);
        if(full=="/")throw new FileProblem("That does not work on the whole system.");
        return full;
    }
    // Turns the library's errors into messages.
    async Task<T> Do<T>(Func<T> work,CancellationToken ct)
    {
        try{return await Task.Run(work,ct).ConfigureAwait(false);}
        catch(Exception ex)when(Problem(ex) is {} problem){throw problem;}
    }
    Exception? Problem(Exception ex)=>ex switch{
        SftpPermissionDeniedException=>new FileProblem("Linux denied access for this user."),
        SftpPathNotFoundException=>new FileNotFoundException(),
        SshOperationTimeoutException=>new FileProblem("The server did not answer in time."),
        SshConnectionException or SocketException or ObjectDisposedException=>new FileProblem("The connection to the server ended."),
        SshException=>new FileProblem(client.IsConnected?"The server refused that"+(string.IsNullOrWhiteSpace(ex.Message)||ex.Message=="Failure"?". The disk may be full, or the item may be in use or not empty.":": "+Clean(ex.Message)):"The connection to the server ended."),
        _=>null};
    static string Clean(string text)=>new(text.Where(c=>!char.IsControl(c)).Take(200).ToArray());

    Dictionary<int,string> Names(string file)
    {
        var found=new Dictionary<int,string>();
        try
        {
            var about=client.GetAttributes(file);
            if(!about.IsRegularFile||about.Size>1_000_000)return found;
            using var data=new MemoryStream();
            client.DownloadFile(file,data);
            foreach(var line in Encoding.UTF8.GetString(data.ToArray()).Split('\n'))
                if(line.Split(':') is [var name,_,var id,..]&&int.TryParse(id,out int number))found.TryAdd(number,name);
        }
        catch(Exception ex)when(ex is SshException or InvalidOperationException or IOException){} // Numbers are shown instead.
        return found;
    }
    static short Mode(SftpFileAttributes a)
    {
        // SSH.NET wants the octal digits as a decimal number, such as 4755.
        static int Digit(bool r,bool w,bool x)=>(r?4:0)+(w?2:0)+(x?1:0);
        return (short)(1000*Digit(a.IsUIDBitSet,a.IsGroupIDBitSet,a.IsStickyBitSet)+100*Digit(a.OwnerCanRead,a.OwnerCanWrite,a.OwnerCanExecute)+
            10*Digit(a.GroupCanRead,a.GroupCanWrite,a.GroupCanExecute)+Digit(a.OthersCanRead,a.OthersCanWrite,a.OthersCanExecute));
    }
    static string Rights(SftpFileAttributes a)
    {
        static string Three(bool r,bool w,bool x,bool special,char mark)=>(r?"r":"-")+(w?"w":"-")+(special?x?mark:char.ToUpperInvariant(mark):x?'x':'-');
        char kind=a.IsDirectory?'d':a.IsSymbolicLink?'l':a.IsNamedPipe?'p':a.IsSocket?'s':a.IsCharacterDevice?'c':a.IsBlockDevice?'b':'-';
        return kind+Three(a.OwnerCanRead,a.OwnerCanWrite,a.OwnerCanExecute,a.IsUIDBitSet,'s')+Three(a.GroupCanRead,a.GroupCanWrite,a.GroupCanExecute,a.IsGroupIDBitSet,'s')+
            Three(a.OthersCanRead,a.OthersCanWrite,a.OthersCanExecute,a.IsStickyBitSet,'t');
    }
    // About is the item itself. Behind is what a link points to, or null when that is missing.
    FileRow Row(string name,SftpFileAttributes about,SftpFileAttributes? behind)
    {
        bool link=about.IsSymbolicLink,folder=(link?behind:about)?.IsDirectory==true;
        string owner=names.Value.Users.GetValueOrDefault(about.UserId,about.UserId.ToString())+" "+names.Value.Groups.GetValueOrDefault(about.GroupId,about.GroupId.ToString());
        return new(name,folder,folder?0:(behind??about).Size,(behind??about).LastWriteTimeUtc,name.StartsWith('.')?FileAttributes.Hidden:0,link&&folder,
            Rights:Rights(about),Owner:owner);
    }
    public Task<FileListing> Browse(string path,CancellationToken ct)=>Do(()=>{
        string full=path.Trim()==""?home:Full(path);
        if(!client.GetAttributes(full).IsDirectory)throw new FileProblem("That is a file, not a folder.");
        var items=new List<ISftpFile>();
        bool partial=false;
        foreach(var f in client.ListDirectory(full))
        {
            ct.ThrowIfCancellationRequested();
            if(f.Name is "." or "..")continue;
            if(items.Count>=LocalSide.MaxRows){partial=true;break;}
            items.Add(f);
        }
        // Each link needs its own question, so ask several at a time.
        var behind=new SftpFileAttributes?[items.Count];
        Parallel.ForEach(Enumerable.Range(0,items.Count).Where(i=>items[i].IsSymbolicLink),new ParallelOptions{MaxDegreeOfParallelism=16,CancellationToken=ct},i=>{
            try{behind[i]=client.GetAttributes(Join(full,items[i].Name));}
            catch(SshException)when(client.IsConnected){} // It points nowhere, or to a place this user cannot see.
        });
        return new FileListing(full,[..items.Select((f,i)=>Row(f.Name,f.Attributes,behind[i]))],partial);
    },ct);
    ISftpFile Find(string full)
    {
        string name=NameOf(full);
        return client.ListDirectory(Up(full)!).FirstOrDefault(f=>f.Name==name)??throw new FileNotFoundException();
    }
    public Task MakeFolder(string path,CancellationToken ct)=>Do(()=>{
        string full=Item(path);
        // An existing folder is fine, as on Windows, because a folder copy may continue an earlier one.
        if(Look(full) is {} there)return there.IsDirectory?true:throw new FileProblem("A file already has that name.");
        client.CreateDirectory(full);
        return true;
    },ct);
    SftpFileAttributes? Look(string full){try{return client.GetAttributes(full);}catch(SftpPathNotFoundException){return null;}}
    public Task Rename(string path,string to,CancellationToken ct)=>Do(()=>{
        string from=Item(path),next=Item(to);
        if(client.ListDirectory(Up(next)!).Any(f=>f.Name==NameOf(next)))throw new FileProblem("That name is already in use.");
        Find(from).MoveTo(next);
        return true;
    },ct);
    public Task Delete(string path,CancellationToken ct)=>Do(()=>{Remove(Find(Item(path)),ct);return true;},ct);
    // Removes a link itself and never what it points to.
    void Remove(ISftpFile item,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(item.IsDirectory)foreach(var inner in client.ListDirectory(item.FullName).ToArray())if(inner.Name is not ("." or ".."))Remove(inner,ct);
        item.Delete();
    }
    public Task<IFileSource> Read(string path,CancellationToken ct)=>Do<IFileSource>(()=>{
        string full=Item(path);
        var about=client.GetAttributes(full);
        if(about.IsDirectory)throw new FileProblem("That is a folder.");
        // Reading a device or pipe could wait forever.
        if(!about.IsRegularFile)throw new FileProblem("That is a device, pipe or socket, not a file.");
        return new Source(this,full,Row(NameOf(full),about,null));
    },ct);
    // Pieces of an upload travel side by side, so the end of an interrupted one can have gaps. This much is sent again.
    const int Loose=4*1024*1024;
    static string Hidden(string? ticket)=>"."+(ticket==null?Guid.NewGuid().ToString("N")+".partial":Unfinished.Named(ticket));
    public Task Discard(string folder,string ticket,CancellationToken ct)=>Do(()=>{
        string temp=Join(Full(folder),Hidden(ticket));
        if(Look(temp)!=null)client.DeleteFile(temp);
        return true;
    },ct);
    public Task<IFileSearch> Search(string path,string text,CancellationToken ct)=>Do<IFileSearch>(()=>{
        string full=path.Trim()==""?"/":Full(path);
        if(!client.GetAttributes(full).IsDirectory)throw new FileProblem("That is a file, not a folder.");
        // Not files on a disk, but the inside of the running system.
        string[] unreal=["/proc","/sys","/dev","/run"];
        return new FileSearch([full],text,(folder,stop)=>{
            if(full=="/"&&unreal.Contains(folder))return [];
            try{return [..client.ListDirectory(folder).Where(f=>f.Name is not ("." or "..")).Select(f=>Row(f.Name,f.Attributes,null))];}
            catch(SshException)when(client.IsConnected){return null;}
            catch(Exception ex)when(Problem(ex) is not null&&!client.IsConnected){throw new InvalidOperationException("The connection to the server ended.");}
        },Join);
    },ct);
    static string Hash(Stream file,long from,int count,CancellationToken ct)
    {
        using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        var data=new byte[Math.Min(1<<18,count)];
        file.Seek(from,SeekOrigin.Begin);
        while(count>0)
        {
            ct.ThrowIfCancellationRequested();
            int n=file.Read(data,0,Math.Min(count,data.Length));
            if(n==0)throw new FileProblem("The file became shorter while it was copied.");
            hash.AppendData(data,0,n);
            count-=n;
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    Task<string> Check(string path,long from,int count,CancellationToken ct)=>Do(()=>{using var file=client.Open(path,FileMode.Open,FileAccess.Read);return Hash(file,from,count,ct);},ct);
    public Task<IFileTarget> Write(string path,long size,DateTime modified,bool overwrite,CancellationToken ct,string? ticket=null)=>Do<IFileTarget>(()=>{
        string full=Item(path),folder=Up(full)!;
        SftpFileAttributes? old=null;
        try
        {
            var found=client.Get(full);
            if(found.IsDirectory)throw new FileProblem("A folder already has that name.");
            // Another path in the answer means that this name is a link.
            if(found.FullName!=Join(client.Get(folder).FullName,NameOf(full)))throw new FileProblem("That name is a link. Copy to the file it points to instead.");
            if(!found.IsRegularFile)throw new FileProblem("That name is in use by a device, pipe or socket.");
            old=found.Attributes;
        }
        catch(SftpPathNotFoundException){}
        if(old!=null&&!overwrite)throw new FileTaken(Row(NameOf(full),old,null));
        if(size<Unfinished.Least)ticket=null;
        long kept=0;
        string temp=Join(folder,Hidden(ticket));
        if(ticket!=null)
            try
            {
                var before=client.Get(temp);
                // Only a plain file under its own name, never a link.
                if(before.IsRegularFile&&before.FullName==Join(client.Get(folder).FullName,NameOf(temp))&&before.Attributes.Size<=size)kept=Math.Max(0,before.Attributes.Size-Loose);
                else{ticket=null;temp=Join(folder,Hidden(null));}
            }
            catch(SftpPathNotFoundException){}
        try
        {
            var disk=client.GetStatus(folder);
            if((decimal)disk.AvailableBlocks*disk.BlockSize<size-kept)throw new FileProblem("There is not enough free space on that disk.");
        }
        catch(Exception ex)when(ex is SshException or NotSupportedException&&client.IsConnected){} // Not every server can say.
        if(kept==0)client.Create(temp).Dispose();
        try
        {
            // The new content must never be easier to read than the file it replaces, also while it arrives.
            if(old!=null)Match(temp,old);
        }
        catch{if(kept==0)Discard(temp);throw;}
        return new Target(this,temp,full,size,modified,old,kept,ticket!=null);
    },ct);
    // Gives a new file the owner, group and permissions of the one it replaces.
    void Match(string temp,SftpFileAttributes old)
    {
        var mine=client.GetAttributes(temp);
        if(mine.UserId!=old.UserId||mine.GroupId!=old.GroupId)
        {
            // Closed to others first, because the next step can fail.
            mine.SetPermissions(600);client.SetAttributes(temp,mine);
            mine=client.GetAttributes(temp);
            mine.UserId=old.UserId;mine.GroupId=old.GroupId;
            try{client.SetAttributes(temp,mine);}
            catch(SshException)when(client.IsConnected){throw new FileProblem("This user may not keep the file's owner, so it was not replaced.");}
            mine=client.GetAttributes(temp);
        }
        mine.SetPermissions(Mode(old));
        client.SetAttributes(temp,mine);
    }
    void Discard(string temp){try{client.DeleteFile(temp);}catch(Exception ex)when(ex is SshException or InvalidOperationException or IOException or SocketException){}}

    // SSH.NET sends or receives many pieces at once, which matters on a distant server. It does that with whole
    // streams, so these two hand over one piece at a time between it and the queue.
    abstract class Handover : Stream
    {
        protected readonly SemaphoreSlim Ready=new(0),Used=new(0);
        internal Task Work=Task.CompletedTask;
        protected async Task Wait(CancellationToken ct)
        {
            var used=Used.WaitAsync(ct);
            if(await Task.WhenAny(used,Work).ConfigureAwait(false)==Work&&!used.IsCompleted)
            {
                await Work.ConfigureAwait(false);
                throw new FileProblem("The server ended the copy early.");
            }
            await used.ConfigureAwait(false);
        }
        public override bool CanRead=>true;public override bool CanWrite=>true;public override bool CanSeek=>false;
        public override long Length=>throw new NotSupportedException();
        public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
        public override void Flush(){}
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override int Read(byte[] b,int o,int c)=>throw new NotSupportedException();
        public override void Write(byte[] b,int o,int c)=>throw new NotSupportedException();
    }
    sealed class Outgoing : Handover
    {
        ReadOnlyMemory<byte> piece;
        volatile bool done;
        internal async Task Give(ReadOnlyMemory<byte> data,CancellationToken ct){if(data.Length==0)return;piece=data;Ready.Release();await Wait(ct).ConfigureAwait(false);}
        internal void End(){done=true;Ready.Release();}
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default)
        {
            while(piece.Length==0){if(done)return 0;await Ready.WaitAsync(ct).ConfigureAwait(false);}
            int n=Math.Min(buffer.Length,piece.Length);
            piece[..n].CopyTo(buffer);
            piece=piece[n..];
            if(piece.Length==0)Used.Release();
            return n;
        }
        public override Task<int> ReadAsync(byte[] b,int o,int c,CancellationToken ct)=>ReadAsync(b.AsMemory(o,c),ct).AsTask();
    }
    sealed class Incoming : Handover
    {
        Memory<byte> room;
        internal async Task Fill(Memory<byte> buffer,CancellationToken ct){room=buffer;Ready.Release();await Wait(ct).ConfigureAwait(false);}
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> data,CancellationToken ct=default)
        {
            while(data.Length>0)
            {
                while(room.Length==0)await Ready.WaitAsync(ct).ConfigureAwait(false);
                int n=Math.Min(data.Length,room.Length);
                data[..n].CopyTo(room);
                data=data[n..];room=room[n..];
                if(room.Length==0)Used.Release();
            }
        }
        public override Task WriteAsync(byte[] b,int o,int c,CancellationToken ct)=>WriteAsync(b.AsMemory(o,c),ct).AsTask();
    }
    static void Shut(SftpFileStream? file){try{file?.Dispose();}catch(Exception ex)when(ex is SshException or InvalidOperationException or IOException or SocketException){}}
    static async Task Quiet(Task work){try{await work.ConfigureAwait(false);}catch(Exception){}}

    sealed class Source(SftpSide side,string path,FileRow row) : IFileSource
    {
        readonly System.Security.Cryptography.IncrementalHash hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        readonly CancellationTokenSource stop=new();
        readonly Incoming pipe=new();
        long left=row.Size;
        bool started;
        public FileRow Row=>row;
        public bool CanResume=>true;
        SftpFileStream? tail; // For a copy that continues
        public Task<string> Check(long from,int count,CancellationToken ct)=>side.Check(path,from,count,ct);
        public Task Start(long at,CancellationToken ct)=>at==0?Task.CompletedTask:side.Do(()=>{
            tail=side.client.Open(path,FileMode.Open,FileAccess.Read);
            tail.Seek(at,SeekOrigin.Begin);left=row.Size-at;
            return true;
        },ct);
        public async Task<int> Next(Memory<byte> buffer,CancellationToken ct)
        {
            int want=(int)Math.Min(buffer.Length,left);
            if(want==0)return 0;
            if(tail!=null)
            {
                await side.Do(()=>{for(int had=0;had<want;){int n=tail.Read(buffer.Span[had..want]);if(n==0)throw new FileProblem("The file became shorter while it was copied.");had+=n;}return true;},ct).ConfigureAwait(false);
                hash.AppendData(buffer.Span[..want]);
                left-=want;
                return want;
            }
            if(!started){started=true;pipe.Work=Task.Run(()=>side.client.DownloadFileAsync(path,pipe,stop.Token));}
            try{await pipe.Fill(buffer[..want],ct).ConfigureAwait(false);}
            catch(FileProblem){throw new FileProblem("The file became shorter while it was copied.");}
            catch(Exception ex)when(side.Problem(ex) is {} problem){throw problem;}
            hash.AppendData(buffer.Span[..want]);
            left-=want;
            return want;
        }
        public async Task<string> Finish(CancellationToken ct)
        {
            if(left!=0)throw new FileProblem("The file was not read to its end.");
            if(tail!=null)
            {
                var now=await side.Do(()=>side.client.GetAttributes(path),ct).ConfigureAwait(false);
                if(now.Size!=row.Size||now.LastWriteTimeUtc!=row.Modified)throw new FileProblem("The original changed while it was copied. Copy it again.");
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        public async ValueTask DisposeAsync(){Shut(tail);stop.Cancel();await Quiet(pipe.Work);hash.Dispose();stop.Dispose();}
    }
    sealed class Target(SftpSide side,string temp,string path,long size,DateTime modified,SftpFileAttributes? old,long kept,bool ticket) : IFileTarget
    {
        bool keep=ticket,spoiled;
        long have=kept;
        SftpFileStream? tail; // For a copy that continues
        public long Kept=>kept;
        public bool Keep{set=>keep=value&&ticket&&!spoiled;}
        public Task<string> Check(long from,int count,CancellationToken ct)=>side.Check(temp,from,count,ct);
        public Task Start(long at,CancellationToken ct)=>at==0?Task.CompletedTask:side.Do(()=>{
            if(at>kept)throw new FileProblem("The unfinished part is gone.");
            var rest=side.client.Open(temp,FileMode.Open,FileAccess.ReadWrite);
            try{rest.SetLength(at);rest.Seek(at,SeekOrigin.Begin);}
            catch{Shut(rest);throw;}
            tail=rest;written=have=at;
            return true;
        },ct);
        readonly System.Security.Cryptography.IncrementalHash hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        readonly CancellationTokenSource stop=new();
        readonly Outgoing pipe=new();
        long written;
        bool started,moved;
        public async Task Next(ReadOnlyMemory<byte> data,CancellationToken ct)
        {
            if(written+data.Length>size)throw new FileProblem("The file became longer while it was copied.");
            if(tail!=null)
            {
                await side.Do(()=>{tail.Write(data.Span);return true;},ct).ConfigureAwait(false);
                hash.AppendData(data.Span);
                written+=data.Length;have=written;
                return;
            }
            if(!started){started=true;pipe.Work=Task.Run(()=>side.client.UploadFileAsync(pipe,temp,true,null,stop.Token));}
            try{await pipe.Give(data,ct).ConfigureAwait(false);}
            catch(Exception ex)when(side.Problem(ex) is {} problem){throw problem;}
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
            if(tail!=null)await side.Do(()=>{tail.Flush();tail.Dispose();return true;},ct).ConfigureAwait(false);
            pipe.End();
            try{await pipe.Work.WaitAsync(ct).ConfigureAwait(false);}
            catch(Exception ex)when(side.Problem(ex) is {} problem){throw problem;}
            await side.Do(()=>{
                // SSH protects the data on its way. The size shows that all of it was stored.
                if(side.client.GetAttributes(temp).Size!=size)throw new FileProblem("The server did not store the whole file, so the copy was discarded.");
                if(old!=null)side.Match(temp,old); // Writing clears some permissions.
                if(modified.Year is >1970 and <2106)side.client.SetLastWriteTimeUtc(temp,modified);
                ct.ThrowIfCancellationRequested();
                if(old==null)
                {
                    // This kind of rename fails when the name was taken in the meantime.
                    side.client.RenameFile(temp,path);
                }
                else
                {
                    try{side.client.RenameFile(temp,path,true);}
                    catch(NotSupportedException)
                    {
                        // Servers other than OpenSSH may not replace in one step. Keep the old file until the new one is there.
                        string aside=temp+".old";
                        side.client.RenameFile(path,aside);
                        try{side.client.RenameFile(temp,path);}
                        catch{side.client.RenameFile(aside,path);throw;}
                        side.Discard(aside);
                    }
                }
                return true;
            },CancellationToken.None).ConfigureAwait(false);
            moved=true;
        }
        public async ValueTask DisposeAsync()
        {
            Shut(tail);
            stop.Cancel();
            await Quiet(pipe.Work);
            hash.Dispose();stop.Dispose();
            if(!moved&&!(keep&&have>=Unfinished.Least))await Task.Run(()=>side.Discard(temp));
        }
    }
}
