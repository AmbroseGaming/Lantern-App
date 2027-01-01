using System.Security.Cryptography;
using System.Text.Json;

namespace Lantern;

internal record PackageRecord(string FileName,long Bytes,string Sha256)
{
    public static async Task<PackageRecord> Read(string path,CancellationToken token)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".exe" or ".msi" or ".msix" or ".zip"))
            throw new InvalidDataException("Choose an EXE, MSI, MSIX or ZIP file.");
        await using var input = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,
            131072,FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length==0) throw new InvalidDataException("This file is empty.");
        var hash=await SHA256.HashDataAsync(input,token).ConfigureAwait(false);
        return new(Path.GetFileName(path),input.Length,Convert.ToHexString(hash));
    }
}

internal record PackageRule(string Application,string Publisher,string Scope,string Version);
internal record PlanTarget(string Computer,DateTimeOffset Captured,bool Partial,string[] Recorded,string Finding,string Action);
internal record DeploymentPreview(string Kind,DateTimeOffset Created,PackageRecord Package,PackageRule Detection,
    PlanTarget[] Targets,string[] BeforeDeployment)
{
    public string ToJson()=>JsonSerializer.Serialize(this,new JsonSerializerOptions {WriteIndented=true});

    public static PlanTarget Inspect(Snapshot report,PackageRule desired)
    {
        bool Match(string a,string b)=>string.Equals(a.Trim(),b.Trim(),StringComparison.OrdinalIgnoreCase);
        var named=report.Apps.Where(e=>Match(e.Name,desired.Application)).ToArray();
        var candidates=named.Where(e=>Match(e.Scope,desired.Scope) &&
            (desired.Publisher.Length==0 || Match(e.Publisher,desired.Publisher))).ToArray();
        var versions=candidates.Select(e=>e.Version.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        bool partial=report.Warnings.Length>0;
        (string finding,string action) = true switch
        {
            _ when candidates.Length==0 && named.Length>0 => ("Publisher or scope differs","Review identity"),
            _ when candidates.Length==0 && partial => ("Incomplete scan","Rescan"),
            _ when candidates.Length==0 => ("Not recorded","Check before install"),
            _ when candidates.Select(e=>e.Publisher.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any()
                => ("Multiple publishers","Review identity"),
            _ when versions.Length>1 => ("Side-by-side versions","Review versions"),
            _ when versions[0].Length==0 => ("Version unknown","Check version"),
            _ when Match(versions[0],desired.Version) => ("Requested version found","Skip"),
            _ => ("Version differs","Review change")
        };
        return new(report.Computer,report.Captured,partial,versions,finding,action);
    }

    public static DeploymentPreview Create(PackageRecord package,PackageRule rule,IEnumerable<Snapshot> targets)
    {
        if (string.IsNullOrWhiteSpace(rule.Application) || string.IsNullOrWhiteSpace(rule.Version)
            || rule.Scope is not ("Machine" or "Current user"))
            throw new InvalidDataException("Enter an application name, version and installation scope.");
        var rows=targets.Select(t=>Inspect(t,rule)).ToArray();
        if (rows.Length==0) throw new InvalidDataException("Choose at least one PC.");
        return new("Lantern inventory preview v1",DateTimeOffset.Now,package,rule,rows,
            ["Verify package source, signature and digest. This preview only records the file hash.",
             "Confirm each device identity, refresh its inventory and check permissions and user consent.",
             "Review installation arguments, backup, reboot and rollback requirements. No action is authorized."]);
    }
}
