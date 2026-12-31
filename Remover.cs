using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Buckoff;

/// One removal's saved settings. Items are pairs of kind and name; Tasks maps a task's path to its file.
public sealed record Backup(string App, DateTime When, string[][] Items, Dictionary<string, string> Tasks)
{
    [System.Text.Json.Serialization.JsonIgnore] public string Folder { get; init; } = "";

    /// "Krita's", "Old apps'"
    [System.Text.Json.Serialization.JsonIgnore] public string Whose => App + (App.EndsWith('s') ? "'" : "'s");
    public string WhenText => When.ToString("d MMM yyyy, HH:mm");
    public string Contents => string.Join(", ", Items.GroupBy(i => i[0] == "COM entry" ? i[0] : i[0].ToLowerInvariant()).Select(g => g.Count() == 1 ? $"1 {g.Key}" : $"{g.Count()} {Plural(g.Key)}"));
    /// Files stay in the Recycle Bin; the backup only knows where they were. Backups from before 1.4 don't list them.
    [System.Text.Json.Serialization.JsonIgnore] public List<string> Files => [.. Items.Where(i => i[0] is "Folder" or "Shortcut").Select(i => i[1])];
    public string What => Files.Count == 0 ? "settings" : Files.Count == Items.Length ? "files" : "files and settings";
    /// Windows only reads these from the registry when it starts.
    public bool NeedsRestart => Items.Any(i => i[0] is "Service" or "Firewall rule");
    public override string ToString() => $"{App}, {WhenText}";

    static string Plural(string kind) => kind.EndsWith("ry") ? kind[..^1] + "ies" : kind + "s";
}

public sealed record BackupLine(string Kind, string Name, string Holds)
{
    public PathParts Parts => PathParts.Of(Name);
    public override string ToString() => $"{Kind} {Name}";
}

/// Removes chosen leftovers so that it can be undone: files go to the Recycle Bin,
/// and settings are backed up before anything is touched.
public static partial class Remover
{
    /// Takes an app whose files are gone off Windows' list. Returns what went wrong, if anything did.
    public static string? ClearEntry(InstalledApp app)
    {
        if (!InstalledApps.Read(store: false).Any(a => a.Broken && a.Stamp == app.Stamp)) return "Its files are back, so nothing was changed.";
        return Remove(app.Name, [new("Registry key", InstalledApps.EntryOf(app), "")], 0).Problem;
    }

    /// Everything a backup would put back: each registry key with the values it holds, and the other settings by name.
    public static List<BackupLine> Contents(Backup backup)
    {
        var keys = new List<(string Key, List<string> Values)>();
        foreach (var name in new[] { MyRegistry, AdminRegistry })
            if (Path.Combine(backup.Folder, name) is var path && File.Exists(path)) keys.AddRange(ReadKeys(File.ReadAllText(path)));
        var lines = new List<BackupLine>();
        var bin = InBin(backup);
        foreach (var item in backup.Items)
        {
            if (backup.Files.Contains(item[1]))
            {
                lines.Add(new(item[0], item[1], OnDisk(item[1]) ? "Already there" : bin.ContainsKey(item[1]) ? "In the Recycle Bin" : "No longer in the Recycle Bin"));
                continue;
            }
            var key = item[0] switch { "Registry key" or "COM entry" or "File association" => item[1], "Service" => $@"HKLM\{Leftovers.ServicesKey}\{item[1]}", _ => null };
            var inside = key is null ? [] : keys.Where(k => Leftovers.IsInside(k.Key, key)).ToList();
            if (inside.Count == 0) lines.Add(new(item[0], item[1], ""));
            foreach (var (found, values) in inside) lines.Add(new(item[0], found, string.Join(", ", values)));
        }
        return lines;
    }

