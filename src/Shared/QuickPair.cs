using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Authentication.ExtendedProtection;
using System.Security.Cryptography;
using System.Text;

namespace Lantern;

internal sealed partial class PairLink
{
    // UDP locates an untrusted candidate. It never carries a comparison number.
    internal async Task<KnownPeer> Discover(bool samePC,Confirm confirm,CancellationToken token,Action? ready=null,TimeSpan? life=null,Action<KnownPeer>? older=null)
    {
        Stage="local discovery";
        var locals=LocalAddress.Available().Where(a=>IPAddress.IsLoopback(a.Address)==samePC).ToArray();
        if(locals.Length==0)throw new InvalidDataException("No local network found. Check the network connection.");
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(token);
        var ct=cancel.Token;
#if WORKSTATION
        async Task<(LocalAddress,KnownPeer)?> Probe(LocalAddress local)
        {
            try
            {
                using var udp=new UdpClient(new IPEndPoint(local.Address,0)){EnableBroadcast=true};
                var ip=local.Address.GetAddressBytes();
                var mask=local.Mask.GetAddressBytes();
                if(!samePC)for(int i=0;i<4;i++)ip[i]=(byte)(ip[i]|~mask[i]);
                var dest=new IPEndPoint(new IPAddress(ip),Port);
                string nonce=Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
                var question=Encoding.ASCII.GetBytes("LD3 "+nonce+" "+Code(local));
                // Lantern before 0.36.0 pairs in another way and stays silent. It answers only its own question.
                string oldNonce=Asker+nonce[Asker.Length..];
                var oldQuestion=Encoding.ASCII.GetBytes("LD2 "+oldNonce+" "+Code(local));
                for(int round=0;;round++)
                {
                    await udp.SendAsync(question,dest,ct);
                    if(round>0&&older!=null)await udp.SendAsync(oldQuestion,dest,ct);
                    using var window=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    window.CancelAfter(1800);
                    try
                    {
                        while(true)
                        {
                            var answer=await udp.ReceiveAsync(window.Token);
                            if(answer.RemoteEndPoint.Port!=Port||answer.Buffer.Length>260)continue;
                            if(Encoding.ASCII.GetString(answer.Buffer).Split(' ') is not [var kind,var challenge,var code])continue;
                            bool old=kind=="LA2"&&challenge==oldNonce;
                            if(!old&&(kind!="LA3"||challenge!=nonce))continue;
                            KnownPeer candidate;
                            try{candidate=Parse(code,local);}catch(InvalidDataException){continue;}
                            if(candidate.Address!=answer.RemoteEndPoint.Address.ToString())continue;
                            if(!old)return (local,candidate);
                            older?.Invoke(candidate);
                        }
                    }
                    catch(OperationCanceledException) when(!ct.IsCancellationRequested){}
                }
            }
            catch(SocketException){return null;}
        }
        var probes=locals.Select(Probe).ToList();
        try
        {
            while(probes.Count>0)
            {
                var done=await Task.WhenAny(probes);
                probes.Remove(done);
                if(await done is not {} picked)continue;
                cancel.Cancel();
                await Exchange(picked.Item1,picked.Item2,true,token,null,null,null,confirm,life);
                return picked.Item2;
            }
            throw new InvalidDataException("Discovery failed. Check network and firewall access.");
        }
        finally{cancel.Cancel();}
#else
        using var socket=new UdpClient(AddressFamily.InterNetwork);
        socket.ExclusiveAddressUse=true;
        socket.Client.Bind(new IPEndPoint(samePC?IPAddress.Loopback:IPAddress.Any,Port));
        ready?.Invoke();
        while(true)
        {
            var packet=await socket.ReceiveAsync(ct);
            if(packet.Buffer.Length>260)continue;
            var addr=packet.RemoteEndPoint.Address;
            var matches=locals.Where(l=>l.Permits(addr)).ToArray();
            if(matches.Length!=1)continue;
            var local=matches[0];
            if(Encoding.ASCII.GetString(packet.Buffer).Split(' ') is not [("LD3" or "LD2") and var kind,var nonce,var code]||
                nonce.Length!=32||!nonce.All(Uri.IsHexDigit))continue;
            KnownPeer peer;
            try{peer=Parse(code,local);}catch(InvalidDataException){continue;}
            if(peer.Address!=addr.ToString())continue;
            if(kind=="LD2")
            {
                // A Workstation before 0.36.0. A newer one that looks for an old Controller marks its question.
                if(!nonce.StartsWith(Asker,StringComparison.Ordinal))older?.Invoke(peer);
                continue;
            }
            var response=Encoding.ASCII.GetBytes("LA3 "+nonce+" "+Code(local));
            void Announce()=>socket.Send(response,response.Length,packet.RemoteEndPoint);
            // The Workstation may have given up in the meantime. Then listen for the next question.
            try{await Exchange(local,peer,true,ct,Announce,null,null,confirm,life);}
            catch(NoCaller){Stage="local discovery";continue;}
            return peer;
        }
#endif
    }

