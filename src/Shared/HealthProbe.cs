using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Lantern;

// What a PC says about itself. Reading it changes nothing, needs no driver and no administrator.
internal sealed record DriveSpace(string Name,long Size,long Free);
// Failing is null when the drive does not say. Limit is the temperature that the drive itself calls too hot.
internal sealed record DiskState(string Id,string Model,bool? Failing,string Note="",int? Temperature=null,int? Limit=null,int? Worn=null);
// Heat is what Windows reports for the processor or the case. Many PCs report nothing there.
internal sealed record HealthFacts(DateTimeOffset At,DriveSpace[] Drives,DiskState[] Disks,int? Heat=null)
{
    const int Most=64;
    static string Clean(string? text,int most)=>new(((text??"").Where(c=>!char.IsControl(c)).Take(most)).ToArray());
    static int? Degrees(int? t)=>t is >0 and <150?t:null;
    // For facts from another PC. They are only shown and compared, but they must not be able to flood this one.
    internal HealthFacts? Checked()
    {
        if(Drives==null||Disks==null||Drives.Length>Most||Disks.Length>Most||Drives.Any(d=>d==null)||Disks.Any(d=>d==null))return null;
        return new(DateTimeOffset.Now,
            [..Drives.Where(d=>d.Size>0&&d.Free>=0&&d.Free<=d.Size).Select(d=>d with{Name=Clean(d.Name,8)}).DistinctBy(d=>d.Name)],
            [..Disks.Select(d=>new DiskState(Clean(d.Id,16),Clean(d.Model,60),d.Failing,Clean(d.Note,120),Degrees(d.Temperature),Degrees(d.Limit),d.Worn is >=0 and <=255?d.Worn:null)).DistinctBy(d=>d.Id)],
            Degrees(Heat));
    }
}

