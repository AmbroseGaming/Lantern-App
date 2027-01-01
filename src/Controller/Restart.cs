namespace Lantern;

// Restarts Lantern's service on a PC, or the PC itself. The question comes first, because nobody there is asked.
sealed partial class Dashboard
{
    internal static string RestartQuestion(string pc,bool whole)=>whole?
        $"Restart {pc} now?\n\nAll programs there close, and work that was not saved is lost. {pc} usually answers again within a few minutes, also when nobody signs in.":
        $"Restart Lantern on {pc}?\n\nThis helps when Lantern there does not respond as it should. Other programs stay open, and {pc} answers again after about ten seconds.";
    async void RestartOn(KnownPeer peer,bool whole)
    {
        string pc=peer.Title();
        if(testing!=null){status.Text="Finish the current connection first.";return;}
        if(Held(peer))return;
        if(LanternBox.Show(this,RestartQuestion(pc,whole),whole?"Restart PC":"Restart Lantern",
            MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        if(!await ConnectionAllowed(this)||testing!=null||IsDisposed||Held(peer))return;
        using var c=CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        testing=c;testingPin=peer.Pin;connecting="Connecting…";InvalidatePeer(peer);
        var entry=ActivityLog.Begin(ActivityLog.Install,pc,whole?"Restart the PC":"Restart Lantern");
        string? problem=null;
        bool done=false;
        try
        {
            await Visit(peer,whole?Sessions.RestartPc:Sessions.RestartLantern,c.Token,async(stream,token)=>{
                var reply=await DiagWire.Read<SessionReply>(stream,token);
                if(!reply.Ok)throw new InvalidDataException(reply.Message);
                done=true;
            });
        }
        // The PC may be gone before the goodbye arrives.
        catch(Exception)when(done){}
        catch(Exception ex)when(ex is not OutOfMemoryException)
        {
            problem=ex is InvalidDataException&&ex.Message=="Update Lantern on both PCs."?$"{pc} has an older Lantern that cannot do this. Choose Update Lantern… for it first.":
                ex is VisitFailed or InvalidDataException or OwnerLockedException?ex.Message:"The connection was lost. Check the PC before you try again.";
        }
        finally
        {
            entry.Done(problem??"Started",problem!=null);
            testing=null;testingPin=null;connecting="";
            if(!IsDisposed){if(done)presence.Restarting(peer.Pin,whole);InvalidatePeer(peer);}
        }
        if(IsDisposed||closing.IsCancellationRequested)return;
        status.Text=problem??(whole?$"{pc} is restarting. Its card shows when it is back.":$"Lantern on {pc} is restarting.");
        if(problem!=null&&!covered)LanternBox.Show(this,problem,"Could not restart "+pc,MessageBoxButtons.OK,MessageBoxIcon.Warning);
    }
}
