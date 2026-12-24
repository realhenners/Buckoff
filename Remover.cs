using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Buckoff;

/// Removes chosen leftovers so that it can be undone: files go to the Recycle Bin,
/// and settings are backed up before anything is touched.
public static class Remover
{
    public static string BackupRoot { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Buckoff", "Backups");

    /// Returns the backup folder, if one was needed, and what went wrong, if anything did.
    /// The caller should scan again to learn what is really gone.
    public static (string? Backup, string? Problem) Remove(string appName, IReadOnlyList<Leftover> chosen, nint window)
    {
        string? backup = null, problem = null;
        var settings = chosen.Where(c => !c.OnDisk).ToList();
        if (settings.Count > 0)
        {
            try
            {
                backup = BackUp(appName, settings);
                var mine = settings.Where(s => s.Path.StartsWith(@"HKCU\")).ToList();
                if (mine.Count > 0) Import(DeletionFile(mine));
                // Tasks the user made can go without admin rights, so try that before asking.
                var admin = settings.Except(mine).Where(s => s.Kind != "Scheduled task" || !DeleteTask(s.Path)).ToList();
                if (admin.Count > 0) AskForAdmin(admin);
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223) { problem = "Windows needed permission, and it was declined."; }
            catch (Exception e) { problem = e.Message; }
        }
        // Last, so services have stopped using them.
        foreach (var item in chosen.Where(c => c.OnDisk))
            if (!Recycle(item.Path, window)) problem ??= "Some files are in use, or removing them was cancelled.";
        return (backup, problem);
    }

    /// Runs a second copy of Buckoff as admin, so there is one prompt however many items there are.
    static void AskForAdmin(List<Leftover> items)
    {
        var content = JsonSerializer.Serialize(items.Select(i => new[] { i.Kind, i.Id ?? i.Path }));
        WithLockedFile(content, file =>
        {
            using var admin = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--remove \"{file}\"") { UseShellExecute = true, Verb = "runas" })!;
            admin.WaitForExit();
            if (admin.ExitCode != 0) throw new IOException("Windows couldn't remove some of them.");
        });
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
        var registry = items["Registry key"].Concat(items["Startup entry"]).ToList();
        if (registry.Count > 0) Try(() => Import(DeletionFile(registry)));
        var rules = items["Firewall rule"].Select(r => r.Path).ToList();
        if (rules.Count > 0) ok &= RemoveFirewallRules(rules);
        return ok;
    }

    static bool DeleteTask(string path) => Exec("schtasks.exe", "/delete", "/tn", path, "/f").Code == 0;

    // Goes through Windows' firewall commands because the firewall ignores direct registry edits until a restart.
    // The ids travel in an environment variable so none of them can be read as a command.
    static bool RemoveFirewallRules(List<string> ids)
    {
        Environment.SetEnvironmentVariable("BUCKOFF_RULES", string.Join('\n', ids));
        return Exec(@"WindowsPowerShell\v1.0\powershell.exe", "-NoProfile", "-NonInteractive", "-Command",
            "$ErrorActionPreference='Stop'; $env:BUCKOFF_RULES -split \"`n\" | ForEach-Object { Remove-NetFirewallRule -Name ([WildcardPattern]::Escape($_)) }").Code == 0;
    }

    const string Header = "Windows Registry Editor Version 5.00";

    static string BackUp(string appName, List<Leftover> items)
    {
        var text = new StringBuilder();
        var tasks = new List<(string Name, string Xml)>();
        foreach (var item in items)
        {
            switch (item.Kind)
            {
                case "Registry key": text.Append(Export(item.Path)); break;
                case "Service": text.Append(Export($@"HKLM\{Leftovers.ServicesKey}\{item.Path}")); break;
                case "Startup entry": AddValue(SplitValue(item.Path)); break;
                case "Firewall rule": AddValue(($@"HKLM\{Leftovers.FirewallKey}", item.Id!)); break;
                case "Scheduled task":
                    dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
                    scheduler.Connect();
                    tasks.Add((item.Path.Trim('\\'), (string)scheduler.GetFolder(@"\").GetTask(item.Path).Xml));
                    break;
                default: throw new InvalidOperationException($"Don't know how to back up a {item.Kind}.");
            }
        }

        var folder = Path.Combine(BackupRoot, $"{SafeName(appName)} {DateTime.Now:yyyy-MM-dd HHmmss}");
        Directory.CreateDirectory(folder);
        if (text.Length > 0) File.WriteAllText(Path.Combine(folder, "Registry.reg"), $"{Header}\r\n\r\n{text}", Encoding.Unicode);
        foreach (var (name, xml) in tasks) File.WriteAllText(Path.Combine(folder, $"Task {SafeName(name)}.xml"), xml, Encoding.Unicode);
        File.WriteAllText(Path.Combine(folder, "How to restore.txt"), """
            Registry.reg: double-click it. Then restart Windows if it held services or firewall rules.
            Task files: open Task Scheduler, choose Action > Import Task, and pick the file.
            Files and folders: restore them from the Recycle Bin.
            """);
        return folder;

        void AddValue((string Key, string Name) value)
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
            if (item.Kind == "Registry key") text.AppendLine($"[-{FullName(item.Path)}]").AppendLine();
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
        if (Exec("reg.exe", "import", file).Code != 0) throw new IOException("Windows couldn't remove some registry entries.");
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
            if (reader.ReadToEnd() != content) throw new IOException("The removal list was changed by another program.");
            use(temp);
        }
        finally { File.Delete(temp); }
    }

    /// Runs one of Windows' own tools from System32, hidden.
    static (int Code, string Output) Exec(string tool, params string[] args)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, tool), args)
        {
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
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

    static bool Recycle(string path, nint window)
    {
        var operation = new FileOperation
        {
            Window = window,
            Function = 3, // FO_DELETE
            From = path + "\0", // the marshaller adds the second terminator
            // ALLOWUNDO | NOCONFIRMATION | WANTNUKEWARNING: use the Recycle Bin, and have
            // Windows ask before anything that won't fit there is deleted for good.
            Flags = 0x40 | 0x10 | 0x4000,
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
