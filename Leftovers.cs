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
    public bool IsKey => Kind is "Registry key" or "COM entry" or "File association";
    public string SizeText => InstalledApp.FormatSize(SizeKb);
    public PathParts Parts => PathParts.Of(Path);
    public override string ToString() => $"{Kind} {Path}";
}

/// A path split before its last name, so a narrow column can shorten the start and still show the end.
public sealed record PathParts(string Start, string End)
{
    public static PathParts Of(string path) => path.LastIndexOf('\\') is > 0 and var at ? new(path[..at], path[at..]) : new("", path);
}

/// Finds what an uninstalled app left behind. Only looks; never changes anything.
/// Matches exact names and recorded paths, and skips whatever another app still uses.
public static partial class Leftovers
{
    static readonly (RegistryHive Hive, RegistryView View, string Path, string Label)[] SoftwareKeys =
    [
        (RegistryHive.CurrentUser, RegistryView.Registry64, "Software", @"HKCU\Software"),
        (RegistryHive.LocalMachine, RegistryView.Registry64, "SOFTWARE", @"HKLM\SOFTWARE"),
        (RegistryHive.LocalMachine, RegistryView.Registry32, "SOFTWARE", @"HKLM\SOFTWARE\WOW6432Node"),
    ];

    /// With `force`, the app is still installed: its entry in Windows' list is included too.
    public static List<Leftover> Find(InstalledApp app, IEnumerable<InstalledApp> installed, bool sizes = true, bool force = false)
    {
        // Windows clears up after Store apps itself, and a name match could be a desktop version
        // or part of Windows: "Windows Media Player" is both a Store app and a Windows folder.
        if (app.Package is not null) return [];

        var others = installed.Where(o => (o.Hive, o.View, o.Id) != (app.Hive, app.View, app.Id)).ToList();
        var inUse = others.SelectMany(PathsOf).ToList();
        bool Free(string folder) => !IsProtected(folder) && !inUse.Any(p => IsInside(p, folder));
        var match = new NameMatch(app, others);
        var found = new List<Leftover>();
        if (force && InstalledApps.IsInstalled(app)) found.Add(new("Registry key", InstalledApps.EntryOf(app), "Keeps the app on Windows' list"));

        void AddFolder(string path, string why)
        {
            if (Free(path) && Directory.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                found.Add(new("Folder", path, why));
        }

        var homes = PathsOf(app).Where(Free).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var home in homes) AddFolder(home, "Named in the app's own install record");

        foreach (var folder in SteamFolders(app)) AddFolder(folder, "Steam keeps this game's extras here");

        foreach (var root in DataRoots())
            foreach (var (path, why) in match.In(Folders(root), name => Folders(Path.Combine(root, name))))
                AddFolder(Path.Combine(root, path), why);

        const string Appeared = "Appeared while the app was being installed";
        var watched = FromInstall(app, others);
        var watchedFolders = watched.Where(w => w.Kind == "Folder" && Free(w.Path)).Select(w => w.Path).ToList();
        foreach (var path in watchedFolders) AddFolder(path, Appeared);

        // Everything below is matched by the program it runs, never by name.
        var owned = homes.Concat(watchedFolders).Concat(found.Where(f => f.Kind == "Folder").Select(f => f.Path)).ToList();
        if (force && HasDriver(owned)) throw new InvalidOperationException("It has a driver in its folder, and removing that by force could stop Windows from starting.");

        foreach (var root in ShortcutRoots())
        {
            foreach (var file in Directory.EnumerateFiles(root, "*.lnk", Everything))
                if (match.IsApp(Path.GetFileNameWithoutExtension(file)))
                    found.Add(new("Shortcut", file, "Named after the app"));
            // Launchers make web-style shortcuts for their games.
            if (app.GameLink is { } link)
                foreach (var file in Directory.EnumerateFiles(root, "*.url", Everything))
                    if (match.IsApp(Path.GetFileNameWithoutExtension(file)) && Opens(file, link))
                        found.Add(new("Shortcut", file, "Starts the game"));
        }

        foreach (var (hive, view, path, label) in SoftwareKeys)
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

        // Only what is still there, and what Buckoff would record today.
        if (watched.Count > 0)
            found.AddRange(watched.Where(w => w.Kind != "Folder").Intersect(Here()).Select(w => new Leftover(w.Kind, w.Path, Appeared)));

        found.AddRange(Classes(owned));
        found.AddRange(Services(owned));
        found.AddRange(Tasks(owned));
        found.AddRange(FirewallRules(owned));

        // A folder or key already covers everything inside it.
        var folders = found.Where(f => f.Kind == "Folder").Select(f => f.Path).ToList();
        var keys = found.Where(f => f.Kind == "Registry key").Select(f => f.Path).ToList();
        return [.. found
            .Where(f => !f.OnDisk || !folders.Any(p => !p.Equals(f.Path, StringComparison.OrdinalIgnoreCase) && IsInside(f.Path, p)))
            .Where(f => f.Kind != "Registry key" || !keys.Any(p => !p.Equals(f.Path, StringComparison.OrdinalIgnoreCase) && IsInside(f.Path, p)))
            .DistinctBy(f => (f.Kind, (f.Id ?? f.Path).ToLowerInvariant()))
            .Select(f => sizes && f.Kind == "Folder" ? f with { SizeKb = SizeOf(f.Path) } : f)];
    }

