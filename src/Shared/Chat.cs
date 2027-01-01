using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Lantern;

// Text messages between the Controller and one workstation. Chat has its own connection, so it
// works next to a session and while the Controller is locked. It carries text, a small copy of the
// workstation's wallpaper for its card, and how full, warm and healthy its drives are. It cannot open a session, run a command or reach a file.
//
// Mine was written on this side. Done means that it arrived there, or that it was read here.
internal sealed record ChatLine(string Id,DateTimeOffset Time,bool Mine,string Text,bool Done=false);

// Picture is the SHA-256 of the wallpaper that the Controller already has, or empty. A Controller
// before 0.38.0 leaves it out, and is never sent one.
// Health says that this Controller takes health readings. One before 0.44.0 leaves it out.
internal sealed record ChatHello(int Version,byte[]? Issuer=null,byte[]? Signature=null,string? Picture=null,bool Health=false);
internal sealed record ChatFrame(string? Id=null,DateTimeOffset? Time=null,string? Text=null,string? Ack=null,byte[]? Picture=null,HealthFacts? Health=null);

// The messages with one PC, kept on this side.
internal sealed class ChatLog
{
    internal const int MaxText=2000,MaxLines=500,MaxWaiting=100;
    readonly object sync=new();
    readonly string file;
    readonly Func<byte[],byte[]> seal;
    ChatLine[] lines=[];
    // Raised outside the lock, on whichever thread made the change.
    internal event Action? Changed;
    internal event Action<ChatLine>? Arrived;
    internal ChatLog(string path,Func<byte[],byte[]>? protect=null,Func<byte[],byte[]>? open=null)
    {
        file=path;seal=protect??(b=>b);
        if(!File.Exists(file))return;
        var bytes=File.ReadAllBytes(file);
        try{lines=JsonSerializer.Deserialize<ChatLine[]>(open==null?bytes:open(bytes))??[];}
        // Start a new conversation and keep the damaged one for a look.
        catch(Exception ex)when(ex is JsonException or CryptographicException){File.Move(file,file+".damaged",true);}
    }
    internal ChatLine[] Lines{get{lock(sync)return lines;}}
    internal int Unread{get{lock(sync)return lines.Count(l=>!l.Mine&&!l.Done);}}
    internal ChatLine? NextWaiting{get{lock(sync)return lines.FirstOrDefault(l=>l.Mine&&!l.Done);}}

    internal static string? Clean(string? text)
    {
        if(text==null)return null;
        text=new string(text.Replace("\r\n","\n").Replace('\r','\n').Where(c=>!char.IsControl(c)||c is '\n' or '\t').ToArray()).Trim();
        return text.Length is 0 or >MaxText?null:text;
    }
    // Returns what went wrong, or null.
    internal string? Say(string text)
    {
        if(Clean(text) is not {} clean)return $"Write a message of up to {MaxText:N0} characters.";
        lock(sync)
        {
            if(lines.Count(l=>l.Mine&&!l.Done)>=MaxWaiting)return "Too many messages are still waiting to be delivered.";
            try{Store([..lines,new(Guid.NewGuid().ToString("N"),DateTimeOffset.Now,true,clean)]);}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or CryptographicException){return "The message could not be saved.";}
        }
        Changed?.Invoke();
        return null;
    }
    // Saves before returning, so the other side may be told that it arrived.
    internal void Receive(string? id,DateTimeOffset? time,string? text)
    {
        if(id is not {Length:32}||!id.All(char.IsAsciiHexDigit)||time==null||Clean(text) is not {} clean)throw new InvalidDataException("Invalid chat message.");
        ChatLine line=new(id,time.Value>DateTimeOffset.Now?DateTimeOffset.Now:time.Value,false,clean);
        lock(sync)
        {
            // It came before, but the confirmation got lost.
            if(lines.Any(l=>l.Id==id))return;
            Store([..lines,line]);
        }
        Changed?.Invoke();
        Arrived?.Invoke(line);
    }
    internal void Delivered(string id)=>Finish(l=>l.Mine&&l.Id==id);
    internal void MarkRead()=>Finish(l=>!l.Mine);
    void Finish(Func<ChatLine,bool> which)
    {
        lock(sync)
        {
            if(!lines.Any(l=>!l.Done&&which(l)))return;
            Store([..lines.Select(l=>!l.Done&&which(l)?l with{Done=true}:l)]);
        }
        Changed?.Invoke();
    }
    void Store(ChatLine[] next)
    {
        // The oldest go first, but never one that still has to be delivered or read.
        for(int extra=next.Length-MaxLines;extra>0;extra--)
        {
            int at=Array.FindIndex(next,l=>l.Done);
            if(at<0)break;
            next=[..next[..at],..next[(at+1)..]];
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file+".new",seal(JsonSerializer.SerializeToUtf8Bytes(next)));
        File.Move(file+".new",file,true);
        lines=next;
    }
}