internal static class HealthProbe
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern SafeFileHandle CreateFileW(string name,uint access,uint share,nint security,uint how,uint flags,nint template);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool DeviceIoControl(SafeFileHandle device,uint code,byte[]? ask,int asked,byte[] answer,int size,out int got,nint overlapped);
    const uint Query=0x2D1400,Predict=0x2D1100;

    internal static HealthFacts Read()=>new(DateTimeOffset.Now,Drives(),Disks(),Heat());

    static DriveSpace[] Drives()
    {
        var found=new List<DriveSpace>();
        foreach(var d in DriveInfo.GetDrives())
            // Small partitions belong to Windows or the maker of the PC, and are meant to be full.
            try{if(d is {DriveType:DriveType.Fixed,IsReady:true,TotalSize:>=8L<<30})found.Add(new(d.Name.TrimEnd('\\'),d.TotalSize,d.TotalFreeSpace));}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
        return [..found];
    }
    static byte[]? Ask(SafeFileHandle device,int property,int size,byte[]? more=null)
    {
        var ask=new byte[8+Math.Max(4,more?.Length??0)];
        BitConverter.TryWriteBytes(ask,property);
        more?.CopyTo(ask,8);
        // This kind is answered into the space of the question.
        if(more!=null)Array.Resize(ref ask,size);
        var answer=new byte[size];
        return DeviceIoControl(device,Query,ask,ask.Length,answer,size,out int got,0)&&got>=8?answer:null;
    }
    static DiskState[] Disks()
    {
        var found=new List<DiskState>();
        for(int i=0;i<32;i++)
        {
            // No right to read or write is asked for, only to ask about the drive.
            using var disk=CreateFileW(@"\\.\PhysicalDrive"+i,0,3,0,3,0,0);
            if(disk.IsInvalid)continue;
            string model="";
            bool nvme=false;
            if(Ask(disk,0,1024) is {} about)
            {
                string Text(int at){int from=BitConverter.ToInt32(about,at);if(from<=0||from>=about.Length)return "";int end=Array.IndexOf(about,(byte)0,from);return Encoding.ASCII.GetString(about,from,(end<0?about.Length:end)-from).Trim();}
                model=(Text(12)+" "+Text(16)).Trim();
                nvme=about[28]==17;
            }
            if(model=="")model="Drive "+i;
            // Drives that Windows only makes up have no health of their own.
            if(model.Contains("Virtual",StringComparison.OrdinalIgnoreCase))continue;
            bool? failing=null;string note="";int? worn=null;
            if(nvme)
            {
                // The health page of an NVMe drive.
                var page=new byte[40];
                int[] which=[3,2,2,0,40,512];
                for(int n=0;n<which.Length;n++)BitConverter.TryWriteBytes(page.AsSpan(4*n),which[n]);
                if(Ask(disk,50,560,page) is {} health)(failing,note,worn)=Judge(health.AsSpan(48,512));
            }
            else
            {
                var answer=new byte[516];
                // The drive's own prediction that it will fail (SMART).
                if(DeviceIoControl(disk,Predict,null,0,answer,answer.Length,out _,0)){failing=BitConverter.ToUInt32(answer)!=0;if(failing==true)note="The drive expects to fail soon";}
            }
            var (now,limit)=Ask(disk,52,512) is {} heat?Temperature(heat):(null,null);
            found.Add(new(i.ToString(),model,failing,note,now,limit,worn));
        }
        return [..found];
    }
    internal static (bool? Failing,string Note,int? Worn) Judge(ReadOnlySpan<byte> page)
    {
        // An empty page is no answer. A working drive has a temperature.
        if(BitConverter.ToUInt16(page[1..])==0)return (null,"",null);
        int warning=page[0];
        // Bit 1 is about the temperature, which is judged on its own.
        string note=(warning&8)!=0?"The drive only allows reading now":(warning&1)!=0?"The drive's spare memory is nearly used up":(warning&4)!=0?"The drive reports that it is no longer reliable":(warning&16)!=0?"The drive's power backup has failed":"";
        return (note!="",note,page[5]);
    }
    internal static (int? Now,int? Limit) Temperature(ReadOnlySpan<byte> answer)
    {
        static int? Real(short t)=>t is >0 and <150?t:null;
        int count=BitConverter.ToUInt16(answer[12..]);
        if(count==0)return (null,null);
        // The first sensor is the drive as a whole.
        return (Real(BitConverter.ToInt16(answer[26..])),Real(BitConverter.ToInt16(answer[10..])));
    }

    [StructLayout(LayoutKind.Explicit,Size=16)] struct Value{[FieldOffset(0)]public uint Status;[FieldOffset(8)]public double Number;}
    [StructLayout(LayoutKind.Sequential)] struct Item{public nint Name;public Value Value;}
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)] static extern uint PdhOpenQueryW(string? source,nint user,out nint query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(nint query,string path,nint user,out nint counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)] static extern uint PdhGetFormattedCounterArrayW(nint counter,uint format,ref int size,out int count,nint items);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(nint query);
    // The thermal zones of Windows, in kelvin. Where the maker of the PC left them out there are none.
    static int? Heat()
    {
        if(PdhOpenQueryW(null,0,out nint query)!=0)return null;
        nint space=0;
        try
        {
            if(PdhAddEnglishCounterW(query,@"\Thermal Zone Information(*)\Temperature",0,out nint counter)!=0||PdhCollectQueryData(query)!=0)return null;
            int size=0;
            PdhGetFormattedCounterArrayW(counter,0x200,ref size,out _,0);
            if(size is <=0 or >1<<20)return null;
            space=Marshal.AllocHGlobal(size);
            if(PdhGetFormattedCounterArrayW(counter,0x200,ref size,out int count,space)!=0)return null;
            double most=0;
            for(int i=0;i<count;i++)
            {
                // Each entry is a pointer to the name and then the value.
                var item=Marshal.PtrToStructure<Item>(space+i*Marshal.SizeOf<Item>());
                if(item.Value.Status is 0 or 1)most=Math.Max(most,item.Value.Number-273.15);
            }
            return most is >0 and <150?(int)Math.Round(most):null;
        }
        catch(DllNotFoundException){return null;}
        finally{PdhCloseQuery(query);if(space!=0)Marshal.FreeHGlobal(space);}
    }

    internal static void Check()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Health of a PC: "+what);}
        var page=new byte[512];
        Require(Judge(page).Failing==null,"an empty page says nothing");
        BitConverter.TryWriteBytes(page.AsSpan(1),(ushort)330);page[5]=14;
        Require(Judge(page) is {Failing:false,Worn:14},"a good drive");
        page[0]=2;Require(Judge(page).Failing==false,"too hot is not failing");
        page[0]=4;Require(Judge(page) is {Failing:true,Note.Length:>0},"a drive that is not reliable");
        var heat=new byte[64];
        Require(Temperature(heat)==(null,null),"no sensor");
        BitConverter.TryWriteBytes(heat.AsSpan(12),(ushort)1);BitConverter.TryWriteBytes(heat.AsSpan(10),(short)55);BitConverter.TryWriteBytes(heat.AsSpan(26),(short)47);
        Require(Temperature(heat)==(47,55),"a sensor");
        BitConverter.TryWriteBytes(heat.AsSpan(10),short.MinValue);
        Require(Temperature(heat)==(47,null),"no limit of its own");
        var here=Read();
        Require(here.Drives.Any(d=>d.Free>0)&&here.Checked()!=null,"this PC");
        var odd=new HealthFacts(DateTimeOffset.MinValue,[new("C:",100,200),new("D:\u0007"+new string('x',99),100,50)],[new("0",new string('m',999),true,Temperature:9000)]).Checked()!;
        Require(odd is {Drives:[{Name.Length:8}],Disks:[{Model.Length:60,Temperature:null,Failing:true}]}&&odd.At>DateTimeOffset.Now.AddMinutes(-1),"nonsense from another PC is cut down");
        Require(new HealthFacts(default,null!,[]).Checked()==null&&new HealthFacts(default,new DriveSpace[65],[]).Checked()==null,"or refused");
    }
}
