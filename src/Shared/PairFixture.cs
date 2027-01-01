namespace Lantern;

internal static class PairFixture
{
    // Fresh temporary profiles never access normal pairing data.
    public static async Task<int> Run(string name,string step)
    {
        if(!Guid.TryParseExact(name,"N",out _)||!Console.IsInputRedirected||!Console.IsOutputRedirected)return 2;
        string path=Path.Combine(Path.GetTempPath(),"LanternPairTest-"+name);
        if(!Directory.Exists(path))return 3;
        // Never by accident on the ports of a Lantern that is open.
        if(Environment.GetEnvironmentVariable("LANTERN_TEST_PORTS") is {Length:>0} ports)
        {
            if(!int.TryParse(ports,out int by)||by is <=0 or >2000)return 5;
            PairLink.MovePorts(by);
        }
        // The renewal test runs one pairing on dates that are years apart.
        if(int.TryParse(Environment.GetEnvironmentVariable("LANTERN_TEST_DAYS"),out int days)&&days is >=-2000 and <=2000)Lasting.MoveDate(days);
        using var link=new PairLink(path);
        var local=LocalAddress.Available().First();
        using var time=new CancellationTokenSource(TimeSpan.FromSeconds(step=="unattended"?115:step is "two" or "screens"?55:step is "monitor" or "silence"?45:18));
        Console.WriteLine(link.Code(local));
        Console.Out.Flush();
        var code=await Console.In.ReadLineAsync(time.Token);
        if(code==null)return 4;
        if(step=="lan-check")
        {
            // Diagnostic stops before approving or saving any identity.
            try
            {
                await link.Discover(false,(peer,number,_,ct)=>{
                    Console.WriteLine($"CHECK {peer.Address} {number}");
                    Console.Out.Flush();
                    return Task.FromCanceled(new CancellationToken(true));
                },time.Token,()=>{Console.WriteLine("READY");Console.Out.Flush();});
                return 6;
            }
            catch(OperationCanceledException) when(!time.IsCancellationRequested&&link.Peers.Length==0){return 0;}
        }
        if(step is "numbers" or "decline" or "first" or "second" or "leave" or "expire")
        {
            // Which PC confirms first, and who leaves, differs for each step. The script gives the answers.
            try
            {
                await link.Discover(true,async (peer,number,other,ct)=>{
                    Console.WriteLine(number);
                    Console.Out.Flush();
                    if(step is "second" or "leave"){await other.WaitAsync(ct);Console.WriteLine("OTHER");Console.Out.Flush();}
                    string? answer=await Task.Run(Console.In.ReadLine,CancellationToken.None).WaitAsync(ct);
                    if(answer!="match")throw new OperationCanceledException();
                },time.Token,()=>{Console.WriteLine("READY");Console.Out.Flush();},step=="expire"?TimeSpan.FromSeconds(2):null);
#if WORKSTATION
                if(link.UpdateKey!=ReleaseKey.Public)return 10;
#endif
                return step is "numbers" or "first" or "second"&&link.Peers.Length==1?0:6;
            }
            catch(InvalidDataException ex)when(step is "first" or "expire" or "decline"&&link.Peers.Length==0)
            {
                // The other PC left, or nobody confirmed in time.
                return ex.Message.StartsWith("The other PC")||step=="expire"&&ex.Message.StartsWith("The digits expired")?0:11;
            }
            catch(OperationCanceledException) when(step is "decline" or "leave"&&!time.IsCancellationRequested&&link.Peers.Length==0){return 0;}
        }
        // How many days ago this side renewed.
        if(step=="renewed"){Console.WriteLine(link.Peers.Single().Renewed is {} at?Math.Round((Lasting.Now-at).TotalDays):"never");return 0;}
        bool fresh=step=="new";
        if(step=="absent")return link.Peers.Length==0?0:8;
        if(step=="retained")return link.Peers.Length==1?0:9;
        // Test: one Controller with two PCs at the same time.
        if(step=="two"){await UnattendedFixture.Two(link,path,time.Token);return 0;}
        // Test: the picture and the mouse go through the monitors of this PC.
        if(step=="screens"){await UnattendedFixture.Screens(link,path,time.Token);return 0;}
#if !WORKSTATION
        // Test: an update behind a session with another PC.
        if(step=="busy"){link.Dispose();await Dashboard.TestBusy(path,()=>{Console.WriteLine("READY");Console.Out.Flush();});return 0;}
#endif
        if(step=="add")
        {
            await link.Verify(local,link.Parse(code,local),true,time.Token,()=>{Console.WriteLine("READY");Console.Out.Flush();});
            return link.Peers.Length==2?0:6;
        }
        var peer=fresh?link.Parse(code,local):link.Peers.Single();
        if(step=="unattended")
        {
            await UnattendedFixture.Check(link,path,peer,time.Token);
            return 0;
        }
        if(step=="diagnostics")
        {
            if(!System.Net.IPAddress.IsLoopback(local.Address)||peer.Address!="127.0.0.1")return 5;
            await link.Trial(local,peer,time.Token,DiagnosticFixture.Check,()=>{Console.WriteLine("READY");Console.Out.Flush();});
            return 0;
        }
        if(step is "monitor" or "silence")
        {
            using var stop=new CancellationTokenSource();
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(stop.Token,time.Token);
            var elapsed=new System.Diagnostics.Stopwatch();
            bool interrupted=false;
            bool complete=false;
            try
            {
                await link.Watch(local,peer,report=>{
                    if(report.State==LinkState.Waiting){Console.WriteLine("READY");Console.Out.Flush();}
                    if(step=="silence")
                    {
                        if(report.State==LinkState.Online && !elapsed.IsRunning)
                        {
                            elapsed.Start();
#if WORKSTATION
                            // Keep the TLS socket open without sending another check.
                            Thread.Sleep(TimeSpan.FromSeconds(35));
                            complete=true;
                            stop.Cancel();
#endif
                        }
#if !WORKSTATION
                        if(report.State==LinkState.Interrupted && elapsed.IsRunning)
                        {
                            complete=elapsed.Elapsed.TotalSeconds is >=29 and <34.5 && report.Pulses==1;
                            stop.Cancel();
                        }
#endif
                        return;
                    }
                    if(report.State==LinkState.Interrupted)interrupted=true;
                    if(report.State!=LinkState.Online)return;
#if !WORKSTATION
                    // Drop the first verified socket to test reconnect without changing a real interface.
                    if(report.Pulses==2)throw new IOException("Test interruption.");
#endif
                    if(report.Connections==2&&report.Pulses>=4&&interrupted&&report.LastSeen!=null)
                    {
                        complete=true;
                        stop.Cancel();
                    }
                },linked.Token);
            }
            catch(OperationCanceledException) when(stop.IsCancellationRequested&&complete){return 0;}
            return 7;
        }
        if(step=="forget")
        {
            link.Forget(peer);
            try{await link.Verify(local,peer,false,time.Token);return 5;}
            catch(InvalidDataException){return 0;}
        }
        await link.Verify(local,peer,fresh,time.Token,()=>{Console.WriteLine("READY");Console.Out.Flush();});
        return link.Peers.Single().Pin==peer.Pin?0:6;
    }
}



