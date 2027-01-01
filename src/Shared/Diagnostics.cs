using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace Lantern;

internal record DiagProcess(string Name,int Pid,long Started,long Memory,int Session,bool CanClose,double? Cpu);
internal record Metric(string Name,string Value);
internal record SharedItem(int Id,string Name,bool Folder,long Size,DateTime Modified);
internal record DiagRequest(string Action,int Id=0,long Stamp=0,Parcel? File=null,string? Name=null,FileAsk? Disk=null,Entry? Program=null,string[]? Also=null,string? Extra=null);
// A service of Windows. Also are the running ones that stop with it. Risk says that stopping it can cut Lantern off.
internal record ServiceName(string Name,string Title);
internal record ServiceRow(string Name,string Title,string State,string Startup,bool CanStop,ServiceName[]? Also=null,string Risk="")
{
    internal const string Running="Running",Disabled="Disabled",Lantern="lantern",Network="network";
}
internal record StartItem(string Name,string Path);
// How an uninstall on the other PC is going. Waiting means that someone has to click there.
internal record Removing(string Program,string Note,bool Done=false,bool Ok=true,bool Waiting=false);
internal record DiagResult(string Message="",bool Ok=true,Snapshot? Inventory=null,Metric[]? Hardware=null,
    DiagProcess[]? Processes=null,SharedItem[]? Files=null,string? Folder=null,long Stamp=0,
    string? Text=null,byte[]? Pixels=null,Parcel? File=null,string[]? History=null,FileReply? Disk=null,Removing? Removal=null,ServiceRow[]? Services=null,StartItem[]? Starts=null);

internal static class DiagWire
{
    internal const int W=640,H=360;
    internal static async Task Write<T>(Stream stream,T body,CancellationToken ct)
    {
        byte[] payload=JsonSerializer.SerializeToUtf8Bytes(body);
        if(payload.Length>8*1024*1024)throw new InvalidDataException();
        byte[] size=new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(size,payload.Length);
        await stream.WriteAsync(size,ct);
        await stream.WriteAsync(payload,ct);
    }
    internal static async Task<T> Read<T>(Stream stream,CancellationToken ct)
    {
        byte[] header=new byte[4];
        await stream.ReadExactlyAsync(header,ct);
        int size=BinaryPrimitives.ReadInt32BigEndian(header);
        if(size<1||size>(typeof(T)==typeof(DiagRequest)?128*1024:typeof(T)==typeof(SessionAsk)||typeof(T)==typeof(SessionReply)||typeof(T)==typeof(UpdateAsk)||typeof(T)==typeof(UpdateReply)||typeof(T)==typeof(StreamGo)?4096:typeof(T)==typeof(StreamState)?128*1024:8*1024*1024))throw new InvalidDataException();
        byte[] payload=new byte[size];
        await stream.ReadExactlyAsync(payload,ct);
        return JsonSerializer.Deserialize<T>(payload)??throw new InvalidDataException();
    }
    internal static async Task<Parcel> Describe(FileStream source,CancellationToken ct,bool large=false)
    {
        if(!large&&source.Length>Parcel.Limit)throw new InvalidDataException("Maximum size is 256 MiB.");
        var info=new Parcel(Path.GetFileName(source.Name),source.Length,
            Convert.ToHexString(await SHA256.HashDataAsync(source,ct)));
        info.Validate(large);
        source.Position=0;
        return info;
    }
    internal static async Task Copy(Stream source,Stream target,long size,CancellationToken ct,Action<long>? progress=null)
    {
        var bytes=new byte[65536];
        for(long done=0;done<size;)
        {
            int count=await source.ReadAsync(bytes.AsMemory(0,(int)Math.Min(bytes.Length,size-done)),ct);
            if(count==0)throw new EndOfStreamException();
            await target.WriteAsync(bytes.AsMemory(0,count),ct);
            done+=count;
            progress?.Invoke(done);
        }
    }
    internal static async Task<DiagResult> Query(Stream stream,DiagRequest request,CancellationToken ct)
    {
        await Write(stream,request,ct);
        return await Read<DiagResult>(stream,ct);
    }
    internal static async Task<DiagResult> Upload(Stream stream,FileStream source,Parcel info,CancellationToken ct,Action<long>? progress=null)
    {
        var response=await Query(stream,new("offer",File:info),ct);
        if(!response.Ok)return response;
        await Copy(source,stream,info.Length,ct,progress);
        return await Read<DiagResult>(stream,ct);
    }
    internal static async Task<DiagResult> Download(Stream stream,SharedItem item,long stamp,string path,CancellationToken ct,Action<long>? progress=null,bool large=false)
    {
        var result=await Query(stream,new("fetch",item.Id,stamp),ct);
        if(!result.Ok)return result;
        var info=result.File??throw new InvalidDataException();
        info.Validate(large);
        if(info.Name!=item.Name||info.Length!=item.Size)throw new InvalidDataException("File changed. Refresh first.");
        await Parcel.Save(stream,info,path,ct,progress,large:large);
        return new($"Verified and saved {info.Name}  •  {info.Length:N0} bytes");
    }
}
