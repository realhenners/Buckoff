using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace Buckoff;

/// Microsoft Store and other packaged apps. Windows keeps these apart from the registry's list.
public static class StoreApps
{
    // Only used to notice changes: it can still list versions that are gone, so the package manager has the last word.
    const string PackagesKey = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    static readonly Lock gate = new();
    static string? seen;
    static List<InstalledApp> known = [];

    public static List<InstalledApp> Read()
    {
        lock (gate)
        {
            var now = string.Join('\n', Packages());
            if (now == seen) return known;
            // PowerShell reaches the package manager without a 25 MB library, but takes a moment, hence the cache.
            var (code, json) = Remover.PowerShell(ListScript);
            if (code != 0) return known;
            known = Parse(json);
            seen = now;
            return known;
        }
    }

    public static bool IsInstalled(string family) => Read().Any(a => a.Id == family);

    public static void Remove(string package)
    {
        var (code, output) = Remover.PowerShell("try { Remove-AppxPackage -Package $env:BUCKOFF_INPUT -ErrorAction Stop } catch { ($_.Exception.Message -split '\\r?\\n')[0]; exit 1 }", package);
        if (code != 0) throw new IOException(output.Trim() is { Length: > 0 } why ? why : "Windows couldn't remove it.");
        lock (gate) seen = null;
    }

    static string[] Packages()
    {
        using var key = Registry.CurrentUser.OpenSubKey(PackagesKey);
        return key?.GetSubKeyNames() ?? [];
    }

    /// "Name_1.0.0.0_x64__publisher" belongs to the family "Name_publisher", whatever its version.
    public static string FamilyOf(string package) => package.Split('_') is { Length: 5 } p ? $"{p[0]}_{p[4]}" : package;

    // Left out: parts of Windows, shared components with no Start menu entry, packages that only
    // support a desktop app, and the Store, its installer and Windows Security, which are hard to get back.
    const string ListScript = """
        $ErrorActionPreference = 'Stop'
        [void][Windows.Management.Deployment.PackageManager,Windows.Management.Deployment,ContentType=WindowsRuntime]
        $fixed = @(Get-AppxPackage | Where-Object NonRemovable | ForEach-Object PackageFullName)
        $keep = 'Microsoft.WindowsStore', 'Microsoft.DesktopAppInstaller', 'Microsoft.SecHealthUI'
        $list = @((New-Object Windows.Management.Deployment.PackageManager).FindPackagesForUser('') | Where-Object {
            !$_.IsFramework -and !$_.IsResourcePackage -and !$_.IsBundle -and $_.SignatureKind -ne 'System' -and !$_.EffectiveExternalPath `
            -and $_.Id.FullName -notin $fixed -and $_.Id.Name -notin $keep -and @($_.GetAppListEntries()).Count
        } | ForEach-Object {
            , @($_.Id.FullName, $_.DisplayName, $_.PublisherDisplayName, $_.InstalledDate.ToString('yyyyMMdd'), [string]$_.Logo.LocalPath, [string]$_.InstalledPath)
        })
        # Plain ASCII, so the console's code page can't spoil accented names.
        [regex]::Replace((ConvertTo-Json $list -Compress), '[^\x00-\x7F]', { '\u{0:x4}' -f [int]$args[0].Value[0] })
        """;

    public static List<InstalledApp> Parse(string json) =>
        [.. JsonSerializer.Deserialize<string[][]>(json)!.Where(p => !string.IsNullOrWhiteSpace(p[1])).Select(p => new InstalledApp
        {
            Hive = RegistryHive.CurrentUser,
            View = RegistryView.Default, // registry entries never use this, so the two can't be confused
            Id = FamilyOf(p[0]),
            Package = p[0],
            Name = p[1],
            Publisher = p[2],
            Version = p[0].Split('_')[1],
            Installed = InstalledApps.ParseDate(p[3]),
            IconSource = p[4],
            InstallLocation = p.Length > 5 ? p[5] ?? "" : "",
            CanUninstall = true,
        })];
}
