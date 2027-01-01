using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Lantern;

// The Controller's side of chat. Paired workstations keep one connection open to it.
internal sealed class ChatHost(string folder,Action changed,Action<KnownPeer,ChatLine> arrived,int port=0,bool loopback=false,Func<string,string>? pictured=null,Action<string,byte[]>? picture=null,Action<string,HealthFacts>? health=null) : IDisposable
{
    const int MaxStrangers=16;
    sealed record Saved(byte[] Key,ChatHello Hello);
    readonly object sync=new();
    readonly Dictionary<string,ChatLog> logs=[];
    readonly Dictionary<string,CancellationTokenSource> online=[];
    KnownPeer[] peers=[];
    string self="";
    X509Certificate2? key;
    ChatHello? hello;
    TcpListener? server;
    CancellationTokenSource? running;
    int greeting;
    string KeyFile=>Path.Combine(folder,"key.bin");
    static byte[] Seal(byte[] b)=>ProtectedData.Protect(b,null,DataProtectionScope.CurrentUser);
    static byte[] Open(byte[] b)=>ProtectedData.Unprotect(b,null,DataProtectionScope.CurrentUser);

    // False until the owner has unlocked Lantern once since chat was added.
    internal bool Ready{get{lock(sync)return hello!=null;}}
    // The chat key has dates of its own. A new one takes over well before it ends.
    internal bool Fresh{get{lock(sync)return hello!=null&&key!=null&&key.NotAfter>Lasting.Now.AddDays(180);}}
    internal bool Online(string pin){lock(sync)return online.ContainsKey(pin);}
    internal int Unread(string pin)
    {
        try{lock(sync)return peers.Any(p=>p.Pin==pin)?Log(pin).Unread:0;}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return 0;} // Opening the chat reports it.
    }
    internal ChatLog Log(string pin)
    {
        lock(sync)
        {
            if(logs.TryGetValue(pin,out var log))return log;
            log=new(Path.Combine(folder,pin+".bin"),Seal,Open);
            log.Changed+=changed;
            log.Arrived+=line=>{
                KnownPeer? from;
                lock(sync)from=peers.FirstOrDefault(p=>p.Pin==pin);
                if(from!=null)arrived(from,line);
            };
            return logs[pin]=log;
        }
    }
    internal void Follow(string pin,IEnumerable<KnownPeer> known)
    {
        lock(sync)
        {
            peers=[..known];
            foreach(var (gone,c) in online.Where(o=>peers.All(p=>p.Pin!=o.Key)).ToArray()){online.Remove(gone);Cancel(c);}
            if(self==pin)return;
            self=pin;hello=null;
            try
            {
                if(!File.Exists(KeyFile)||JsonSerializer.Deserialize<Saved>(Open(File.ReadAllBytes(KeyFile))) is not {} saved)return;
                var cert=new X509Certificate2(saved.Key);
                if(cert.NotAfter>DateTime.Now&&ChatProof.Genuine(saved.Hello,Pin(cert),self)){key=cert;hello=saved.Hello;}
                else cert.Dispose();
            }
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException or FormatException){}
        }
    }
    static string Pin(X509Certificate2 c)=>c.GetCertHashString(HashAlgorithmName.SHA256);
    // Makes the chat key and lets the identity sign it. Does nothing when that is done already.
    internal void Introduce(Func<string,ChatHello> vouch)
    {
        lock(sync)
        {
            if(Fresh||self=="")return;
            using var rsa=RSA.Create(2048);
            var request=new CertificateRequest(ChatProof.Subject,rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            using var made=request.CreateSelfSigned(new DateTimeOffset(Lasting.Now.AddMinutes(-5)),new DateTimeOffset(Lasting.Now.AddDays(Lasting.Days)));
            var pfx=made.Export(X509ContentType.Pfx);
            var signed=vouch(Pin(made));
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(KeyFile+".new",Seal(JsonSerializer.SerializeToUtf8Bytes(new Saved(pfx,signed))));
            File.Move(KeyFile+".new",KeyFile,true);
            key=new X509Certificate2(pfx);hello=signed;
        }
        changed();
    }

    internal void Start()
    {
        CancellationToken ct;
        lock(sync)
        {
            if(running!=null)return;
            running=new();ct=running.Token;
        }
        _=Listen(ct);
    }
    // The port is free when this returns.
    internal void Stop()
    {
        lock(sync)
        {
            if(running is {} r)Cancel(r);
            running=null;
            server?.Stop();server=null;
            online.Clear();
        }
        changed();
    }
    public void Dispose()=>Stop();
    static void Cancel(CancellationTokenSource c){try{c.Cancel();}catch(ObjectDisposedException){}}

    async Task Listen(CancellationToken ct)
    {
        while(!ct.IsCancellationRequested)
        {
            TcpListener? mine=null;
            try
            {
                lock(sync)
                {
                    if(ct.IsCancellationRequested)return;
                    if(hello!=null)
                    {
                        mine=new(loopback?IPAddress.Loopback:IPAddress.Any,port==0?ChatWire.Port:port){ExclusiveAddressUse=true};
                        mine.Start(8);server=mine;
                    }
                }
                while(mine!=null){var tcp=await mine.AcceptTcpClientAsync(ct).ConfigureAwait(false);_=Greet(tcp,ct);}
            }
            // A second Lantern window may hold the port. Try again later.
            catch(Exception ex)when(ex is SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException){mine?.Stop();}
            try{await Task.Delay(mine==null?500:3000,ct).ConfigureAwait(false);}catch(OperationCanceledException){return;}
        }
    }
    async Task Greet(TcpClient tcp,CancellationToken ct)
    {
        using var _=tcp;
        if(Interlocked.Increment(ref greeting)>MaxStrangers){Interlocked.Decrement(ref greeting);return;}
        bool known=false;
        void Done(){if(!known){known=true;Interlocked.Decrement(ref greeting);}}
        try
        {
            if(tcp.Client.RemoteEndPoint is not IPEndPoint from||!LocalAddress.Available().Any(a=>a.Permits(from.Address)))return;
            LocalTrust.KeepAlive(tcp.Client);
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            X509Certificate2 mine;ChatHello mineSigned;KnownPeer[] allowed;
            lock(sync){if(hello==null||key==null)return;mine=key;mineSigned=hello;allowed=peers;}
            using var tls=new SslStream(tcp.GetStream(),false,(_,cert,_,_)=>cert is X509Certificate2 x&&
                x.Subject=="CN=Lantern-Workstation"&&allowed.Any(p=>p.Pin==Pin(x)&&Lasting.Lasts(x,p.Renewed)));
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions{ServerCertificate=mine,ClientCertificateRequired=true,
                EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,AllowTlsResume=false,CertificateChainPolicy=LocalTrust.Policy()},limit.Token).ConfigureAwait(false);
            string? pin=tls.RemoteCertificate?.GetCertHashString(HashAlgorithmName.SHA256);
            if(!tls.IsMutuallyAuthenticated||pin==null)return;
            await ChatWire.Write(tls,mineSigned with{Picture=pictured?.Invoke(pin),Health=health!=null},limit.Token).ConfigureAwait(false);
            if((await ChatWire.Read<ChatHello>(tls,limit.Token).ConfigureAwait(false)).Version!=ChatWire.Version)return;
            using var c=CancellationTokenSource.CreateLinkedTokenSource(ct);
            ChatLog log;
            lock(sync)
            {
                // Stopped or unpaired in the meantime.
                if(ct.IsCancellationRequested||peers.All(p=>p.Pin!=pin))return;
                log=Log(pin);
                // The PC came back before the old connection was noticed as dead.
                if(online.Remove(pin,out var old))Cancel(old);
                online[pin]=c;
            }
            Done();
            changed();
            try{await ChatWire.Talk(tls,log,c.Token,bytes=>picture?.Invoke(pin,bytes),heard:health==null?null:facts=>health(pin,facts)).ConfigureAwait(false);}
            finally
            {
                lock(sync){if(online.TryGetValue(pin,out var now)&&now==c)online.Remove(pin);}
                changed();
            }
        }
        // A lost connection is normal, and a stranger must not be able to stop the listener.
        catch(Exception ex)when(ex is not OutOfMemoryException){}
        finally{Done();}
    }
}