    // Marks the old question when a new Workstation asks it.
    const string Asker="0000000000";
    // Both directions against a stand-in for the older side, over loopback and away from Lantern's own ports.
    internal static async Task CheckOlder()
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Older Lantern: "+what);}
        var dir=Directory.CreateTempSubdirectory();
        int before=Port;
        try
        {
            using var link=new PairLink(dir.FullName);
            using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(20));
            string code=$"LP1/{Other}/127.0.0.1/OLD-PC/{new string('A',64)}";
            var seen=new TaskCompletionSource<KnownPeer>(TaskCreationOptions.RunContinuationsAsynchronously);
            int count=0;
            void Older(KnownPeer p){Interlocked.Increment(ref count);seen.TrySetResult(p);}
            using var udp=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
            int mine=((IPEndPoint)udp.Client.LocalEndPoint!).Port;
#if WORKSTATION
            Port=mine;
            var search=link.Discover(true,(_,_,_,_)=>Task.CompletedTask,limit.Token,older:Older);
            while(true)
            {
                var asked=await udp.ReceiveAsync(limit.Token);
                // The old Controller knows only this question.
                if(Encoding.ASCII.GetString(asked.Buffer).Split(' ') is not ["LD2",{Length:32} nonce,_])continue;
                await udp.SendAsync(Encoding.ASCII.GetBytes("LA2 "+nonce+" "+code),asked.RemoteEndPoint,limit.Token);
                break;
            }
#else
            using(var free=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))Port=((IPEndPoint)free.Client.LocalEndPoint!).Port;
            var search=link.Discover(true,(_,_,_,_)=>Task.CompletedTask,limit.Token,older:Older);
            var to=new IPEndPoint(IPAddress.Loopback,Port);
            // A newer Workstation that asks the old question comes first, and must not count.
            await udp.SendAsync(Encoding.ASCII.GetBytes("LD2 "+Asker+new string('B',22)+" "+code.Replace("OLD-PC","NEW-PC")),to,limit.Token);
            await udp.SendAsync(Encoding.ASCII.GetBytes("LD2 "+new string('C',32)+" "+code),to,limit.Token);