    public static List<(string Key, List<string> Values)> ReadKeys(string reg)
    {
        var keys = new List<(string, List<string>)>();
        foreach (var line in reg.Split('\n').Select(l => l.TrimEnd('\r')))
        {
            if (line.StartsWith('[') && line.EndsWith(']'))
                keys.Add((line[1..^1].Replace("HKEY_CURRENT_USER\\", "HKCU\\").Replace("HKEY_LOCAL_MACHINE\\", "HKLM\\"), []));
            else if (keys.Count > 0 && line.StartsWith("@=")) keys[^1].Item2.Add("(Default)");
            else if (keys.Count > 0 && ValueName().Match(line) is { Success: true } m) keys[^1].Item2.Add(m.Groups[1].Value.Replace("\\\"", "\"").Replace(@"\\", @"\"));
        }
        return keys;
    }

    [GeneratedRegex("""^"((?:[^"\\]|\\.)*)"=""")]
    private static partial Regex ValueName();

    /// Moves a backup to the Recycle Bin.
    public static bool DeleteBackup(Backup backup, nint window) =>
        Path.GetDirectoryName(backup.Folder) == BackupRoot && Recycle(backup.Folder, window);

    public static string BackupRoot { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Buckoff", "Backups");

    /// Returns the backup folder, if one was needed, and what went wrong, if anything did.
    /// The caller should scan again to learn what is really gone.
    public static (string? Backup, string? Problem) Remove(string appName, IReadOnlyList<Leftover> chosen, nint window)
    {
        string? backup = null, problem = null;
        var settings = chosen.Where(c => !c.OnDisk).ToList();
        if (chosen.Count > 0)
        {
            try
            {
                backup = BackUp(appName, [.. chosen]);
                var mine = settings.Where(s => s.Path.StartsWith(@"HKCU\")).ToList();
                if (mine.Count > 0) Import(DeletionFile(mine));
                // Tasks the user made can go without admin rights, so try that before asking.
                var admin = settings.Except(mine).Where(s => s.Kind != "Scheduled task" || !DeleteTask(s.Path)).ToList();
                if (admin.Count > 0) AskForAdmin("--remove", JsonSerializer.Serialize(admin.Select(i => new[] { i.Kind, i.Id ?? i.Path })), "Windows couldn't remove some of them.");
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223) { problem = "Windows needed permission, and it was declined."; }
            catch (Exception e) { problem = e.Message; }
        }
        // Last, so services have stopped using them.
        var binned = 0;
        foreach (var item in chosen.Where(c => c.OnDisk))
            if (Recycle(item.Path, window)) binned++;
            else
                problem ??= InUse.By([item.Path]) is { Count: > 0 } users
                    ? $"{string.Join(", ", users)} is using some of the files. Close it, then try again."
                    : "Some files are in use, or removing them was cancelled.";
        if (backup is not null && settings.Count == 0 && binned == 0) // nothing happened, so there is nothing to undo
        {
            Directory.Delete(backup, true);
            backup = null;
        }
        return (backup, problem);
    }

    static bool OnDisk(string path) => File.Exists(path) || Directory.Exists(path);

    /// Which of a backup's files are in the Recycle Bin, and under what name.
    static Dictionary<string, string> InBin(Backup backup)
    {
        var found = new Dictionary<string, string>();
        var user = WindowsIdentity.GetCurrent().User!.Value;
        foreach (var drive in backup.Files.GroupBy(p => Path.GetPathRoot(p)!))
        {
            var bin = Path.Combine(drive.Key, "$Recycle.Bin", user);
            if (!Directory.Exists(bin)) continue;
            var records = new List<(string Path, DateTime Deleted, string Data)>();
            foreach (var record in Directory.EnumerateFiles(bin, "$I*"))
            {
                try
                {
                    if (ReadBinRecord(File.ReadAllBytes(record)) is var (path, deleted) && Path.Combine(bin, "$R" + Path.GetFileName(record)[2..]) is var data && OnDisk(data)) records.Add((path, deleted, data));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            // The same folder may have been removed more than once. This backup's went in just after the backup was made.
            var from = backup.When.ToUniversalTime();
            foreach (var file in drive)
                if (records.Where(r => r.Path.Equals(file, StringComparison.OrdinalIgnoreCase) && r.Deleted > from.AddSeconds(-5) && r.Deleted < from.AddHours(1)).OrderBy(r => r.Deleted).FirstOrDefault().Data is { } data)
                    found[file] = data;
        }
        return found;
    }

    /// Windows keeps a small "$I" file for everything in the bin: format, size, time deleted, and where it was.
    public static (string Path, DateTime Deleted)? ReadBinRecord(byte[] record)
    {
        if (record.Length < 28) return null;
        var start = BitConverter.ToInt64(record) switch { 1 => 24, 2 => 28, _ => 0 }; // version 2 has the path's length first
        if (start == 0) return null;
        try { return (Encoding.Unicode.GetString(record[start..]).Split('\0')[0], DateTime.FromFileTimeUtc(BitConverter.ToInt64(record, 16))); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    /// Moves a backup's files out of the Recycle Bin. Never replaces anything. Returns what couldn't be put back.
    static List<string> RestoreFiles(Backup backup, nint window)
    {
        var problems = new List<string>();
        var bin = InBin(backup);
        foreach (var file in backup.Files)
        {
            var name = Path.GetFileName(file);
            if (OnDisk(file))
            {
                if (bin.ContainsKey(file)) problems.Add($"{name} is there already, so the old one stays in the Recycle Bin.");
            }
            else if (!bin.TryGetValue(file, out var data)) problems.Add($"{name} is no longer in the Recycle Bin.");
            else if (!Shell(2 /* FO_MOVE */, data, file, 0x10 | 0x200 /* NOCONFIRMATION | NOCONFIRMMKDIR */, window) || !OnDisk(file)) problems.Add($"Windows couldn't put {name} back.");
            else
            {
                try { File.Delete(Path.Combine(Path.GetDirectoryName(data)!, "$I" + Path.GetFileName(data)[2..])); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // only leaves an empty line in the bin
            }
        }
        return problems;
    }

    /// Runs a second copy of Buckoff as admin, so there is one prompt however many items there are.
    public static void AskForAdmin(string job, string content, string failure) => WithLockedFile(content, file =>
    {
        using var admin = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"{job} \"{file}\"") { UseShellExecute = true, Verb = "runas" })!;
        admin.WaitForExit();
        if (admin.ExitCode != 0) throw new IOException(failure);
    });

    sealed record AdminRestore(string? Registry, Dictionary<string, string> Tasks);

    public static List<Backup> Backups()
    {
        var found = new List<Backup>();
        if (!Directory.Exists(BackupRoot)) return found;
        foreach (var folder in Directory.EnumerateDirectories(BackupRoot))
        {
            try
            {
                if (JsonSerializer.Deserialize<Backup>(File.ReadAllText(Path.Combine(folder, Index))) is { App: not null, Items: not null, Tasks: not null } backup)
                    found.Add(backup with { Folder = folder });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { } // not a finished backup
        }
        return [.. found.OrderByDescending(b => b.When)];
    }

    /// Puts a backup's files back, then its settings over whatever is there now. The backup is kept. Returns what went wrong, if anything did.
    public static string? Restore(Backup backup, nint window)
    {
        var problems = RestoreFiles(backup, window);
        if (RestoreSettings(backup) is { } problem) problems.Add(problem);
        return problems.Count == 0 ? null : string.Join(" ", problems);
    }

    static string? RestoreSettings(Backup backup)
    {
        try
        {
            string? Text(string name) => Path.Combine(backup.Folder, name) is var path && File.Exists(path) ? File.ReadAllText(path) : null;
            if (Text(MyRegistry) is { } mine) Import(mine);
            var tasks = backup.Tasks.ToDictionary(t => t.Key, t => Text(Path.GetFileName(t.Value)) ?? throw new IOException($"{t.Value} is missing from the backup."));
            var admin = new AdminRestore(Text(AdminRegistry), tasks.Where(t => !CreateTask(t.Key, t.Value)).ToDictionary());
            if (admin.Registry is not null || admin.Tasks.Count > 0)
                AskForAdmin("--restore", JsonSerializer.Serialize(admin), "Windows couldn't restore some of them.");
            return null;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return "Some settings need permission from Windows, and it was declined."; }
        catch (Exception e) { return e.Message; }
    }

    public static bool RestoreAsAdmin(string file)
    {
        var job = JsonSerializer.Deserialize<AdminRestore>(File.ReadAllText(file))!;
        var ok = true;
        foreach (var (path, xml) in job.Tasks) ok &= CreateTask(path, xml);
        if (job.Registry is not null) Import(job.Registry);
        return ok;
    }

    static bool CreateTask(string path, string xml)
    {
        var ok = false;
        WithLockedFile(xml, file => ok = Exec("schtasks.exe", "/create", "/tn", path, "/xml", file, "/f").Code == 0);
        return ok;
    }

    /// The admin copy's whole job. One failure doesn't stop the rest.
    public static bool RemoveAsAdmin(string file)
    {
        var items = JsonSerializer.Deserialize<string[][]>(File.ReadAllText(file))!.Select(i => new Leftover(i[0], i[1], "")).ToLookup(i => i.Kind);
        var ok = true;
        void Try(Action action)
        {
            try { action(); }
            catch (Exception) { ok = false; }
        }

        foreach (var service in items["Service"])
        {
            Exec("sc.exe", "stop", service.Path);
            for (var i = 0; i < 20 && Exec("sc.exe", "query", service.Path) is (0, var state) && !state.Contains("STOPPED"); i++) Thread.Sleep(500);
            ok &= Exec("sc.exe", "delete", service.Path).Code == 0;
        }
        foreach (var task in items["Scheduled task"]) ok &= DeleteTask(task.Path);
        var registry = items.SelectMany(g => g).Where(i => i.IsKey || i.Kind == "Startup entry").ToList();
        if (registry.Count > 0) Try(() => Import(DeletionFile(registry)));
        var rules = items["Firewall rule"].Select(r => r.Path).ToList();
        if (rules.Count > 0) ok &= RemoveFirewallRules(rules);
        return ok;
    }

    static bool DeleteTask(string path) => Exec("schtasks.exe", "/delete", "/tn", path, "/f").Code == 0;

    // Asks the firewall itself, because it ignores direct registry edits until a restart.
    static bool RemoveFirewallRules(List<string> ids)
    {
        var rules = FirewallRules(ids);
        var ok = rules.Count == ids.Count;
        foreach (var rule in rules)
        {
            try { rule.Delete_(); }
            catch (COMException) { ok = false; }
        }
        return ok;
    }

    /// Windows' own records of these firewall rules. Found by ID, because different rules often share a name.
    public static List<dynamic> FirewallRules(List<string> ids)
    {
        dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator")!)!;
        var found = new List<dynamic>();
        foreach (var rule in locator.ConnectServer(".", @"root\StandardCimv2").ExecQuery("SELECT * FROM MSFT_NetFirewallRule"))
            // Not rule.InstanceID: C# only gets that right for the first rule it reads.
            if (ids.Contains((string)rule.Properties_.Item("InstanceID").Value)) found.Add(rule);
        return found;
    }

    /// Input travels in an environment variable, so it can never be read as a command.
    public static (int Code, string Output) PowerShell(string script, string input = "")
    {
        var start = Tool(@"WindowsPowerShell\v1.0\powershell.exe", "-NoProfile", "-NonInteractive", "-Command", script);
        start.Environment["BUCKOFF_INPUT"] = input;
        return Exec(start);
    }

    const string Header = "Windows Registry Editor Version 5.00";
    const string Index = "Contents.json", MyRegistry = "Registry.reg", AdminRegistry = "Registry (admin).reg";

    static string BackUp(string appName, List<Leftover> items)
    {
        // Kept apart because the admin copy may run as a different user, with its own HKCU.
        StringBuilder mine = new(), admins = new();
        var tasks = new List<(string Name, string Xml)>();
        foreach (var item in items)
        {
            var text = item.Path.StartsWith(@"HKCU\") ? mine : admins;
            switch (item.Kind)
            {
                case "Folder" or "Shortcut": break; // the Recycle Bin has them
                case "Registry key" or "COM entry" or "File association": text.Append(Export(item.Path)); break;
                case "Service": text.Append(Export($@"HKLM\{Leftovers.ServicesKey}\{item.Path}")); break;
                case "Startup entry": AddValue(text, SplitValue(item.Path)); break;
                case "Firewall rule": AddValue(text, ($@"HKLM\{Leftovers.FirewallKey}", item.Id!)); break;
                case "Scheduled task":
                    dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
                    scheduler.Connect();
                    tasks.Add((item.Path, (string)scheduler.GetFolder(@"\").GetTask(item.Path).Xml));
                    break;
                default: throw new InvalidOperationException($"Don't know how to back up a {item.Kind}.");
            }
        }

        var folder = Path.Combine(BackupRoot, $"{SafeName(appName)} {DateTime.Now:yyyy-MM-dd HHmmss}");
        Directory.CreateDirectory(folder);
        void Save(string name, string content) => File.WriteAllText(Path.Combine(folder, name), content, Encoding.Unicode);
        if (mine.Length > 0) Save(MyRegistry, $"{Header}\r\n\r\n{mine}");
        if (admins.Length > 0) Save(AdminRegistry, $"{Header}\r\n\r\n{admins}");
        var files = new Dictionary<string, string>();
        foreach (var (name, xml) in tasks) Save(files[name] = $"Task {files.Count + 1} {SafeName(name.Trim('\\'))}.xml", xml);
        File.WriteAllText(Path.Combine(folder, "How to restore.txt"), """
            In Buckoff: open Backups, open this one and choose Restore. By hand:
            Registry files: double-click them. Then restart Windows if they held services or firewall rules.
            Task files: open Task Scheduler, choose Action > Import Task, and pick the file.
            Files and folders: restore them from the Recycle Bin.
            """);
        // Last, so a half-written backup is never offered.
        Save(Index, JsonSerializer.Serialize(new Backup(appName, DateTime.Now, [.. items.Select(i => new[] { i.Kind, i.Path })], files)));
        return folder;

        static void AddValue(StringBuilder text, (string Key, string Name) value)
        {
            using var key = Open(value.Key);
            var data = key?.GetValue(value.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string
                ?? throw new IOException($"Couldn't back up {value.Name}, so no settings were removed.");
            text.AppendLine($"[{FullName(value.Key)}]").AppendLine(ValueLine(value.Name, data, key!.GetValueKind(value.Name))).AppendLine();
        }
    }

    static string SafeName(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    static string Export(string key)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"buckoff-{Guid.NewGuid():N}.reg");
        try
        {
            if (Exec("reg.exe", "export", FullName(key), temp, "/y").Code != 0) throw new IOException($"Couldn't back up {key}, so no settings were removed.");
            var text = File.ReadAllText(temp);
            return text[text.IndexOf('[')..];
        }
        finally { File.Delete(temp); }
    }

    /// In a .reg file, "[-key]" deletes a key and "name"=- deletes a value.
    public static string DeletionFile(IEnumerable<Leftover> items)
    {
        var text = new StringBuilder(Header).AppendLine().AppendLine();
        foreach (var item in items)
        {
            if (item.Path.Any(char.IsControl)) continue; // would break the file's line format
            if (item.IsKey) text.AppendLine($"[-{FullName(item.Path)}]").AppendLine();
            else
            {
                var (key, name) = SplitValue(item.Path);
                text.AppendLine($"[{FullName(key)}]").AppendLine($"\"{Escape(name)}\"=-").AppendLine();
            }
        }
        return text.ToString();
    }

    static void Import(string content) => WithLockedFile(content, file =>
    {
        if (Exec("reg.exe", "import", file).Code != 0) throw new IOException("Windows couldn't change some registry entries.");
    });

    /// Holds the file open so nothing can swap its contents while an admin prompt is up.
    static void WithLockedFile(string content, Action<string> use)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"buckoff-{Guid.NewGuid():N}.reg");
        try
        {
            File.WriteAllText(temp, content, Encoding.Unicode);
            using var hold = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new StreamReader(hold);
            if (reader.ReadToEnd() != content) throw new IOException("Buckoff's list was changed by another program.");
            use(temp);
        }
        finally { File.Delete(temp); }
    }

    /// Runs one of Windows' own tools from System32, hidden.
    static (int Code, string Output) Exec(string tool, params string[] args) => Exec(Tool(tool, args));

    static ProcessStartInfo Tool(string tool, params string[] args) =>
        new(Path.Combine(Environment.SystemDirectory, tool), args) { CreateNoWindow = true, RedirectStandardOutput = true };

    static (int Code, string Output) Exec(ProcessStartInfo start)
    {
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    public static string ValueLine(string name, string data, RegistryValueKind kind) =>
        $"\"{Escape(name)}\"=hex({(kind == RegistryValueKind.ExpandString ? 2 : 1)}):"
        + string.Join(',', Encoding.Unicode.GetBytes(data + '\0').Select(b => b.ToString("x2")));

    static string Escape(string text) => text.Replace(@"\", @"\\").Replace("\"", "\\\"");

    static string FullName(string key) => key.Replace("HKCU\\", "HKEY_CURRENT_USER\\").Replace("HKLM\\", "HKEY_LOCAL_MACHINE\\");

    /// Startup entries are listed as "...\Run\name", and the name itself may contain backslashes.
    public static (string Key, string Name) SplitValue(string path)
    {
        const string run = @"\CurrentVersion\Run\";
        var end = path.IndexOf(run, StringComparison.Ordinal) + run.Length;
        return (path[..(end - 1)], path[end..]);
    }

    static RegistryKey? Open(string key)
    {
        using var root = RegistryKey.OpenBaseKey(key.StartsWith("HKLM") ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64);
        return root.OpenSubKey(key[5..]);
    }

    // ALLOWUNDO | NOCONFIRMATION | WANTNUKEWARNING: use the Recycle Bin, and have
    // Windows ask before anything that won't fit there is deleted for good.
    static bool Recycle(string path, nint window) => Shell(3 /* FO_DELETE */, path, null, 0x40 | 0x10 | 0x4000, window);

    static bool Shell(uint job, string from, string? to, ushort flags, nint window)
    {
        var operation = new FileOperation
        {
            Window = window,
            Function = job,
            From = from + "\0", // the marshaller adds the second terminator
            To = to is null ? null : to + "\0",
            Flags = flags,
        };
        return SHFileOperation(ref operation) == 0 && !operation.Aborted;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FileOperation
    {
        public nint Window;
        public uint Function;
        public string From;
        public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public nint NameMappings;
        public string? ProgressTitle;
    }

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)]
    static extern int SHFileOperation(ref FileOperation operation);
}
