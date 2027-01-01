using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Lantern;

// What the tray app shows. The service sends a new one after every change.
internal sealed record ChatView(string? Controller,bool Online,ChatLine[] Lines,string? Problem=null);
internal sealed record ChatSay(string? Text=null,bool Read=false,byte[]? Picture=null);
internal sealed record ChatCall(X509Certificate2 Identity,KnownPeer Controller,IPAddress? Address);

// The service's side of chat. It keeps one connection to the paired Controller, and dials only
// after that Controller has answered a check-in. People on this PC reach it through the local pipe.
internal sealed class ChatDesk(string folder,Func<ChatCall?> now,bool loopback=false,int port=0,Func<HealthFacts>? probe=null)
{
    const int Shown=200;
    readonly object sync=new();
    ChatLog? log;
    string logPin="";
    volatile bool online;
    internal bool Online=>online;
    volatile byte[]? picture; // The wallpaper of whoever is signed in. The service passes it on and never opens it.
    volatile HealthFacts? facts; // How full, warm and healthy the drives are, read every few minutes
    // Each new connection starts with the last reading. A drive that hangs holds up only this.
    internal async Task Measure(CancellationToken ct)
    {
        while(true)
        {
            try{facts=await Task.Run(probe??HealthProbe.Read,ct).WaitAsync(ct);}
            catch(Exception ex)when(!ct.IsCancellationRequested&&ex is not OutOfMemoryException){}
            await Task.Delay(TimeSpan.FromMinutes(5),ct);
        }
    }
    int revision;
    void Moved()=>Interlocked.Increment(ref revision);
    // Each Controller has its own conversation, so a new one never sees the old messages.
    ChatLog? Current()
    {
        if(now() is not {} call)return null;
        lock(sync)
        {
            if(logPin==call.Controller.Pin)return log;
            var next=new ChatLog(Path.Combine(folder,$"chat-{call.Controller.Pin[..16]}.json"));
            next.Changed+=Moved;
            log=next;logPin=call.Controller.Pin;
            return log;
        }
    }

    internal async Task Run(CancellationToken ct)
    {
        long next=0;
        int pause=0;
        while(true)
        {
            await Task.Delay(500,ct);
            if(Environment.TickCount64<next||now() is not {Address:{} address} call)continue;
            bool met=false;
            try{if(Current() is {} chat)await Connect(call,address,chat,()=>met=true,ct);}
            catch(Exception ex)when(!ct.IsCancellationRequested&&ex is not OutOfMemoryException){}
            finally{if(online){online=false;Moved();}}
            // An older Controller, or one without its chat key yet, answers check-ins but not this.
            pause=met?2000:Math.Clamp(pause*2,4000,30_000);
            next=Environment.TickCount64+pause;
        }
    }
    async Task Connect(ChatCall call,IPAddress address,ChatLog chat,Action met,CancellationToken ct)
    {
        var local=LocalAddress.Available().FirstOrDefault(a=>IPAddress.IsLoopback(a.Address)==loopback&&a.Permits(address));
        if(local==null)return;
        using var c=CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var tcp=new TcpClient(new IPEndPoint(local.Address,0));
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(c.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        await tcp.ConnectAsync(address,port==0?ChatWire.Port:port,limit.Token);
        LocalTrust.KeepAlive(tcp.Client);
        using var tls=new SslStream(tcp.GetStream(),false,(_,cert,_,_)=>cert is X509Certificate2 x&&
            x.Subject==ChatProof.Subject&&Lasting.Lasts(x,null));
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost="Lantern-Chat",
            ClientCertificates=new X509CertificateCollection{call.Identity},EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
            AllowTlsResume=false,CertificateChainPolicy=LocalTrust.Policy()},limit.Token);
        // Nothing is sent until the paired Controller's own signature vouches for this key.
        var hello=await ChatWire.Read<ChatHello>(tls,limit.Token);
        string? pin=tls.RemoteCertificate?.GetCertHashString(HashAlgorithmName.SHA256);
        if(!tls.IsMutuallyAuthenticated||pin==null||!ChatProof.Genuine(hello,pin,call.Controller.Pin,c=>Lasting.Lasts(c,call.Controller.Renewed)))throw new AuthenticationException();
        await ChatWire.Write(tls,new ChatHello(ChatWire.Version),limit.Token);
        if(hello.Version!=ChatWire.Version)return;
        limit.CancelAfter(Timeout.InfiniteTimeSpan);
        met();
        online=true;Moved();
        var watch=Watch();
        try{await ChatWire.Talk(tls,chat,c.Token,null,hello.Picture==null?null:()=>picture,hello.Picture??"",null,hello.Health?()=>facts:null);}
        finally{c.Cancel();await watch;}
        // Changing the Controller on this PC ends chat too.
        async Task Watch()
        {
            try
            {
                while(now() is {} still&&still.Controller.Pin==call.Controller.Pin)await Task.Delay(300,c.Token);
                c.Cancel();
            }
            catch(OperationCanceledException){}
        }
    }

    // One tray app on the local pipe. It gets the conversation now and after every change.
    internal async Task Serve(Stream pipe,CancellationToken ct)
    {
        using var end=CancellationTokenSource.CreateLinkedTokenSource(ct);
        string? problem=null;
        async Task Show()
        {
            (int,bool,string?,string?)? last=null;
            while(true)
            {
                var chat=Current();
                var call=now();
                var state=(Volatile.Read(ref revision),online,call?.Controller.Pin,problem);
                if(last!=state)
                {
                    last=state;
                    await ChatWire.Write(pipe,new ChatView(call?.Controller.Name,online,chat==null?[]:[..chat.Lines.TakeLast(Shown)],problem),end.Token);
                }
                await Task.Delay(200,end.Token);
            }
        }
        async Task Hear()
        {
            while(true)
            {
                var say=await ChatWire.Read<ChatSay>(pipe,end.Token);
                var chat=Current();
                if(say.Read)chat?.MarkRead();
                if(ChatWire.IsPicture(say.Picture))picture=say.Picture;
                if(say.Text is {} text)problem=chat==null?"No Controller is set up on this PC.":chat.Say(text);
            }
        }
        Task show=Show(),hear=Hear();
        await Task.WhenAny(show,hear);
        end.Cancel();
        try{await Task.WhenAll(show,hear);}catch(Exception ex)when(ex is not OutOfMemoryException){}
    }
}
