namespace Lantern;

// Connects a second system for the file transfer window, next to the one it was opened for.
// Files between the two go through this Controller. Neither system learns about the other.
sealed partial class Dashboard
{
    // Everything except this PC and the system that is already on the right.
    FilePartner[] FilePartners(KnownPeer? peer,SshSystem? system,PairLink? link)=>[
        ..machines.Where(m=>m.Peer!=null&&m.Peer.Pin!=peer?.Pin).Select(m=>new FilePartner(m.Name,false,(c,serve)=>JoinPc(m.Peer!,link,c,serve),KeyOf(m))),
        ..linux.Where(s=>s!=system).Select(s=>new FilePartner(s.Name,true,(c,serve)=>JoinLinux(s,c,serve),KeyOf(s)))];

    // With a PC already open, its link is shared, because the pairing profile can be open only once.
    async Task JoinPc(KnownPeer peer,PairLink? shared,CancellationTokenSource c,Func<IFileSide,Func<bool>,string,CancellationToken,Task> serve)
    {
        bool own=shared==null;
        if(HeldBack(peer) is {} why)throw new InvalidDataException(why);
        if(own)
        {
            if(testing!=null)throw new InvalidDataException("Finish the current connection to another PC first.");
            if(!await ConnectionAllowed(this))throw new InvalidDataException("Lantern needs the owner password and LAN access for this.");
            if(testing!=null||IsDisposed||HeldBack(peer)!=null||c.IsCancellationRequested)throw new OperationCanceledException();
            testing=c;testingPin=peer.Pin;connecting="Connecting…";InvalidatePeer(peer);
        }
        Loan? loan=null;
        joined.Add(peer.Pin);
        var entry=ActivityLog.Begin(ActivityLog.Session,peer.Title(),SessionName(Sessions.Files));
        var d=new Dialed();
        string? problem=null;
        try
        {
            if(own)loan=await BorrowSoon(c.Token);
            var with=shared??loan!.Link;
            if(own)IntroduceChat(with);
            await Call(d,with,peer,Sessions.Files,c.Token,async(stream,token)=>{
                if(own){connecting="File transfer";InvalidatePeer(peer);}
                await serve(await RemoteSide.Greet(stream,peer.Title(),c,token),()=>with.PeerClosed(peer.Pin),"all drives",token);
            });
        }
        catch(Exception ex)when(ex is InvalidDataException or OwnerLockedException){problem=ex.Message;}
        catch(Exception)when(!d.Reached&&!c.IsCancellationRequested){problem=NoAnswer(peer.Title(),d.Heard);}
        catch(Exception)when(d.Reached){} // The window says that the connection ended.
        finally
        {
            entry.Done(problem?.Split('\n')[0]??(d.Reached?"Ended":"Canceled before it connected"),problem!=null);
            joined.Remove(peer.Pin);
            loan?.Dispose();
            if(own){testing=null;testingPin=null;connecting="";}
            if(!IsDisposed)InvalidatePeer(peer);
        }
        if(problem!=null)throw new InvalidDataException(problem);
    }
    async Task JoinLinux(SshSystem system,CancellationTokenSource c,Func<IFileSide,Func<bool>,string,CancellationToken,Task> serve)
    {
        // Says by itself what went wrong.
        if(await EnterSsh(system,info=>new Renci.SshNet.SftpClient(info),c.Token) is not {} entered)return;
        var client=entered.Client;
        var entry=ActivityLog.Begin(ActivityLog.Session,system.Name,"File transfer as "+entered.User);
        string? problem=null;
        try
        {
            client.KeepAliveInterval=TimeSpan.FromSeconds(30);
            await serve(new SftpSide(client),()=>!client.IsConnected,"signed in as "+entered.User,c.Token);
        }
        catch(OperationCanceledException){}
        catch(Exception ex)when(ex is Renci.SshNet.Common.SshException or System.Net.Sockets.SocketException or IOException or InvalidOperationException){problem=$"The files of {system.Name} could not be opened. The server may not allow SFTP for {entered.User}.";}
        finally
        {
            entry.Done(problem??"Ended",problem!=null);
            await Task.Run(()=>{try{client.Dispose();}catch(Exception ex)when(ex is Renci.SshNet.Common.SshException or System.Net.Sockets.SocketException or IOException or InvalidOperationException){}});
        }
        if(problem!=null)throw new InvalidDataException(problem);
    }
}
