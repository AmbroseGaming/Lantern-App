using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Lantern;

// Status only. A check-in shows that a paired PC is running. It never opens a session,
// carries a command or grants anything, so it also works while the Controller is locked.
//
//   Workstation  "LHQ1"  I am here (to the Controller's last address, and now and then the subnet)
//   Controller   "LHP1"  prove it, with a fresh random number
//   Workstation  "LHB1"  state, signed with the paired identity
//
// The Workstation speaks first, so it needs no open port. The fresh number stops anyone
// from making a PC look alive by repeating an old packet.
internal enum AgentState : byte { Ready=0, Paused=1 }

internal static class Probes
{
    internal const int NonceSize=16,Size=52;
    internal static int Port=42867; // Only the pairing tests move it.
    // Names both identities without showing them. This is not proof of identity.
    internal static byte[] Packet(ReadOnlySpan<byte> magic,ReadOnlySpan<byte> nonce,string from,string to)
    {
        var packet=new byte[Size];
        magic.CopyTo(packet);nonce.CopyTo(packet.AsSpan(4));
        byte[] text=[..nonce,..Convert.FromHexString(from),..Convert.FromHexString(to)];
        SHA256.HashData(text,packet.AsSpan(20));
        return packet;
    }
    internal static bool Matches(ReadOnlySpan<byte> packet,ReadOnlySpan<byte> magic,string from,string to)=>
        packet.Length==Size&&packet[..4].SequenceEqual(magic)&&packet.SequenceEqual(Packet(magic,packet.Slice(4,NonceSize),from,to));
}

internal static class CheckInProof
{
    // magic 4, challenge 16, state 1, certificate length 2, certificate, signature
    const int Head=23;
    internal const int MaxSize=1400;
    static byte[] Text(ReadOnlySpan<byte> head,string station,string controller)=>
        [.."Lantern check-in v1\0"u8,..head,..Convert.FromHexString(station),..Convert.FromHexString(controller)];
    internal static byte[] Sign(X509Certificate2 identity,ReadOnlySpan<byte> challenge,string controller,AgentState state)
    {
        byte[] cert=identity.RawData;
        var head=new byte[Head];
        "LHB1"u8.CopyTo(head);challenge.CopyTo(head.AsSpan(4));
        head[20]=(byte)state;
        head[21]=(byte)(cert.Length>>8);head[22]=(byte)cert.Length;
        using var key=identity.GetRSAPrivateKey()??throw new CryptographicException();
        var signature=key.SignData(Text(head,Convert.ToHexString(SHA256.HashData(cert)),controller),HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        byte[] packet=[..head,..cert,..signature];
        return packet.Length<=MaxSize?packet:throw new CryptographicException("Identity is too large for a check-in.");
    }
    internal static AgentState? Verify(ReadOnlySpan<byte> packet,ReadOnlySpan<byte> challenge,string station,string controller)
    {
        if(packet.Length is <=Head or >MaxSize||!packet[..4].SequenceEqual("LHB1"u8)||!packet.Slice(4,Probes.NonceSize).SequenceEqual(challenge))return null;
        int length=packet[21]<<8|packet[22];
        if(length==0||length>=packet.Length-Head||packet[20]>(byte)AgentState.Paused)return null;
        var cert=packet.Slice(Head,length).ToArray();
        // Only the certificate confirmed during pairing is ever parsed.
        if(!Convert.ToHexString(SHA256.HashData(cert)).Equals(station,StringComparison.OrdinalIgnoreCase))return null;
        try
        {
            using var identity=new X509Certificate2(cert);
            using var key=identity.GetRSAPublicKey();
            if(key==null||!key.VerifyData(Text(packet[..Head],station,controller),packet[(Head+length)..],HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))return null;
        }
        catch(CryptographicException){return null;}
        return (AgentState)packet[20];
    }
}

#if WORKSTATION
internal static class CheckIn
{
    internal static readonly TimeSpan Interval=TimeSpan.FromSeconds(5);
    // Where the Controller may be. The subnet broadcast finds it after an address change.
    internal static List<(LocalAddress Local,IPAddress Target)> Places(IPAddress remote,bool search,bool loopback)
    {
        var tries=new List<(LocalAddress Local,IPAddress Target)>();
        foreach(var local in LocalAddress.Available().Where(a=>IPAddress.IsLoopback(a.Address)==loopback))
        {
            if(local.Permits(remote))tries.Add((local,remote));
            if(!search||loopback)continue;
            var ip=local.Address.GetAddressBytes();
            var mask=local.Mask.GetAddressBytes();
            for(int i=0;i<4;i++)ip[i]=(byte)(ip[i]|~mask[i]);
            tries.Add((local,new IPAddress(ip)));
        }
        return tries;
    }
    // Returns where the Controller answered, or null.
    internal static async Task<IPAddress?> Once(X509Certificate2 identity,KnownPeer controller,AgentState state,bool search,CancellationToken ct,bool loopback=false,int port=0)
    {
        if(port==0)port=Probes.Port;
        string self=Convert.ToHexString(SHA256.HashData(identity.RawData));
        async Task<IPAddress?> Say(LocalAddress local,IPAddress target)
        {
            using var udp=new UdpClient(new IPEndPoint(local.Address,0)){EnableBroadcast=true};
            using var wait=CancellationTokenSource.CreateLinkedTokenSource(ct);
            wait.CancelAfter(1500);
            try
            {
                await udp.SendAsync(Probes.Packet("LHQ1"u8,RandomNumberGenerator.GetBytes(Probes.NonceSize),self,controller.Pin),new IPEndPoint(target,port),wait.Token);
                while(true)
                {
                    var asked=await udp.ReceiveAsync(wait.Token);
                    if(asked.RemoteEndPoint.Port!=port||!local.Permits(asked.RemoteEndPoint.Address)||
                        !Probes.Matches(asked.Buffer,"LHP1"u8,controller.Pin,self))continue;
                    await udp.SendAsync(CheckInProof.Sign(identity,asked.Buffer.AsSpan(4,Probes.NonceSize),controller.Pin,state),asked.RemoteEndPoint,wait.Token);
                    return asked.RemoteEndPoint.Address;
                }
            }
            // Nobody is listening. The Controller is closed, busy pairing or away.
            catch(Exception ex)when(!ct.IsCancellationRequested&&ex is OperationCanceledException or SocketException){return null;}
        }
        return (await Task.WhenAll(Places(IPAddress.Parse(controller.Address),search,loopback).Select(p=>Say(p.Local,p.Target)))).FirstOrDefault(a=>a!=null);
    }
}
#endif
