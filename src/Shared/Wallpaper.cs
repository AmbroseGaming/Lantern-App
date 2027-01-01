using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace Lantern;

// The desktop background of whoever runs this, made small enough to travel with chat.
// The Lantern icon reads it, never the service, so no picture is opened with service rights.
internal static class Wallpaper
{
    internal const int Width=480,Height=270;
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool SystemParametersInfoW(uint action,uint size,StringBuilder text,uint flags);
    static string Chosen()
    {
        var path=new StringBuilder(1024);
        return SystemParametersInfoW(0x73,(uint)path.Capacity,path,0)?path.ToString():"";
    }
    // Windows keeps its own copy here, also when the original is gone or on a drive that is away.
    static string Copy=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),@"Microsoft\Windows\Themes\TranscodedWallpaper");
    // Changes whenever the background does.
    internal static string Stamp()
    {
        static string Of(string file)
        {
            try{var f=new FileInfo(file);return f.Exists?f.Length+" "+f.LastWriteTimeUtc.Ticks:"";}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return "";}
        }
        string path=Chosen();
        return $"{path}|{(path==""?"":Of(path))}|{Of(Copy)}|{SystemColors.Desktop.ToArgb()}";
    }
    internal static byte[]? Read()
    {
        string path=Chosen();
        if(path!="")foreach(string file in new[]{path,Copy})
            if(Load(file) is {} image)using(image)return Shrink(image);
        // No picture, or none that can be read. The plain color is still the background.
        using var plain=new Bitmap(16,9);
        using(var g=Graphics.FromImage(plain))g.Clear(SystemColors.Desktop);
        return Shrink(plain);
    }
    // Returns null for a file that is not a picture.
    internal static Bitmap? Load(string file)
    {
        try
        {
            var info=new FileInfo(file);
            return !info.Exists||info.Length>200*1024*1024?null:Open(File.ReadAllBytes(file),200_000_000);
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return null;}
    }
    // The size is known before anything is decoded, so a made-up one cannot use up the memory.
    internal static Bitmap? Open(byte[] bytes,long pixels)
    {
        try
        {
            using var stream=new MemoryStream(bytes);
            using var raw=Image.FromStream(stream,false,false);
            if((long)raw.Width*raw.Height>pixels)return null;
            // Phones store a photo sideways and say how to turn it.
            if(raw.PropertyIdList.Contains(0x112)&&raw.GetPropertyItem(0x112)?.Value is [var turn,..])
                raw.RotateFlip(turn switch{3=>RotateFlipType.Rotate180FlipNone,6=>RotateFlipType.Rotate90FlipNone,8=>RotateFlipType.Rotate270FlipNone,_=>RotateFlipType.RotateNoneFlipNone});
            return new Bitmap(raw);
        }
        catch(Exception ex)when(ex is ArgumentException or ExternalException or OutOfMemoryException or OverflowException){return null;}
    }
    // Fills the box and cuts off what does not fit, as Windows does.
    internal static void Fill(Graphics g,Image image,Rectangle box)
    {
        float scale=Math.Max((float)box.Width/image.Width,(float)box.Height/image.Height);
        float w=box.Width/scale,h=box.Height/scale;
        g.InterpolationMode=InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode=PixelOffsetMode.HighQuality;
        using var edges=new ImageAttributes();
        edges.SetWrapMode(WrapMode.TileFlipXY);
        g.DrawImage(image,box,(image.Width-w)/2,(image.Height-h)/2,w,h,GraphicsUnit.Pixel,edges);
    }
    internal static byte[] Shrink(Image image)
    {
        using var small=new Bitmap(Width,Height,PixelFormat.Format24bppRgb);
        using(var g=Graphics.FromImage(small)){g.Clear(Color.Black);Fill(g,image,new(0,0,Width,Height));}
        var jpeg=ImageCodecInfo.GetImageEncoders().Single(c=>c.FormatID==ImageFormat.Jpeg.Guid);
        for(long quality=88;;quality-=12)
        {
            using var made=new MemoryStream();
            using var how=new EncoderParameters(1);
            how.Param[0]=new(System.Drawing.Imaging.Encoder.Quality,quality);
            small.Save(made,jpeg,how);
            if(made.Length<=ChatWire.MaxPicture||quality<=16)return made.ToArray();
        }
    }
    internal static void Check()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Wallpaper: "+what);}
        var random=new Random(5);
        using var noise=new Bitmap(900,300);
        for(int x=0;x<900;x++)for(int y=0;y<300;y++)noise.SetPixel(x,y,Color.FromArgb(random.Next(256),random.Next(256),random.Next(256)));
        var bytes=Shrink(noise);
        Require(ChatWire.IsPicture(bytes),"the busiest picture still fits, "+bytes.Length);
        using(var back=Open(bytes,1_000_000))Require(back is {Width:Width,Height:Height},"reads it back");
        Require(Open(bytes,1000)==null,"refuses a huge picture before it is decoded");
        Require(Open([0xFF,0xD8,0xFF,1,2,3],1_000_000)==null&&!ChatWire.IsPicture("not a picture"u8.ToArray())&&!ChatWire.IsPicture(new byte[ChatWire.MaxPicture+1]),"refuses other data");
        Require(Read() is {} mine&&ChatWire.IsPicture(mine)&&Stamp()==Stamp(),"reads this PC's background");
    }
}
