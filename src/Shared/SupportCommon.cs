using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Lantern;

internal static class TemporaryIdentity
{
    public static X509Certificate2 Create(string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(12));
        // Windows Schannel uses the imported key until the certificate is disposed.
        return new X509Certificate2(certificate.Export(X509ContentType.Pfx));
    }
}

internal static class LocalTrust
{
    // Lantern trusts only the exact certificate confirmed during pairing. A LAN-only
    // connection must not depend on reaching a public certificate authority.
    internal static X509ChainPolicy Policy()=>new()
    {
        TrustMode=X509ChainTrustMode.CustomRootTrust,
        DisableCertificateDownloads=true,
        RevocationMode=X509RevocationMode.Offline
    };
    // Notice a peer that lost power instead of waiting on a dead connection.
    internal static void KeepAlive(Socket socket)
    {
        socket.SetSocketOption(SocketOptionLevel.Socket,SocketOptionName.KeepAlive,true);
        socket.SetSocketOption(SocketOptionLevel.Tcp,SocketOptionName.TcpKeepAliveTime,10);
        socket.SetSocketOption(SocketOptionLevel.Tcp,SocketOptionName.TcpKeepAliveInterval,3);
        socket.SetSocketOption(SocketOptionLevel.Tcp,SocketOptionName.TcpKeepAliveRetryCount,5);
    }
}

internal record LocalAddress(IPAddress Address, IPAddress Mask, string? AdapterId=null)
{
    static bool Private(IPAddress ip) => ip.GetAddressBytes() is [10,_,_,_] or
        [172, >=16 and <=31,_,_] or [192,168,_,_];

    public static IEnumerable<LocalAddress> Available()
    {
        yield return new(IPAddress.Loopback, IPAddress.Parse("255.255.255.255"));
        foreach (var card in NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211))
        foreach (var ip in card.GetIPProperties().UnicastAddresses)
            if (Private(ip.Address)) yield return new(ip.Address, ip.IPv4Mask,card.Id);
    }

    public bool Permits(IPAddress other)
    {
        if (Address.Equals(IPAddress.Loopback)) return other.Equals(IPAddress.Loopback);
        if (!Private(other) || !Private(Address) || Address.Equals(other)) return false;
        uint mask = BinaryPrimitives.ReadUInt32BigEndian(Mask.GetAddressBytes());
        uint delta = BinaryPrimitives.ReadUInt32BigEndian(Address.GetAddressBytes()) ^
                     BinaryPrimitives.ReadUInt32BigEndian(other.GetAddressBytes());
        return mask != 0 && (delta & mask) == 0;
    }

    public override string ToString() => Address.Equals(IPAddress.Loopback) ? "This PC only" : Address.ToString();
}



