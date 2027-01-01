using Microsoft.Win32;
using System.Diagnostics;
using System.Text.Json;

namespace Lantern;

// Key and Removal are filled in only by the installed service, which can also uninstall.
record Entry(string Name, string Version, string Publisher, string Scope, string Key = "", string Removal = "");

// One of the places where Windows lists installed programs. Sid is set for a user's own list.
record ProgramPlace(string Id, RegistryHive Hive, RegistryView View, string Path, string Scope, string? Sid = null)
{
    internal const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    internal static readonly ProgramPlace[] Machine = [
        new("m64", RegistryHive.LocalMachine, RegistryView.Registry64, Uninstall, "Machine"),
        new("m32", RegistryHive.LocalMachine, RegistryView.Registry32, Uninstall, "Machine")];
    internal static readonly ProgramPlace[] Here = [.. Machine,
        new("u64", RegistryHive.CurrentUser, RegistryView.Registry64, Uninstall, "Current user"),
        new("u32", RegistryHive.CurrentUser, RegistryView.Registry32, Uninstall, "Current user")];
    // Null for anything that Windows itself would not show in its list.
    internal static Entry? Entry(RegistryKey? key, string scope)
    {
        string title = Value(key, "DisplayName");
        return title.Length > 0 && Value(key, "SystemComponent") != "1"
            ? new(title, Value(key, "DisplayVersion"), Value(key, "Publisher"), scope) : null;
    }
    internal static string Value(RegistryKey? key, string name) => key?.GetValue(name, null,
        RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString()?.Trim() ?? "";
}
record Snapshot(string Computer, string Windows, string Processor, string Memory,
    string Disk, DateTimeOffset Captured, Entry[] Apps, string[] Warnings)
{
    public Entry[] Filter(string query) => Apps.Where(a =>
        new[] { a.Name, a.Publisher, a.Version, a.Scope }.Any(s =>
            s.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase))).ToArray();

    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });

    public static Snapshot Read(ProgramPlace[]? places = null, Func<ProgramPlace, string, RegistryKey, string>? removal = null)
    {
        var warnings = new HashSet<string>();
        var records = new HashSet<Entry>();
        foreach (var place in places ?? ProgramPlace.Here)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(place.Hive, place.View);
                using var programs = root.OpenSubKey(place.Path);
                if (programs == null) continue;
                foreach (string id in programs.GetSubKeyNames())
                {
                    try
                    {
                        using var key = programs.OpenSubKey(id);
                        if (ProgramPlace.Entry(key, place.Scope) is not { } app) continue;
                        records.Add(removal == null ? app : app with { Key = place.Id + "|" + id, Removal = removal(place, id, key!) });
                    }
                    catch (Exception ex) when (Unavailable(ex)) { warnings.Add("Some entries were inaccessible."); }
                }
            }
            catch (Exception ex) when (Unavailable(ex)) { warnings.Add($"{place.Scope} {place.View} unavailable."); }
        }

        string cpu = "Unavailable", disk = "Unavailable";
        try
        {
            cpu = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
                "ProcessorNameString", null)?.ToString()?.Trim() ?? cpu;
        }
        catch (Exception ex) when (Unavailable(ex)) { warnings.Add("CPU details unavailable."); }
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
            disk = $"{drive.AvailableFreeSpace / 1073741824d:N1} GB free of {drive.TotalSize / 1073741824d:N0} GB";
        }
        catch (Exception ex) when (Unavailable(ex)) { warnings.Add("System drive unavailable."); }
        var version = Environment.OSVersion.Version;
        string os = $"Windows {(version.Build >= 22000 ? "11" : "10")} · Build {version.Build}";
        var memory = new Microsoft.VisualBasic.Devices.ComputerInfo().TotalPhysicalMemory;
        return new(Environment.MachineName, os, cpu, $"{memory / 1073741824d:N1} GB", disk,
            DateTimeOffset.Now, records.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Version).ThenBy(r => r.Scope).ToArray(), warnings.ToArray());
    }

    internal static bool Unavailable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;
}
