using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Lantern;

// The Controller names the session it wants. The installed service answers before anything runs.
// It also carries the current close password check, see CloseRule.
internal sealed record SessionAsk(int Version,string Kind,CloseRule? Closing=null);
internal sealed record SessionReply(bool Ok,string Message="",bool Staging=false,string Version="",bool Monitors=false);

internal static class Sessions
{
    internal const int Version=1;
    internal const string Files="files",Diagnostics="diagnostics",Monitor="monitor",Control="control",Stream="stream",Unpair="unpair",Stage="stage",Update="update",Settings="settings",RestartPc="restart-pc",RestartLantern="restart-lantern";
    internal static bool Known(string kind)=>kind is Files or Diagnostics or Monitor or Control or Stream or Unpair or Stage or Update or Settings or RestartPc or RestartLantern;
    // Sessions that show this PC's screen. Only these can be ended by the person at the PC.
    internal static bool OnScreen(string? kind)=>kind is Monitor or Control or Stream;
    internal static string Notice(string controller,string kind)=>kind switch{
        Monitor=>$"{controller} has begun monitor session",
        Control or Stream=>$"{controller} has begun remote connection",
        Files=>$"{controller} has begun file session",
        Stage=>$"{controller} is sending an installer",
        Update=>$"{controller} is updating Lantern",
        Settings=>$"{controller} is changing a Lantern setting",
        RestartPc=>$"{controller} is restarting this PC",
        RestartLantern=>$"{controller} is restarting Lantern",
        Diagnostics=>$"{controller} has begun diagnostics session",
        _=>$"{controller} removed this PC from Lantern"};
}

internal sealed partial class PairLink
{
    internal void Relocate(KnownPeer current)
    {
        lock(saving)
        if(Peers.Any(p=>p.Pin==current.Pin&&p.Address!=current.Address))
            Store(data with{Peers=Peers.Select(p=>p.Pin==current.Pin?p with{Address=current.Address}:p).ToArray()});
    }
    // The probe finds the other PC after an address change. It is not proof of identity.
    // Only the pinned certificates in the following TLS handshake authorize a session.
#if WORKSTATION
    // Signs check-ins between sessions, when the profile itself is closed.
    internal X509Certificate2 Signer()=>new(data.Key);
    internal static async Task<(LocalAddress Local,KnownPeer Peer)?> FindController(string self,KnownPeer peer,bool search,CancellationToken ct,bool loopback=false)
    {
        var tries=CheckIn.Places(IPAddress.Parse(peer.Address),search,loopback);
        async Task<(LocalAddress,KnownPeer)?> Try(LocalAddress local,IPAddress target)
        {
            try
            {
                using var udp=new UdpClient(new IPEndPoint(local.Address,0)){EnableBroadcast=true};
                byte[] nonce=RandomNumberGenerator.GetBytes(16);
                await udp.SendAsync(Probes.Packet("LSQ1"u8,nonce,self,peer.Pin),new IPEndPoint(target,Port),ct);
                byte[] expected=Probes.Packet("LSA1"u8,nonce,peer.Pin,self);
                using var wait=CancellationTokenSource.CreateLinkedTokenSource(ct);
                wait.CancelAfter(1200);
                while(true)
                {
                    var reply=await udp.ReceiveAsync(wait.Token);
                    var from=reply.RemoteEndPoint.Address;
                    if(reply.RemoteEndPoint.Port==Port&&local.Permits(from)&&reply.Buffer.AsSpan().SequenceEqual(expected))
                        return (local,peer with{Address=from.ToString()});
                }
            }
            catch(OperationCanceledException)when(!ct.IsCancellationRequested){return null;}
            catch(SocketException){return null;}
        }
        var results=await Task.WhenAll(tries.Select(t=>Try(t.Local,t.Target)));
        return results.FirstOrDefault(r=>r!=null);
    }
#else
    // Signs the key that chat uses. Needs the unlocked identity.
    internal ChatHello Vouch(string chatPin)=>ChatProof.Sign(Identity(),chatPin);
    // The service on the other PC keeps staged installers. Known once it has accepted the session.
    internal bool CanStage{get;private set;}
    // Empty for a PC with 0.29.0 or older, which cannot be updated from here.
    internal string PcVersion{get;private set;}="";
    // The same for one PC, because sessions with several PCs can share this profile.
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,(string Version,bool Staging,bool Monitors)> about=[];
    internal (string Version,bool Staging,bool Monitors) About(string pin)=>about.TryGetValue(pin,out var a)?a:("",false,false);
    // Waits for the service on one paired PC, wherever its address moved on the local network.
    internal async Task Unattended(KnownPeer peer,string kind,CancellationToken ct,Func<Stream,CancellationToken,Task> session,Action? ready=null,Action<IPAddress>? located=null,Action<bool>? heard=null)
    {
        if(!Protected)throw new InvalidDataException("Set the owner password first.");
        if(!Peers.Any(p=>p.Pin==peer.Pin))throw new InvalidDataException("Unknown or removed pairing.");
        about.TryRemove(peer.Pin,out _);
        Identity(); // Fails here while the Controller is locked, before anything listens.
        using var udp=new UdpClient(AddressFamily.InterNetwork);
        udp.ExclusiveAddressUse=true;
        // The loopback tests stay on loopback, so Windows has no reason to ask about the firewall.
        udp.Client.Bind(new IPEndPoint(IPAddress.IsLoopback(IPAddress.Parse(peer.Address))?IPAddress.Loopback:IPAddress.Any,Port));
        ready?.Invoke();
        while(true)
        {
            UdpReceiveResult packet;
            try{packet=await udp.ReceiveAsync(ct);}
            catch(SocketException ex)when(ex.SocketErrorCode==SocketError.ConnectionReset){continue;}
            var from=packet.RemoteEndPoint.Address;
            if(packet.Buffer.Length!=Probes.Size||!packet.Buffer.AsSpan(0,4).SequenceEqual("LSQ1"u8))continue;
            byte[] nonce=packet.Buffer[4..20];
            if(!packet.Buffer.AsSpan().SequenceEqual(Probes.Packet("LSQ1"u8,nonce,peer.Pin,Pin)))
            {
                // A Lantern service called, but for another pairing. Only used to explain a failure.
                if(from.ToString()==peer.Address)heard?.Invoke(false);
                continue;
            }
            heard?.Invoke(true);
            var locals=LocalAddress.Available().Where(a=>a.Permits(from)).ToArray();
            if(locals.Length!=1)continue;
            var current=peer with{Address=from.ToString()};
            byte[] answer=Probes.Packet("LSA1"u8,nonce,Pin,peer.Pin);
            await Trial(locals[0],current,ct,async(stream,token)=>{
                Relocate(current);
                located?.Invoke(from);
                await DiagWire.Write(stream,new SessionAsk(Sessions.Version,kind,data.Closing),token);
                var reply=await DiagWire.Read<SessionReply>(stream,token);
                PcVersion=Updating.Parse(reply.Version)?.ToString(3)??"";
                about[peer.Pin]=(PcVersion,reply.Staging,reply.Monitors);
                if(!reply.Ok)throw new InvalidDataException(reply.Message);
                CanStage=reply.Staging;
                await session(stream,token);
            },()=>{
                udp.Send(answer,answer.Length,packet.RemoteEndPoint);
                udp.Dispose();
            });
            return;
        }
    }
#endif
}

