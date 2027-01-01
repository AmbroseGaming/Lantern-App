using System.Security.Cryptography;
namespace Lantern;

internal record Parcel(string Name,long Length,string Digest)
{
    public const long Limit=256L*1024*1024;
    // Installed PCs have no size cap. The one-time and shared-folder paths keep theirs.
    public void Validate(bool large=false)
    {
        if(string.IsNullOrWhiteSpace(Name)||Name.Length>180||Name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
            Name.EndsWith('.')||Name!=Name.Trim()||Name.Any(c=>char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)||
            Length<0||!large&&Length>Limit||Digest is not {Length:64}||!Digest.All(Uri.IsHexDigit))
            throw new InvalidDataException("Unsupported file name, size or digest.");
    }
    public static async Task Confirm(Stream stream,byte expected,CancellationToken ct)
    {
        var reply=new byte[1];
        await stream.ReadExactlyAsync(reply,ct);
        if(reply[0]!=expected)throw new InvalidDataException("Transfer declined or interrupted.");
    }
    public static byte[] Fixture()=>Enumerable.Range(0,180027).Select(i=>(byte)(i%251)).ToArray();
    internal static async Task Save(Stream source,Parcel offer,string path,CancellationToken ct,Action<long>? progress=null,Action? beforeMove=null,bool large=false)
    {
        if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||path.AsSpan(2).Contains(':')||
            new DriveInfo(Path.GetPathRoot(path)!).DriveType is var type&&type!=DriveType.Fixed&&!(large&&type==DriveType.Removable)||File.Exists(path)||Directory.Exists(path))
            throw new InvalidDataException("Choose an unused name on a local fixed disk.");
        string temp=Path.Combine(Path.GetDirectoryName(path)!,Guid.NewGuid()+".partial");
        bool created=false;
        try
        {
            await using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
            {
                created=true;
                using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer=new byte[65536];
                for(long left=offer.Length;left>0;)
                {
                    int read=await source.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,left)),ct);
                    if(read==0)throw new EndOfStreamException();
                    digest.AppendData(buffer,0,read);
                    await file.WriteAsync(buffer.AsMemory(0,read),ct);
                    left-=read;
                    progress?.Invoke(offer.Length-left);
                }
                if(Convert.ToHexString(digest.GetHashAndReset())!=offer.Digest)throw new InvalidDataException("Integrity check failed.");
            }
            // FAT and exFAT drives cannot hold the download marker.
            if(!large||new DriveInfo(Path.GetPathRoot(path)!).DriveFormat is "NTFS" or "ReFS")
                await File.WriteAllTextAsync(temp+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n",ct);
            ct.ThrowIfCancellationRequested();
            beforeMove?.Invoke();
            File.Move(temp,path,false);
            created=false;
        }
        finally{if(created)File.Delete(temp);}
    }
    public static async Task Check()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var item=new Parcel("test.txt",3,Convert.ToHexString(SHA256.HashData("abc"u8)));
            string target=Path.Combine(dir.FullName,item.Name);
            async Task Reject(byte[] bytes,CancellationToken token)
            {
                try {await Save(new MemoryStream(bytes),item,target,token);throw new InvalidOperationException("Expected rejection");}
                catch(Exception ex) when(ex is InvalidDataException or EndOfStreamException or OperationCanceledException){}
            }
            await Reject("xyz"u8.ToArray(),default);
            await Reject([1],default);
            await Reject([1,2,3],new CancellationToken(true));
            if(dir.GetFiles().Length!=0)throw new InvalidOperationException("Partial file");
            await File.WriteAllTextAsync(target,"existing");
            await Reject("abc"u8.ToArray(),default);
            if(File.ReadAllText(target)!="existing")throw new InvalidOperationException("Overwrite");
            try{(item with{Name=@"..\file"}).Validate();throw new InvalidOperationException("Invalid path accepted");}
            catch(InvalidDataException){}
        }
        finally{dir.Delete(true);}
    }
}
