using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lantern;

// Single writer per device. A missing or unreadable enrollment never grants access.
internal sealed record Enrollment(string Peer, Guid Generation,
    [property: JsonRequired] bool Locked, [property: JsonRequired] bool Disconnected);
internal sealed class SafetyGate
{
    readonly string path;
    readonly TimeProvider clock;
    readonly object sync = new();
    Enrollment state;
    long? renewed;
    long lastSequence;
    bool faulted;
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    public static string Fingerprint(X509Certificate peer) =>
        peer.GetCertHashString(HashAlgorithmName.SHA256);

    public static SafetyGate Enroll(string path, string approvedPeer, TimeProvider clock)
    {
        if (approvedPeer.Length != 64 || !approvedPeer.All(Uri.IsHexDigit))
            throw new ArgumentException("Invalid peer fingerprint.");
        var state = new Enrollment(approvedPeer, Guid.NewGuid(), false, false);
        Save(path, state, false);
        return new(path, clock);
    }

    public SafetyGate(string path, TimeProvider clock)
    {
        this.path = path;
        this.clock = clock;
        try
        {
            state = JsonSerializer.Deserialize<Enrollment>(File.ReadAllBytes(path))
                ?? throw new InvalidDataException("No enrollment.");
        }
        catch (JsonException ex) { throw new InvalidDataException("Unreadable enrollment.", ex); }
        if (state.Generation == Guid.Empty || state.Peer?.Length != 64 || !state.Peer.All(Uri.IsHexDigit))
            throw new InvalidDataException("Incomplete enrollment.");
    }

    public Enrollment State { get { lock (sync) return state; } }

    // Only called by an authenticated session. A reload rotates the challenge.
    public Guid Challenge { get; } = Guid.NewGuid();
    public bool Renew(string authenticatedPeer, Guid generation, Guid challenge, long sequence)
    {
        lock (sync)
        {
            if (faulted || state.Locked || state.Disconnected || authenticatedPeer != state.Peer ||
                generation != state.Generation || challenge != Challenge || sequence <= lastSequence)
                return false;
            lastSequence = sequence;
            renewed = clock.GetTimestamp();
            return true;
        }
    }

    public bool Active
    {
        get
        {
            lock (sync)
            {
                if (faulted || state.Locked || state.Disconnected || renewed is not long stamp) return false;
                var age = clock.GetElapsedTime(stamp);
                return age >= TimeSpan.Zero && age < Lifetime;
            }
        }
    }

    public void LockFleet() => Stop(true);
    public void Disconnect() => Stop(false);
    void Stop(bool fleet)
    {
        lock (sync)
        {
            renewed = null;
            faulted = true;
            state = state with { Generation = Guid.NewGuid(), Locked = fleet || state.Locked,
                Disconnected = !fleet || state.Disconnected };
            Save(path, state, true);
            faulted = false;
        }
    }

    static void Save(string path, Enrollment state, bool replace)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, state);
                file.Flush(true);
            }
            File.Move(temp, path, replace);
        }
        finally { File.Delete(temp); }
    }
}
