using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Security;
using System.Text.Json;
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
    /// Installed by Windows Installer, whose commands are the same for every app.
    public bool IsMsi { get; init; }
    public string QuietString { get; init; } = "";
    /// Commands for changing or repairing the app, empty if it doesn't offer that.
    public string ModifyCommand { get; init; } = "";
    public string RepairCommand { get; init; } = "";
    public bool CanQuiet => Package is null && !Broken && (IsMsi || QuietString != "");
    /// Still listed although its files are gone.
    public bool Broken { get; init; }
    public string Action => Broken ? "Clear entry" : "Uninstall";
    /// Set for Microsoft Store and other packaged apps, which Windows itself removes.
    public string? Package { get; init; }

    /// Epic's own record of a game, which goes when the game does.
    public string? Manifest { get; init; }
    /// The program that has to uninstall this game, if it is one.
    public string? Launcher => Manifest is not null || UninstallString.Contains("com.epicgames.launcher:", StringComparison.OrdinalIgnoreCase) ? "Epic Games"
        : UninstallString.Contains("steam://uninstall/", StringComparison.OrdinalIgnoreCase) ? "Steam" : null;
    /// How the game's own shortcuts begin.
    public string? GameLink => Launcher switch { "Steam" => "steam://rungameid/" + Id.Replace("Steam App ", ""), "Epic Games" => "com.epicgames.launcher://apps/", _ => null };
    /// Windows Installer keeps records of its own that would be left wrong, and launchers would still count the game as installed.
    public bool CanForce => Package is null && Manifest is null && CanUninstall && !IsMsi && !Broken && !IsBuckoff
        && (Launcher is null || !File.Exists(Uninstaller.Command(UninstallString, Id, File.Exists).File));

    /// Changes when the app is replaced or updated.
    public (RegistryHive, RegistryView, string, string, string, long?, bool) Stamp => (Hive, View, Id, Name, Version, SizeKb, Broken);

    long? measuredKb;
    /// Worked out by Buckoff when Windows doesn't know the size.
    public long? MeasuredKb
    {
        get => measuredKb;
        set { measuredKb = value; PropertyChanged?.Invoke(this, new(nameof(SizeText))); }
    }
    public long? Kb => SizeKb ?? MeasuredKb;
    public string SizeText => (SizeKb is null && MeasuredKb is not null ? "~" : "") + FormatSize(Kb);
    public bool IsGame => Launcher is not null
        || GameFolders.Any(f => InstallLocation.Contains(f, StringComparison.OrdinalIgnoreCase));
    static readonly string[] GameFolders = [@"\steamapps\common\", @"\Epic Games\", @"\GOG Games\", @"\GOG Galaxy\Games\", @"\Riot Games\", @"\XboxGames\"];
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
                    var msi = key.GetValue("WindowsInstaller") is 1 && Guid.TryParseExact(id, "B", out _);
                    var (modify, repair) = ChangeCommands(id, msi, Text("ModifyPath"), key.GetValue("NoModify") is 1, key.GetValue("NoRepair") is 1);
                    var app = new InstalledApp
                    {
                        IsMsi = msi,
                        QuietString = Text("QuietUninstallString"),
                        ModifyCommand = modify,
                        RepairCommand = repair,
                        Broken = !msi && Uninstaller.IsBroken(Text("UninstallString"), Text("InstallLocation"), Text("DisplayIcon"), Directory.Exists),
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
        var folders = apps.Values.Select(a => a.InstallLocation.TrimEnd('\\')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var epic = EpicGames().Where(g => !folders.Contains(g.InstallLocation.TrimEnd('\\')));
        return store ? [.. apps.Values, .. epic, .. StoreApps.Read()] : [.. apps.Values, .. epic];
    }

    /// Epic doesn't put its games on Windows' list, but keeps a file for each one.
    static IEnumerable<InstalledApp> EpicGames()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
        if (!Directory.Exists(folder)) yield break;
        foreach (var file in Directory.EnumerateFiles(folder, "*.item"))
        {
            InstalledApp? game = null;
            try { game = EpicGame(File.ReadAllText(file), file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (game is not null) yield return game;
        }
    }

    /// Null for add-ons, which go with their game, and for files that make no sense.
    public static InstalledApp? EpicGame(string json, string file)
    {
        try
        {
            using var manifest = JsonDocument.Parse(json);
            string Text(string name) => manifest.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";
            var (name, id, main) = (Text("DisplayName"), Text("AppName"), Text("MainGameAppName"));
            if (name == "" || id == "" || main != "" && main != id) return null;
            var location = Text("InstallLocation").Replace('/', '\\');
            return new()
            {
                Name = name, Version = Text("AppVersionString"), InstallLocation = location, Manifest = file, CanUninstall = true,
                IconSource = Text("LaunchExecutable") is { Length: > 0 } exe && location != "" ? Path.Combine(location, exe.Replace('/', '\\')) : null,
                SizeKb = manifest.RootElement.TryGetProperty("InstallSize", out var size) && size.TryGetInt64(out var bytes) && bytes > 0 ? bytes / 1024 : null,
                Hive = RegistryHive.LocalMachine, View = RegistryView.Default, Id = "Epic " + id,
            };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException) { return null; }
    }

    /// Many Windows Installer apps record their uninstall command as ModifyPath, so theirs is never used.
    public static (string Modify, string Repair) ChangeCommands(string id, bool msi, string modifyPath, bool noModify, bool noRepair) => (
        noModify ? "" : msi ? "msiexec.exe /I" + id : modifyPath.Contains("msiexec", StringComparison.OrdinalIgnoreCase) ? "" : modifyPath,
        msi && !noRepair ? "msiexec.exe /f" + id : "");

    /// Where the app's entry in Windows' list is kept.
    public static string EntryOf(InstalledApp app) =>
        (app.Hive == RegistryHive.CurrentUser ? @"HKCU\" : @"HKLM\")
        + (app is { Hive: RegistryHive.LocalMachine, View: RegistryView.Registry32 } ? UninstallPath.Replace(@"SOFTWARE\", @"SOFTWARE\WOW6432Node\") : UninstallPath) + @"\" + app.Id;

    public static bool IsInstalled(InstalledApp app)
    {
        if (app.Package is not null) return StoreApps.IsInstalled(app.Id);
        if (app.Manifest is not null) return File.Exists(app.Manifest);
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
