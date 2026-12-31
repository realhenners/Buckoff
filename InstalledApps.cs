using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Buckoff;

public sealed class InstalledApp : INotifyPropertyChanged
{
    public required string Name { get; init; }
    public string Publisher { get; init; } = "";
    public string Version { get; init; } = "";
    public long? SizeKb { get; init; }
    public DateTime? Installed { get; init; }
    public string? IconSource { get; init; }

    public required RegistryHive Hive { get; init; }
    public required RegistryView View { get; init; }
    public required string Id { get; init; }
    public string UninstallString { get; init; } = "";
    public string InstallLocation { get; init; } = "";
    public bool CanUninstall { get; init; }
    /// Set for Microsoft Store and other packaged apps, which Windows itself removes.
    public string? Package { get; init; }

    /// Changes when the app is replaced or updated.
    public (RegistryHive, RegistryView, string, string, string, long?) Stamp => (Hive, View, Id, Name, Version, SizeKb);

    public string SizeText => FormatSize(SizeKb);
    public string InstalledText => Installed?.ToString("d MMM yyyy") ?? "";
    /// Buckoff's icon is the same green as the list, so its row needs a black tile behind it.
    public bool IsBuckoff => IconSource is not null && Path.GetFileName(InstalledApps.ParseIcon(IconSource).Path).Equals("Buckoff.exe", StringComparison.OrdinalIgnoreCase);
    public string Initial => StringInfo.GetNextTextElement(Name).ToUpper();

    ImageSource? icon;
    public ImageSource? Icon
    {
        get => icon;
        set { icon = value; PropertyChanged?.Invoke(this, new(nameof(Icon))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    // Screen readers use this as the row's name.
    public override string ToString() => Name;

    public static string FormatSize(long? kb) => kb switch
    {
        null => "",
        >= 1024 * 1024 => $"{kb / 1048576.0:0.0} GB",
        _ => $"{Math.Max(1, kb.Value / 1024)} MB",
    };
}

/// Reads the installed-programs list, and Store apps. Opens every key read-only.
public static class InstalledApps
{
    const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    /// `all` includes the hidden components and updates that Windows keeps off its own list.
    public static List<InstalledApp> Read(bool all = false, bool store = true)
    {
        var apps = new Dictionary<(string, string, string), InstalledApp>();
        // HKCU's list is shared between 32- and 64-bit, so it is read once.
        foreach (var (hive, view) in new[]
        {
            (RegistryHive.LocalMachine, RegistryView.Registry64),
            (RegistryHive.LocalMachine, RegistryView.Registry32),
            (RegistryHive.CurrentUser, RegistryView.Registry64),
        })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var list = root.OpenSubKey(UninstallPath);
            foreach (var id in list?.GetSubKeyNames() ?? [])
            {
                try
                {
                    using var key = list!.OpenSubKey(id);
                    if (key is null || !(all || IsListed(n => key.GetValue(n)))) continue;

                    string Text(string name) => (key.GetValue(name) as string)?.Trim() ?? "";
                    var app = new InstalledApp
                    {
                        Hive = hive,
                        View = view,
                        Id = id,
                        UninstallString = Text("UninstallString"),
                        InstallLocation = Text("InstallLocation"),
                        CanUninstall = key.GetValue("NoRemove") is not 1,
                        Name = Text("DisplayName"),
                        Publisher = Text("Publisher"),
                        Version = Text("DisplayVersion"),
                        SizeKb = key.GetValue("EstimatedSize") is int kb && kb != 0 ? (uint)kb : null,
                        Installed = ParseDate(Text("InstallDate")),
                        IconSource = Text("DisplayIcon") is { Length: > 0 } icon ? icon : MsiIcon(id),
                    };
                    apps.TryAdd((app.Name, app.Version, all ? $"{hive}{view}{id}" : app.UninstallString), app);
                }
                catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException)
                {
                    // One locked or half-deleted entry must not hide the rest.
                }
            }
        }
        return store ? [.. apps.Values, .. StoreApps.Read()] : [.. apps.Values];
    }

    public static bool IsInstalled(InstalledApp app)
    {
        if (app.Package is not null) return StoreApps.IsInstalled(app.Id);
        using var root = RegistryKey.OpenBaseKey(app.Hive, app.View);
        using var key = root.OpenSubKey($@"{UninstallPath}\{app.Id}");
        return key is not null && IsListed(n => key.GetValue(n));
    }

    /// Same rules Windows uses to decide what appears under installed programs.
    public static bool IsListed(Func<string, object?> value) =>
        !string.IsNullOrWhiteSpace(value("DisplayName") as string)
        && value("SystemComponent") is not 1
        && string.IsNullOrEmpty(value("ParentKeyName") as string)
        && value("ReleaseType") as string is not ("Update" or "Hotfix" or "Security Update" or "Update Rollup" or "Service Pack")
        && (!string.IsNullOrEmpty(value("UninstallString") as string) || value("WindowsInstaller") is 1);

    public static DateTime? ParseDate(string? text) =>
        DateTime.TryParseExact(text, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    /// Splits "path,index"; the path may be quoted and may contain commas.
    public static (string Path, int Index) ParseIcon(string source)
    {
        var comma = source.LastIndexOf(',');
        var index = 0;
        if (comma > 0 && int.TryParse(source[(comma + 1)..], NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out index))
            source = source[..comma];
        return (Environment.ExpandEnvironmentVariables(source.Trim().Trim('"')), index);
    }

    public static ImageSource? LoadIcon(string source)
    {
        try
        {
            var (path, index) = ParseIcon(source);
            if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                var logo = new BitmapImage();
                logo.BeginInit();
                logo.CacheOption = BitmapCacheOption.OnLoad; // don't hold the app's file open
                logo.DecodePixelWidth = 48;
                logo.UriSource = new Uri(path);
                logo.EndInit();
                logo.Freeze();
                return logo;
            }
            using var icon = System.Drawing.Icon.ExtractIcon(path, index, 48);
            if (icon is null) return null;
            var image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            return null; // Missing or damaged icon files are common; the row shows an initial instead.
        }
    }

    /// The list as a CSV file, or as columns separated by tabs.
    public static string Table(IEnumerable<InstalledApp> apps, bool csv)
    {
        string Cell(string text)
        {
            if (!csv) return text.Replace('\t', ' ').ReplaceLineEndings(" ");
            // Spreadsheets run cells that start like a formula, and app names can be anything.
            if (text.Length > 0 && "=+-@\t\r".Contains(text[0])) text = "'" + text;
            return $"\"{text.Replace("\"", "\"\"")}\"";
        }
        var rows = apps.Select(a => new[] { a.Name, a.Publisher, a.Version, a.SizeText, a.Installed?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "" });
        return string.Concat(rows.Prepend(["App", "Publisher", "Version", "Size", "Installed"]).Select(r => string.Join(csv ? ',' : '\t', r.Select(Cell)) + "\r\n"));
    }

    static string? MsiIcon(string id)
    {
        if (PackProductCode(id) is not { } code) return null;
        using var product = Registry.ClassesRoot.OpenSubKey($@"Installer\Products\{code}");
        return product?.GetValue("ProductIcon") as string;
    }

    /// Windows Installer stores product codes with each GUID byte's two digits swapped.
    public static string? PackProductCode(string id) =>
        Guid.TryParseExact(id, "B", out var guid)
            ? string.Concat(guid.ToByteArray().Select(b => $"{b & 15:X}{b >> 4:X}"))
            : null;
}
