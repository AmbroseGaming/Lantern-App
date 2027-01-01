using System.Security.Cryptography;

namespace Lantern;

static class FleetChecks
{
    public static void Run()
    {
        var dir=Directory.CreateTempSubdirectory("LanternChecks-");
        var file=Path.Combine(dir.FullName,"fleet.v1.dat");
        var fixture=Path.Combine(dir.FullName,"Sample.zip");
        try
        {
            void Require(bool ok,string reason)
            {
                if(!ok) throw new InvalidOperationException(reason);
            }
            void Refuses<T>(Action attempt) where T:Exception
            {
                try { attempt(); }
                catch(T) { return; }
                throw new InvalidOperationException("Expected "+typeof(T).Name);
            }
            var time=new DateTimeOffset(2026,12,20,10,0,0,TimeSpan.Zero);
            var current=new Snapshot("STUDIO","Windows 11","Sample processor","32 GB","184 GB free",time,
                [new("7-Zip","25.01","Igor Pavlov","Machine"),new("Daybook","1.1.1","Personal","Current user"),
                new("Firefox","140.1","Mozilla","Machine"),new("Lantern","0.5.0","Personal","Current user"),
                new("Python","3.13","PSF","Machine"),new("Python","3.12","PSF","Machine")],[]);
            var second=current with {Computer="WORKSHOP", Windows="Windows 10", Apps=[
                current.Apps[0],current.Apps[1],current.Apps[2] with {Version="139.0"},current.Apps[3],
                current.Apps[5],current.Apps[4],new("VLC","3.0","VideoLAN","Machine")]};
            var third=current with {Computer="LAPTOP", Warnings=["Partial scan"],Apps=[current.Apps[0],current.Apps[3]]};
            FleetLibrary Open()=>new(dir.FullName,current.Computer);
            var library=Open();
            var stale=Open();
            Refuses<InvalidDataException>(()=>library.Save(current));
            library.Save(second);
            Require(!File.ReadAllText(file).Contains(second.Computer),"Unprotected report");
            Refuses<IOException>(()=>stale.Save(third));
            Refuses<InvalidDataException>(()=>library.Save(second with {Computer="workshop"}));
            Refuses<InvalidDataException>(()=>library.Save(second with {Captured=time.AddDays(-1)},true));
            library.Save(second with {Captured=time.AddHours(1)},true);
            library.Save(third);
            var reopened=Open();
            Require(reopened.Saved.Length==2 && reopened.Find("workshop")?.Captured==time.AddHours(1),"Reopen");
            var matrix=SoftwareRow.Build([current,..reopened.Saved]);
            Require(matrix.Length==6 && matrix.Count(r=>r.Mixed)==1 &&
                matrix.Single(r=>r.App=="Python").Versions[0]=="3.12, 3.13","Version aggregation");
            using var view=new FleetWindow(current,null,reopened) { Opacity=0,ShowInTaskbar=false };
            view.Show();
            view.TestFilters();
            Application.DoEvents();
            using var bmp=new Bitmap(view.Width,view.Height);
            view.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));
            bmp.Save("fleet.local.png");
            view.Close();
            File.WriteAllText(fixture,"abc");
            var package=Task.Run(()=>PackageRecord.Read(fixture,CancellationToken.None)).GetAwaiter().GetResult();
            Require(package.Sha256=="BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD" &&
                package.Bytes==3 && package.FileName=="Sample.zip","File digest");
            Snapshot[] computers=[current,..reopened.Saved];
            var rule=new PackageRule("Firefox","Mozilla","Machine","140.1");
            var report=DeploymentPreview.Create(package,rule,computers);
            Require(report.Targets.Length==3 && !report.ToJson().Contains(dir.Name),"Preview privacy");
            Refuses<InvalidDataException>(()=>DeploymentPreview.Create(package,rule,[]));
            Require(DeploymentPreview.Inspect(current,rule with {Publisher="Other"}).Action=="Review identity",
                "Conflicting publisher");
            Require(DeploymentPreview.Inspect(current,rule with {Application="Python",Publisher="PSF"}).Action=="Review versions",
                "Multiple versions");
            Require(DeploymentPreview.Inspect(current,rule with {Application="Missing"}).Finding=="Not recorded",
                "Missing application");
            using var plan=new PlanWindow(computers,matrix.Single(x=>x.App=="Firefox")) { Opacity=0,ShowInTaskbar=false };
            plan.Show();
            plan.TestPreview(package);
            Application.DoEvents();
            using var shot=new Bitmap(plan.Width,plan.Height);
            plan.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
            shot.Save("plan.local.png");
            plan.Close();
            reopened.Forget("workshop");
            Require(Open().Saved.Length==1,"Forget");
            var bytes=File.ReadAllBytes(file);
            bytes[^1]^=1;
            File.WriteAllBytes(file,bytes);
            Refuses<CryptographicException>(()=>Open());
            Require(File.ReadAllBytes(file).SequenceEqual(bytes),"Corrupt data overwritten");
        }
        finally
        {
            File.Delete(file);
            File.Delete(fixture);
            File.Delete(file+".lock");
            dir.Delete();
        }
    }
}