// The Controller's identity is sealed while Lantern is locked, so chat uses a key of its own.
// The identity signs that key once. The key is good for chat only, because sessions and
// pairing accept nothing but the identity itself.
internal static class ChatProof
{
    internal const string Subject="CN=Lantern-Chat";
    internal static byte[] Text(string chatPin)=>[.."Lantern chat key v1\0"u8,..Convert.FromHexString(chatPin)];
    internal static ChatHello Sign(X509Certificate2 identity,string chatPin)
    {
        using var key=identity.GetRSAPrivateKey()??throw new CryptographicException();
        return new(ChatWire.Version,identity.RawData,key.SignData(Text(chatPin),HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1));
    }
    internal static bool Genuine(ChatHello hello,string chatPin,string controllerPin,Func<X509Certificate2,bool>? lasts=null)
    {
        // Only the certificate confirmed during pairing is ever parsed.
        if(hello is not {Issuer.Length:>0,Signature.Length:>0}||
            !Convert.ToHexString(SHA256.HashData(hello.Issuer)).Equals(controllerPin,StringComparison.OrdinalIgnoreCase))return false;
        try
        {
            using var issuer=new X509Certificate2(hello.Issuer);
            using var key=issuer.GetRSAPublicKey();
            return key!=null&&(lasts==null||lasts(issuer))&&key.VerifyData(Text(chatPin),hello.Signature,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        }
        catch(CryptographicException){return false;}
    }
}

internal static class ChatWire
{
    // The Controller's firewall rule for sessions already covers this port. Pairing's Monitor uses it
    // too, so the Controller closes chat while the pairing window is open.
    internal static int Port=42868; // Only the pairing tests move it.
    internal const int Version=1,Limit=64*1024;
    internal const int MaxPicture=40_000; // Fits the limit as text
    internal static bool IsPicture(byte[]? bytes)=>bytes is {Length:>4 and <=MaxPicture}&&bytes[0]==0xFF&&bytes[1]==0xD8&&bytes[2]==0xFF;
    internal static async Task Write<T>(Stream stream,T body,CancellationToken ct)
    {
        var payload=JsonSerializer.SerializeToUtf8Bytes(body);
        var packet=new byte[4+payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(packet,payload.Length);
        payload.CopyTo(packet,4);
        await stream.WriteAsync(packet,ct);
        await stream.FlushAsync(ct);
    }
    internal static async Task<T> Read<T>(Stream stream,CancellationToken ct,int limit=Limit)
    {
        var header=new byte[4];
        await stream.ReadExactlyAsync(header,ct);
        int size=BinaryPrimitives.ReadInt32BigEndian(header);
        if(size<1||size>limit)throw new InvalidDataException("Invalid chat message.");
        var payload=new byte[size];
        await stream.ReadExactlyAsync(payload,ct);
        return JsonSerializer.Deserialize<T>(payload)??throw new InvalidDataException("Invalid chat message.");
    }
    // Both sides run this until the connection ends. One message is under way at a time in each
    // direction, and it counts as delivered only after the other side has saved it.
    // Only the workstation offers a picture, and only the Controller takes one.
    internal static async Task Talk(Stream stream,ChatLog log,CancellationToken ct,Action<byte[]>? take=null,Func<byte[]?>? offer=null,string had="",Action<HealthFacts>? heard=null,Func<HealthFacts?>? tell=null)
    {
        using var end=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var writing=new SemaphoreSlim(1,1);
        var wake=new SemaphoreSlim(1);
        void Wake()=>wake.Release();
        async Task Put(ChatFrame frame)
        {
            await writing.WaitAsync(end.Token);
            try{await Write(stream,frame,end.Token);}finally{writing.Release();}
        }
        async Task Send()
        {
            string? last=null;
            while(true)
            {
                await wake.WaitAsync(end.Token);
                if(log.NextWaiting is not {} next||next.Id==last)continue;
                last=next.Id;
                await Put(new(next.Id,next.Time,next.Text));
            }
        }
        async Task Hear()
        {
            while(true)
            {
                var frame=await Read<ChatFrame>(stream,end.Token);
                if(frame.Ack is {} id){log.Delivered(id);continue;}
                if(frame.Picture is {} picture)
                {
                    if(take==null||!IsPicture(picture))throw new InvalidDataException("Unexpected picture.");
                    take(picture);continue;
                }
                if(frame.Health is {} health)
                {
                    if(heard==null||health.Checked() is not {} facts)throw new InvalidDataException("Unexpected reading.");
                    heard(facts);continue;
                }
                log.Receive(frame.Id,frame.Time,frame.Text);
                await Put(new(Ack:frame.Id));
            }
        }
        async Task Show()
        {
            byte[]? last=null;
            HealthFacts? told=null;
            while(true)
            {
                if(tell?.Invoke() is {} facts&&!ReferenceEquals(facts,told)){told=facts;await Put(new(Health:facts));}
                if(offer?.Invoke() is {} now&&!ReferenceEquals(now,last))
                {
                    last=now;
                    string digest=Convert.ToHexString(SHA256.HashData(now));
                    if(digest!=had){had=digest;await Put(new(Picture:now));}
                }
                await Task.Delay(1000,end.Token);
            }
        }
        log.Changed+=Wake;
        try
        {
            Task send=Send(),hear=Hear(),show=Show();
            var first=await Task.WhenAny(send,hear,show);
            end.Cancel();
            try{await Task.WhenAll(send,hear,show);}catch(Exception){} // The first one tells why it ended.
            await first;
        }
        finally{log.Changed-=Wake;}
    }
}
