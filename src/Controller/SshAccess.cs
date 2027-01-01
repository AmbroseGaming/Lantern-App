using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Transport;
using Renci.SshNet.Security;

namespace Lantern;

// Either a password, or a private key with its passphrase if it has one.
internal sealed record SshSecret(string? Password,string? Key=null,string? Phrase=null);
// What is saved for one Linux system. Only Box is secret. HostKey is the server's own key that was accepted.
internal sealed record SshSignIn(string User,bool ByKey,string? HostKey,bool Owned,byte[] Box)
{
    internal string Label=>User+(ByKey?"  •  SSH key":"  •  password");
}

// Saved sign-ins, by address. Windows encrypts each secret for this Windows account. If an owner
// password is set, the secret is first sealed with the owner's key, so it also needs that password.
internal sealed class SshSafe
{
    static readonly byte[] Entropy="Lantern.Ssh.v1"u8.ToArray();
    readonly string file;
    Dictionary<string,SshSignIn> items;
    internal SshSafe(string path)
    {
        file=path;
        items=new(StringComparer.OrdinalIgnoreCase);
        if(!File.Exists(file))return;
        try
        {
            foreach(var (address,item) in JsonSerializer.Deserialize<Dictionary<string,SshSignIn>>(File.ReadAllText(file))??[])
                if(item is {User:not null,Box:not null})items[address]=item;
        }
        catch(JsonException)
        {
            // Keep the damaged file for a look, and let the owner sign in again.
            File.Move(file,file+".unreadable-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        }
    }
    internal SshSignIn? Find(string address)=>items.GetValueOrDefault(address);

    internal static SshSignIn Pack(string user,SshSecret secret,string? hostKey)
    {
        var plain=JsonSerializer.SerializeToUtf8Bytes(secret);
        try
        {
            var sealedByOwner=OwnerLock.Close(plain);
            return new(user,secret.Key!=null,hostKey,sealedByOwner!=null,
                ProtectedData.Protect(sealedByOwner??plain,Entropy,DataProtectionScope.CurrentUser));
        }
        finally{CryptographicOperations.ZeroMemory(plain);}
    }
    // Throws OwnerLockedException while Lantern is locked.
    internal static SshSecret Unpack(SshSignIn item,bool use=true)
    {
        byte[] plain=[];
        try
        {
            plain=ProtectedData.Unprotect(item.Box,Entropy,DataProtectionScope.CurrentUser);
            if(item.Owned)plain=OwnerLock.Open(plain,use);
            return JsonSerializer.Deserialize<SshSecret>(plain)??throw new InvalidDataException();
        }
        catch(Exception ex)when(ex is CryptographicException or JsonException or InvalidDataException)
        {
            throw new InvalidDataException("The saved sign-in cannot be opened with this Windows account and owner password. Set it up again.");
        }
        finally{CryptographicOperations.ZeroMemory(plain);}
    }
    internal void Set(string address,SshSignIn item)=>Store(new(items,StringComparer.OrdinalIgnoreCase){[address]=item});
    internal void Remove(string address)
    {
        if(!items.ContainsKey(address))return;
        var next=new Dictionary<string,SshSignIn>(items,StringComparer.OrdinalIgnoreCase);
        next.Remove(address);
        Store(next);
    }
    // A new address may be another machine, so its key has to be accepted again before anything is sent.
    internal void Move(string from,string to)
    {
        if(from.Equals(to,StringComparison.OrdinalIgnoreCase)||Find(from) is not {} item)return;
        var next=new Dictionary<string,SshSignIn>(items,StringComparer.OrdinalIgnoreCase){[to]=item with{HostKey=null}};
        next.Remove(from);
        Store(next);
    }
    // For a backup: every sign-in without the protection of this Windows account. The owner's seal stays on.
    // Also names the ones that cannot be opened here.
    internal static (Dictionary<string,SshSignIn> Items,string[] Lost) Carry(string path)
    {
        var all=JsonSerializer.Deserialize<Dictionary<string,SshSignIn>>(File.ReadAllText(path))??[];
        var carried=new Dictionary<string,SshSignIn>();
        var lost=new List<string>();
        foreach(var (address,item) in all)
            try{carried[address]=item with{Box=ProtectedData.Unprotect(item.Box,Entropy,DataProtectionScope.CurrentUser)};}
            catch(CryptographicException){lost.Add(address);}
        return (carried,[..lost]);
    }
    internal static void Accept(string path,byte[] carried)
    {
        var all=JsonSerializer.Deserialize<Dictionary<string,SshSignIn>>(carried)??[];
        if(all.Values.Any(i=>i is not {User:not null,Box:not null}))throw new InvalidDataException();
        new SshSafe(path).Store(new(all.ToDictionary(i=>i.Key,i=>i.Value with{Box=ProtectedData.Protect(i.Value.Box,Entropy,DataProtectionScope.CurrentUser)}),StringComparer.OrdinalIgnoreCase));
    }
    void Store(Dictionary<string,SshSignIn> next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file+".new",JsonSerializer.Serialize(next));
        File.Move(file+".new",file,true);
        items=next;
    }
}

// A message that can be shown as it is.
internal class SshProblem(string message,string why=""):Exception(message)
{
    internal string Why=>why; // For the activity log: what exactly happened.
}
// The server answered and turned this sign-in down.
internal sealed class SshRefused(string message,string why=""):SshProblem(message,why);
// The system is there, but SSH does not talk to this PC. Often a pause after refused sign-ins.
internal sealed class SshBlocked(string message,string why=""):SshProblem(message,why);
// The server showed a key that is not the accepted one. Nothing secret has been sent.
internal sealed class SshHostKeyException(string found,bool changed):Exception("The server's key is not accepted.")
{
    internal string Found=>found;
    internal bool Changed=>changed;
}

internal static class SshAccess
{
    internal const int MaxKeyFile=64*1024;
    static string Fingerprint(byte[] blob)=>"SHA256:"+Convert.ToBase64String(SHA256.HashData(blob)).TrimEnd('=');
    // A key starts with the length and name of its type.
    static string KeyType(byte[] blob)
    {
        int length=blob.Length<4?0:System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(blob);
        return length is <1 or >64||length>blob.Length-4?"unknown":Encoding.ASCII.GetString(blob,4,length);
    }
    static string Describe(byte[] blob)=>KeyType(blob)+" "+Fingerprint(blob);

