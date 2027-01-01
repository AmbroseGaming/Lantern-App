using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Lantern;

internal record KnownPeer(string Pin,string Address,string Name,DateTime? Renewed=null)
{
    public override string ToString()=>$"{Name}   ·   {Address}   ·   {Pin[..12]}";
}

internal sealed partial class PairLink : IDisposable
{
#if WORKSTATION
    public const string Role="Workstation", Other="Controller";
#else
    public const string Role="Controller", Other="Workstation";
#endif
    // Only tests use other ones, so they can run beside an open Lantern.
    static int Port=42867,ThirdPort=42869;
    internal static void MovePorts(int by){Port+=by;StatusPort+=by;ThirdPort+=by;Probes.Port+=by;ChatWire.Port+=by;}
    internal string Stage {get;private set;}="preflight";
    readonly string file;
    readonly bool machine;
    X509Certificate2? opened;
    readonly byte[] entropy=System.Text.Encoding.UTF8.GetBytes("Lantern.Pair.v1."+Role);
    readonly FileStream guard;
    record Profile(byte[] Key,KnownPeer[] Peers,Vault? Vault=null,string? Pin=null,CloseRule? Closing=null,string? UpdateKey=null);
    Profile data;
    public KnownPeer[] Peers=>data.Peers;
    public string Pin=>data.Pin!;
    DataProtectionScope Scope=>machine?DataProtectionScope.LocalMachine:DataProtectionScope.CurrentUser;
    public string Code(LocalAddress local)=>$"LP1/{Role}/{local.Address}/{Environment.MachineName}/{Pin}";

