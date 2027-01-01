using System.Diagnostics;
using System.Text.Json;

namespace Lantern;

internal record RunningApp(string Name, int Pid, double MemoryMiB, int Threads)
{
    public static RunningApp[] Read()
    {
        var rows = new List<RunningApp>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    rows.Add(new(process.ProcessName, process.Id,
                        Math.Round(process.WorkingSet64 / 1048576d, 1), process.Threads.Count));
                }
                catch (Exception e) when (e is InvalidOperationException or
                    System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    // A process may have exited between enumeration and reading its counters.
                }
            }
        }
        return rows.OrderByDescending(x => x.MemoryMiB).ThenBy(x => x.Pid).ToArray();
    }
}

internal record Difference(string Status, string Name, string Here, string Saved, string Publisher, string Scope)
{
    const int MaxBytes = 8 * 1024 * 1024;
    public static Snapshot Load(Stream input)
    {
        if (input.Length > MaxBytes) throw new InvalidDataException("Inventory exceeds 8 MiB.");
        var s = JsonSerializer.Deserialize<Snapshot>(input, new JsonSerializerOptions { MaxDepth = 8 });
        static bool Invalid(string? t) => t == null || t.Length > 2048 || t.Any(char.IsControl);
        if (s == null || Invalid(s.Computer) || string.IsNullOrWhiteSpace(s.Computer) ||
            Invalid(s.Windows) || Invalid(s.Memory) || Invalid(s.Disk) || Invalid(s.Processor) ||
            s.Captured == default || s.Warnings == null || s.Warnings.Length > 100 || s.Warnings.Any(Invalid) ||
            s.Apps == null || s.Apps.Length > 20000 ||
            s.Apps.Any(a => a == null || Invalid(a.Name) || string.IsNullOrWhiteSpace(a.Name) ||
                Invalid(a.Version) || Invalid(a.Publisher) || Invalid(a.Scope)))
            throw new InvalidDataException("Choose an inventory exported by Lantern.");
        return s;
    }

    // Preserve side-by-side versions. Version strings are vendor-specific, so never infer upgrade direction.
    internal static (string, string, string) Key(Entry e) => (
        e.Name.Trim().ToUpperInvariant(), e.Publisher.Trim().ToUpperInvariant(), e.Scope.Trim().ToUpperInvariant());

    public static Difference[] Compare(Snapshot here, Snapshot saved)
    {
        var left = here.Apps.ToLookup(Key);
        var right = saved.Apps.ToLookup(Key);
        var changes = new List<Difference>();
        string[] Versions(IEnumerable<Entry> group) => group.Select(a => a.Version.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        string Show(string[] v) => v.Length == 0 ? "—" :
            string.Join(", ", v.Select(x => x.Length == 0 ? "Unknown" : x));
        foreach (var k in left.Select(g => g.Key).Union(right.Select(g => g.Key)))
        {
            var a = Versions(left[k]);
            var b = Versions(right[k]);
            if (a.SequenceEqual(b, StringComparer.OrdinalIgnoreCase)) continue;
            var app = left[k].FirstOrDefault() ?? right[k].First();
            var status = a.Length == 0 ? "Saved only" : b.Length == 0 ? "Local only" : "Version differs";
            changes.Add(new(status, app.Name, Show(a), Show(b), app.Publisher, app.Scope));
        }
        return changes.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

