using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Lantern;

// Set only by the installed service. Covers every drive and needs nobody at this PC.
internal sealed record Unattended(bool FilesOnly,Func<string[]> History,Action<string,string> Record,Removals Removals,ServiceDesk Services,ProgramStart Starts);

internal sealed class DiagnosticHost(string? root,Func<Parcel,string?> destination,Func<DiagProcess,bool> confirm,Unattended? full=null)
{
    [DllImport("kernel32.dll")] static extern bool IsProcessCritical(nint process,out bool critical);
    string Here()
    {
        if(folders.Count==0)throw new InvalidDataException("Open a drive first.");
        return folders.Aggregate(Path.Combine);
    }
    static bool BadName(string name)=>string.IsNullOrWhiteSpace(name)||name.Length>180||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||name.EndsWith('.')||name!=name.Trim();
    DiagResult ListAll(DiagRequest q)
    {
        var before=folders.ToArray();
        if(q.Action=="enter")
        {
            var item=Lookup(q);
            if(!item.Folder||folders.Count>=128)throw new InvalidDataException("Cannot open that folder.");
            folders.Add(item.Name);
        }
        else if(q.Action=="up"&&folders.Count>0)folders.RemoveAt(folders.Count-1);
        else if(q.Action=="root")folders.Clear();
        try
        {
            var rows=new List<SharedItem>();
            bool partial=false;
            if(folders.Count==0)
                foreach(var d in DriveInfo.GetDrives())
                {
                    long size=0;
                    try{if(!d.IsReady)continue;size=d.TotalSize;}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){continue;}
                    rows.Add(new(rows.Count,d.Name,true,size,DateTime.UtcNow));
                }
            else foreach(var f in new DirectoryInfo(Here()).EnumerateFileSystemInfos())
            {
                if(rows.Count>=20000){partial=true;break;}
                try{rows.Add(new(rows.Count,f.Name,(f.Attributes&FileAttributes.Directory)!=0,f is FileInfo file?file.Length:0,f.LastWriteTimeUtc));}
                catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){partial=true;}
            }
            entries=rows;revision++;
            return new(partial?"Partial folder listing (20,000 item limit or inaccessible entries).":folders.Count==0?$"{rows.Count} drives":$"{rows.Count:N0} items",
                Files:rows.OrderByDescending(x=>x.Folder).ThenBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ToArray(),
                Folder:folders.Count==0?"All drives":Here(),Stamp:revision);
        }
        catch{folders.Clear();folders.AddRange(before);throw;}
    }
    DiagResult NewFolder(DiagRequest q)
    {
        if(q.Name is not {} name||BadName(name))return new("Unsupported folder name.",false);
        string path=Path.Combine(Here(),name);
        if(File.Exists(path)||Directory.Exists(path))return new("That name is already in use.",false);
        Directory.CreateDirectory(path);
        full!.Record("created folder",path);
        return ListAll(new("list"));
    }
    DiagResult Kill(DiagRequest q)
    {
        if(!closable.TryGetValue(q.Id,out var item)||item.Started!=q.Stamp)return new("Refresh processes first.",false);
        using var p=Process.GetProcessById(item.Pid);
        if(p.HasExited||p.StartTime.ToUniversalTime().Ticks!=item.Started||p.ProcessName!=item.Name)return new("The process changed. Refresh first.",false);
        if(!IsProcessCritical(p.Handle,out bool critical)||critical)return new("Windows needs that process.",false);
        full!.Record("ended process",$"{item.Name} ({item.Pid})");
        p.Kill();
        closable.Remove(q.Id);
        return new($"{item.Name} ended." );
    }
    readonly List<string> folders=[];
    List<SharedItem> entries=[];
    long revision;
    readonly Dictionary<int,DiagProcess> closable=[];
    static readonly FileAttributes Skip=FileAttributes.ReparsePoint|FileAttributes.System|FileAttributes.Hidden;
    static bool Visible(FileSystemInfo f)=>(f.Attributes&Skip)==0;

    internal static string ValidateRoot(string path)
    {
        string full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if(full.Contains('~')&&!full.StartsWith(@"\\"))
        {
            var expanded=new StringBuilder(32768);
            if(GetLongPathName(full,expanded,32768) is >0 and <32768)full=expanded.ToString();
        }
        var dir=new DirectoryInfo(full);
        if(full.StartsWith(@"\\")||dir.Parent==null||
            new DriveInfo(dir.Root.FullName).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new InvalidDataException("Choose a folder on a local drive.");
        for(var at=dir;at.Parent!=null;at=at.Parent)
            if(!at.Exists||(at.Attributes&FileAttributes.ReparsePoint)!=0||(at==dir&&!Visible(at)))throw new InvalidDataException("Choose a visible folder without links.");
        return full;
    }
    string Current()
    {
        if(root==null)throw new InvalidDataException("No folder shared.");
        return ValidateRoot(folders.Aggregate(root,Path.Combine));
    }
    SharedItem Lookup(DiagRequest q)
    {
        if(q.Stamp!=revision||q.Id<0||q.Id>=entries.Count)throw new InvalidDataException("Refresh the folder first.");
        return entries[q.Id];
    }
    DiagResult List(DiagRequest q)
    {
        if(root==null)return new("Workstation did not share a folder.",false);
        if(q.Action=="enter")
        {
            var item=Lookup(q);
            if(!item.Folder||folders.Count>=64)throw new InvalidDataException("Cannot open that folder.");
            folders.Add(item.Name);
        }
        else if(q.Action=="up"&&folders.Count>0)folders.RemoveAt(folders.Count-1);
        else if(q.Action=="root")folders.Clear();
        entries.Clear();revision++;
        try
        {
            var dir=new DirectoryInfo(Current());
            var rows=new List<SharedItem>();
            bool partial=false;
            foreach(var f in dir.EnumerateFileSystemInfos())
            {
                if(rows.Count>=5000){partial=true;break;}
                try
                {
                    if(!Visible(f)||f.Name.EndsWith('.')||f.Name.EndsWith(' '))continue;
                    rows.Add(new(rows.Count,f.Name,f is DirectoryInfo,f is FileInfo file?file.Length:0,f.LastWriteTimeUtc));
                }
                catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){partial=true;}
            }
            entries=rows;
            return new(partial?"Partial folder listing (5,000 item limit or inaccessible entries).":$"{rows.Count:N0} items",
                Files:rows.OrderByDescending(x=>x.Folder).ThenBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ToArray(),
                Folder:Path.Combine(new DirectoryInfo(root).Name,Path.GetRelativePath(root,dir.FullName)).TrimEnd('.','\\'),Stamp:revision);
        }
        catch{folders.Clear();throw;}
    }

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern uint GetLongPathName(string path,StringBuilder buffer,uint capacity);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern uint GetFinalPathNameByHandle(SafeFileHandle file,StringBuilder buffer,uint capacity,uint flags);
    [StructLayout(LayoutKind.Sequential)]
    struct FileDetails
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created,Accessed,Written;
        public uint Volume,High,Low,Links,IndexHigh,IndexLow;
    }
    [DllImport("kernel32.dll")] static extern bool GetFileInformationByHandle(SafeFileHandle file,out FileDetails details);
    FileStream Open(DiagRequest q)
    {
        var item=Lookup(q);
        if(full!=null)
        {
            var file=new FileInfo(Path.Combine(Here(),item.Name));
            if(item.Folder||!file.Exists)throw new InvalidDataException("File unavailable.");
            var opened=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,q.Action=="fetch"?FileShare.Read:FileShare.ReadWrite|FileShare.Delete,65536,true);
            if(q.Action!="fetch"||opened.Length==item.Size&&file.LastWriteTimeUtc==item.Modified)return opened;
            opened.Dispose();
            throw new InvalidDataException("File changed. Refresh first.");
        }
        var info=new FileInfo(Path.Combine(Current(),item.Name));
        if(item.Folder||!info.Exists||!Visible(info))throw new InvalidDataException("File unavailable.");
        var stream=new FileStream(info.FullName,FileMode.Open,FileAccess.Read,q.Action=="fetch"?FileShare.Read:FileShare.ReadWrite,65536,true);
        try
        {
            var final=new StringBuilder(32768);
            var handle=stream.SafeFileHandle;
            if(GetFinalPathNameByHandle(handle,final,32768,0) is 0 or >=32768||
               !string.Equals(final.ToString(),@"\\?\"+info.FullName,StringComparison.OrdinalIgnoreCase)||
               !GetFileInformationByHandle(handle,out var details)||details.Links!=1||
               ((FileAttributes)details.Attributes&Skip)!=0)
                throw new InvalidDataException("Linked or protected file.");
            if(q.Action=="fetch"&&(stream.Length!=item.Size||info.LastWriteTimeUtc!=item.Modified))
                throw new InvalidDataException("File changed. Refresh first.");
            return stream;
        }
        catch{stream.Dispose();throw;}
    }
    DiagResult Preview(DiagRequest q)
    {
        using var file=Open(q);
        string ext=Path.GetExtension(file.Name).ToLowerInvariant();
        if(q.Action=="tail"&&ext is not (".log" or ".txt" or ".json" or ".jsonl" or ".csv" or ".out" or ".trace"))
            return new("Follow supports .log, .txt, .json, .jsonl, .csv, .out and .trace files.",false);
        if(ext is ".jpg" or ".jpeg" or ".png" or ".bmp")
        {
            if(file.Length>12*1024*1024)return new("Image exceeds 12 MiB.",false);
            using var original=Image.FromStream(file,false,false);
            if((long)original.Width*original.Height>24000000)return new("Image exceeds 24 megapixels.",false);
            const int w=DiagWire.W,h=DiagWire.H;
            using var thumb=new Bitmap(w,h,PixelFormat.Format24bppRgb);
            double scale=Math.Min((double)w/original.Width,(double)h/original.Height);
            int width=Math.Max(1,(int)(original.Width*scale)),height=Math.Max(1,(int)(original.Height*scale));
            using(var g=Graphics.FromImage(thumb)){
                g.Clear(Color.FromArgb(20,21,31));
                g.DrawImage(original,(w-width)/2,(h-height)/2,width,height);
            }
            var bits=thumb.LockBits(new(0,0,w,h),ImageLockMode.ReadOnly,thumb.PixelFormat);
            byte[] pixels=new byte[w*h*3];
            try{Marshal.Copy(bits.Scan0,pixels,0,pixels.Length);}finally{thumb.UnlockBits(bits);}
            return new($"{original.Width} × {original.Height}  •  {file.Length:N0} bytes",Pixels:pixels);
        }
        const int limit=65536;
        long size=file.Length;
        if(q.Action=="tail")file.Position=Math.Max(0,size-limit);
        var bytes=new byte[(int)Math.Min(size,limit)];
        file.ReadExactly(bytes);
        using var reader=new StreamReader(new MemoryStream(bytes),Encoding.UTF8,true);
        string text=reader.ReadToEnd();
        if(text.Contains('\0'))return new("Binary file. Text preview unavailable.",false);
        return new(size>limit?(q.Action=="tail"?"Last 64 KiB":"First 64 KiB"):$"{size:N0} bytes",Text:text);
    }

    Dictionary<(int,long),long> previousCpu=[];
    long lastSample;
    DiagResult Processes()
    {
        closable.Clear();
        long now=Stopwatch.GetTimestamp();
        var samples=new Dictionary<(int,long),long>();
        var rows=new List<DiagProcess>();
        using var self=Process.GetCurrentProcess();
        foreach(var process in Process.GetProcesses())
        using(process)
        {
            try
            {
                int session=process.SessionId;
                long start=0;
                bool allow=false;
                double? cpu=null;
                try{
                    start=process.StartTime.ToUniversalTime().Ticks;
                    allow=full!=null?session!=0&&process.Id!=self.Id:session==self.SessionId&&process.Id!=self.Id&&process.MainWindowHandle!=0;
                    if(process.Id!=0)
                    {
                        var key=(process.Id,start);
                        long ticks=process.TotalProcessorTime.Ticks;
                        samples[key]=ticks;
                        if(Stopwatch.GetElapsedTime(lastSample,now).Ticks>0&&previousCpu.TryGetValue(key,out long old))
                            cpu=Math.Clamp((ticks-old)*100d/Stopwatch.GetElapsedTime(lastSample,now).Ticks/Environment.ProcessorCount,0,100);
                    }
                }catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception){}
                var row=new DiagProcess(process.ProcessName,process.Id,start,process.WorkingSet64,session,allow,cpu);
                rows.Add(row);
                if(allow)closable[row.Pid]=row;
            }
            catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException){}
        }
        previousCpu=samples;lastSample=now;
        return new($"{rows.Count} visible processes  •  CPU needs two samples. Some processes restrict access.",Processes:rows.OrderByDescending(x=>x.Memory).ToArray());
    }
    async Task<DiagResult> Close(Stream stream,DiagRequest q,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(!closable.TryGetValue(q.Id,out var item)||item.Started!=q.Stamp)return new("Refresh processes first.",false);
        using var p=Process.GetProcessById(item.Pid);
        bool Matches()=>!p.HasExited&&p.StartTime.ToUniversalTime().Ticks==item.Started&&
            p.SessionId==item.Session&&p.ProcessName==item.Name&&p.MainWindowHandle!=0;
        if(!Matches()||!confirm(item))return new("Close request declined or app changed.",false);
        ct.ThrowIfCancellationRequested();
        // The Controller must still be present after the workstation confirmation.
        using var check=CancellationTokenSource.CreateLinkedTokenSource(ct);
        check.CancelAfter(5000);
        await DiagWire.Write(stream,new DiagResult("confirm-close",Stamp:q.Stamp),check.Token);
        var ack=await DiagWire.Read<DiagRequest>(stream,check.Token);
        if(ack!=new DiagRequest("confirm-close",q.Id,q.Stamp))return new("Confirmation expired.",false);
        ct.ThrowIfCancellationRequested();
        p.Refresh();
        if(!Matches()||!p.CloseMainWindow())return new("Application could not accept a close request.",false);
        closable.Remove(q.Id);
        return new("Close requested. The app may prompt to save changes. Refresh to verify.");
    }
    static DiagResult Hardware()
    {
        var pc=new Microsoft.VisualBasic.Devices.ComputerInfo();
        var values=new List<Metric>{
            new("Computer",Environment.MachineName),new("Operating system",pc.OSFullName+"  •  "+Environment.OSVersion.Version),
            new("CPU",Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0","ProcessorNameString",null)?.ToString()?.Trim()??"Unknown"),
            new("Logical processors",Environment.ProcessorCount.ToString()),
            new("RAM",$"{pc.AvailablePhysicalMemory/1073741824d:N1} GiB available of {pc.TotalPhysicalMemory/1073741824d:N1} GiB"),
            new("Uptime",TimeSpan.FromMilliseconds(Environment.TickCount64).ToString(@"d\d\ hh\h\ mm\m"))};
        try
        {
            using var devices=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if(devices!=null)
            foreach(string key in devices.GetSubKeyNames().Where(x=>int.TryParse(x,out _)))
            {
                using var adapter=devices.OpenSubKey(key);
                if(adapter?.GetValue("DriverDesc") is string model)
                    values.Add(new("Display driver",model+"  •  "+adapter.GetValue("DriverVersion")));
            }
        }
        catch(Exception ex)when(ex is UnauthorizedAccessException or IOException or System.Security.SecurityException){}
        foreach(var d in DriveInfo.GetDrives())
        {
            try{
                string label=$"{d.Name}  •  {d.DriveType}";
                values.Add(new(label,d.DriveType is DriveType.Fixed or DriveType.Removable&&d.IsReady?
                    $"{d.DriveFormat}  •  {d.AvailableFreeSpace/1073741824d:N1} GiB free of {d.TotalSize/1073741824d:N1} GiB":"Capacity not queried"));
            }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){values.Add(new(d.Name,"Unavailable"));}
        }
        return new("Live hardware",Hardware:values.ToArray());
    }
    DiagResult Sample(DiagRequest q)=>q.Action switch{
        "ping"=>new("ready"),
        "hardware"=>Hardware(),
        "apps" when full!=null=>full.Removals.List(),
        "uninstall" or "uninstall-ask" when full!=null=>full.Removals.Begin(q,full.Record),
        "services" when full!=null=>full.Services.List(),
        "service-start" or "service-stop" or "service-restart" when full!=null=>full.Services.Do(q),
        "starts" when full!=null=>full.Starts.List(),
        "start-program" when full!=null=>full.Starts.Start(q),
        "removal" when full!=null=>new(Removal:full.Removals.Current),
        "apps"=>new("Installed desktop programs",Inventory:Snapshot.Read()),
        "processes"=>Processes(),
        "root" or "list" or "enter" or "up"=>full!=null?ListAll(q):List(q),
        "folder" when full!=null=>NewFolder(q),
        "end-process" when full!=null=>Kill(q),
        "history" when full!=null=>new("Sessions on this PC, newest first",History:full.History()),
        "preview" or "tail"=>Preview(q),
        _=>new("Unknown operation.",false)
    };

    internal async Task Run(Stream stream,CancellationToken ct)
    {
        await using var desk=full==null?null:new FileDesk(full.Record);
        await stream.WriteAsync("LDG1"u8.ToArray(),ct);
        while(true)
        {
            using var idle=CancellationTokenSource.CreateLinkedTokenSource(ct);
            idle.CancelAfter(TimeSpan.FromMinutes(1));
            var q=await DiagWire.Read<DiagRequest>(stream,idle.Token);
            if(q.Action=="end")return;
            // The file transfer window. Every drive, for the installed service only.
            if(q is {Action:"disk",Disk:{} ask}&&desk!=null){await desk.Answer(stream,ask,ct);continue;}
            if(full is {FilesOnly:true}&&q.Action is not ("ping" or "list" or "root" or "enter" or "up" or "preview" or "tail" or "fetch" or "offer" or "folder" or "history"))
            {
                await DiagWire.Write(stream,new DiagResult("File access only.",false),ct);
                continue;
            }
            DiagResult result;
            bool streaming=false;
            try
            {
                if(q.Action=="offer"&&q.File is Parcel offer)
                {
                    offer.Validate(full!=null);
                    string? path=full!=null?Path.Combine(Here(),offer.Name):destination(offer);
                    if(path==null||File.Exists(path)||Directory.Exists(path))result=new(full!=null?"That name is already in use in this folder.":"File declined or destination exists.",false);
                    else
                    {
                        streaming=true;
                        await DiagWire.Write(stream,new DiagResult("Accepted"),ct);
                        await Parcel.Save(stream,offer,path,ct,large:full!=null);
                        result=new($"Verified and saved {offer.Name} on Workstation.");
                        full?.Record("received",path);
                    }
                }
                else if(q.Action=="fetch")
                {
                    await using var source=Open(q);
                    var info=await DiagWire.Describe(source,ct,full!=null);
                    streaming=true;
                    await DiagWire.Write(stream,new DiagResult(File:info),ct);
                    await DiagWire.Copy(source,stream,info.Length,ct);
                    full?.Record("sent",source.Name);
                    continue;
                }
                else if(q.Action=="close")result=await Close(stream,q,ct);
                else result=await Task.Run(()=>Sample(q),ct);
            }
            catch(Exception ex)when(!streaming&&ex is not OperationCanceledException)
            {
                result=new(ex is InvalidDataException?ex.Message:"Item unavailable or access denied. Refresh and try again.",false);
            }
            await DiagWire.Write(stream,result,ct);
        }
    }
}