    // The installed service keeps its own machine-wide profile in a folder that only
    // SYSTEM and administrators can open. Everything else uses the per-user profile.
    public PairLink(string folder,bool machineWide=false)
    {
        machine=machineWide;
        if(machine)MachineFolder.Verify(folder);
        else Directory.CreateDirectory(folder);
        file=Path.Combine(folder,Role+".bin");
        guard=new FileStream(file+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        try
        {
            if(File.Exists(file))
            {
                var bytes=ProtectedData.Unprotect(File.ReadAllBytes(file),entropy,Scope);
                try{data=JsonSerializer.Deserialize<Profile>(bytes)??throw new InvalidDataException();}
                finally{CryptographicOperations.ZeroMemory(bytes);}
            }
            else
            {
                using var key=RSA.Create(2048);
                var csr=new CertificateRequest("CN=Lantern-"+Role,key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                using var cert=csr.CreateSelfSigned(new DateTimeOffset(Lasting.Now.AddMinutes(-5)),new DateTimeOffset(Lasting.Now.AddDays(Lasting.Days)));
                data=new Profile(cert.Export(X509ContentType.Pfx),[],Pin:cert.GetCertHashString(HashAlgorithmName.SHA256));
                Save([]);
            }
            if(data.Peers==null||data.Peers.Any(p=>p.Pin.Length!=64||!p.Pin.All(Uri.IsHexDigit)))throw new InvalidDataException();
            if(data.Vault==null)
            {
                opened=new X509Certificate2(data.Key);
                if(!opened.HasPrivateKey)throw new InvalidDataException();
                data=data with{Pin=opened.GetCertHashString(HashAlgorithmName.SHA256)};
            }
            else if(data.Pin is not {Length:64})throw new InvalidDataException();
        }
        catch { guard.Dispose();throw; }
    }
#if WORKSTATION
    // The close password and the update key belong to the Controller that gave them.
    void Save(KnownPeer[] peers,string? key=null)
    {
        bool same=peers.Select(p=>p.Pin).SequenceEqual(data.Peers.Select(p=>p.Pin));
        Store(data with {Peers=peers,Closing=same?data.Closing:null,UpdateKey=key??(same?data.UpdateKey:null)});
    }
    // Updates must be signed with this. A pairing from before 0.36.0 uses the key that came with Lantern.
    internal void TakeKey(string key)=>Save(Peers,key);
    internal string UpdateKey=>data.UpdateKey??ReleaseKey.Public;
#else
    void Save(KnownPeer[] peers)=>Store(data with {Peers=peers});
#endif
    void Store(Profile next)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(next);
        var temp=file+Guid.NewGuid().ToString("N");
        try
        {
            var encrypted=ProtectedData.Protect(bytes,entropy,Scope);
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {output.Write(encrypted);output.Flush(true);}
            File.Move(temp,file,true);
            data=next;
        }
        finally{CryptographicOperations.ZeroMemory(bytes);File.Delete(temp);}
    }

    public KnownPeer Parse(string code,LocalAddress local)
    {
        if(code.Trim().Split('/') is not ["LP1",Other,var address,var name,{Length:64} pin]||
           !IPAddress.TryParse(address,out var ip)||ip.ToString()!=address||!local.Permits(ip)||
           !pin.All(Uri.IsHexDigit)||pin.Equals(Pin,StringComparison.OrdinalIgnoreCase)||
           name.Length is <1 or >63||name.Any(c=>!char.IsLetterOrDigit(c)&&c is not ('-' or '_' or '.')))
            throw new InvalidDataException("Check the opposite role’s code and selected subnet.");
        return new(pin.ToUpperInvariant(),address,name);
    }
    public void Forget(KnownPeer peer)=>Save(Peers.Where(x=>x.Pin!=peer.Pin).ToArray());

    // A sealed Controller identity is usable only while the owner is signed in.
    X509Certificate2 Identity()
    {
        if(opened!=null&&data.Vault==null)return opened;
#if WORKSTATION
        throw new InvalidDataException("Unexpected sealed identity.");
#else
        byte[] key=OwnerLock.Open(data.Key);
        try
        {
            var cert=new X509Certificate2(key);
            if(!cert.HasPrivateKey||cert.GetCertHashString(HashAlgorithmName.SHA256)!=data.Pin)
            {cert.Dispose();throw new InvalidDataException("Identity mismatch.");}
            opened?.Dispose();
            return opened=cert;
        }
        finally{CryptographicOperations.ZeroMemory(key);}
#endif
    }

#if WORKSTATION
    // An administrator moves this account's pairing to the service, so nobody pairs twice.
    internal void CopyTo(string folder,bool machineWide)
    {
        using var target=new PairLink(folder,machineWide);
        target.opened?.Dispose();target.opened=null;
        target.Store(data with{Key=data.Key.ToArray()});
        target.opened=new X509Certificate2(target.data.Key);
    }
#endif

    public Task Verify(LocalAddress local,KnownPeer peer,bool enroll,CancellationToken ct,Action? listening=null) =>
        Exchange(local,peer,enroll,ct,listening,null);

    internal Task Trial(LocalAddress local,KnownPeer peer,CancellationToken ct,Func<Stream,CancellationToken,Task> session,Action? listening=null) =>
        Exchange(local,peer,false,ct,listening,null,session);

    async Task Exchange(LocalAddress local,KnownPeer peer,bool enroll,CancellationToken ct,Action? listening,Action? pulse,Func<Stream,CancellationToken,Task>? trial=null,
        Confirm? confirm=null,TimeSpan? life=null)
    {
        Stage="address validation";
        int port=trial!=null?ThirdPort:pulse==null?Port:StatusPort;
        ct.ThrowIfCancellationRequested();
        if(!enroll&&!Peers.Any(p=>p.Pin==peer.Pin))throw new InvalidDataException("Unknown or removed pairing.");
#if WORKSTATION
        if(confirm==null&&Peers.Any(p=>p.Pin!=peer.Pin))throw new InvalidDataException("Remove the current controller before changing controllers.");
#endif
        var identity=Identity();
        var ip=IPAddress.Parse(peer.Address);
        if(!local.Permits(ip))throw new InvalidDataException("Select a matching local address.");
        if(!LocalAddress.Available().Contains(local))
        {
            if(pulse!=null)throw new AddressMissing();
            throw new InvalidDataException("Address unavailable. Reopen pairing to select an active address.");
        }
#if WORKSTATION
        Stage="TCP connection";
        using var tcp=new TcpClient(new IPEndPoint(local.Address,0));
        using(var connect=CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            connect.CancelAfter(TimeSpan.FromSeconds(10));
            await tcp.ConnectAsync(ip,port,connect.Token);
        }
#else
        Stage="listener setup";
        using var server=new TcpListener(local.Address,port){ExclusiveAddressUse=true};
        server.Start(1);
        Stage="waiting for workstation";
        listening?.Invoke();
        TcpClient? caller=null;
        using(var wait=CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            if(confirm!=null)wait.CancelAfter(TimeSpan.FromSeconds(12));
            try{caller=await server.AcceptTcpClientAsync(wait.Token);}
            catch(OperationCanceledException)when(!ct.IsCancellationRequested){throw new NoCaller();}
        }
        using var tcp=caller;
        server.Stop();
        if(tcp.Client.RemoteEndPoint is not IPEndPoint remote||!remote.Address.Equals(ip))throw new AuthenticationException();
#endif
        if(trial!=null)tcp.NoDelay=true;
        LocalTrust.KeepAlive(tcp.Client);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        Stage="mutual TLS authentication";
        deadline.CancelAfter(TimeSpan.FromSeconds(40));
        var token=deadline.Token;
        bool ended=false;
        using var tls=new SslStream(tcp.GetStream(),false,(_,cert,_,_)=>{
            if(cert is not X509Certificate2 x||x.Subject!="CN=Lantern-"+Other||x.GetCertHashString(HashAlgorithmName.SHA256)!=peer.Pin)return false;
            // Two people compare digits next, so a pairing that ended can start again with the same certificate.
            if(confirm!=null)return true;
            ended=!Lasting.Lasts(x,RenewedAt(peer.Pin));
            return !ended;
        });
        // Numeric comparison needs tls-unique. Normal pinned connections also support TLS 1.3.
        var versions=confirm==null?SslProtocols.Tls12|SslProtocols.Tls13:SslProtocols.Tls12;
        try
        {
#if WORKSTATION
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{
            TargetHost="Lantern-Controller",ClientCertificates=new X509CertificateCollection{identity},EnabledSslProtocols=versions,
            AllowTlsResume=false,CertificateChainPolicy=LocalTrust.Policy()},token);
#else
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions{
            ServerCertificate=identity,ClientCertificateRequired=true,EnabledSslProtocols=versions,
            AllowTlsResume=false,CertificateChainPolicy=LocalTrust.Policy()},token);
#endif
        }
        catch(AuthenticationException)when(ended){throw new InvalidDataException(Lasting.Ended);}
        if(!tls.IsMutuallyAuthenticated || tls.RemoteCertificate?.GetCertHashString(HashAlgorithmName.SHA256)!=peer.Pin)
            throw new AuthenticationException();
        if(trial!=null)
        {
            Stage="live trial";
            Renew(peer.Pin);
            live[peer.Pin]=tcp.Client;
            try{await trial(tls,ct);}finally{live.TryRemove(peer.Pin,out _);}
            return;
        }
        if(confirm!=null)
        {
            Stage="number comparison";
            deadline.CancelAfter(Timeout.InfiniteTimeSpan);
            await ConfirmNumbers(tls,tcp.Client,peer,confirm,ct,life??NumberLife);
        }
        Stage="identity confirmation";
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        if(pulse!=null)
        {
            deadline.CancelAfter(Timeout.InfiniteTimeSpan);
            token.ThrowIfCancellationRequested();
            Stage="heartbeat";
            await Heartbeats(tls,pulse,ct);
            return;
        }
        // Fixed-size liveness exchange only. No actions or inventory are accepted.
        async Task Expect(byte expected)
        {
            byte[] b=new byte[1];
            await tls.ReadExactlyAsync(b,token);
            if(b[0]!=expected)throw new AuthenticationException();
        }
#if WORKSTATION
        await Expect(41);
        string? key=null;
        if(confirm!=null)
        {
            // Both people have confirmed the digits, so this comes from the right Controller.
            byte[] text=new byte[Updating.KeyLength];
            await tls.ReadExactlyAsync(text,token);
            key=System.Text.Encoding.ASCII.GetString(text);
            if(!Updating.Usable(key))throw new InvalidDataException("The Controller sent an unusable update key. Update Lantern on both PCs.");
        }
        await tls.WriteAsync(new byte[]{42},token);
        await Expect(43);
#else
        await tls.WriteAsync(confirm==null?new byte[]{41}:[41,..System.Text.Encoding.ASCII.GetBytes(ReleaseKey.Public)],token);
        await Expect(42);
#endif
        token.ThrowIfCancellationRequested();
        Stage="saving identity";
#if WORKSTATION
        if(enroll)Save([peer with{Renewed=Lasting.Now}],key);
#else
        if(enroll)Save(With(Peers,peer with{Renewed=Lasting.Now},confirm!=null));
#endif
#if !WORKSTATION
        await tls.WriteAsync(new byte[]{43},token);
#endif
    }
