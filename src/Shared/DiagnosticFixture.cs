namespace Lantern;

internal static class DiagnosticFixture
{
    internal static async Task Check(Stream s,CancellationToken ct)
    {
        var dir=Directory.CreateTempSubdirectory("LanternCheck");
        string PathOf(string name)=>Path.Combine(dir.FullName,name);
        static void Require(bool ok,string msg){if(!ok){Console.Error.WriteLine("Diagnostic check: "+msg);throw new InvalidDataException(msg);}}
        try
        {
#if WORKSTATION
            await new DiagnosticHost(null,_=>null,_=>false).Run(s,ct);
            File.WriteAllBytes(PathOf("sample.bin"),Parcel.Fixture());
            File.WriteAllText(PathOf("activity.log"),new string('x',67000)+"END");
            File.WriteAllText(PathOf("hidden.txt"),"hidden");
            File.SetAttributes(PathOf("hidden.txt"),FileAttributes.Hidden);
            dir.CreateSubdirectory("folder");
            using(var bmp=new Bitmap(16,16))bmp.Save(PathOf("tiny.png"),System.Drawing.Imaging.ImageFormat.Png);
            var host=new DiagnosticHost(dir.FullName,f=>{
                if(f.Name!="incoming.bin")return null;
                File.AppendAllText(PathOf("activity.log")," Updated");
                return PathOf("received.bin");
            },_=>false);
            await host.Run(s,ct);
            Require(File.ReadAllBytes(PathOf("received.bin")).SequenceEqual(Parcel.Fixture()),"Incoming content");
#else
            async Task Start()
            {
                var header=new byte[4];await s.ReadExactlyAsync(header,ct);
                Require(header.AsSpan().SequenceEqual("LDG1"u8),"Protocol");
            }
            Task<DiagResult> Ask(string action,int id=0,long stamp=0)=>DiagWire.Query(s,new(action,id,stamp),ct);
            await Start();
            Require(!(await Ask("root")).Ok,"Inventory-only session");
            await DiagWire.Write(s,new DiagRequest("end"),ct);
            await Start();
            Require((await Ask("hardware")).Hardware?.Length>=5,"Hardware");
            Require((await Ask("apps")).Inventory?.Computer==Environment.MachineName,"Apps");
            Require((await Ask("processes")).Processes?.Length>0,"Processes");
            await Task.Delay(75,ct);
            Require((await Ask("processes")).Processes?.Any(x=>x.Cpu.HasValue)==true,"Second CPU sample");
            Require(!(await Ask("close",Environment.ProcessId,-1)).Ok,"Invalid process identity");
            var list=await Ask("root");
            Require(list.Files?.Length==4,"Folder scope");
            var log=list.Files!.Single(x=>x.Name=="activity.log");
            Require((await Ask("preview",log.Id,list.Stamp)).Text?.Length==65536,"Text limit");
            Require((await Ask("tail",log.Id,list.Stamp)).Text?.EndsWith("END")==true,"Log tail");
            var image=list.Files!.Single(x=>x.Name=="tiny.png");
            Require((await Ask("preview",image.Id,list.Stamp)).Pixels?.Length==DiagWire.W*DiagWire.H*3,"Image");
            var sample=list.Files!.Single(x=>x.Name=="sample.bin");
            string file=PathOf("incoming.bin");
            Require((await DiagWire.Download(s,sample,list.Stamp,file,ct)).Ok&&
                File.ReadAllBytes(file).SequenceEqual(Parcel.Fixture())&&File.ReadAllText(file+":Zone.Identifier").Contains("ZoneId=3"),"Download");
            await using(var upload=File.OpenRead(file))
            {
                var info=await DiagWire.Describe(upload,ct);
                Require(!(await DiagWire.Upload(s,upload,info with{Name="deny.bin"},ct)).Ok,"Refusal");
                Require((await DiagWire.Upload(s,upload,info,ct)).Ok,"Upload");
            }
            Require(!(await Ask("fetch",log.Id,list.Stamp)).Ok,"Changed file");
            Require((await Ask("tail",log.Id,list.Stamp)).Text?.EndsWith(" Updated")==true,"Live tail");
            Require((await Ask("enter",list.Files!.Single(x=>x.Folder).Id,list.Stamp)).Files?.Length==0,"Subfolder");
            Require(!(await Ask("preview",log.Id,list.Stamp)).Ok,"Stale item");
            Require((await Ask("up")).Files?.Length==5,"Parent");
            Require(!(await Ask("fetch",-1,-1)).Ok,"Invalid index");
            await DiagWire.Write(s,new DiagRequest("end"),ct);
#endif
        }
        finally{dir.Delete(true);}
    }
}
