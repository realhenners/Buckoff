using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Buckoff;

/// Runs an app's own uninstaller, or has Windows remove a Store app.
public static partial class Uninstaller
{
    /// Returns once the app is gone from Windows' list, or its uninstaller has closed. True means gone.
    public static async Task<bool> Run(InstalledApp app, bool quiet, CancellationToken stop)
    {
        if (app.Package is { } package)
        {
            await Task.Run(() => StoreApps.Remove(package), CancellationToken.None).WaitAsync(stop);
            return !InstalledApps.IsInstalled(app);
        }
        if (app.Launcher is not null)
        {
            // The launcher is often open already and hands the job over, so only the game going counts.
            // Epic has no documented link that uninstalls a game, so this opens its library.
            Start(app.Manifest is not null ? ("com.epicgames.launcher://store/library", "") : Command(app.UninstallString, app.Id, File.Exists))?.Dispose();
            while (await Task.Run(() => InstalledApps.IsInstalled(app), stop)) await Task.Delay(1000, stop);
            return true;
        }
        var command = !quiet ? Command(app.UninstallString, app.Id, File.Exists)
            : app.IsMsi ? Command($"msiexec.exe /X{app.Id} /passive /norestart", app.Id, File.Exists) // /passive shows progress, and unlike /quiet can ask for admin rights
            : Command(app.QuietString, app.Id, File.Exists);
        var before = Processes().Select(p => p.Id).ToHashSet();
        using var process = Start(command);

        // Many uninstallers copy themselves to Temp and exit at once, so follow their children too.
        var family = new HashSet<uint>();
        if (process is not null) family.Add((uint)process.Id);
        for (var goneFor = 0; ;)
        {
            await Task.Delay(500, stop);
            var (installed, running) = await Task.Run(() => (InstalledApps.IsInstalled(app), StillRunning(family, before)), stop);
            // Entries often vanish before the files do. Don't wait for ever, though: a finish page can stay open.
            if (!installed && (!running || ++goneFor >= 20)) return true;
            if (installed && !running) return false;
        }
    }

    /// Opens an app's own options for changing or repairing it.
    public static void Change(string command) => Start(Command(command, "", File.Exists, change: true))?.Dispose();

    static Process? Start((string File, string Args) command) => Process.Start(new ProcessStartInfo(command.File, command.Args)
    {
        UseShellExecute = true, // lets the uninstaller ask for admin rights
        WorkingDirectory = Path.GetDirectoryName(command.File) is { Length: > 0 } folder && Directory.Exists(folder) ? folder : Environment.SystemDirectory,
    });

    /// True only if every folder the entry names is gone, and none of them is on a drive that is merely unplugged.
    public static bool IsBroken(string uninstall, string location, string icon, Func<string, bool> folderExists)
    {
        uninstall = Environment.ExpandEnvironmentVariables(uninstall).Trim();
        if (Program().Match(uninstall) is not { Success: true } program) return false;
        var paths = new List<string?> { Path.GetDirectoryName(program.Groups[1].Value) };
        if (location != "") paths.Add(Environment.ExpandEnvironmentVariables(location).Trim().Trim('"'));
        if (icon != "") paths.Add(Path.GetDirectoryName(InstalledApps.ParseIcon(icon).Path));
        return paths.All(p => !string.IsNullOrEmpty(p) && Path.IsPathFullyQualified(p) && folderExists(Path.GetPathRoot(p)!) && !folderExists(p));
    }

    [GeneratedRegex(@"^""?([a-z]:\\[^""]*?\.(exe|bat|cmd))(?=[""\s]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Program();

    /// Splits a registry uninstall string, which is often unquoted, into program and arguments.
    public static (string File, string Args) Command(string raw, string id, Func<string, bool> exists, bool change = false)
    {
        raw = Environment.ExpandEnvironmentVariables(raw).Trim();
        var msi = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
        if (raw == "") return (msi, "/X" + id);

        // "/I" opens repair options for many MSI apps; "/X" goes straight to removal.
        if (MsiExec().Match(raw) is { Success: true } m)
            return (msi, change ? raw[m.Length..].Trim() : MsiInstall().Replace(raw[m.Length..].Trim(), "/X{"));

        if (raw[0] == '"' && raw.IndexOf('"', 1) is > 0 and var close)
            return (raw[1..close], raw[(close + 1)..].Trim());

        // Longest match first, so C:\Program.exe can't stand in for C:\Program Files\...
        for (var end = raw.Length; end > 0; end = raw.LastIndexOf(' ', end - 1))
            if (exists(raw[..end])) return (raw[..end], raw[end..].Trim());

        var space = raw.IndexOf(' ');
        var (file, args) = space < 0 ? (raw, "") : (raw[..space], raw[space..].Trim());
        var system = Path.Combine(Environment.SystemDirectory, Path.HasExtension(file) ? file : file + ".exe");
        return (exists(system) ? system : file, args);
    }

    [GeneratedRegex(@"^(""[^""]*\\msiexec(\.exe)?""|""msiexec(\.exe)?""|([a-z]:\\\S*\\)?msiexec(\.exe)?)(?=\s|/|$)", RegexOptions.IgnoreCase)]
    private static partial Regex MsiExec();

    [GeneratedRegex(@"/I\s*\{", RegexOptions.IgnoreCase)]
    private static partial Regex MsiInstall();

    static bool StillRunning(HashSet<uint> family, HashSet<uint> before)
    {
        var alive = Processes();
        // `before` guards against old processes whose long-dead parent had the same id.
        while (alive.Any(p => family.Contains(p.Parent) && !before.Contains(p.Id) && family.Add(p.Id))) { }
        return alive.Any(p => family.Contains(p.Id));
    }

    static List<(uint Id, uint Parent)> Processes()
    {
        var found = new List<(uint, uint)>();
        var snapshot = CreateToolhelp32Snapshot(2 /* TH32CS_SNAPPROCESS */, 0);
        if (snapshot == -1) return found;
        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (var more = Process32First(snapshot, ref entry); more; more = Process32Next(snapshot, ref entry))
                found.Add((entry.Id, entry.ParentId));
        }
        finally { CloseHandle(snapshot); }
        return found;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessEntry
    {
        public uint Size, Usage, Id;
        public nint HeapId;
        public uint ModuleId, Threads, ParentId;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
    }

    [DllImport("kernel32.dll")] static extern nint CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode)] static extern bool Process32First(nint snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode)] static extern bool Process32Next(nint snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
}
