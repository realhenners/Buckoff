using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Buckoff;

/// `Id` is set when the name shown in Path isn't enough to tell two items apart.
public sealed record Leftover(string Kind, string Path, string Why, long? SizeKb = null, string? Id = null) : INotifyPropertyChanged
{
    bool ticked;
    public bool Ticked
    {
        get => ticked;
        set { ticked = value; PropertyChanged?.Invoke(this, new(nameof(Ticked))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;

    public (string, string) Key => (Kind, Id ?? Path);
    public bool OnDisk => Kind is "Folder" or "Shortcut";
    public string SizeText => InstalledApp.FormatSize(SizeKb);
    public override string ToString() => $"{Kind} {Path}";
}

/// Finds what an uninstalled app left behind. Only looks; never changes anything.
/// Matches exact names and recorded paths, and skips whatever another app still uses.
public static partial class Leftovers
{
    public static List<Leftover> Find(InstalledApp app, IEnumerable<InstalledApp> installed, bool sizes = true)
    {
        // Windows clears up after Store apps itself, and a name match could be a desktop version
        // or part of Windows: "Windows Media Player" is both a Store app and a Windows folder.
        if (app.Package is not null) return [];

        var others = installed.Where(o => (o.Hive, o.View, o.Id) != (app.Hive, app.View, app.Id)).ToList();
        var inUse = others.SelectMany(PathsOf).ToList();
        bool Free(string folder) => !IsProtected(folder) && !inUse.Any(p => IsInside(p, folder));
        var match = new NameMatch(app, others);
        var found = new List<Leftover>();

        void AddFolder(string path, string why)
        {
            if (Free(path) && Directory.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                found.Add(new("Folder", path, why));
        }

        var homes = PathsOf(app).Where(Free).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var home in homes) AddFolder(home, "Named in the app's own install record");

        foreach (var root in DataRoots())
            foreach (var (path, why) in match.In(Folders(root), name => Folders(Path.Combine(root, name))))
                AddFolder(Path.Combine(root, path), why);

        // Everything below is matched by the program it runs, never by name.
        var owned = homes.Concat(found.Select(f => f.Path)).ToList();

        foreach (var root in ShortcutRoots())
            foreach (var file in Directory.EnumerateFiles(root, "*.lnk", Everything))
                if (match.IsApp(Path.GetFileNameWithoutExtension(file)))
                    found.Add(new("Shortcut", file, "Named after the app"));

        foreach (var (hive, view, path, label) in new[]
        {
            (RegistryHive.CurrentUser, RegistryView.Registry64, "Software", @"HKCU\Software"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, "SOFTWARE", @"HKLM\SOFTWARE"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, "SOFTWARE", @"HKLM\SOFTWARE\WOW6432Node"),
        })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var software = root.OpenSubKey(path);
            if (software is null) continue;
            foreach (var (key, why) in match.In(software.GetSubKeyNames(), name => SubKeys(software, name)))
                found.Add(new("Registry key", $@"{label}\{key}", why));

            using var run = software.OpenSubKey(@"Microsoft\Windows\CurrentVersion\Run");
            foreach (var name in run?.GetValueNames() ?? [])
                if (run!.GetValue(name) is string command && RunsFrom(command, owned))
                    found.Add(new("Startup entry", $@"{label}\Microsoft\Windows\CurrentVersion\Run\{name}", "Starts a program from the app's folder"));
        }

        found.AddRange(Services(owned));
        found.AddRange(Tasks(owned));
        found.AddRange(FirewallRules(owned));

        // A folder already covers everything inside it.
        var folders = found.Where(f => f.Kind == "Folder").Select(f => f.Path).ToList();
        return [.. found
            .Where(f => !f.OnDisk || !folders.Any(p => !p.Equals(f.Path, StringComparison.OrdinalIgnoreCase) && IsInside(f.Path, p)))
            .DistinctBy(f => (f.Kind, (f.Id ?? f.Path).ToLowerInvariant()))
            .Select(f => sizes && f.Kind == "Folder" ? f with { SizeKb = SizeOf(f.Path) } : f)];
    }

    public const string ServicesKey = @"SYSTEM\CurrentControlSet\Services";
    public const string FirewallKey = ServicesKey + @"\SharedAccess\Parameters\FirewallPolicy\FirewallRules";

    /// True if the command's program, not merely one of its arguments, is in one of the folders.
    public static bool RunsFrom(string command, List<string> folders)
    {
        var program = Environment.ExpandEnvironmentVariables(command).TrimStart().TrimStart('"');
        if (program.StartsWith(@"\??\")) program = program[4..];
        return !program.Contains(@"\..\") && folders.Any(f => program.StartsWith(f + @"\", StringComparison.OrdinalIgnoreCase));
    }

    // Drivers are left out: removing the wrong one can stop Windows from starting.
    static IEnumerable<Leftover> Services(List<string> owned)
    {
        using var services = Registry.LocalMachine.OpenSubKey(ServicesKey);
        foreach (var name in services?.GetSubKeyNames() ?? [])
        {
            string program;
            try
            {
                using var key = services!.OpenSubKey(name);
                if (key?.GetValue("Type") is not int type || (type & 0x30) == 0 || key.GetValue("DeleteFlag") is 1) continue;
                using var parameters = key.OpenSubKey("Parameters");
                program = (parameters?.GetValue("ServiceDll") ?? key.GetValue("ImagePath")) as string ?? "";
            }
            catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { continue; }
            if (RunsFrom(program, owned)) yield return new("Service", name, "Runs a program from the app's folder");
        }
    }

    static List<Leftover> Tasks(List<string> owned)
    {
        var found = new List<Leftover>();
        try
        {
            dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
            scheduler.Connect();
            Walk(scheduler.GetFolder(@"\"));
        }
        catch (COMException) { } // Task Scheduler is switched off
        return found;

        void Walk(dynamic folder)
        {
            foreach (var task in folder.GetTasks(1 /* include hidden */))
                if (TaskPrograms((string)task.Xml) is { Count: > 0 } programs && programs.All(p => RunsFrom(p, owned)))
                    found.Add(new("Scheduled task", (string)task.Path, "Runs a program from the app's folder"));
            foreach (var child in folder.GetFolders(0)) Walk(child);
        }
    }

    public static List<string> TaskPrograms(string xml) =>
        [.. XDocument.Parse(xml).Descendants().Where(e => e.Name.LocalName == "Command").Select(e => e.Value)];

    static IEnumerable<Leftover> FirewallRules(List<string> owned)
    {
        using var rules = Registry.LocalMachine.OpenSubKey(FirewallKey);
        foreach (var id in rules?.GetValueNames() ?? [])
            if (rules!.GetValue(id) is string rule && FirewallRule(rule) is var (program, label) && RunsFrom(program, owned))
                yield return new("Firewall rule", label, "Applies to a program in the app's folder", Id: id);
    }

    /// Rules are stored as "v2.33|Action=Allow|Dir=In|Protocol=6|App=C:\...|Name=...|".
    public static (string Program, string Label)? FirewallRule(string rule)
    {
        var parts = rule.Split('|').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToLookup(p => p[0], p => p[1]);
        if (parts["App"].FirstOrDefault() is not { } program) return null;
        var protocol = parts["Protocol"].FirstOrDefault() switch { "6" => "TCP ", "17" => "UDP ", _ => "" };
        var direction = parts["Dir"].FirstOrDefault() == "Out" ? "out" : "in";
        return (program, $"{parts["Name"].FirstOrDefault() ?? Path.GetFileName(program)} ({protocol}{direction})");
    }

    /// Decides whether a folder or registry key is named after the app.
    public sealed class NameMatch
    {
        readonly HashSet<string> names, short_ = [], publishers;

        public NameMatch(InstalledApp app, List<InstalledApp> others)
        {
            publishers = PublisherNames(app.Publisher);
            names = [Squash(app.Name), Squash(WithoutVersion(app.Name))];

            // Another version or edition may still own these names, and so may another app's publisher.
            var taken = others.SelectMany(o => (string[])[Squash(o.Name), Squash(WithoutVersion(o.Name))]).ToHashSet();
            names.ExceptWith(taken);
            foreach (var name in names)
                foreach (var publisher in publishers)
                    if (name.StartsWith(publisher) && name.Length >= publisher.Length + 3) short_.Add(name[publisher.Length..]);
            names.ExceptWith(others.SelectMany(o => PublisherNames(o.Publisher)));
            names.RemoveWhere(n => n.Length < 3 || Shared.Contains(n));
        }

        public bool IsApp(string name) => names.Contains(Squash(name));

        /// Looks for "App" and for "Publisher\App".
        public IEnumerable<(string Path, string Why)> In(IEnumerable<string> top, Func<string, IEnumerable<string>> children)
        {
            foreach (var name in top)
            {
                if (IsApp(name)) yield return (name, "Named after the app");
                else if (publishers.Contains(Squash(name)))
                    foreach (var child in children(name))
                        if (IsApp(child) || short_.Contains(Squash(child)))
                            yield return ($@"{name}\{child}", "Named after the app, in its publisher's folder");
            }
        }
    }

    // Names many programs share; never treated as one app's own.
    static readonly HashSet<string> Shared =
    [
        "microsoft", "windows", "google", "adobe", "nvidia", "intel", "amd", "apple", "programs", "packages", "temp", "cache",
        "commonfiles", "classes", "clients", "policies", "software", "wow6432node", "update", "updater", "setup", "installer",
        "uninstall", "game", "games", "driver", "drivers", "tools", "launcher", "app", "apps", "data", "desktop",
    ];

    static string Squash(string name) => string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    static string WithoutVersion(string name) => VersionText().Replace(name, " ");

    static HashSet<string> PublisherNames(string publisher)
    {
        var plain = CompanySuffix().Replace(publisher, " ").Trim();
        return new[] { Squash(publisher), Squash(plain), Squash(plain.Split(' ')[0]) }.Where(n => n.Length >= 3).ToHashSet();
    }

    [GeneratedRegex(@"\([^)]*\)|\b(v|version|release)\s*\d[\w.+-]*|\b\d+(\.\d+)+[\w.+-]*|\b(x64|x86|amd64|arm64|(32|64)[- ]?bit)\b", RegexOptions.IgnoreCase)]
    private static partial Regex VersionText();

    [GeneratedRegex(@"[,.]?\s+(inc|llc|ltd|limited|gmbh|ag|ab|corp|corporation|company|co|b\.?v|s\.?r\.?o|s\.?a|pty)\b\.?", RegexOptions.IgnoreCase)]
    private static partial Regex CompanySuffix();

    /// Folders the app's own registry entry points at.
    /// The app's own folder, if Windows knows it and it isn't shared.
    public static string? HomeOf(InstalledApp app) => PathsOf(app).FirstOrDefault(p => !IsProtected(p) && Directory.Exists(p));

    /// Apps whose size Windows doesn't record, with the folder to measure. Skips folders another app is in too.
    public static IEnumerable<(InstalledApp App, string Folder)> SizeFolders(IReadOnlyList<InstalledApp> apps)
    {
        var paths = apps.Select(a => (App: a, Paths: PathsOf(a).ToList())).ToList();
        foreach (var app in apps.Where(a => a.SizeKb is null))
        {
            // Not the uninstaller's folder: it is often shared, or only a small part of the app.
            var folder = app.InstallLocation != "" ? app.InstallLocation.Trim().Trim('"')
                : app.IconSource is null ? null : Path.GetDirectoryName(InstalledApps.ParseIcon(app.IconSource).Path);
            if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder)) continue;
            folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            if (Directory.Exists(folder) && !IsProtected(folder) && !paths.Any(p => p.App != app && p.Paths.Any(o => IsInside(o, folder)))) yield return (app, folder);
        }
    }

    static IEnumerable<string> PathsOf(InstalledApp app)
    {
        var uninstaller = app.UninstallString == "" ? "" : Uninstaller.Command(app.UninstallString, app.Id, File.Exists).File;
        var icon = app.IconSource is null ? "" : InstalledApps.ParseIcon(app.IconSource).Path;
        foreach (var raw in new[] { app.InstallLocation.Trim().Trim('"'), Path.GetDirectoryName(uninstaller), Path.GetDirectoryName(icon) })
            if (!string.IsNullOrWhiteSpace(raw) && Path.IsPathFullyQualified(raw))
                yield return Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
    }

    public static bool IsInside(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + @"\", StringComparison.OrdinalIgnoreCase);

    /// Windows itself, and any folder that holds more than one app's files.
    public static bool IsProtected(string folder) =>
        IsInside(folder, Environment.GetFolderPath(Environment.SpecialFolder.Windows))
        || Path.GetPathRoot(folder) == folder
        || KnownFolders.Any(known => IsInside(known, folder));

    static readonly List<string> KnownFolders =
    [
        .. Enum.GetValues<Environment.SpecialFolder>().Select(Environment.GetFolderPath).Where(p => p != ""),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
        .. DataRoots(),
    ];

    static IEnumerable<string> DataRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            local, Path.Combine(local, "Programs"), Path.Combine(Path.GetDirectoryName(local)!, "LocalLow"),
        }.Where(Directory.Exists);
    }

    static IEnumerable<string> ShortcutRoots() => new[]
    {
        Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms,
        Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory,
    }.Select(Environment.GetFolderPath).Where(Directory.Exists);

    // Skips links, so nothing outside the folder is ever counted.
    static readonly EnumerationOptions Everything = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
    static readonly EnumerationOptions TopOnly = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

    static IEnumerable<string> Folders(string root) => Directory.EnumerateDirectories(root, "*", TopOnly).Select(p => Path.GetFileName(p));

    static string[] SubKeys(RegistryKey parent, string name)
    {
        try
        {
            using var key = parent.OpenSubKey(name);
            return key?.GetSubKeyNames() ?? [];
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { return []; }
    }

    public static long SizeOf(string folder) => new DirectoryInfo(folder).EnumerateFiles("*", Everything).Sum(f =>
    {
        try { return f.Length; }
        catch (IOException) { return 0; } // deleted while counting
    }) / 1024;
}