#endif
            var found=await seen.Task.WaitAsync(limit.Token);
            Require(found.Name=="OLD-PC"&&count==1,"names the PC once");
            Require(!search.IsCompleted&&link.Peers.Length==0,"keeps searching and trusts nothing");
            limit.Cancel();
            try{await search;}catch(OperationCanceledException){}
        }
        finally{Port=before;dir.Delete(true);}
    }

    // The digits stay valid this long, so one person can walk from one PC to the other.
    internal static readonly TimeSpan NumberLife=TimeSpan.FromMinutes(10);
    const byte Same=91;
    const int Secret=32;
    static byte[] Promise(byte[] secret)=>SHA256.HashData([.."Lantern pairing v3 promise\0"u8,..secret]);
    // Six digits from this one connection. The Workstation promises its random part before it sees the
    // Controller's part, so somebody in between cannot try connections until the digits happen to match.
    static string Digits(byte[] session,byte[] station,byte[] controller)
    {
        byte[] text=[.."Lantern pairing v3 number\0"u8,..station,..controller];
        var hash=HMACSHA256.HashData(session,text);
        return (BinaryPrimitives.ReadUInt64BigEndian(hash)%1000000).ToString("D6",System.Globalization.CultureInfo.InvariantCulture);
    }
    static async Task ConfirmNumbers(SslStream tls,Socket socket,KnownPeer peer,Confirm confirm,CancellationToken ct,TimeSpan life)
    {
        using var binding=tls.TransportContext?.GetChannelBinding(ChannelBindingKind.Unique);
        if(binding==null||binding.IsInvalid||binding.Size is <33 or >2048)
            throw new AuthenticationException("No TLS channel binding.");
        // Windows SEC_CHANNEL_BINDINGS stores the application data length and offset at 24 and 28.
        var ptr=binding.DangerousGetHandle();
        int len=Marshal.ReadInt32(ptr,24),offset=Marshal.ReadInt32(ptr,28);
        if(len<12||offset<32||len>binding.Size-offset)throw new AuthenticationException("Invalid TLS binding.");
        byte[] session=new byte[len];
        Marshal.Copy(ptr+offset,session,0,len);
        GC.KeepAlive(binding);
        byte[] mine=RandomNumberGenerator.GetBytes(Secret),theirs=new byte[Secret];
        string number;
        using(var quick=CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            quick.CancelAfter(TimeSpan.FromSeconds(15));
#if WORKSTATION
            await tls.WriteAsync(Promise(mine),quick.Token);
            await tls.ReadExactlyAsync(theirs,quick.Token);
            await tls.WriteAsync(mine,quick.Token);
            number=Digits(session,mine,theirs);
#else
            byte[] promise=new byte[32];
            await tls.ReadExactlyAsync(promise,quick.Token);
            await tls.WriteAsync(mine,quick.Token);
            await tls.ReadExactlyAsync(theirs,quick.Token);
            if(!CryptographicOperations.FixedTimeEquals(promise,Promise(theirs)))throw new AuthenticationException("Broken promise.");
            number=Digits(session,theirs,mine);
#endif
        }
        CryptographicOperations.ZeroMemory(session);
        // Either PC may confirm first. Closing or canceling on one PC ends the wait on the other.
        using var over=CancellationTokenSource.CreateLinkedTokenSource(ct);
        over.CancelAfter(life);
        var agreed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool gone=false,confirmed=false;
        async Task Hear()
        {
            byte[] answer=new byte[1];
            try
            {
                await tls.ReadExactlyAsync(answer,over.Token);
                if(answer[0]!=Same)throw new IOException();
                agreed.TrySetResult();
                // The other PC says nothing more until this one has confirmed, so anything readable means that it left.
                while(!Volatile.Read(ref confirmed))
                {
                    if(socket.Poll(0,SelectMode.SelectRead))throw new IOException();
                    await Task.Delay(300,over.Token);
                }
            }
            catch(OperationCanceledException){}
            catch(Exception ex)when(ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
            {
                if(Volatile.Read(ref confirmed)&&agreed.Task.IsCompleted)return;
                gone=true;
                over.Cancel();
            }
        }
        var hearing=Hear();
        try
        {
            await confirm(peer,number,agreed.Task,over.Token);
            over.Token.ThrowIfCancellationRequested();
            Volatile.Write(ref confirmed,true);
            await tls.WriteAsync(new[]{Same},over.Token);
            await agreed.Task.WaitAsync(over.Token);
            await hearing;
        }
        catch(Exception ex)when(over.IsCancellationRequested&&!ct.IsCancellationRequested&&ex is OperationCanceledException or IOException)
        {
            throw new InvalidDataException(gone?"The other PC canceled or closed the connection. Start again on both PCs.":"The digits expired. Start again on both PCs.");
        }
        finally
        {
            over.Cancel();
            await hearing;
        }
    }
}

// Shows the digits and returns once the person says that they match. The task completes when the other PC confirmed.
internal delegate Task Confirm(KnownPeer peer,string number,Task other,CancellationToken ct);
