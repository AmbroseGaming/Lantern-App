using System.Security.Cryptography.X509Certificates;

namespace Lantern;

// A pairing lasts two years after the last renewal. Each PC renews its own record when it has just proven who the
// other one is, so there is nothing to agree on, and a renewal that one side missed changes nothing for the other.
// The certificates stay the same. Their own dates count only until the first renewal.
internal static class Lasting
{
    internal const int Days=730,Every=90;
    internal const string Ended="This pairing has ended, because the two PCs had no contact for two years. Pair them again.";
    static TimeSpan shift;
    // Only tests move the date, so that a pairing can be older than the test.
    internal static void MoveDate(int days)=>shift=TimeSpan.FromDays(days);
    internal static DateTime Now=>DateTime.UtcNow+shift;
    // A date in the future comes from a clock that was wrong. The next contact corrects it.
    internal static bool Due(KnownPeer p)=>p.Renewed is not {} at||at>Now.AddDays(1)||Now-at>=TimeSpan.FromDays(Every);
    internal static bool Lasts(X509Certificate2 c,DateTime? renewed)=>c.NotBefore.ToUniversalTime()<=Now&&
        (c.NotAfter.ToUniversalTime()>Now||renewed is {} at&&Now-at<TimeSpan.FromDays(Days));
    internal static string Until(KnownPeer p)=>p.Renewed is {} at?"good until "+at.AddDays(Days).ToLocalTime().ToString("d"):"renews at the next contact";
}

internal sealed partial class PairLink
{
    readonly object saving=new(); // Two sessions can share one profile.
    DateTime? RenewedAt(string pin)=>Peers.FirstOrDefault(p=>p.Pin==pin)?.Renewed;
    // Only for a PC that has just proven its identity. It can never bring back one that was removed.
    internal bool Renew(string pin)
    {
        KnownPeer? peer;
        lock(saving)
        {
            peer=Peers.FirstOrDefault(p=>p.Pin==pin);
            if(peer==null||!Lasting.Due(peer))return false;
            // The old date still counts, and the next contact tries again.
            try{SetRenewed(pin,Lasting.Now);}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return false;}
        }
#if !WORKSTATION
        ActivityLog.Add(ActivityLog.Access,peer.Name,"Pairing renewed","For two years from today");
#endif
        return true;
    }
    internal void SetRenewed(string pin,DateTime? at)=>Store(data with{Peers=[..Peers.Select(p=>p.Pin==pin?p with{Renewed=at}:p)]});

    internal static void CheckRenewal()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Renewal: "+what);}
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var peer=new KnownPeer(new('A',64),"192.0.2.1","PC-1");
            using(var link=new PairLink(dir.FullName))
            {
                link.Store(link.data with{Peers=[peer,peer with{Pin=new('B',64),Name="PC-2"}]});
                Require(link.Renew(peer.Pin)&&!link.Renew(peer.Pin),"an earlier pairing renews once");
                Require(link.Peers[1].Renewed==null&&link.Peers.Length==2,"only the one that was there");
                var first=link.Peers[0].Renewed;
                Lasting.MoveDate(Lasting.Every-1);
                Require(!link.Renew(peer.Pin),"not before three months");
                Lasting.MoveDate(Lasting.Every);
                Require(link.Renew(peer.Pin)&&link.Peers[0].Renewed>first,"after three months");
                Lasting.MoveDate(0);
                Require(link.Renew(peer.Pin),"a date from a wrong clock is corrected");
                link.Forget(peer);
                Require(!link.Renew(peer.Pin)&&link.Peers.Length==1,"a removed PC stays removed");
            }
            using(var link=new PairLink(dir.FullName))Require(link.Peers is [{Name:"PC-2",Renewed:null}],"saved");
        }
        finally{Lasting.MoveDate(0);dir.Delete(true);}
    }
}
