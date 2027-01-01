using System.Buffers.Binary;
using System.IO.Compression;

namespace Lantern;

// Number is the one that Windows shows in its Settings. Key counts from 0 for F1, which makes Sunshine show it.
internal sealed record DesktopScreen(string Name,int X,int Y,int W,int H,bool Primary,int Number=0,int Key=-1);
internal sealed record DesktopScreens(DesktopScreen[] Screens,int Current);

// Screen and input messages inside an authenticated session. Tiles are raw pixels with
// Deflate compression, so no network data ever reaches an image parser.
internal static class DesktopWire
{
    internal const byte Screens=1,Frame=2,Note=3,Staged=4,Ack=10,Input=11,Select=12,Refresh=13,Stage=14;
    internal const byte Move=1,Button=2,Wheel=3,Key=4,ReleaseAll=5;
    internal const int InputSize=13,MaxFrame=64*1024*1024,MaxCommand=256,Tile=64,MaxSide=16384;

    internal static async Task Write(Stream stream,byte type,ReadOnlyMemory<byte> body,CancellationToken ct)
    {
        var packet=new byte[5+body.Length];
        packet[0]=type;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1),body.Length);
        body.CopyTo(packet.AsMemory(5));
        await stream.WriteAsync(packet,ct);
        await stream.FlushAsync(ct);
    }
    internal static async Task<(byte Type,byte[] Body)> Read(Stream stream,int limit,CancellationToken ct)
    {
        var header=new byte[5];
        await stream.ReadExactlyAsync(header,ct);
        int size=BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1));
        if(size<0||size>limit)throw new InvalidDataException("Invalid desktop message.");
        var body=new byte[size];
        await stream.ReadExactlyAsync(body,ct);
        return (header[0],body);
    }
    internal static byte[] Command(byte kind,int a=0,int b=0,int c=0)
    {
        var body=new byte[InputSize];
        body[0]=kind;
        BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(1),a);
        BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(5),b);
        BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(9),c);
        return body;
    }
    // Encodes one rectangle of a 32-bit image as 24-bit pixels.
    internal static byte[] Pack(ReadOnlySpan<byte> image,int stride,int x,int y,int w,int h,bool rough)
    {
        var raw=new byte[w*h*3];
        byte mask=(byte)(rough?0xF0:0xFF);
        int o=0;
        for(int row=0;row<h;row++)
        {
            var line=image.Slice((y+row)*stride+x*4,w*4);
            for(int i=0;i<line.Length;i+=4)
            {
                raw[o]=(byte)(line[i]&mask);raw[o+1]=(byte)(line[i+1]&mask);raw[o+2]=(byte)(line[i+2]&mask);
                o+=3;
            }
        }
        using var ms=new MemoryStream(raw.Length/4+64);
        ms.Write(new byte[12]);
        using(var z=new DeflateStream(ms,CompressionLevel.Fastest,true))z.Write(raw);
        var packet=ms.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(packet,(ushort)x);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2),(ushort)y);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(4),(ushort)w);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(6),(ushort)h);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(8),packet.Length-12);
        return packet;
    }
    internal static byte[] Join(int width,int height,int sequence,List<byte[]> tiles)
    {
        var body=new byte[12+tiles.Sum(t=>t.Length)];
        BinaryPrimitives.WriteUInt16BigEndian(body,(ushort)width);
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(2),(ushort)height);
        BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(4),sequence);
        BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(8),tiles.Count);
        int at=12;
        foreach(var t in tiles){t.CopyTo(body,at);at+=t.Length;}
        return body;
    }
    internal static (int W,int H,int Sequence,int Count) Header(ReadOnlySpan<byte> body)
    {
        if(body.Length<12)throw new InvalidDataException("Invalid frame.");
        int w=BinaryPrimitives.ReadUInt16BigEndian(body),h=BinaryPrimitives.ReadUInt16BigEndian(body[2..]);
        int count=BinaryPrimitives.ReadInt32BigEndian(body[8..]);
        if(w is <1 or >MaxSide||h is <1 or >MaxSide||count<0||count>body.Length/12)throw new InvalidDataException("Invalid frame.");
        return (w,h,BinaryPrimitives.ReadInt32BigEndian(body[4..]),count);
    }
    // Every rectangle is checked against the image before any pixel is written.
    internal static void Apply(byte[] body,byte[] image,int width,int height)
    {
        var (w,h,_,count)=Header(body);
        if(w!=width||h!=height||image.Length!=w*h*4)throw new InvalidDataException("Invalid frame size.");
        var parts=new List<(int X,int Y,int W,int H,int At,int Size)>();
        int at=12;
        for(int i=0;i<count;i++)
        {
            if(body.Length-at<12)throw new InvalidDataException("Invalid tile.");
            var head=body.AsSpan(at,12);
            int x=BinaryPrimitives.ReadUInt16BigEndian(head),y=BinaryPrimitives.ReadUInt16BigEndian(head[2..]);
            int tw=BinaryPrimitives.ReadUInt16BigEndian(head[4..]),th=BinaryPrimitives.ReadUInt16BigEndian(head[6..]);
            int size=BinaryPrimitives.ReadInt32BigEndian(head[8..]);
            at+=12;
            if(tw<1||th is <1 or >Tile||x+tw>w||y+th>h||size<1||size>body.Length-at)throw new InvalidDataException("Invalid tile.");
            parts.Add((x,y,tw,th,at,size));
            at+=size;
        }
        if(at!=body.Length)throw new InvalidDataException("Invalid frame length.");
        Parallel.ForEach(parts,new ParallelOptions{MaxDegreeOfParallelism=4},p=>{
            var raw=new byte[p.W*p.H*3];
            using var z=new DeflateStream(new MemoryStream(body,p.At,p.Size),CompressionMode.Decompress);
            z.ReadExactly(raw);
            if(z.ReadByte()!=-1)throw new InvalidDataException("Invalid tile data.");
            int o=0;
            for(int row=0;row<p.H;row++)
                for(int i=((p.Y+row)*w+p.X)*4,end=i+p.W*4;i<end;i+=4,o+=3)
                {
                    image[i]=raw[o];image[i+1]=raw[o+1];image[i+2]=raw[o+2];image[i+3]=255;
                }
        });
    }
}