    /// Apps removed before Buckoff was here: something still starts a program of theirs, but its folder is gone.
    /// Goes only by that, because a folder nobody recognises may still be somebody's.
    public static List<InstalledApp> Removed(List<InstalledApp> installed)
    {
        var inUse = installed.SelectMany(PathsOf).ToList();
        var names = installed.SelectMany(a => (string[])[Squash(a.Name), Squash(WithoutVersion(a.Name))]).ToHashSet();
        return [.. Programs().Select(c => ProgramIn(c)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => GoneApp(p, DataRoots(), File.Exists, Directory.Exists)).OfType<InstalledApp>()
            .DistinctBy(a => a.InstallLocation.ToLowerInvariant())
            .Where(a => !inUse.Any(p => IsInside(p, a.InstallLocation) || a.Publisher != "" && p.Equals(Path.GetDirectoryName(a.InstallLocation), StringComparison.OrdinalIgnoreCase))
                && !names.Contains(Squash(a.Publisher != "" ? a.Publisher : a.Name)))
            .OrderBy(a => a.Name)];
    }

    /// What those apps left. Skips any that came back since.
    public static List<Leftover> Old(List<InstalledApp> removed, List<InstalledApp> installed) =>
        [.. removed.Where(a => !Directory.Exists(a.InstallLocation)).AsParallel().AsOrdered().WithDegreeOfParallelism(4)
            .SelectMany(a => Find(a, installed).Select(f => f with { Why = $"From {a.Name}. {f.Why}" })).AsEnumerable().DistinctBy(f => f.Key)];

