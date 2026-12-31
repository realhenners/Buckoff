using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.Win32;

namespace Buckoff.Setup;

/// Puts Buckoff in Program Files for everyone on this PC, or takes it out again.
static class Setup
{
#if DEBUG
    // Test builds never touch the real copy: they install to a folder of the tester's choosing, for this user only.
    public static readonly string Target = Environment.GetEnvironmentVariable("BUCKOFF_TEST_TARGET") ?? throw new InvalidOperationException("Set BUCKOFF_TEST_TARGET first.");
    static readonly string Shortcut = Target + ".lnk";
    static readonly RegistryKey Hive = Registry.CurrentUser;
    const string Entry = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BuckoffSetupTest";
#else
    public static readonly string Target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Buckoff");
    static readonly string Shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Buckoff.lnk");
    static readonly RegistryKey Hive = Registry.LocalMachine;
    const string Entry = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Buckoff";
#endif
    static readonly string Exe = Path.Combine(Target, "Buckoff.exe");

    static Stream? Payload => Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip");
    public static readonly bool Installs = Assembly.GetExecutingAssembly().GetManifestResourceNames().Contains("payload.zip");
    public static string Version => Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
    public static string? InstalledVersion => File.Exists(Exe) ? FileVersionInfo.GetVersionInfo(Exe).FileVersion : null;

    /// Unpacks next to the old copy and swaps the two, so a failure leaves the old one working.
    public static void Install(Action<double> progress)
    {
        string fresh = Target + ".new", old = Target + ".old";
        Clear(fresh);
        long size = 0;
        try
        {
            using (var zip = new ZipArchive(Payload!))
            {
                var done = 0;
                foreach (var file in zip.Entries)
                {
                    if (file.Name != "")
                    {
                        var path = Path.GetFullPath(Path.Combine(fresh, file.FullName));
                        if (!path.StartsWith(fresh + @"\", StringComparison.OrdinalIgnoreCase)) throw new IOException("The setup file is damaged.");
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        using var from = file.Open();
                        using var to = File.Create(path);
                        from.CopyTo(to);
                        size += file.Length;
                    }
                    progress(++done / (double)zip.Entries.Count);
                }
            }
            CloseBuckoff();
            Clear(old);
            if (Directory.Exists(Target)) Retry(() => Directory.Move(Target, old));
            try { Retry(() => Directory.Move(fresh, Target)); }
            catch
            {
                if (Directory.Exists(old)) Directory.Move(old, Target);
                throw;
            }
        }
        catch
        {
            try { Clear(fresh); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }

        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        var link = shell.CreateShortcut(Shortcut);
        link.TargetPath = Exe;
        link.WorkingDirectory = Target;
        link.Description = "Uninstall apps and clear what they leave behind";
        link.Save();

        var remover = Path.Combine(Target, "Uninstall.exe");
        Hive.DeleteSubKeyTree(Entry, false);
        using (var key = Hive.CreateSubKey(Entry))
        {
            key.SetValue("DisplayName", "Buckoff");
            key.SetValue("Publisher", "Henners");
            key.SetValue("DisplayVersion", InstalledVersion ?? Version);
            key.SetValue("DisplayIcon", Exe);
            key.SetValue("InstallLocation", Target);
            key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            key.SetValue("URLInfoAbout", "https://github.com/realhenners/Buckoff");
            key.SetValue("UninstallString", $"\"{remover}\"");
            key.SetValue("QuietUninstallString", $"\"{remover}\" /S");
            key.SetValue("EstimatedSize", (int)(size / 1024), RegistryValueKind.DWord);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        // The new copy already works, so an old file that is still open is no reason to fail.
        try { Clear(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// Backups in the user's AppData are kept on purpose: they may still be needed.
    public static void Uninstall()
    {
        CloseBuckoff();
        File.Delete(Shortcut);
        var self = Assembly.GetExecutingAssembly().Location;
        if (Directory.Exists(Target))
        {
            foreach (var file in Directory.GetFiles(Target, "*", SearchOption.AllDirectories))
                if (!file.Equals(self, StringComparison.OrdinalIgnoreCase)) Retry(() => File.Delete(file));
            foreach (var folder in Directory.GetDirectories(Target)) Directory.Delete(folder, true);
        }
        Hive.DeleteSubKeyTree(Entry, false);
        if (!self.StartsWith(Target + @"\", StringComparison.OrdinalIgnoreCase)) { Clear(Target); return; }
        // A running program can't delete itself, so Windows' own tools finish once this window closes.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            $"/d /c for /l %i in (1,1,20) do @(ping -n 2 127.0.0.1 >nul & rd /s /q \"{Target}\" 2>nul & if not exist \"{Target}\" exit)")
        { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory });
    }

    /// Through Explorer, so Buckoff doesn't inherit setup's admin rights.
    public static void Open() => Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"\"{Exe}\"");

    static void CloseBuckoff()
    {
        var open = Process.GetProcessesByName("Buckoff").Where(p =>
        {
            try { return p.MainModule.FileName.Equals(Exe, StringComparison.OrdinalIgnoreCase); }
            catch (Exception) { return false; } // already closing
        }).ToList();
        // Ask more than once: a copy that is still starting up misses the first request.
        for (var i = 0; i < 20 && open.Any(p => !p.HasExited); i++)
        {
            foreach (var p in open.Where(p => !p.HasExited)) { p.Refresh(); p.CloseMainWindow(); }
            Thread.Sleep(500);
        }
        if (open.Any(p => !p.HasExited)) throw new IOException("Close Buckoff, then try again.");
    }

    static void Clear(string folder)
    {
        if (Directory.Exists(folder)) Retry(() => Directory.Delete(folder, true));
    }

    /// Antivirus programs often hold new files open for a moment.
    static void Retry(Action action)
    {
        for (var i = 0; ; i++)
        {
            try { action(); return; }
            catch (Exception e) when (i < 10 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(300); }
        }
    }
}
