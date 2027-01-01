using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Lantern;

// Only the local safety lab uses this transport. No machine inventory crosses it.
internal static class PairingLab
{
    sealed class TestClock : TimeProvider
    {
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public long Ticks;
        public override long GetTimestamp() => Ticks;
    }

    public static async Task Run(Action<string> passed)
    {
        using var controller = TemporaryIdentity.Create("localhost");
        using var client = TemporaryIdentity.Create("test-client");
        var clock = new TestClock();
        var dir = Directory.CreateTempSubdirectory("LanternLab-");
        string file = Path.Combine(dir.FullName, "client.json");
        string local = Path.Combine(dir.FullName, "offline.json");
        try
        {
            void Check(bool ok, string label)
            {
                if (!ok) throw new InvalidOperationException(label);
                passed(label);
            }
            string pin = SafetyGate.Fingerprint(controller);
            var gate = SafetyGate.Enroll(file, pin, clock);
            var generation = gate.State.Generation;
            Check(!gate.Active, "New enrollment starts suspended");
            bool duplicate = false;
            try { SafetyGate.Enroll(file, pin, clock); } catch (IOException) { duplicate = true; }
            Check(duplicate, "Duplicate enrollment refused");
            await Exchange(controller, client, gate);
            Check(gate.Active, "Mutual TLS and first heartbeat");
            Check(!gate.Renew(pin, generation, gate.Challenge, 1), "Duplicate heartbeat rejected");
            clock.Ticks = SafetyGate.Lifetime.Ticks - 1;
            Check(gate.Active, "Lease valid just before deadline");
            clock.Ticks++;
            Check(!gate.Active, "Lease expires at 30 seconds");
            foreach (var mismatch in new[] { Mismatch.Controller, Mismatch.Client })
            {
                var fresh = new SafetyGate(file,clock);
                bool refused = await Exchange(controller, client, fresh, mismatch);
                Check(refused && !fresh.Active, $"Unapproved {mismatch.ToString().ToLowerInvariant()} rejected");
            }
            var reboot = new SafetyGate(file,clock);
            Check(!reboot.Active && !reboot.Renew(pin,generation,gate.Challenge,2), "Old session rejected after restart");
            await Exchange(controller, client, reboot, lockCheck: Check);
            var locked = new SafetyGate(file,clock);
            Check(!reboot.Active && locked.State.Locked && locked.State.Generation != generation &&
                !locked.Renew(pin,locked.State.Generation,locked.Challenge,1), "Fleet lock survives reload");
            var offline = SafetyGate.Enroll(local,pin,clock);
            offline.Disconnect();
            var disconnected = new SafetyGate(local,clock);
            Check(disconnected.State.Disconnected && !disconnected.Renew(pin,disconnected.State.Generation,
                disconnected.Challenge,1), "Local disconnect survives reload");
            File.WriteAllText(local, System.Text.Json.JsonSerializer.Serialize(new {
                disconnected.State.Peer, disconnected.State.Generation, Disconnected = false }));
            bool invalid = false;
            try { _ = new SafetyGate(local,clock); } catch (InvalidDataException) { invalid = true; }
            Check(invalid,"Incomplete enrollment fails closed");
            var blocked = SafetyGate.Enroll(Path.Combine(dir.FullName,"blocked.json"),pin,clock);
            string blockedFile = Path.Combine(dir.FullName,"blocked.json");
            try
            {
                Check(blocked.Renew(pin,blocked.State.Generation,blocked.Challenge,1), "Test lease established");
                using var held = File.Open(blockedFile, FileMode.Open, FileAccess.Read, FileShare.None);
                bool failed = false;
                try { blocked.LockFleet(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = true; }
                Check(failed && !blocked.Active && !blocked.Renew(pin,blocked.State.Generation,blocked.Challenge,2),
                    "Failed lock write suspends access in memory");
            }
            finally { File.Delete(blockedFile); }
            var home = new LocalAddress(IPAddress.Parse("192.168.0.6"),IPAddress.Parse("255.255.255.0"));
            Check(home.Permits(IPAddress.Parse("192.168.0.7")) && !home.Permits(IPAddress.Parse("192.168.1.7")) &&
                !home.Permits(IPAddress.Parse("203.0.113.2")) && !home.Permits(IPAddress.Loopback),
                "External and off-subnet addresses refused");
        }
        finally
        {
            File.Delete(file);
            File.Delete(local);
            dir.Delete();
        }
    }

    enum Mismatch { None, Client, Controller }
    static async Task<bool> Exchange(X509Certificate2 controller, X509Certificate2 client, SafetyGate gate,
        Mismatch mismatch = Mismatch.None, Action<bool,string>? lockCheck = null)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var ct = deadline.Token;
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start(1);
        using var outgoing = new TcpClient(AddressFamily.InterNetwork);
        await outgoing.ConnectAsync((IPEndPoint)listener.LocalEndpoint,ct);
        using var incoming = await listener.AcceptTcpClientAsync(ct);
        listener.Stop();
        var clientPin = mismatch == Mismatch.Client ? gate.State.Peer : SafetyGate.Fingerprint(client);
        var serverPin = mismatch == Mismatch.Controller ? clientPin : gate.State.Peer;
        bool clientRejected = false, controllerRejected = false;
        static bool Matches(X509Certificate? cert, string pin) =>
            cert is X509Certificate2 x && x.NotBefore <= DateTime.Now && x.NotAfter > DateTime.Now &&
            SafetyGate.Fingerprint(x) == pin;
        using var server = new SslStream(incoming.GetStream(),false,(_,cert,_,_) =>
        {
            clientRejected = !Matches(cert,clientPin);
            return !clientRejected;
        });
        using var peer = new SslStream(outgoing.GetStream(),false,(_,cert,_,_) =>
        {
            controllerRejected = !Matches(cert,serverPin);
            return !controllerRejected;
        });
        const SslProtocols protocols = SslProtocols.Tls12 | SslProtocols.Tls13;
        async Task Serve()
        {
            try
            {
                await server.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
                    ServerCertificate = controller, ClientCertificateRequired = true, EnabledSslProtocols = protocols
                },ct);
            }
            catch { incoming.Dispose(); throw; }
            var challenge = new byte[32];
            await server.ReadExactlyAsync(challenge,ct);
            await server.WriteAsync(challenge,ct);
            if (lockCheck == null) return;
            // The test sends only a synthetic label, never this PC's inventory.
            var label = new byte[10];
            await server.ReadExactlyAsync(label,ct);
            lockCheck(label.AsSpan().SequenceEqual("LAB-CLIENT"u8), "Authenticated sample received");
            await server.WriteAsync("LOCK"u8.ToArray(),ct);
            var ack = new byte[22];
            await server.ReadExactlyAsync(ack,ct);
            lockCheck(ack.AsSpan(0,6).SequenceEqual("LOCKED"u8) &&
                ack.AsSpan(6).SequenceEqual(challenge.AsSpan(16)), "Lock acknowledged for this session");
        }
        var serving = Serve();
        try
        {
            await peer.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
                TargetHost = "localhost", ClientCertificates = new X509CertificateCollection { client },
                EnabledSslProtocols = protocols
            },ct);
            if (!peer.IsMutuallyAuthenticated) throw new AuthenticationException("Missing peer identity.");
            byte[] request = [..gate.State.Generation.ToByteArray(), ..gate.Challenge.ToByteArray()];
            await peer.WriteAsync(request,ct);
            var response = new byte[32];
            await peer.ReadExactlyAsync(response,ct);
            if (!gate.Renew(SafetyGate.Fingerprint(peer.RemoteCertificate!),new Guid(response[..16]),
                new Guid(response[16..]),1)) throw new InvalidOperationException("Heartbeat refused.");
            if (lockCheck != null)
            {
                lockCheck(gate.Active, "Fresh session accepted");
                await peer.WriteAsync("LAB-CLIENT"u8.ToArray(),ct);
                var signal = new byte[4];
                await peer.ReadExactlyAsync(signal,ct);
                if (!signal.AsSpan().SequenceEqual("LOCK"u8)) throw new InvalidDataException("Unexpected lab signal.");
                gate.LockFleet();
                lockCheck(!gate.Active && gate.State.Locked, "Client suspended before acknowledgement");
                byte[] ack = [.."LOCKED"u8, ..gate.Challenge.ToByteArray()];
                await peer.WriteAsync(ack,ct);
            }
            await serving;
            return false;
        }
        catch (Exception ex) when (mismatch != Mismatch.None && ex is AuthenticationException or IOException or SocketException)
        {
            return mismatch == Mismatch.Client ? clientRejected : controllerRejected;
        }
        finally
        {
            deadline.Cancel();
            try { await serving; } catch when (serving.IsCanceled || serving.IsFaulted) { }
        }
    }
}