// Private state for the installed service. A folder that another account created
// or can write to is refused, because the service runs with full rights. Users can read a shared one.
internal static class MachineFolder
{
    internal static string Default=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"Lantern.Agent");
    static readonly System.Security.Principal.SecurityIdentifier
        System_=new(System.Security.Principal.WellKnownSidType.LocalSystemSid,null),
        Admins=new(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid,null),
        Users=new(System.Security.Principal.WellKnownSidType.BuiltinUsersSid,null);
    const System.Security.AccessControl.FileSystemRights Reading=System.Security.AccessControl.FileSystemRights.ReadAndExecute|System.Security.AccessControl.FileSystemRights.Synchronize;
    static System.Security.AccessControl.DirectorySecurity Rules(bool shared)
    {
        var rules=new System.Security.AccessControl.DirectorySecurity();
        rules.SetAccessRuleProtection(true,false);
        rules.SetOwner(Admins);
        foreach(var id in shared?new[]{System_,Admins,Users}:[System_,Admins])
            rules.AddAccessRule(new(id,id==Users?Reading:System.Security.AccessControl.FileSystemRights.FullControl,
                System.Security.AccessControl.InheritanceFlags.ContainerInherit|System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                System.Security.AccessControl.PropagationFlags.None,System.Security.AccessControl.AccessControlType.Allow));
        return rules;
    }
    internal static void Prepare(string folder,bool shared=false)
    {
        if(!Directory.Exists(folder))System.IO.FileSystemAclExtensions.Create(new DirectoryInfo(folder),Rules(shared));
        Verify(folder,shared);
    }
    internal static void Verify(string folder,bool shared=false)
    {
        var dir=new DirectoryInfo(folder);
        if(!dir.Exists||(dir.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Service folder is missing.");
        var acl=System.IO.FileSystemAclExtensions.GetAccessControl(dir);
        bool Trusted(System.Security.Principal.IdentityReference? id)=>System_.Equals(id)||Admins.Equals(id);
        if(!Trusted(acl.GetOwner(typeof(System.Security.Principal.SecurityIdentifier)))||!acl.AreAccessRulesProtected||
            acl.GetAccessRules(true,true,typeof(System.Security.Principal.SecurityIdentifier)).Cast<System.Security.AccessControl.FileSystemAccessRule>()
                .Any(r=>r.AccessControlType==System.Security.AccessControl.AccessControlType.Allow&&!Trusted(r.IdentityReference)&&
                    !(shared&&Users.Equals(r.IdentityReference)&&(r.FileSystemRights&~Reading)==0)))
            throw new InvalidDataException("Service folder permissions were changed.");
    }
}