#if !WORKSTATION
    // A PC that lost its pairing in an uninstall comes back with a new identity and the same name. The owner has just
    // compared the digits and was told, so the new entry takes the place of the old one.
    internal static KnownPeer? Earlier(KnownPeer[] saved,KnownPeer peer)=>saved.FirstOrDefault(p=>p.Pin!=peer.Pin&&p.Name.Equals(peer.Name,StringComparison.OrdinalIgnoreCase));
    internal static KnownPeer[] With(KnownPeer[] saved,KnownPeer peer,bool compared)=>
        [..saved.Where(p=>p.Pin!=peer.Pin&&!(compared&&p.Name.Equals(peer.Name,StringComparison.OrdinalIgnoreCase))),peer];
#endif
    sealed class NoCaller():IOException("Nobody connected.");
    // By identity, because file transfer can have two PCs open at once.
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,Socket> live=new();
    // Between requests the other PC never sends anything, so a readable idle
    // connection means that it closed the session.
    internal bool PeerClosed(string pin)
    {
        try{return live.TryGetValue(pin,out var s)&&s.Poll(0,SelectMode.SelectRead);}
        catch(Exception ex)when(ex is SocketException or ObjectDisposedException){return true;}
    }
    public void Dispose()
    {
        opened?.Dispose();
        CryptographicOperations.ZeroMemory(data.Key);
        guard.Dispose();
    }
}
