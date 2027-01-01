using System.Buffers.Binary;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;

namespace Lantern;

// This status channel never carries jobs. A heartbeat does not authorize any operation.
internal enum LinkState { Waiting, Online, Interrupted, MissingInterface }
internal sealed record LinkReport(LinkState State,DateTimeOffset? LastSeen,int Connections,long Pulses);

internal sealed partial class PairLink
{
    static readonly TimeSpan PulseInterval=TimeSpan.FromSeconds(5);
    static readonly TimeSpan ContactLimit=TimeSpan.FromSeconds(30);
    sealed class AddressMissing : IOException { }
    static int StatusPort=42868;

    public async Task Watch(LocalAddress local,KnownPeer peer,Action<LinkReport> report,CancellationToken ct)
    {
        int connections=0;
        long pulses=0;
        DateTimeOffset? last=null;
        report(new(LinkState.Waiting,null,0,0));
        while(true)
        {
            ct.ThrowIfCancellationRequested();
            bool first=true;
            try
            {
                await Exchange(local,peer,false,ct,null,()=>
                {
                    ct.ThrowIfCancellationRequested();
                    if(first){connections++;first=false;}
                    last=DateTimeOffset.Now;
                    report(new(LinkState.Online,last,connections,++pulses));
                });
            }
            catch(Exception e) when(e is IOException or OperationCanceledException ||
                e is SocketException s && s.SocketErrorCode is not (SocketError.AddressAlreadyInUse or SocketError.AccessDenied))
            {
                ct.ThrowIfCancellationRequested();
                var state=e is AddressMissing or SocketException {SocketErrorCode:SocketError.AddressNotAvailable}
                    ? LinkState.MissingInterface : LinkState.Interrupted;
                report(new(state,last,connections,pulses));
                await Task.Delay(TimeSpan.FromSeconds(3),ct);
            }
        }
    }

    static async Task Heartbeats(SslStream stream,Action pulse,CancellationToken ct)
    {
        // Fixed-size, versioned ping and reply. TLS authenticates each new session.
        var packet=new byte[12];
        byte[] expected=new byte[12];
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ContactLimit);
        var token=limit.Token;
        for(long sequence=1;;sequence=checked(sequence+1))
        {
            "LPS1"u8.CopyTo(expected);
            BinaryPrimitives.WriteInt64BigEndian(expected.AsSpan(4),sequence);
#if WORKSTATION
            await stream.WriteAsync(expected,token);
            expected[2]=(byte)'R';
            await stream.ReadExactlyAsync(packet,token);
            if(!packet.AsSpan().SequenceEqual(expected))throw new AuthenticationException("Invalid status reply.");
#else
            await stream.ReadExactlyAsync(packet,token);
            if(!packet.AsSpan().SequenceEqual(expected))throw new AuthenticationException("Invalid status check.");
            packet[2]=(byte)'R';
            await stream.WriteAsync(packet,token);
#endif
            token.ThrowIfCancellationRequested();
            limit.CancelAfter(ContactLimit);
            pulse();
#if WORKSTATION
            await Task.Delay(PulseInterval,token);
#else
            // Bound work from a paired sender that transmits too quickly.
            await Task.Delay(250,token);
#endif
        }
    }
}

