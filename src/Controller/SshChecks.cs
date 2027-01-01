using System.Text.Json;
using Renci.SshNet;

namespace Lantern;

// Real sign-ins against the throwaway server on this PC.
internal static class SshChecks
{
    // A made-up saved sign-in, written by the real code, for the key test.
    internal static void MakeUp(string folder)
    {
        if(Directory.Exists(folder))throw new IOException("Use a new folder.");
        const string password="made-up password é",phrase="made-up phrase";
        using var rsa=System.Security.Cryptography.RSA.Create(2048);
        string key=rsa.ExportRSAPrivateKeyPem()+"\n";
        using var link=new PairLink(Path.Combine(folder,"Lantern","Pairing"));
        string recovery=link.Protect(password);
        var safe=new SshSafe(Path.Combine(folder,"Lantern","ssh-signins.json"));
        safe.Set("192.0.2.1:22",SshSafe.Pack("root",new SshSecret(null,key,phrase),null));
        safe.Set("192.0.2.2:22",SshSafe.Pack("root",new SshSecret("made-up"),null));
        File.WriteAllText(Path.Combine(folder,"key.txt"),key);
        File.WriteAllLines(Path.Combine(folder,"made-up.txt"),[password,recovery,phrase]);
    }

    sealed record Setup(int Port,int OtherPort,int ClosedPort,string Password,string Phrase);
    internal static int Run(string folder,string part)
    {
        // An error in a window must fail the check, not wait in a dialog.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        using var log=new StreamWriter(Path.Combine(folder,"result.log"),false){AutoFlush=true};
        try
        {
            switch(part)
            {
                case "signin":Task.Run(()=>All(folder,log)).GetAwaiter().GetResult();Window(folder,log);break;
                case "block":Block(folder,log);break;
                case "files":Task.Run(()=>Files(folder,log)).GetAwaiter().GetResult();break;
                case "filewindow":FileWindow(folder,log);break;
                case "show":Show(folder);break;
                case "shell":Shell(folder,log);break;
                case "games":Games(folder,log);break;
                default:throw new ArgumentException(part);
            }
            log.WriteLine("DONE");return 0;
        }
        catch(Exception ex){log.WriteLine("FAIL "+ex);return 1;}
    }
    static T Client<T>(string folder,string user,Func<ConnectionInfo,T> create,bool other=false) where T:BaseClient
    {
        var setup=JsonSerializer.Deserialize<Setup>(File.ReadAllText(Path.Combine(folder,"setup.json")))!;
        var secret=user=="root"?new SshSecret(null,SshAccess.ReadKeyFile(Path.Combine(folder,"ed25519"))):new SshSecret(setup.Password);
        return Task.Run(()=>SshAccess.Open(new("Throwaway","127.0.0.1",other?setup.OtherPort:setup.Port),user,secret,File.ReadAllLines(Path.Combine(folder,"host-keys.txt"))[other?2:0],create,default)).GetAwaiter().GetResult();
    }
    static async Task Files(string folder,StreamWriter log)
    {
        void Check(bool ok,string what){if(!ok)throw new InvalidOperationException(what);log.WriteLine("PASS files: "+what);}
        async Task<string> Fails(Func<Task> work){try{await work();}catch(Exception ex)when(ex is FileProblem or FileNotFoundException){return FileText.Explain(ex);}return "";}
        using var root=Client(folder,"root",i=>new SftpClient(i));
        using var plain=Client(folder,"sample",i=>new SftpClient(i));
        IFileSide side=new SftpSide(root),other=new SftpSide(plain);
        async Task<FileRow?> Row(string path)=>(await side.Browse(side.Up(path)!,default)).Rows.FirstOrDefault(r=>r.Name==side.NameOf(path));
        async Task Put(IFileSide to,string path,byte[] data,bool overwrite=false)
        {
            await using var target=await to.Write(path,data.Length,new DateTime(2024,3,5,6,7,8,DateTimeKind.Utc),overwrite,default);
            if(data.Length>0)await target.Next(data,default);
            await target.Finish(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)),default);
        }
        async Task<byte[]> Get(IFileSide from,string path)
        {
            await using var source=await from.Read(path,default);
            var data=new MemoryStream();var piece=new byte[100_000];
            int n;while((n=await source.Next(piece,default))>0)data.Write(piece,0,n);
            await source.Finish(default);
            return data.ToArray();
        }
        async Task<bool> Clean(string at)=>!(await side.Browse(at,default)).Rows.Any(r=>r.Name.EndsWith(".partial"));

        var start=await side.Browse("",default);
        Check(start.Path=="/root"&&(await other.Browse("",default)).Path=="/home/sample","starts in the home folder");
        var srv=await side.Browse("/srv/names/../",default);
        Check(srv.Path=="/srv"&&srv.Rows.Single(r=>r.Name=="current") is {Folder:true,Link:true}&&srv.Rows.Single(r=>r.Name=="broken") is {Folder:false}&&srv.Rows.All(r=>r.Name is not ("." or "..")),"links to folders, broken links and .. in a path");
        Check(await Row("/srv/game/start.sh") is {Rights:"-rwsr-xr-x",Owner:"game game",Size:10}&&await Row("/srv/game/latest.log") is {Folder:false,Size:9},"permissions, owner names and the size behind a link");

        var big=new byte[5_000_001];new Random(3).NextBytes(big);
        await Put(side,"/root/big.bin",big);
        Check((await Get(side,"/root/big.bin")).SequenceEqual(big)&&(await Row("/root/big.bin"))!.Modified==new DateTime(2024,3,5,6,7,8,DateTimeKind.Utc),"a large file goes there and back, with its date");
        await Put(side,"/root/empty",[]);
        Check((await Get(side,"/root/empty")).Length==0&&await Row("/root/empty")!=null,"empty file");
        bool taken=false;
        try{await Put(side,"/srv/game/server.properties",[1]);}catch(FileTaken t){taken=t.Existing.Size==8;}
        Check(taken,"a used name asks first");
        await Put(side,"/srv/game/server.properties","motd=new"u8.ToArray(),true);
        await Put(side,"/srv/game/start.sh","#!/bin/bash\n"u8.ToArray(),true);
        Check(await Row("/srv/game/server.properties") is {Rights:"-rw-r-----",Owner:"game game"}&&await Row("/srv/game/start.sh") is {Rights:"-rwsr-xr-x",Owner:"game game"}&&(await Get(side,"/srv/game/server.properties")).AsSpan().SequenceEqual("motd=new"u8),"a replaced file keeps its owner and permissions");
        using(var simple=Client(folder,"sample",i=>new SftpClient(i),true))
        {
            IFileSide old=new SftpSide(simple);
            await Put(old,"/home/sample/mine",[1]);await Put(old,"/home/sample/mine",[2,3],true);
            Check((await Get(old,"/home/sample/mine")).SequenceEqual(new byte[]{2,3})&&!(await side.Browse("/home/sample",default)).Rows.Any(r=>r.Name.Contains(".partial")),"replacing on a server that cannot do it in one step");
        }
        Check((await Fails(()=>Put(side,"/srv/game/latest.log",[1],true))).Contains("link")&&(await Get(side,"/srv/game/logs/a.log")).Length==9,"a link is not overwritten");
        await Put(side,"/srv/current/new.txt",[1]);
        Check(await Row("/srv/game/new.txt")!=null,"copying into a linked folder");
        Check((await Fails(()=>Put(other,"/home/sample/theirs.txt",[1],true))).Contains("owner")&&(await Get(side,"/home/sample/theirs.txt")).Length==14&&await Clean("/home/sample"),"an owner that cannot be kept stops the copy");
        Check((await Fails(()=>Put(other,"/srv/x",[1]))).Contains("denied")&&(await Fails(()=>Get(other,"/srv/secret"))).Contains("denied")&&(await Fails(()=>other.Browse("/root",default))).Contains("denied"),"Linux permissions are explained");
        Check((await Fails(()=>Get(side,"/srv/pipe"))).Contains("pipe"),"a pipe is not read");
        await using(var broken=await side.Write("/root/bad",3,default,false,default))
        {
            await broken.Next(new byte[]{1,2,3},default);
            Check((await Fails(()=>broken.Finish(new string('0',64),default))).Contains("match"),"a wrong copy is refused");
        }
        await using(var half=await side.Write("/root/half",9_000_000,default,false,default))await half.Next(new byte[2_000_000],default);
        Check(await Row("/root/bad")==null&&await Row("/root/half")==null&&await Clean("/root"),"nothing is left of a stopped copy");

        // An interrupted copy goes on, in both directions.
        {
            var movie=new byte[40*1024*1024+9];new Random(4).NextBytes(movie);
            var stamp=new DateTime(2024,3,5,6,7,8,DateTimeKind.Utc);
            string here=Directory.CreateDirectory(Path.Combine(folder,"resume")).FullName,file=Path.Combine(here,"movie.bin"),backed=Path.Combine(here,"back.bin");
            File.WriteAllBytes(file,movie);File.SetLastWriteTimeUtc(file,stamp);
            var local=new LocalSide(network:true,recycle:true);
            var queue=new FileQueue((_,_)=>throw new InvalidOperationException("asked"),_=>{},default);
            async Task<FileJob> Run(FileJob job){queue.Add([job]);await queue.Idle;if(job.State!=JobState.Done)throw new InvalidOperationException("copy: "+job.Note);return job;}
            async Task Half(IFileSide to,string path,string ticket)
            {
                await using var target=await to.Write(path,movie.Length,stamp,false,default,ticket);
                for(int at=0;at<30;at+=2)await target.Next(movie.AsMemory(at<<20,2<<20),default);
                target.Keep=true;
            }
            var row=new FileRow("movie.bin",false,movie.Length,stamp);
            string up=Unfinished.Ticket("",file,row,"/root/movie.bin");
            await Half(side,"/root/movie.bin",up);
            Check((await side.Browse("/root",default)).Rows.Single(r=>r.Name=="."+up+".partial").Size>=8<<20,"an interrupted upload keeps its part");
            long part=(await side.Browse("/root",default)).Rows.Single(r=>r.Name=="."+up+".partial").Size;
            var job=await Run(new(local,side,file,"/root","movie.bin",false,0,true));
            Check(job.Began==part-(4<<20)&&(await Get(side,"/root/movie.bin")).SequenceEqual(movie)&&await Clean("/root"),"an upload goes on where it stopped");
            await Half(local,backed,Unfinished.Ticket("",  "/root/movie.bin",row,backed));
            job=await Run(new(side,local,"/root/movie.bin",here,"back.bin",false,0,false));
            Check(job.Began==30<<20&&File.ReadAllBytes(backed).SequenceEqual(movie)&&Directory.GetFiles(here,"*.partial").Length==0,"a download goes on where it stopped");
            await Half(side,"/root/other.bin",up);await side.Discard("/root",up,default);
            Check(await Clean("/root"),"an unfinished part can be discarded");
            // Something else under that name is not trusted.
            movie[^1]^=1;movie[(30<<20)-(4<<20)-5]^=1;
            await Half(side,"/root/movie2.bin",Unfinished.Ticket("",file,row,"/root/movie2.bin"));
            job=await Run(new(local,side,file,"/root","movie2.bin",false,0,true));
            Check(job.Began==0&&(await Get(side,"/root/movie2.bin")).SequenceEqual(File.ReadAllBytes(file)),"a part that does not fit starts again");
            await side.Delete("/root/movie.bin",default);await side.Delete("/root/movie2.bin",default);
            Directory.Delete(here,true);
            var found=new List<FileFound>();
            await using(var search=await side.Search("/srv","a.LOG",default))
                for(FoundBatch b;!(b=await search.More(default)).Done||b.Items.Length>0;await Task.Delay(20)){found.AddRange(b.Items);if(b.Done)break;}
            Check(found is [{Folder:"/srv/game/logs",Row.Name:"a.log"}],"finds a file once, without following links");
        }

        // From one Linux system to another, as in the file transfer window. The second connection stands in for the other system.
        using(var far=Client(folder,"root",i=>new SftpClient(i)))
        {
            IFileSide to=new SftpSide(far);
            var queue=new FileQueue((_,_)=>throw new InvalidOperationException("asked"),_=>{},default);
            queue.Add([new(side,to,"/root/big.bin","/srv/game","moved.bin",false,0,true),new(side,to,"/srv/names","/srv/game","names",true,0,true)]);
            await queue.Idle;
            Check(queue.Jobs.Count>2&&queue.Jobs.All(j=>j.State==JobState.Done)&&(await Get(side,"/srv/game/moved.bin")).SequenceEqual(big),"files go from one Linux system to another");
            await to.Delete("/srv/game/moved.bin",default);await to.Delete("/srv/game/names",default);
        }
        await side.Rename("/srv/game/latest.log","/srv/game/newest.log",default);
        Check(await Row("/srv/game/newest.log")!=null&&await Row("/srv/game/logs/a.log")!=null,"renaming a link leaves its file alone");
        Check((await Fails(()=>side.Rename("/srv/game/newest.log","/srv/game/start.sh",default))).Contains("in use"),"rename onto a used name");
        await side.Delete("/srv/game/newest.log",default);
        Check(await Row("/srv/game/newest.log")==null&&(await Get(side,"/srv/game/logs/a.log")).Length==9,"deleting a link leaves its file alone");
        await side.Delete("/srv/current",default);await side.Delete("/srv/broken",default);
        Check(await Row("/srv/current")==null&&await Row("/srv/broken")==null&&await Row("/srv/game/start.sh")!=null,"deleting a link to a folder leaves the folder alone");
        await side.MakeFolder("/root/new",default);await side.MakeFolder("/root/new",default);await side.MakeFolder("/root/new/deep",default);await Put(side,"/root/new/deep/f",[1]);
        await side.Delete("/root/new",default);
        Check(await Row("/root/new")==null,"deleting a folder with contents");
        Check(await Fails(()=>side.Delete("/",default))!=""&&await Fails(()=>side.Delete("/root/..",default))!=""&&await Fails(()=>side.Delete("/srv/NAMES",default))!="","the whole system and near names are not deleted");
    }
    static void FileWindow(string folder,StreamWriter log)
    {
        var client=Client(folder,"root",i=>new SftpClient(i));
        FileTransferWindow.CheckLinux(new SftpSide(client),()=>!client.IsConnected,Directory.CreateDirectory(Path.Combine(folder,"local")).FullName,Path.Combine(folder,"drop"));
        log.WriteLine("PASS window: Linux files upload, download and stop when the connection drops");
        var clock=System.Diagnostics.Stopwatch.StartNew();
        client.Dispose();
        log.WriteLine($"     letting go of a lost connection took {clock.ElapsedMilliseconds} ms");
    }
    // Draws recorded output of real programs, made for a window of 100 by 30, to compare by eye.
    static void Show(string folder)
    {
        foreach(string file in Directory.GetFiles(folder,"*.raw"))
        {
            using var c=new CancellationTokenSource();
            using var form=new ShellWindow(Path.GetFileName(file),"root",c){Opacity=0,ShowInTaskbar=false};
            form.Show();
            for(int i=0;i<2000&&form.Grid!=(100,30);i++)form.ClientSize+=new Size(Math.Sign(100-form.Grid.Columns),Math.Sign(30-form.Grid.Rows));
            var data=File.ReadAllBytes(file);
            int end=data.AsSpan().LastIndexOf("\x1b[?1049l"u8);
            form.Show(end<0?data:data[..end]);
            Application.DoEvents();
            form.Shot(file+".png");
        }
    }
    static void Shell(string folder,StreamWriter log)
    {
        void Check(bool ok,string what){if(!ok)throw new InvalidOperationException(what);log.WriteLine("PASS "+what);}
        bool Until(Func<bool> done,int seconds=20)
        {
            var clock=System.Diagnostics.Stopwatch.StartNew();
            while(!done()){if(clock.Elapsed.TotalSeconds>seconds)return false;Application.DoEvents();Thread.Sleep(5);}
            return true;
        }
        using(var client=Client(folder,"root",i=>new SshClient(i)))
        using(var c=new CancellationTokenSource())
        using(var form=new ShellWindow("Throwaway","root",c){Opacity=0,ShowInTaskbar=false})
        {
            form.Show();
            var run=form.Run(client,c.Token);
            Check(Until(()=>form.Screen().EndsWith("root@throwaway:~#")),"shell: prompt");
            form.Type("hellp\x7fo é\r");
            Check(Until(()=>form.Screen().Contains("you said hello é")),"shell: typing, correcting and an answer");
            form.Type("size\r");
            Check(Until(()=>form.Screen().Contains($"size {form.Grid.Columns}x{form.Grid.Rows}")),"shell: the server knows the window size");
            var before=form.Grid;
            form.ClientSize=new(form.ClientSize.Width+200,form.ClientSize.Height-120);
            Check(Until(()=>form.Grid!=before),"shell: the window changes its grid");
            Until(()=>false,1);
            form.Type("size\r");
            Check(Until(()=>form.Screen().Contains($"size {form.Grid.Columns}x{form.Grid.Rows}")),"shell: a new window size arrives there");
            form.Type("edit\r");
            Check(Until(()=>form.Screen().EndsWith("EDITOR")),"shell: a full-screen program");
            form.Type("q");
            Check(Until(()=>form.Screen().EndsWith("~#")&&!form.Screen().Contains("EDITOR")),"shell: the earlier screen comes back");
            var clock=System.Diagnostics.Stopwatch.StartNew();
            form.Type("many\r");
            Check(Until(()=>form.Screen().Contains("line 29999\n")),"shell: 30,000 lines");
            log.WriteLine($"     30,000 lines took {clock.ElapsedMilliseconds} ms");
            Until(()=>false,1);
            form.Shot(Path.Combine(folder,"shell-session.png"));
            form.Type("exit\r");
            Check(Until(()=>form.Screen().Contains("logout"))&&Until(()=>form.Text!=""&&form.Controls.OfType<TableLayoutPanel>().Any(t=>t.Controls[0].Text.Contains("ended"))),"shell: the end is shown");
            c.Cancel();
            Check(Until(()=>run.IsCompleted),"shell: closes");
        }
    }
    // The game server page and a console against a real Linux system with made-up servers.
    static void Games(string folder,StreamWriter log)
    {
        void Check(bool ok,string what){if(!ok)throw new InvalidOperationException(what);log.WriteLine("PASS games: "+what);}
        // This check has no main loop, and DoEvents takes the context away each time it returns. Without it, work that goes on
        // after an answer from the server would open its questions on another thread, which can lock up both.
        WindowsFormsSynchronizationContext.AutoInstall=false;
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        bool Until(Func<bool> done,int seconds=20)
        {
            var clock=System.Diagnostics.Stopwatch.StartNew();
            while(!done()){if(clock.Elapsed.TotalSeconds>seconds)return false;Application.DoEvents();Thread.Sleep(5);}
            return true;
        }
        string file=Path.Combine(folder,"game-servers.json");
        // With this file, the windows are visible and stay a moment for a picture.
        bool look=File.Exists(Path.Combine(folder,"look"));
        void Pose(){if(look)Until(()=>false,2);}
        T Shown<T>(T form) where T:Form{form.Opacity=look?1:0;form.ShowInTaskbar=false;form.Show();return form;}
        GameFound[] Offered()
        {
            // The dialog runs its own loop, so a timer answers it.
            string said="";
            using var timer=new System.Windows.Forms.Timer{Interval=look?2500:200};
            timer.Tick+=(_,_)=>{if(Application.OpenForms.OfType<GameFindDialog>().FirstOrDefault() is {} d){said=string.Join("|",d.Controls.OfType<TickList>().SelectMany(t=>t.Items.Cast<object>()));timer.Stop();((Button)d.AcceptButton!).PerformClick();}};
            timer.Start();
            Until(()=>said!="",30);
            log.WriteLine("     offered: "+said);
            return [..said.Split('|').Select(t=>new GameFound(new(t.Split("   •   ")[0]),t,true))];
        }
        // Start, stop, settings and firewall, with every question answered by its own button.
        void Work(GameWindow form,Func<string,GameReading?> Of)
        {
            const int power=6,setup=7,port=3;
            int At(string name)=>Array.FindIndex(form.TestRows,r=>r.Server.Name==name);
            var asked=new List<string>();
            string press="Yes";Action<GameSettingsWindow>? fill=null;
            // One after the other, each again until it says that it is done.
            var steps=new List<Func<GameBackupsWindow,bool>>();
            var deletes=new List<Func<GameDeleteDialog,bool>>();
            using var timer=new System.Windows.Forms.Timer{Interval=look?1500:150};
            timer.Tick+=(_,_)=>{
                if(Application.OpenForms.OfType<LanternBox>().FirstOrDefault() is {} box)
                {
                    if(box.InvokeRequired)throw new InvalidOperationException("A question is on another thread.");
                    asked.Add(string.Join("\n",box.Controls.OfType<Label>().Select(l=>l.Text)));
                    (box.Controls.OfType<Button>().FirstOrDefault(b=>b.DialogResult.ToString()==press)??box.Controls.OfType<Button>().First()).PerformClick();
                }
                else if(fill is {} now&&Application.OpenForms.OfType<GameSettingsWindow>().FirstOrDefault() is {} settings){fill=null;now(settings);}
                else if(steps.Count>0&&Application.OpenForms.OfType<GameBackupsWindow>().FirstOrDefault() is {} copies){var step=steps[0];steps.RemoveAt(0);if(!step(copies))steps.Insert(0,step);}
                else if(deletes.Count>0&&Application.OpenForms.OfType<GameDeleteDialog>().FirstOrDefault() is {} gone){var step=deletes[0];deletes.RemoveAt(0);if(!step(gone))deletes.Insert(0,step);}
            };
            var kept=new List<Func<GameAllBackupsWindow,bool>>();var news=new List<Func<GameNewDialog,bool>>();
            timer.Tick+=(_,_)=>{
                if(Application.OpenForms.OfType<LanternBox>().Any())return;
                if(kept.Count>0&&Application.OpenForms.OfType<GameAllBackupsWindow>().FirstOrDefault() is {} every){var step=kept[0];kept.RemoveAt(0);if(!step(every))kept.Insert(0,step);}
                else if(news.Count>0&&Application.OpenForms.OfType<GameNewDialog>().FirstOrDefault() is {} made){var step=news[0];news.RemoveAt(0);if(!step(made))news.Insert(0,step);}
            };
            timer.Start();
            string All()=>string.Join("\n---\n",asked)+"\n"+form.TestSaid+"\n"+form.TestWhy+"\n"+string.Join("\n",form.TestRows.Select(r=>$"{r.Server.Name}: {r.Said}, port {r.Port}, screen {r.Screen}"));
            bool Settled(Func<bool> done){if(Until(()=>!form.TestBusy&&done(),40))return true;log.WriteLine("     never settled: "+All());return false;}

            Check(Until(()=>form.TestCell(At("Alpha"),port).EndsWith("closed")&&form.TestCell(At("Beta"),port).EndsWith("open")),"ufw: one port is closed and one is open: "+form.TestCell(At("Alpha"),port));
            form.TestPick(At("Alpha"));
            Check(form.TestPortButton,"the button for the port");
            press="No";form.TestOpenPort();
            Check(Settled(()=>asked.Count==1)&&asked[0].Contains("ufw allow 42565/tcp")&&form.TestCell(At("Alpha"),port).EndsWith("closed"),"shows the rule, and No adds nothing");
            press="Yes";form.TestOpenPort();
            Check(Settled(()=>form.TestCell(At("Alpha"),port).EndsWith("open"))&&!form.TestPortButton,"Yes opens the port");

            Check(form.TestOffer(At("Alpha"),power)=="Stop"&&form.TestOffer(At("Beta"),power)==null&&form.TestOffer(At("Gamma"),power)==null&&form.TestOffer(At("lanternstray"),power)=="Stop"&&form.TestOffer(At("own"),power)==null,"what each server offers");
            asked.Clear();press="No";form.TestPush(At("Alpha"),power);
            Check(Settled(()=>asked.Count==1)&&asked[0].Contains("2 players are on it")&&Of("Alpha")!.State==GameState.On,"asks before it stops, and No leaves the server on");
            press="Yes";form.TestPush(At("Alpha"),power);
            Check(Settled(()=>Of("Alpha")?.State==GameState.Off)&&form.TestSaid.Contains("Alpha has stopped"),"stops: "+form.TestSaid.Split('\n')[^1]);
            Check(form.TestOffer(At("Alpha"),power)=="Start"&&form.TestOffer(At("Gamma"),power)=="Start","both servers on one port can start now");
            form.TestPush(At("Alpha"),power);
            Check(Settled(()=>Of("Alpha")?.State==GameState.On)&&form.TestSaid.Contains("Alpha is on"),"starts: "+form.TestSaid.Split('\n')[^1]);
            string was=Of("Alpha")!.Screen;
            form.TestRestart(At("Alpha"));
            Check(Settled(()=>Of("Alpha")?.State==GameState.On&&Of("Alpha")!.Screen!=was),"restarts in a new screen");
            // With a number in the file "restarts", as often as that, to find what happens only now and then.
            string often=Path.Combine(folder,"restarts");
            for(int i=File.Exists(often)?int.Parse(File.ReadAllText(often)):0;i>0;i--){was=Of("Alpha")!.Screen;form.TestRestart(At("Alpha"));Check(Settled(()=>Of("Alpha")?.State==GameState.On&&Of("Alpha")!.Screen!=was),"restarts again");}

            asked.Clear();string shown="";
            fill=s=>{s.TestSet("server-port","42566");shown=s.TestSaid;s.TestSet("server-port","42580");shown+="\n"+s.TestSaid;s.TestSet("motd","Hello");s.TestSave();};
            form.TestPush(At("Alpha"),setup);
            Check(Settled(()=>Of("Alpha") is {State:GameState.On,Port:42580}&&form.TestCell(At("Alpha"),port)=="42580  open"),"a new port, with its rule and a restart: "+All());
            Check(shown.Contains("used by Beta")&&shown.Contains("42580/tcp is closed")&&asked.Any(a=>a.Contains("ufw allow 42580/tcp"))&&asked.Any(a=>a.Contains("Restart Alpha now")),"warns about ports while typing, and asks for each step: "+shown);
            foreach(string a in asked)log.WriteLine("     asked: "+a.Replace("\n"," / "));
            fill=s=>{shown=s.Text;s.Close();};
            form.TestPush(At("Gamma"),setup);
            Check(Settled(()=>fill==null)&&shown.Contains("Gamma"),"closes the settings without a question when nothing changed");

            // A backup of the running server, a change in the world, and the way back.
            string level="/home/lantern-games/alpha/world/level.dat",seen="";
            string Run(string command){using var client=Client(folder,"root",i=>new SshClient(i));return client.RunCommand(command).Result.Trim();}
            form.TestPick(At("Alpha"));asked.Clear();
            steps.AddRange([w=>{seen=w.TestSaid;w.TestKeep(2);w.TestBackup();return true;},w=>{if(w.TestBusy||w.TestRows.Length==0)return false;if(look)Until(()=>false,1);seen+="\n"+w.TestSaid+"\n"+w.TestRestore(0);w.Close();return true;}]);
            form.TestBackups();
            Check(Settled(()=>steps.Count==0)&&seen.Contains("No backups yet"),"the backups of a running server: "+seen+"\n"+form.TestWhy+", steps "+steps.Count+"\n"+All());
            Check(seen.Contains("read back without errors")&&seen.EndsWith("False")&&Run("ls /root/game-backups/alpha-*").EndsWith("_1.21.1.tar.gz"),"a backup, and no restore while the server is on: "+seen);
            Check(Dashboard.GamesOf(file,"127.0.0.1").Single(g=>g.Name=="Alpha").Keep==2,"remembers how many to keep");
            Check(Run("grep -c save-on /home/lantern-games/alpha/logs/latest.log")=="1","the server saves again");
            Run("echo second > "+level);
            form.TestPush(At("Alpha"),power);
            Check(Settled(()=>Of("Alpha")?.State==GameState.Off),"stops before a restore");
            form.TestPick(At("Alpha"));asked.Clear();
            steps.AddRange([w=>w.TestRestore(0),w=>{if(w.TestBusy||!w.TestSaid.Contains("Restored"))return false;seen=w.TestSaid;w.Close();return true;}]);
            form.TestBackups();
            Check(Settled(()=>steps.Count==0)&&asked.Any(a=>a.Contains("moved aside"))&&Run("cat "+level)=="first"&&Run("cat /home/lantern-games/alpha/world.before-restore-*/level.dat")=="second","restores after a question: "+seen);

            // Deleting for good: a running server never, a wrong password not, and then only what was shown.
            asked.Clear();form.TestDelete(At("lanternstray"));
            Check(Settled(()=>form.TestSaid.Contains("lanternstray is running"))&&Run("ls /home/lantern-games/stray | wc -l")!="0","does not delete a running server");
            form.TestPush(At("lanternstray"),power);
            Check(Settled(()=>Of("lanternstray") is not {Running:true}),"sends stop again to a server that did not take the first one");
            string shownRed="",wrong="";form.IsOwner=p=>p=="the owner";
            deletes.AddRange([d=>{shownRed=d.TestSaid;d.Try("a guess");return true;},d=>{if(!d.TestReady)return false;wrong=d.TestSaid;d.Try("the owner");return true;}]);
            form.TestDelete(At("Alpha"));
            Check(Settled(()=>deletes.Count==0&&form.TestRows.All(r=>r.Server.Name!="Alpha"))&&form.TestSaid.Contains("Alpha is deleted"),"deletes after the owner password: "+All());
            Check(shownRed.Contains("/home/lantern-games/alpha")&&shownRed.Contains("/root/start-alpha.sh")&&wrong.Contains("does not match"),"shows what goes, and refuses a wrong password");
            Check(Run("ls -A /home/lantern-games")=="beta\ngamma\nstray"&&Run("ls /root/start-*.sh")=="/root/start-beta.sh\n/root/start-gamma.sh"&&Run("ls /root/game-backups/alpha-*/*.tar.gz | wc -l")=="1"&&Dashboard.GamesOf(file,"127.0.0.1").All(g=>g.Name!="Alpha"),"nothing else is gone, and the backup stays");

            // The backups of the deleted server can still be found and deleted.
            string before="",after="";asked.Clear();
            kept.AddRange([w=>{before=string.Join(", ",w.TestRows.Select(r=>$"{r.Place} {r.Count} '{r.Owner}'"));return w.TestDelete(0);},w=>{if(w.TestBusy)return false;after=w.TestSaid;w.Close();return true;}]);
            form.TestAllBackups();
            Check(Settled(()=>kept.Count==0)&&before.StartsWith("alpha-")&&before.EndsWith(" 1 ''")&&asked.Any(a=>a.Contains("gone for good"))&&after.StartsWith("Deleted")&&Run("ls -d /root/game-backups 2>/dev/null")=="","deletes the backups of a deleted server: "+before+"\n"+after);

            // A new server, from the button to a running game. Mojang's pages and the download are made up here.
            const string page="https://piston-meta.mojang.com/v1/lt.json";
            string sum=Convert.ToHexString(System.Security.Cryptography.SHA1.HashData("made up"u8)).ToLowerInvariant();
            GameWindow.Fetch=(url,_)=>Task.FromResult(url==page?$$$"""{"id":"1.21.11","downloads":{"server":{"url":"https://piston-data.mojang.com/server.jar","sha1":"{{{sum}}}","size":7}},"javaVersion":{"majorVersion":99}}""":
                $$$"""{"versions":[{"id":"1.21.11","type":"release","releaseTime":"2025-12-09T12:00:00+00:00","url":"{{{page}}}"}]}""");
            string refused="";asked.Clear();
            news.AddRange([d=>{d.Try("Family world",42566,true);return true;},d=>{if(!d.TestReady)return false;refused=d.TestSaid;d.Try("Family world",42590,true);
                // It has closed by now, or says why not.
                if(d.TestReady&&d.Result==null){refused+="\n"+d.TestSaid;d.Close();}return true;}]);
            form.TestNew();
            Check(Settled(()=>news.Count==0&&Of("Family world")?.State==GameState.Off)&&refused.Contains("Beta is set to port 42566"),"installs a new server, after refusing a port that is taken: "+refused+"\n"+All());
            Check(asked.Any(a=>a.Contains("/home/minecraft/family-world")&&a.Contains("limited account"))&&Run("stat -c %U /home/minecraft/family-world/server.jar")=="minecraft"&&Dashboard.GamesOf(file,"127.0.0.1").Any(g=>g.Name=="Family world"),"says first what it makes");
            form.TestPush(At("Family world"),power);
            Check(Settled(()=>Of("Family world") is {State:GameState.On,Port:42590}),"the new server starts");
            Pose();
            form.TestPush(At("Family world"),power);
            Check(Settled(()=>Of("Family world")?.State==GameState.Off),"and stops");

            // Updated and back again, from the menu.
            GameWindow.Fetch=(url,_)=>Task.FromResult(url.EndsWith("list.json")||url==GameInstall.List?$$$"""{"versions":[{"id":"26.9","type":"release","releaseTime":"2026-12-09T12:00:00+00:00","url":"{{{page}}}?new"},{"id":"1.21.11","type":"release","releaseTime":"2025-12-09T12:00:00+00:00","url":"{{{page}}}"}]}""":
                $$$"""{"id":"{{{(url.EndsWith("new")?"26.9":"1.21.11")}}}","downloads":{"server":{"url":"https://piston-data.mojang.com/server.jar","sha1":"{{{sum}}}","size":7}},"javaVersion":{"majorVersion":99}}""");
            Run("cd /home/minecraft/family-world && mkdir -p world logs && echo old > world/level.dat && echo '[x]: Starting minecraft server version 1.21.11' > logs/latest.log && chown -R minecraft: .");
            string offered="";asked.Clear();bool undid=false;
            var ups=new List<Func<GameUpdateDialog,bool>>{d=>{offered=d.TestVersions+" "+d.TestUndo();d.Try(0);return true;}};
            timer.Tick+=(_,_)=>{if(ups.Count>0&&!Application.OpenForms.OfType<LanternBox>().Any()&&Application.OpenForms.OfType<GameUpdateDialog>().FirstOrDefault() is {} d){var step=ups[0];ups.RemoveAt(0);if(!step(d))ups.Insert(0,step);}};
            form.TestUpdate(At("Family world"));
            Check(Settled(()=>ups.Count==0&&form.TestSaid.Contains("is updated to 26.9"))&&offered=="26.9 False"&&asked.Any(a=>a.Contains("From 1.21.11 to 26.9")&&a.Contains("Backs up the world first")&&a.Contains("as the account minecraft"))&&Run("cat /home/minecraft/family-world/.lantern-before/.lantern-about").StartsWith("1.21.11|2"),"updates a server after a backup: "+offered+"\n"+string.Join("\n",asked)+"\n"+form.TestSaid);
            Run("echo new > /home/minecraft/family-world/world/level.dat");asked.Clear();
            ups.Add(d=>{undid=d.TestUndo();return true;});
            form.TestUpdate(At("Family world"));
            Check(Settled(()=>ups.Count==0&&form.TestSaid.Contains("is back at 1.21.11"))&&undid&&asked.Any(a=>a.Contains("It brings back 1.21.11 and the world of"))&&Run("cat /home/minecraft/family-world/world/level.dat; ls -d /home/minecraft/family-world/.lantern-before 2>/dev/null")=="old","undoes the update, with the world: "+string.Join("\n",asked)+"\n"+form.TestSaid);

            // FTB's list, a search and the summary.
            GameWindow.Fetch=(url,_)=>Task.FromResult(url==GamePacks.Popular?"""{"packs":[5,6]}""":url==GamePacks.Search("sky")?"""{"packs":[7]}""":url[^2]!='/'?"{}":
                $$$"""{"id":{{{url[^1]}}},"name":"Pack {{{url[^1]}}}","synopsis":"Dig down, not up.","versions":[{"id":9,"name":"1.0","type":"release","specs":{"minimum":4096,"recommended":6144},"targets":[{"type":"game","version":"1.18.2"}]}]}""");
            asked.Clear();press="No";string packs="";
            var choose=new List<Func<GamePackDialog,bool>>{d=>{packs=d.TestPacks;d.TestSearch("sky");return true;},d=>{if(!d.TestReady)return false;packs+=" then "+d.TestPacks;d.Try("Sky world",42592,true);d.Close();return true;}};
            timer.Tick+=(_,_)=>{if(choose.Count>0&&!Application.OpenForms.OfType<LanternBox>().Any()&&Application.OpenForms.OfType<GamePackDialog>().FirstOrDefault() is {} d){var step=choose[0];choose.RemoveAt(0);if(!step(d))choose.Insert(0,step);}};
            form.TestNewPack();
            Check(Settled(()=>choose.Count==0)&&packs=="Pack 5|Pack 6 then Pack 7"&&asked.Any(a=>a.Contains("Pack 7 1.0 with FTB's own installer")&&a.Contains("/home/minecraft/sky-world"))&&Run("ls /home/minecraft")=="family-world","FTB's packs, a search, and No installs nothing: "+packs+"\n"+string.Join("\n",asked));

            asked.Clear();string heard="";
            var steam=new List<Func<GameSteamDialog,bool>>{d=>{d.Try(GameSteam.Valheim,"Viking",42600,"abc");return true;},d=>{heard=d.TestSaid;d.Try(GameSteam.Valheim,"Viking",42600,"abc12");d.Close();return true;}};
            timer.Tick+=(_,_)=>{if(steam.Count>0&&!Application.OpenForms.OfType<LanternBox>().Any()&&Application.OpenForms.OfType<GameSteamDialog>().FirstOrDefault() is {} d){var step=steam[0];steam.RemoveAt(0);if(!step(d))steam.Insert(0,step);}};
            form.TestNewSteam();
            Check(Settled(()=>steam.Count==0)&&heard.Contains("5 to 32")&&asked.Any(a=>a.Contains("Valheim from Steam, ports 42600, 42601")&&a.Contains("/home/steam/viking")),"a Steam game, and No installs nothing: "+heard+"\n"+string.Join("\n",asked));
        }
        GameReading? wanted=null;
        using(var client=Client(folder,"root",i=>new SshClient(i)))
        using(var c=new CancellationTokenSource())
        using(var form=Shown(new GameWindow("Game server","127.0.0.1",[],c,list=>Dashboard.KeepGames(file,"127.0.0.1",list),r=>wanted=r,()=>{})))
        {
            var run=form.Run(client,c.Token);
            var offered=Offered();
            Check(offered.Length==5&&offered.Any(f=>f.Why.EndsWith("own of sample")),"an empty list offers what is there");
            GameReading? Of(string name)=>form.TestRows.FirstOrDefault(r=>r.Server.Name==name);
            Check(Until(()=>Of("Alpha")?.State==GameState.On&&form.TestPlayers(Array.IndexOf(form.TestRows,Of("Alpha")!)).StartsWith("2 of 20")),"on, with its players: "+form.TestSaid);
            Check(Of("Alpha") is {Port:42565}&&Of("Beta") is {State:GameState.Starting}&&Of("Gamma") is {State:GameState.Off}&&Of("lanternstray") is {State:GameState.On},"starting, off and one without a script");
            Check(form.TestSaid.Contains("Signed in as root")&&Dashboard.GamesOf(file,"127.0.0.1").Length==5,"the account, and the saved list");
            int at=Array.IndexOf(form.TestRows,Of("Alpha")!);
            form.TestPick(at);Pose();
            form.TestPush(at);
            Check(wanted is {Screen:not ""},"the console button");
            using(var one=Client(folder,"root",i=>new SshClient(i)))
            using(var two=Client(folder,"root",i=>new SshClient(i)))
            using(var c1=new CancellationTokenSource())
            using(var c2=new CancellationTokenSource())
            using(var first=Shown(new ShellWindow("Game server","root",c1,"Alpha",Dashboard.ConsoleCommand(wanted!.Screen))))
            using(var second=Shown(new ShellWindow("Game server","root",c2,"Alpha",Dashboard.ConsoleCommand(wanted.Screen))))
            {
                var a=first.Run(one,c1.Token);
                Check(Until(()=>first.Screen().Contains("Done")),"the console shows the running server: "+first.Screen());
                var b=second.Run(two,c2.Token);
                Check(Until(()=>second.Screen().Contains("Done")),"a second one joins it");
                first.Type("say hello\r");
                Check(Until(()=>first.Screen().Contains("You typed say hello")&&second.Screen().Contains("You typed say hello")),"typing reaches the server and shows in both");
                string asked="";
                first.View.Guard=key=>{asked=key;return false;};
                first.View.Press('\x03');Until(()=>false,1);
                Check(asked=="Ctrl+C"&&!first.Screen().Contains("GOT CTRL+C"),"Ctrl+C is held back");
                first.BringToFront();Pose();
                first.Close();
                Check(Until(()=>a.IsCompleted),"the window closes without a question");
                second.Type("still here\r");
                Check(Until(()=>second.Screen().Contains("You typed still here")),"the server and the other window go on");
                second.Close();Until(()=>b.IsCompleted);
            }
            Until(()=>false,2);
            var before=Of("Alpha");
            Check(Until(()=>!ReferenceEquals(Of("Alpha"),before)&&Of("Alpha")?.State==GameState.On),"the server is still on after its console was closed");
            Work(form,Of);
            form.Close();
            Check(Until(()=>run.IsCompleted),"the page closes");
        }
        using(var client=Client(folder,"sample",i=>new SshClient(i)))
        using(var c=new CancellationTokenSource())
        using(var form=Shown(new GameWindow("Game server","127.0.0.1",Dashboard.GamesOf(file,"127.0.0.1"),c,_=>true,_=>{},()=>{})))
        {
            var run=form.Run(client,c.Token);
            Check(Until(()=>form.TestSaid.Contains("Signed in as sample, with sudo")),"a sudo account: "+form.TestSaid);
            foreach(var r in form.TestRows)log.WriteLine($"     {r.Server.Name}: {r.Said}. {r.Note}");
            Check(form.TestRows.All(r=>r.Server.Session=="own"?r.State==GameState.On:r.State is GameState.Unknown&&r.Screen==""),"it does not call the servers of root off");
            form.TestPick(0);Pose();
            form.Close();Until(()=>run.IsCompleted);
        }
        using(var client=Client(folder,"sample",i=>new SshClient(i)))
        using(var c=new CancellationTokenSource())
        using(var form=Shown(new GameWindow("Game server","127.0.0.1",[],c,_=>true,_=>{},()=>{})))
        {
            var run=form.Run(client,c.Token);
            var offered=Offered();
            Check(offered.Any(f=>f.Server.Name=="Own"&&f.Why.Contains("start-own.sh"))&&!offered.Any(f=>f.Why.Contains("start-alpha")),"its scripts come from its home folder");
            Check(Until(()=>form.TestRows.Any(r=>r.Server.Name=="Own"&&r is {State:GameState.On,Port:42570,Screen:not ""})),"its own server is on: "+form.TestSaid);
            form.TestPick(Array.FindIndex(form.TestRows,r=>r.Server.Name=="Own"));
            Check(Until(()=>form.TestSaid.Contains("only root may read ufw"))&&!form.TestPortButton,"a normal account cannot check the firewall, and is told so");
            form.Close();Until(()=>run.IsCompleted);
        }
    }
    // A server that shuts this PC out after two refused sign-ins, as a NAS may do.
    static void Block(string folder,StreamWriter log)
    {
        void Check(bool ok,string what){if(!ok)throw new InvalidOperationException(what);log.WriteLine("PASS block: "+what);}
        var setup=JsonSerializer.Deserialize<Setup>(File.ReadAllText(Path.Combine(folder,"setup.json")))!;
        void Kind(string kind)=>File.WriteAllText(Path.Combine(folder,"block"),kind);
        Kind("refused");
        var system=new SshSystem("Home NAS","127.0.0.1",setup.Port,true);
        string file=Path.Combine(folder,"all.log");
        int had=File.Exists(file)?File.ReadAllLines(file).Length:0;
        string[] New(){Thread.Sleep(150);var all=File.Exists(file)?File.ReadAllLines(file):[];var next=all[had..];had=all.Length;return next;}
        var good=SshSignInDialog.TryWindow(system,null,"sample",null,setup.Password,true);
        Check(good.Saved!=null&&good.Asked!=""&&New() is ["connection","password sample"],"a new NAS: key, sign-in and storage over one connection");
        var first=SshSignInDialog.TryWindow(system,null,"guest",null,"wrong",true);
        var made=New();log.WriteLine("     one press: "+string.Join(", ",made)+". It said: "+first.Said);
        Check(made is ["connection","password guest"],"one press is one connection and one sign-in");
        Check(first.Saved==null&&first.Said.Contains("tried once"),"says that it was refused");
        // The window that stays open remembers the trusted key. Here a second refusal shuts this PC out.
        var known=new SshSignIn("guest",false,File.ReadAllLines(Path.Combine(folder,"host-keys.txt"))[0],false,[]);
        SshSignInDialog.TryWindow(system,known,"guest",null,"wrong",false);
        Check(New() is ["connection","password guest"],"again one of each");
        var shut=SshSignInDialog.TryWindow(system,known,"guest",null,"right",false);
        made=New();log.WriteLine("     shut out: "+string.Join(", ",made)+". It said: "+shut.Said);
        Check(made is ["shut out"]&&shut.Said.Contains("blocking this PC"),"says that the server is blocking, after one call");
        var card=Dashboard.TestRest(folder,system,known with{Box=SshSafe.Pack("guest",new SshSecret("wrong"),null).Box});
        while(!card.IsCompleted){Application.DoEvents();Thread.Sleep(5);}
        card.GetAwaiter().GetResult();
        Check(New() is ["shut out"],"the card calls once, then nothing calls by itself");
        // A server that shuts out whoever hangs up at the key question, as 0.41.0 did. Even the right password failed there.
        Kind("hangup");
        for(int i=0;i<2;i++)
        {
            var kept=SshSignInDialog.TryWindow(system,null,"sample",null,setup.Password,true);
            Check(kept.Saved!=null&&New() is ["connection","password sample"],"no hanging up at the key question "+(i+1));
        }
        // OpenSSH's own penalties turn an address away in plain text. The fourth refusal in a row crosses the limit.
        Kind("penalty");
        for(int i=0;i<4;i++)SshSignInDialog.TryWindow(system,known,"guest",null,"wrong",false);
        Check(New() is ["connection","password guest","connection","password guest","connection","password guest","connection","password guest"],"penalties: four presses, four sign-ins");
        shut=SshSignInDialog.TryWindow(system,known,"sample",null,setup.Password,false);
        made=New();log.WriteLine("     penalty: "+string.Join(", ",made)+". It said: "+shut.Said);
        Check(made is ["shut out"]&&shut.Said.Contains("blocking this PC"),"penalties: says that the server is blocking");
        // A server that shuts out whoever leaves without a sign-in. The online check up to 0.43.0 did that.
        Kind("hasty");
        Check(SshCheck.Test(system,default).GetAwaiter().GetResult()==Health.Online,"hasty: the old check is answered");
        Thread.Sleep(300);
        shut=SshSignInDialog.TryWindow(system,known,"sample",null,setup.Password,false);
        made=New();log.WriteLine("     hasty: "+string.Join(", ",made)+". It said: "+shut.Said);
        Check(made is ["connection","shut out"]&&shut.Said.Contains("blocking this PC"),"hasty: the old check gets this PC shut out");
        Kind("refused");SshSignInDialog.TryWindow(system,known,"sample",null,setup.Password,false);New();
        Kind("hasty");
        var hour=Dashboard.TestHour(folder,system,known with{User="sample",Box=SshSafe.Pack("sample",new SshSecret(setup.Password),null).Box});
        while(!hour.IsCompleted){Application.DoEvents();Thread.Sleep(5);}
        hour.GetAwaiter().GetResult();
        made=New();
        Check(made.Length==12&&made.Chunk(2).All(c=>c is ["connection","password sample"]),"an hour of checks and a refresh: every call signs in, "+made.Length/2+" in all");
    }
    static void Window(string folder,StreamWriter log)
    {
        void Check(bool ok,string what){if(!ok)throw new InvalidOperationException(what);log.WriteLine("PASS "+what);}
        var setup=JsonSerializer.Deserialize<Setup>(File.ReadAllText(Path.Combine(folder,"setup.json")))!;
        var system=new SshSystem("Throwaway","127.0.0.1",setup.Port);
        string key=Path.Combine(folder,"ed25519-locked");
        int Attempts()=>File.ReadAllLines(Path.Combine(folder,"attempts.log")).Length;
        int before=Attempts();
        var no=SshSignInDialog.TryWindow(system,null,"root",key,setup.Phrase,false);
        Check(no.Saved==null&&no.Asked.Contains("SHA256:")&&Attempts()==before,"window: an untrusted server gets nothing");
        var yes=SshSignInDialog.TryWindow(system,null,"root",key,setup.Phrase,true);
        Check(yes.Saved is {ByKey:true,User:"root",HostKey:not null}&&yes.Said.Contains("Throwaway Linux 1.0"),"window: root signs in with an imported key");
        var again=SshSignInDialog.TryWindow(system,yes.Saved,"sample",null,setup.Password,false);
        Check(again.Saved is {ByKey:false}&&again.Asked=="","window: a known server is not asked about again");
        var bad=SshSignInDialog.TryWindow(system,yes.Saved,"sample",null,"wrong",false);
        Check(bad.Saved==null&&bad.Said.Contains("did not accept"),"window: a wrong password is not saved");
        var stranger=SshSignInDialog.TryWindow(system with{Nas=true},yes.Saved,"Guest",Path.Combine(folder,"stranger"),"",false);
        Check(stranger.Saved==null&&stranger.Said.Contains("SHA256:")&&stranger.Said.Contains("two minutes"),"window: a NAS that refuses a key gets its fingerprint shown");
        var other=SshSignInDialog.TryWindow(system with{Port=setup.OtherPort},yes.Saved,"sample",null,setup.Password,false);
        Check(other.Saved==null&&other.Asked.Contains("CHANGED"),"window: a changed server warns first");
        var nas=Dashboard.TestStorage(folder,system,yes.Saved!,again.Saved! with{Box=SshSafe.Pack("sample",new SshSecret("wrong"),null).Box},Attempts);
        while(!nas.IsCompleted){Application.DoEvents();Thread.Sleep(5);}
        nas.GetAwaiter().GetResult();
        Check(true,"window: a NAS card reads its storage, holds back after a refusal and stops when locked");
    }
    static async Task All(string folder,StreamWriter log)
    {
        void Check(bool ok,string what){if(!ok)throw new InvalidOperationException(what);log.WriteLine("PASS "+what);}
        var setup=JsonSerializer.Deserialize<Setup>(File.ReadAllText(Path.Combine(folder,"setup.json")))!;
        var system=new SshSystem("Throwaway","127.0.0.1",setup.Port);
        string Key(string name)=>SshAccess.ReadKeyFile(Path.Combine(folder,name));
        int Attempts()=>File.Exists(Path.Combine(folder,"attempts.log"))?File.ReadAllLines(Path.Combine(folder,"attempts.log")).Length:0;
        async Task<string> Signed(string user,SshSecret secret,string? accepted)
        {
            using var client=await SshAccess.Open(system,user,secret,accepted,i=>new SshClient(i),default);
            return await SshAccess.Describe(client,default);
        }
        async Task<string> Problem(Func<Task> run)
        {
            try{await run();return "";}
            catch(SshProblem ex){return ex.Message;}
        }

        string found="";
        try{await Signed("root",new(null,Key("ed25519")),null);}
        catch(SshHostKeyException ex)when(!ex.Changed){found=ex.Found;}
        Check(found.Contains(" SHA256:")&&Attempts()==0,"a new server key stops before anything is sent");
        Check(File.ReadAllLines(Path.Combine(folder,"host-keys.txt")).Contains(found),"the shown fingerprint matches ssh-keygen");

        foreach(var name in new[]{"ed25519","rsa","rsa-pem","ecdsa","putty.ppk"})
            Check(await Signed("root",new(null,Key(name)),found)=="Throwaway Linux 1.0","root signs in with "+name);
        using(var nas=await SshAccess.Open(system,"root",new(null,Key("ed25519")),found,i=>new SshClient(i),default))
            Check(await StorageReading.Read(nas,default) is {Volumes:[{Mount:"/volume1",Size:1024000000,Free:768000000,Trouble:"1 of 2 drives work."}],Heat:52},"the storage of a NAS is read over SSH");
        Check(await Signed("root",new(null,Key("ed25519-locked"),setup.Phrase),found)!="","root signs in with a key that has a passphrase");
        Check((await Problem(()=>Signed("root",new(null,Key("ed25519-locked")),found))).Contains("has a passphrase"),"a missing passphrase is explained");
        Check((await Problem(()=>Signed("root",new(null,Key("ed25519-locked"),"wrong"),found))).Contains("passphrase"),"a wrong passphrase is explained");
        Check(await Problem(()=>Signed("root",new(null,Key("stranger")),found)) is var no&&no.Contains("did not accept this key")&&no.Contains(SshAccess.Print(Key("stranger"),null)),"an unknown key is refused, and its fingerprint is shown");
        Check((await Problem(()=>{Key("ed25519.pub");return Task.CompletedTask;})).Contains("public half"),"a public key file is recognized");

        Check(await Signed("sample",new(setup.Password),found)!="","a user signs in with a password");
        Check(await Signed("asker",new(setup.Password),found)!="","a password asked as a question works");
        Check((await Problem(()=>Signed("sample",new("wrong"),found))).Contains("did not accept"),"a wrong password is refused");
        Check((await Problem(()=>Signed("root",new(setup.Password),found))).Contains("SSH key only"),"root with a password is refused and explained");

        foreach(var line in File.ReadAllLines(Path.Combine(folder,"host-keys.txt")).Take(2))
            Check(await Signed("root",new(null,Key("ed25519")),line)!="","the accepted kind of server key is asked for: "+line.Split(' ')[0]);
        int before=Attempts();
        bool changed=false;
        try{using var _=await SshAccess.Open(system with{Port=setup.OtherPort},"sample",new(setup.Password),found,i=>new SshClient(i),default);}
        catch(SshHostKeyException ex)when(ex.Changed){changed=true;}
        Check(changed&&Attempts()==before,"a changed server key is refused before the password is sent");
        Check((await Problem(async()=>{using var _=await SshAccess.Open(system with{Port=setup.ClosedPort},"root",new("x"),found,i=>new SshClient(i),default);})).Contains("refused the connection"),"a closed port is explained");
        using(var files=await SshAccess.Open(system,"root",new(null,Key("ed25519")),found,i=>new SftpClient(i),default))
            Check(files.IsConnected,"the same sign-in opens a file connection");

        foreach(var name in new[]{"ed25519","rsa","ecdsa"})
        {
            string print=SshAccess.Print(Key(name),null);
            foreach(var end in new[]{".pk8",".pk8-locked"})
            {
                string? phrase=end==".pk8"?null:setup.Phrase;
                Check(SshAccess.Print(Key(name+end),phrase)==print&&await Signed("root",new(null,Key(name+end),phrase),found)!="",$"signs in with {name}{end}, and it is the same key");
            }
        }
        Check((await Problem(async()=>{await Signed("root",new(null,Key("ed25519.pk8-locked"),"wrong"),found);})).Contains("passphrase"),"a wrong passphrase of such a key is explained");

        string saved=Path.Combine(folder,"saved.json");
        var safe=new SshSafe(saved);
        var secret=new SshSecret(null,Key("ed25519-locked"),setup.Phrase);
        safe.Set("a",SshSafe.Pack("root",secret,found));
        safe.Set("b",SshSafe.Pack("sample",new(setup.Password),found));
        string text=File.ReadAllText(saved);
        var raw=JsonSerializer.Deserialize<Dictionary<string,SshSignIn>>(text)!;
        Check(!text.Contains(setup.Password)&&!text.Contains(setup.Phrase)&&!text.Contains("PRIVATE KEY")&&
            raw.Values.All(r=>r.Box.AsSpan().IndexOf("PRIVATE KEY"u8)<0&&r.Box.AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(setup.Password))<0),"the saved file holds no readable secret");
        safe=new(saved);
        Check(SshSafe.Unpack(safe.Find("A")!)==secret&&await Signed("root",SshSafe.Unpack(safe.Find("a")!),safe.Find("a")!.HostKey)!="","a saved key signs in after a restart");
        safe.Move("a","c");
        Check(safe.Find("a")==null&&safe.Find("c") is {HostKey:null,User:"root"},"a new address needs its server key accepted again");
        safe.Remove("b");
        Check(new SshSafe(saved).Find("b")==null,"a forgotten sign-in is gone from the file");

        var (_,ownerKey,_)=OwnerLock.Create("throwaway owner");
        OwnerLock.Adopt(ownerKey);
        var owned=SshSafe.Pack("sample",new(setup.Password),found);
        Check(owned.Owned&&SshSafe.Unpack(owned).Password==setup.Password,"an owner password also seals the sign-in");
        OwnerLock.Lock();
        bool locked=false;
        try{SshSafe.Unpack(owned);}catch(OwnerLockedException){locked=true;}
        Check(locked,"a locked Lantern cannot open the sign-in");
        File.WriteAllText(saved,"{broken");
        Check(new SshSafe(saved).Find("c")==null&&Directory.GetFiles(folder,"saved.json.unreadable-*").Length==1,"a damaged file is kept aside");
    }
}
