using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Lantern;

// A report is evidence about a machine at a point in time, never a trusted device identity.
internal sealed class FleetLibrary
{
    const int MaxBytes = 32 * 1024 * 1024;
    const int MaxEntries = 50000;
    const int MaxDevices = 24;
    readonly string file;
    readonly string local;
    readonly Dictionary<string,Snapshot> records = new(StringComparer.OrdinalIgnoreCase);
    byte[]? revision;

    public Snapshot[] Saved => records.Values.OrderBy(s => s.Computer,StringComparer.OrdinalIgnoreCase).ToArray();
    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lantern", "Reports");

    public FleetLibrary(string directory, string computer)
    {
        file = Path.Combine(directory,"fleet.v1.dat");
        local = computer.Trim();
        if (!File.Exists(file)) return;
        var bytes = ReadBytes();
        revision = SHA256.HashData(bytes);
        var decoded = ProtectedData.Unprotect(bytes,null,DataProtectionScope.CurrentUser);
        try
        {
            using var json = JsonDocument.Parse(decoded, new JsonDocumentOptions { MaxDepth=10 });
            if (json.RootElement.ValueKind != JsonValueKind.Array || json.RootElement.GetArrayLength() > MaxDevices)
                throw new InvalidDataException("Invalid fleet library.");
            int entries=0;
            foreach (var item in json.RootElement.EnumerateArray())
            {
                using var input = new MemoryStream(Encoding.UTF8.GetBytes(item.GetRawText()),false);
                var report = Difference.Load(input);
                entries += report.Apps.Length;
                if (entries > MaxEntries || !records.TryAdd(report.Computer.Trim(),report))
                    throw new InvalidDataException("Invalid or duplicate fleet reports.");
            }
        }
        finally { CryptographicOperations.ZeroMemory(decoded); }
    }

    byte[] ReadBytes()
    {
        using var stream = File.OpenRead(file);
        if (stream.Length > MaxBytes) throw new InvalidDataException("Fleet library exceeds 32 MiB.");
        var data = new byte[checked((int)stream.Length)];
        stream.ReadExactly(data);
        return data;
    }

    public Snapshot? Find(string name) => records.GetValueOrDefault(name.Trim());

    public void Save(Snapshot report, bool replace = false)
    {
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(report.ToJson()),false);
        report = Difference.Load(source);
        string name = report.Computer.Trim();
        if (name.Equals(local,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("This PC is already included. Use Compare JSON for older local reports.");
        var old = Find(name);
        if (old != null && !replace) throw new InvalidDataException("A report already exists for this computer.");
        if (old != null && report.Captured < old.Captured)
            throw new InvalidDataException("An older report cannot replace a newer one. Use Compare JSON instead.");
        var next = new Dictionary<string,Snapshot>(records,records.Comparer) { [name] = report };
        Commit(next);
    }

    public void Forget(string computer)
    {
        var next = new Dictionary<string,Snapshot>(records,records.Comparer);
        if (next.Remove(computer.Trim())) Commit(next);
    }

    void Commit(Dictionary<string,Snapshot> next)
    {
        if (next.Count > MaxDevices || next.Values.Sum(s=>s.Apps.Length) > MaxEntries)
            throw new InvalidDataException("This preview supports 24 saved devices and 50,000 software entries.");
        var payload = JsonSerializer.SerializeToUtf8Bytes(next.Values);
        byte[] encrypted;
        try
        {
            if (payload.Length > MaxBytes) throw new InvalidDataException("Fleet library exceeds 32 MiB.");
            encrypted = ProtectedData.Protect(payload,null,DataProtectionScope.CurrentUser);
        }
        finally { CryptographicOperations.ZeroMemory(payload); }
        if (encrypted.Length > MaxBytes) throw new InvalidDataException("Fleet library exceeds 32 MiB.");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var guard = File.Open(file+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        if (File.Exists(file) ? revision == null || !SHA256.HashData(ReadBytes()).SequenceEqual(revision) : revision != null)
            throw new IOException("Another window changed this library. Reopen Fleet and retry.");
        string temp = file+"."+Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                stream.Write(encrypted);
                stream.Flush(true);
            }
            File.Move(temp,file,true);
        }
        finally { File.Delete(temp); }
        revision = SHA256.HashData(encrypted);
        records.Clear();
        foreach (var (key,value) in next) records.Add(key,value);
    }
}

internal record SoftwareRow(string App, string Publisher, string Scope, string?[] Versions)
{
    public int Installed => Versions.Count(v=>v != null);
    public bool Mixed => Versions.Where(v=>v != null).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any();
    public bool Incomplete => Installed < Versions.Length;
    public bool Matches(string term) => new[] {App,Publisher,Scope}.Concat(Versions)
        .Any(v=>v?.Contains(term,StringComparison.OrdinalIgnoreCase) == true);

    public static SoftwareRow[] Build(IReadOnlyList<Snapshot> devices)
    {
        var apps = devices.SelectMany((device,index) => device.Apps.Select(app => (index,app)));
        return apps.GroupBy(x => Difference.Key(x.app)).Select(group =>
        {
            var first = group.First().app;
            var versions = new string?[devices.Count];
            foreach (var device in group.GroupBy(x=>x.index))
                versions[device.Key] = string.Join(", ",device.Select(x => x.app.Version.Trim())
                    .Select(v=>v.Length==0 ? "Unknown" : v).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.OrdinalIgnoreCase));
            return new SoftwareRow(first.Name,first.Publisher,first.Scope,versions);
        }).OrderBy(r=>r.App,StringComparer.OrdinalIgnoreCase).ThenBy(r=>r.Publisher).ToArray();
    }
}
