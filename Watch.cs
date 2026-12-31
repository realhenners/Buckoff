using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace Buckoff;

/// What appeared on the PC while an app was being installed. Items are pairs of kind and path, as in a backup.
public sealed record Watched(string App, string Entry, string[][] Items);

/// Watching an install: compares the PC before and after, and remembers what's new for when the app is uninstalled.
// shortcut: looks two folders deep, and at folders, shortcuts and settings keys only. Loose files need a Leftover kind of their own.
public static partial class Leftovers
{
    static string WatchedFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Buckoff", "Watched.json");

    /// Everything an install could add that Buckoff would be willing to remove.
    public static HashSet<(string Kind, string Path)> Here()
    {
        var found = new HashSet<(string, string)>();
        foreach (var root in DataRoots())
            foreach (var path in TwoDeep(FoldersIn(root), name => FoldersIn(Path.Combine(root, name))))
                found.Add(("Folder", Path.Combine(root, path)));
        foreach (var root in ShortcutRoots())
            foreach (var file in Directory.EnumerateFiles(root, "*.lnk", Everything))
                found.Add(("Shortcut", file));
        foreach (var (hive, view, path, label) in SoftwareKeys)
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var software = root.OpenSubKey(path);
            if (software is null) continue;
            foreach (var key in TwoDeep(software.GetSubKeyNames(), name => SubKeys(software, name)))
                found.Add(("Registry key", $@"{label}\{key}"));
        }
        return found;
    }

    static List<string> FoldersIn(string path)
    {
        try { return [.. Folders(path)]; }
        catch (DirectoryNotFoundException) { return []; } // gone since its parent was listed
    }

    /// "App" and "Publisher\App", without the names that many programs share.
    public static IEnumerable<string> TwoDeep(IEnumerable<string> top, Func<string, IEnumerable<string>> children) =>
        top.Where(IsOwnName).SelectMany(t => children(t).Where(IsOwnName).Select(c => $@"{t}\{c}").Prepend(t));

    static bool IsOwnName(string name) => Squash(name) is { Length: > 0 } n && !Shared.Contains(n) && !n.StartsWith("windows") && n != "buckoff";

    /// The apps that are new since `before`. If there are none, the ones that changed version.
    public static List<InstalledApp> Added(List<InstalledApp> before, List<InstalledApp> after)
    {
        var versions = before.GroupBy(InstalledApps.EntryOf).ToDictionary(g => g.Key, g => g.First().Version);
        var added = after.Where(a => !versions.ContainsKey(InstalledApps.EntryOf(a))).ToList();
        return added.Count > 0 ? added : [.. after.Where(a => versions[InstalledApps.EntryOf(a)] != a.Version)];
    }

    /// Returns how many things were new, counting a folder or key and what's in it as one.
    public static int Remember(List<InstalledApp> added, HashSet<(string Kind, string Path)> before, HashSet<(string Kind, string Path)> after)
    {
        var fresh = after.Except(before).ToList();
        var items = fresh.Select(i => new[] { i.Kind, i.Path }).ToList();
        var all = ReadWatched();
        foreach (var app in added)
        {
            var entry = InstalledApps.EntryOf(app);
            // An update adds to what the first install recorded.
            var earlier = all.Where(w => w.Entry == entry).SelectMany(w => w.Items);
            all = [.. all.Where(w => w.Entry != entry), new(app.Name, entry, [.. earlier.Concat(items).DistinctBy(i => (i[0], i[1]))])];
        }
        all.RemoveAll(w => !w.Items.Any(i => after.Contains((i[0], i[1])))); // nothing of theirs is left
        Directory.CreateDirectory(Path.GetDirectoryName(WatchedFile)!);
        File.WriteAllText(WatchedFile + ".new", JsonSerializer.Serialize(all));
        File.Move(WatchedFile + ".new", WatchedFile, true);
        return fresh.Count(i => !fresh.Contains((i.Kind, Path.GetDirectoryName(i.Path)!)));
    }

    static List<Watched> ReadWatched()
    {
        try { return [.. (JsonSerializer.Deserialize<List<Watched>>(File.ReadAllText(WatchedFile)) ?? []).Where(w => w is { App: not null, Entry: not null, Items: not null } && w.Items.All(i => i is [not null, not null]))]; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    /// What appeared during this app's install and isn't another app's now. A new version can have a new entry, so its name counts too.
    static List<(string Kind, string Path)> FromInstall(InstalledApp app, List<InstalledApp> others)
    {
        var (entry, name) = (InstalledApps.EntryOf(app), Squash(WithoutVersion(app.Name)));
        var items = ReadWatched().Where(w => w.Entry == entry || Squash(WithoutVersion(w.App)) == name).SelectMany(w => w.Items).Select(i => (i[0], i[1])).Distinct().ToList();
        if (items.Count == 0) return [];
        var claimed = Claimed(others);
        return [.. items.Where(i => !claimed(i.Item2))];
    }

    /// Tells whether a path is another app's: its name is on it or on the folder it's in, its publisher's name is on it, or it's in its folder.
    public static Func<string, bool> Claimed(List<InstalledApp> others)
    {
        var names = others.SelectMany(o => (string[])[Squash(o.Name), Squash(WithoutVersion(o.Name))]).ToHashSet();
        var publishers = others.SelectMany(o => PublisherNames(o.Publisher)).ToHashSet();
        var folders = others.SelectMany(PathsOf).Where(p => !IsProtected(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return path =>
        {
            var last = Squash(path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path));
            return names.Contains(last) || names.Contains(Squash(Path.GetFileName(Path.GetDirectoryName(path)) ?? "")) || publishers.Contains(last) || folders.Any(f => IsInside(path, f));
        };
    }
}