    internal static string CheckUser(string user)
    {
        user=user.Trim();
        if(user.Length is <1 or >64||user.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c)))throw new SshProblem("Enter the user name for this system, for example root.");
        return user;
    }
    static PrivateKeyFile Load(string key,string? phrase)
    {
        try{return new(new MemoryStream(Encoding.UTF8.GetBytes(Readable(key,phrase))),string.IsNullOrEmpty(phrase)?null:phrase);}
        catch(SshPassPhraseNullOrEmptyException){throw new SshProblem("This key has a passphrase. Enter it below.");}
        catch(Exception ex)when(ex is not OutOfMemoryException)
        {
            throw new SshProblem(string.IsNullOrEmpty(phrase)?"Lantern cannot read this key. Use an OpenSSH, PEM or PuTTY private key.":
                "Lantern cannot open this key. Check the passphrase.");
        }
    }
    // SSH.NET takes the wrong bytes from an Ed25519 key in the PKCS#8 format, so it offers a key that no server knows.
    // Such a key goes to it in OpenSSH's own format instead. The other kinds of key are read correctly.
    static string Readable(string key,string? phrase)
    {
        var parts=System.Text.RegularExpressions.Regex.Match(key,@"-----BEGIN (ENCRYPTED )?PRIVATE KEY-----([\sA-Za-z0-9+/=]+)-----END");
        if(!parts.Success||parts.Groups[1].Success&&string.IsNullOrEmpty(phrase))return key;
        try
        {
            var data=Convert.FromBase64String(parts.Groups[2].Value);
            var read=parts.Groups[1].Success?Org.BouncyCastle.Security.PrivateKeyFactory.DecryptKey(phrase!.ToCharArray(),data):Org.BouncyCastle.Security.PrivateKeyFactory.CreateKey(data);
            if(read is not Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters)return key;
            return "-----BEGIN OPENSSH PRIVATE KEY-----\n"+Convert.ToBase64String(Org.BouncyCastle.Crypto.Utilities.OpenSshPrivateKeyUtilities.EncodePrivateKey(read),Base64FormattingOptions.InsertLineBreaks)+"\n-----END OPENSSH PRIVATE KEY-----\n";
        }
        catch(Exception ex)when(ex is not OutOfMemoryException){return key;} // SSH.NET says what is wrong with it.
    }
    // The public half, as ssh-keygen -l shows it. It is not secret.
    internal static string Print(string key,string? phrase){using var loaded=Load(key,phrase);return Describe(loaded.HostKeyAlgorithms.First().Data);}
    // Reports a key or passphrase problem before anything connects.
    internal static void CheckKey(string key,string? phrase){using var loaded=Load(key,phrase);}
    // An RSA key can sign in three ways. The outdated SHA-1 one is for old servers only.
    // Each way counts as a failed sign-in when the key is not welcome, so only one is offered.
    sealed class OneWay(PrivateKeyFile key,Func<string?> server):IPrivateKeySource
    {
        static bool Outdated(string? version)=>version!=null&&System.Text.RegularExpressions.Regex.IsMatch(version,@"OpenSSH_([1-6]\.|7\.[01](\D|$))|dropbear_(0|201)");
        public IReadOnlyCollection<HostAlgorithm> HostKeyAlgorithms=>[..key.HostKeyAlgorithms.OrderBy(a=>(a.Name=="ssh-rsa")!=Outdated(server())).Take(1)];
    }
    sealed class Tries{internal bool Failed;internal string Left="";}
    // The library goes on to the next method after a refusal. The same password again would be a second failed
    // sign-in, and a NAS may shut this PC out after two or three.
    sealed class Once:AuthenticationMethod,IDisposable
    {
        readonly AuthenticationMethod inner;
        readonly Tries tries;
        internal Once(AuthenticationMethod method,Tries tries):base(method.Username){inner=method;this.tries=tries;}
        public override string Name=>inner.Name;
        public override AuthenticationResult Authenticate(Session session)
        {
            if(tries.Failed)throw new SshAuthenticationException("Refused once already.");
            var result=inner.Authenticate(session);
            AllowedAuthentications=inner.AllowedAuthentications;
            tries.Failed=result==AuthenticationResult.Failure;
            tries.Left=string.Join(", ",AllowedAuthentications??[]);
            return result;
        }
        public void Dispose()=>(inner as IDisposable)?.Dispose();
    }
    static string Say(Exception how,TimeSpan after)
    {
        string text=string.Join(" ",how.Message.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
        return $"{(how is OperationCanceledException?"No greeting":how.GetType().Name)} after {after.TotalSeconds:0.0} s. {(text.Length>400?text[..400]:text)}";
    }
    static async Task<SshProblem> NoTalk(SshSystem system,Exception how,TimeSpan after,CancellationToken ct)
    {
        bool there=false;
        try{foreach(var a in (await System.Net.Dns.GetHostAddressesAsync(system.Host,AddressFamily.InterNetwork,ct).ConfigureAwait(false)).Take(2))there|=await Reach.Answers(a).ConfigureAwait(false);}
        catch(SocketException){}
        return there?new SshBlocked($"{system.Name} is on, but SSH there does not talk to this PC. It may be blocking this PC for a while after refused sign-ins. Wait two minutes, then try once.",Say(how,after)):
            new SshProblem("Could not reach the system. Check its address and port.");
    }
    internal static string ReadKeyFile(string path)
    {
        if(new FileInfo(path).Length>MaxKeyFile)throw new SshProblem("That file is too large to be an SSH key.");
        string text=File.ReadAllText(path);
        if(text.StartsWith("ssh-")||text.StartsWith("ecdsa-")||text.StartsWith("---- BEGIN SSH2 PUBLIC"))
            throw new SshProblem("That is the public half of the key. Choose the private one, usually the same name without .pub.");
        if(!text.Contains("PRIVATE KEY-----")&&!text.StartsWith("PuTTY-User-Key-File-"))throw new SshProblem("That file is not an SSH private key.");
        return text;
    }

    // Connects and signs in once. Without an accepted key it asks trust, on another thread and while the connection waits.
    // Without trust it stops before signing in and reports the server's key.
    internal static async Task<T> Open<T>(SshSystem system,string user,SshSecret secret,string? accepted,
        Func<ConnectionInfo,T> create,CancellationToken ct,Func<string,bool,bool>? trust=null) where T:BaseClient
    {
        ConnectionInfo info=null!;
        var tries=new Tries();
        using var key=secret.Key is {} text?Load(text,secret.Phrase):null;
        var methods=new List<AuthenticationMethod>();
        if(key!=null)methods.Add(new Once(new PrivateKeyAuthenticationMethod(user,new OneWay(key,()=>info.ServerVersion)),tries));
        else
        {
            string password=secret.Password??"";
            methods.Add(new Once(new PasswordAuthenticationMethod(user,password),tries));
            // Some servers ask for the password as a question instead.
            var asked=new KeyboardInteractiveAuthenticationMethod(user);
            asked.AuthenticationPrompt+=(_,e)=>{
                foreach(var p in e.Prompts)if(!p.IsEchoed&&p.Request.Contains("password",StringComparison.OrdinalIgnoreCase))p.Response=password;
            };
            methods.Add(new Once(asked,tries));
        }
        var usual=TimeSpan.FromSeconds(15);
        // Someone may be comparing the key. Servers wait two minutes for a sign-in.
        info=new ConnectionInfo(system.Host,system.Port,user,methods.ToArray()){Timeout=trust==null?usual:TimeSpan.FromSeconds(110)};
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        if(trust!=null)limit.CancelAfter(usual);
        // A server has several keys. Ask for the kind that was accepted.
        if(accepted?.Split(' ')[0] is {} type)
        {
            var wanted=info.HostKeyAlgorithms.Keys.Where(n=>type=="ssh-rsa"?n is "ssh-rsa" or "rsa-sha2-256" or "rsa-sha2-512":n==type).ToArray();
            if(wanted.Length>0)foreach(var other in info.HostKeyAlgorithms.Keys.Except(wanted).ToArray())info.HostKeyAlgorithms.Remove(other);
        }
        string? found=null;
        var client=create(info);
        client.HostKeyReceived+=(_,e)=>{
            limit.CancelAfter(Timeout.InfiniteTimeSpan);
            found=Describe(e.HostKey);
            if(found!=accepted&&trust?.Invoke(found,accepted!=null)==true)accepted=found;
            e.CanTrust=found==accepted;
            info.Timeout=usual;
        };
        bool done=false;
        var clock=System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await client.ConnectAsync(limit.Token).ConfigureAwait(false);
            done=true;
            return client;
        }
        catch(Exception)when(found!=null&&found!=accepted){throw new SshHostKeyException(found,accepted!=null);}
        catch(Exception ex)when(ex is SshAuthenticationException or SshConnectionException{DisconnectReason:DisconnectReason.NoMoreAuthenticationMethodsAvailable})
        {
            throw new SshRefused((key!=null?$"The server did not accept this key for {user}. Its fingerprint is\n{Describe(key.HostKeyAlgorithms.First().Data)}"+(system.Nas?"\nWait two minutes before you try again.":""):
                "The server did not accept this user name and password."+(user=="root"?" Many servers let root in with an SSH key only.":system.Nas?" Lantern tried once. A NAS may turn this PC away for a while now, so wait two minutes. ASUSTOR usually lets only administrators use SSH.":"")),
                (tries.Left==""?"":"The server allows: "+tries.Left));
        }
        catch(SocketException ex)
        {
            if(ex.SocketErrorCode==SocketError.ConnectionRefused)throw new SshBlocked("The system is on, but SSH refused the connection. It is switched off there, or blocks this PC for a while.",Say(ex,clock.Elapsed));
            throw await NoTalk(system,ex,clock.Elapsed,ct).ConfigureAwait(false);
        }
        catch(OperationCanceledException ex)when(!ct.IsCancellationRequested){throw await NoTalk(system,ex,clock.Elapsed,ct).ConfigureAwait(false);}
        catch(SshOperationTimeoutException ex)when(found==null){throw await NoTalk(system,ex,clock.Elapsed,ct).ConfigureAwait(false);}
        catch(SshOperationTimeoutException){throw new SshProblem("The system did not answer in time.");}
        catch(SshConnectionException ex)when(found==null){throw await NoTalk(system,ex,clock.Elapsed,ct).ConfigureAwait(false);}
        catch(SshConnectionException)
        {
            throw new SshProblem(accepted==null?"The server ended the connection. Try again later.":
                "The server ended the connection, or no longer offers the key you accepted.");
        }
        catch(Exception ex)when(ex is SshException or IOException or ObjectDisposedException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            ct.ThrowIfCancellationRequested();
            throw new SshProblem("Lantern and the server could not agree on a connection.");
        }
        finally{if(!done)client.Dispose();}
    }
    // Reads the name of the system, which also proves that commands run. Changes nothing there.
    internal static async Task<string> Describe(SshClient client,CancellationToken ct)
    {
        try
        {
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(10_000);
            using var ask=client.CreateCommand("cat /etc/os-release 2>/dev/null || uname -sr");
            await ask.ExecuteAsync(limit.Token).ConfigureAwait(false);
            var lines=ask.Result.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
            string name=lines.FirstOrDefault(l=>l.StartsWith("PRETTY_NAME="))?[12..].Trim('"')??(lines.Length==1?lines[0]:"");
            name=new(name.Where(c=>!char.IsControl(c)).Take(80).ToArray());
            return name;
        }
        catch(Exception ex)when(ex is SshException or OperationCanceledException or IOException)
        {
            ct.ThrowIfCancellationRequested();
            return ""; // Signed in, but this account may not run commands.
        }
    }
}