    /// The app a missing program belonged to, going by its folder. Null if the program is there, or too little is missing to tell.
    public static InstalledApp? GoneApp(string program, IEnumerable<string> roots, Func<string, bool> fileExists, Func<string, bool> folderExists)
    {
        // 32-bit programs' entries can mean "Program Files (x86)" when they say "Program Files".
        if (fileExists(program) || fileExists(program.Replace(@"\Program Files\", @"\Program Files (x86)\", StringComparison.OrdinalIgnoreCase))) return null;
        if (roots.Where(r => IsInside(program, r)).MaxBy(r => r.Length) is not { } root || !folderExists(root)) return null;
        var parts = program[(root.Length + 1)..].Split('\\');
        if (parts.Length < 2 || Shared.Contains(Squash(parts[0])) || Squash(parts[0]).StartsWith("windows")) return null;
        var top = Path.Combine(root, parts[0]);
        if (!folderExists(top)) return Gone(parts[0], "", top);
        // Its publisher's folder is still there. The full name keeps a folder called "bin" from matching every other "bin".
        return parts.Length > 2 && !folderExists(Path.Combine(top, parts[1])) ? Gone($"{parts[0]} {parts[1]}", parts[0], Path.Combine(top, parts[1])) : null;

        static InstalledApp Gone(string name, string publisher, string folder) =>
            new() { Name = name, Publisher = publisher, InstallLocation = folder, Hive = RegistryHive.CurrentUser, View = RegistryView.Default, Id = "Gone " + folder };
    }

    /// The program a command starts, without its arguments. Null unless it is a full path.
    public static string? ProgramIn(string command)
    {
        var text = Environment.ExpandEnvironmentVariables(command).Trim();
        if (text.StartsWith(@"\??\")) text = text[4..];
        return ProgramPath().Match(text) is { Success: true } m && !m.Groups[1].Value.Contains(@"\..\") ? m.Groups[1].Value : null;
    }

    [GeneratedRegex(@"^""?([a-z]:\\[^""<>|?*]+?\.(?:exe|dll|sys|ocx|scr|com))(?=[""\s,]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ProgramPath();

    /// Every command Windows has on record that Buckoff can clean up.
    static List<string> Programs()
    {
        var found = new List<string?>();
        foreach (var (hive, path) in new[] { (Registry.CurrentUser, "Software"), (Registry.LocalMachine, "SOFTWARE"), (Registry.LocalMachine, @"SOFTWARE\WOW6432Node") })
        {
            using var run = hive.OpenSubKey(path + @"\Microsoft\Windows\CurrentVersion\Run");
            found.AddRange(run?.GetValueNames().Select(n => run.GetValue(n) as string) ?? []);
        }
        foreach (var (hive, path) in new[] { (Registry.CurrentUser, @"Software\Classes"), (Registry.LocalMachine, @"SOFTWARE\Classes") })
        {
            using var classes = hive.OpenSubKey(path);
            if (classes is null) continue;
            foreach (var list in new[] { "CLSID", @"WOW6432Node\CLSID" })
                foreach (var id in SubKeys(classes, list))
                    found.AddRange(new[] { "InprocServer32", "LocalServer32" }.Select(s => Default(classes, $@"{list}\{id}\{s}")));
            foreach (var name in classes.GetSubKeyNames().Where(n => !IsSharedType(n)).Concat(SubKeys(classes, "Applications").Select(n => $@"Applications\{n}")))
                found.AddRange(SubKeys(classes, $@"{name}\shell").Select(verb => Default(classes, $@"{name}\shell\{verb}\command")));
        }
        found.AddRange(AllServices().Select(s => s.Program));
        found.AddRange(AllTasks().SelectMany(t => t.Programs));
        using var rules = Registry.LocalMachine.OpenSubKey(FirewallKey);
        found.AddRange(rules?.GetValueNames().Select(id => rules.GetValue(id) is string rule ? FirewallRule(rule)?.Program : null) ?? []);
        found.AddRange(ShortcutTargets());
        return [.. found.OfType<string>()];
    }

    static List<string> ShortcutTargets()
    {
        var found = new List<string>();
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        foreach (var file in ShortcutRoots().SelectMany(root => Directory.EnumerateFiles(root, "*.lnk", Everything)))
        {
            try { found.Add((string)shell.CreateShortcut(file).TargetPath); }
            catch (COMException) { } // a damaged shortcut
        }
        return found;
    }

    /// The installed app whose folder this program is in. A game in Steam's folder is the game, not Steam.
    public static InstalledApp? AppOf(string program, IEnumerable<InstalledApp> installed) => installed
        .SelectMany(a => PathsOf(a).Where(p => !IsProtected(p) && IsInside(program, p)).Select(p => (App: a, p.Length)))
        .OrderByDescending(f => f.Length).FirstOrDefault().App;

    public const string ServicesKey = @"SYSTEM\CurrentControlSet\Services";
    public const string FirewallKey = ServicesKey + @"\SharedAccess\Parameters\FirewallPolicy\FirewallRules";

    /// True if the command's program, not merely one of its arguments, is in one of the folders.
    public static bool RunsFrom(string command, List<string> folders)
    {
        var program = Environment.ExpandEnvironmentVariables(command).TrimStart().TrimStart('"');
        if (program.StartsWith(@"\??\")) program = program[4..];
        return !program.Contains(@"\..\") && folders.Any(f => program.StartsWith(f + @"\", StringComparison.OrdinalIgnoreCase));
    }

    static bool Opens(string file, string link)
    {
        try { return File.ReadLines(file).Any(l => l.StartsWith("URL=" + link, StringComparison.OrdinalIgnoreCase)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// Steam keeps workshop items and shaders outside the game's folder, named after the game's number.
    public static IEnumerable<string> SteamFolders(InstalledApp app) =>
        SteamGame().Match(app.Id + "|" + app.InstallLocation) is { Success: true } m
            ? [$@"{m.Groups[2].Value}\workshop\content\{m.Groups[1].Value}", $@"{m.Groups[2].Value}\shadercache\{m.Groups[1].Value}"] : [];

    [GeneratedRegex(@"^Steam App (\d+)\|([a-z]:\\.*\\steamapps)\\common\\", RegexOptions.IgnoreCase)]
    private static partial Regex SteamGame();

    /// COM entries and file types whose programs are all in the app's folders.
    static IEnumerable<Leftover> Classes(List<string> owned)
    {
        if (owned.Count == 0) yield break;
        using var pc = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var everyone = pc.OpenSubKey(@"SOFTWARE\Classes");
        bool IsOwn(RegistryKey classes, string name) => IsOwnFileType([.. SubKeys(classes, $@"{name}\shell").Select(verb => Default(classes, $@"{name}\shell\{verb}\command"))], Default(classes, $@"{name}\DefaultIcon"), owned);
        foreach (var (hive, path, label) in new[] { (RegistryHive.CurrentUser, @"Software\Classes", @"HKCU\Software\Classes"), (RegistryHive.LocalMachine, @"SOFTWARE\Classes", @"HKLM\SOFTWARE\Classes") })
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var classes = root.OpenSubKey(path);
            if (classes is null) continue;
            foreach (var list in new[] { "CLSID", @"WOW6432Node\CLSID" })
                foreach (var id in SubKeys(classes, list))
                {
                    var servers = new[] { "InprocServer32", "LocalServer32" }.Select(s => Default(classes, $@"{list}\{id}\{s}")).OfType<string>().ToList();
                    if (servers.Count > 0 && servers.All(s => RunsFrom(s, owned)))
                        yield return new("COM entry", $@"{label}\{list}\{id}", Default(classes, $@"{list}\{id}") is { Length: > 0 } name ? $"Loads {name} from the app's folder" : "Loads a program from the app's folder");
                }
            foreach (var name in classes.GetSubKeyNames().Where(n => !IsSharedType(n)).Concat(SubKeys(classes, "Applications").Select(n => $@"Applications\{n}")))
            {
                // A type that is also set up for the whole PC by something else is shared, even if this user's part of it isn't.
                if (IsOwn(classes, name) && (hive == RegistryHive.LocalMachine || !Exists(everyone, name) || IsOwn(everyone!, name)))
                    yield return new("File association", $@"{label}\{name}", "Opens files with the app's program");
            }
        }
    }

    /// Right-click menus and link types that every app adds to, so no single app owns them.
    public static bool IsSharedType(string name) => name[0] is '.' or '*' || SharedTypes.Contains(name);
    static readonly HashSet<string> SharedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Directory", "Folder", "Drive", "AllFilesystemObjects", "AllProtocols", "DesktopBackground", "LibraryFolder", "SystemFileAssociations", "Unknown", "Network", "NetServer", "NetShare", "Printers",
        "http", "https", "ftp", "mailto", "file", "tel", "webcal", "InternetShortcut", "lnkfile", "exefile", "txtfile", "htmlfile", "regfile", "batfile", "cmdfile",
    };

    static bool Exists(RegistryKey? parent, string name)
    {
        try
        {
            using var key = parent?.OpenSubKey(name);
            return key is not null;
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { return true; } // can't tell, so leave it
    }

    /// An app can take over a type that belongs to Windows, like "txtfile". Those keep an icon or a command from elsewhere, and stay.
    public static bool IsOwnFileType(List<string?> commands, string? icon, List<string> owned) =>
        commands.Count > 0 && commands.All(c => c is not null && RunsFrom(c, owned))
        && (string.IsNullOrWhiteSpace(icon) || icon.Trim(' ', '"') == "%1" || RunsFrom(icon, owned));

    static string? Default(RegistryKey parent, string name)
    {
        try
        {
            using var key = parent.OpenSubKey(name);
            return key?.GetValue(null) as string;
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    static bool HasDriver(List<string> owned)
    {
        using var services = Registry.LocalMachine.OpenSubKey(ServicesKey);
        foreach (var name in services?.GetSubKeyNames() ?? [])
        {
            try
            {
                using var key = services!.OpenSubKey(name);
                if (key?.GetValue("Type") is int type && (type & 0xB) != 0 && key.GetValue("ImagePath") is string program && RunsFrom(program, owned)) return true;
            }
            catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { }
        }
        return false;
    }

    // Drivers are left out: removing the wrong one can stop Windows from starting.
    static IEnumerable<Leftover> Services(List<string> owned) =>
        AllServices().Where(s => RunsFrom(s.Program, owned)).Select(s => new Leftover("Service", s.Name, "Runs a program from the app's folder"));

    static IEnumerable<(string Name, string Program)> AllServices()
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
            yield return (name, program);
        }
    }

    static IEnumerable<Leftover> Tasks(List<string> owned) =>
        AllTasks().Where(t => t.Programs.Count > 0 && t.Programs.All(p => RunsFrom(p, owned))).Select(t => new Leftover("Scheduled task", t.Path, "Runs a program from the app's folder"));

    static List<(string Path, List<string> Programs)> AllTasks()
    {
        var found = new List<(string, List<string>)>();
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
                found.Add(((string)task.Path, TaskPrograms((string)task.Xml)));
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
        "commonfiles", "internetexplorer", "modifiablewindowsapps", "referenceassemblies", "msbuild", "dotnet", "packagecache", "classes", "clients", "policies", "software", "wow6432node", "update", "updater", "setup", "installer",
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
        // A game's uninstaller and icon belong to its launcher.
        var uninstaller = app.UninstallString == "" || app.Launcher is not null ? "" : Uninstaller.Command(app.UninstallString, app.Id, File.Exists).File;
        var icon = app.IconSource is null || app.Launcher is not null ? "" : InstalledApps.ParseIcon(app.IconSource).Path;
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
