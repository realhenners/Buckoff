using System.IO;
using Microsoft.Win32;

namespace Buckoff;

/// One thing that starts with Windows. `Key` and `Value` are where Windows keeps whether it is switched on.
public sealed record StartupItem(string Name, string Command, bool Everyone, bool On, string Key, string Value, bool Store = false);

/// Lists what starts when the user signs in, and switches it on or off the way Task Manager does. Never deletes anything.
/// shortcut: leaves out scheduled tasks and services, add them if people ask for more than Task Manager shows
public static class Startup
{
    const string Run = @"Microsoft\Windows\CurrentVersion\Run";
    const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    const string StoreTasks = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

    public static List<StartupItem> Read()
    {
        var found = new List<StartupItem>();
        foreach (var (hive, path, list) in new[]
        {
            (Registry.CurrentUser, @"Software\" + Run, "Run"),
            (Registry.LocalMachine, @"SOFTWARE\" + Run, "Run"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\" + Run, "Run32"),
        })
        {
            using var run = hive.OpenSubKey(path);
            foreach (var name in run?.GetValueNames() ?? [])
                if (name != "" && run!.GetValue(name) is string { Length: > 0 } command) Add(name, command, hive, list, name);
        }
        foreach (var (hive, folder) in new[] { (Registry.CurrentUser, Environment.SpecialFolder.Startup), (Registry.LocalMachine, Environment.SpecialFolder.CommonStartup) })
            if (Environment.GetFolderPath(folder) is { Length: > 0 } path && Directory.Exists(path))
                foreach (var file in Directory.EnumerateFiles(path))
                    if (!Path.GetFileName(file).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                        Add(Path.GetFileNameWithoutExtension(file), file, hive, "StartupFolder", Path.GetFileName(file));

        var names = StoreApps.Read().ToDictionary(a => a.Id, a => a.Name, StringComparer.OrdinalIgnoreCase);
        using var families = Registry.CurrentUser.OpenSubKey(StoreTasks);
        foreach (var family in families?.GetSubKeyNames() ?? [])
        {
            if (!names.TryGetValue(family, out var app)) continue;
            using var tasks = families!.OpenSubKey(family);
            foreach (var task in tasks?.GetSubKeyNames() ?? [])
            {
                using var key = tasks!.OpenSubKey(task);
                // 3 and 4 are set by an organisation's policy, and aren't the user's to change.
                if (key?.GetValue("State") is int state and >= 0 and <= 2)
                    found.Add(new(app, "Microsoft Store app", false, state == 2, $@"{StoreTasks}\{family}\{task}", "State", Store: true));
            }
        }
        return [.. found.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)];

        void Add(string name, string command, RegistryKey hive, string list, string value)
        {
            using var approved = hive.OpenSubKey(Approved + list);
            found.Add(new(name, command, hive == Registry.LocalMachine, IsOn(approved?.GetValue(value) as byte[]), Approved + list, value));
        }
    }

    /// Windows writes 2 or 6 for on and 3 or 7 for off. Nothing written means it was never switched off.
    public static bool IsOn(byte[]? state) => state is not { Length: > 0 } || state[0] % 2 == 0;

    public static byte[] StateOf(bool on, DateTime now) => on ? [2, .. new byte[11]] : [3, 0, 0, 0, .. BitConverter.GetBytes(now.ToFileTimeUtc())];

    public static void Set(StartupItem item, bool on)
    {
        if (item.Everyone)
        {
            Remover.AskForAdmin("--startup", System.Text.Json.JsonSerializer.Serialize(new[] { item.Key, item.Value, on ? "on" : "off" }), "Windows couldn't change it.");
            return;
        }
        using var key = Registry.CurrentUser.CreateSubKey(item.Key);
        if (item.Store) key.SetValue(item.Value, on ? 2 : 1, RegistryValueKind.DWord);
        else key.SetValue(item.Value, StateOf(on, DateTime.Now), RegistryValueKind.Binary);
    }

    /// The admin copy's whole job. Only ever writes to Windows' own on and off lists.
    public static bool SetAsAdmin(string file)
    {
        if (System.Text.Json.JsonSerializer.Deserialize<string[]>(File.ReadAllText(file)) is not [var list, var name, var state]) return false;
        if (list is not (Approved + "Run" or Approved + "Run32" or Approved + "StartupFolder")) return false;
        using var key = Registry.LocalMachine.CreateSubKey(list);
        key.SetValue(name, StateOf(state == "on", DateTime.Now), RegistryValueKind.Binary);
        return true;
    }
}
