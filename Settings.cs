using System.IO;
using System.Text.Json;

namespace Buckoff;

/// What the window looked like last time, and whether to look for updates.
public sealed record Settings(double Width = 1180, double Height = 760, bool Maximized = false, string Sort = "Name", bool Descending = false,
    bool? CheckUpdates = null, DateTime LastCheck = default) // null: not asked yet
{
    static string DefaultFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Buckoff", "Settings.json");

    public static Settings Load(string? file = null)
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(file ?? DefaultFile)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save(string? file = null)
    {
        file ??= DefaultFile;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(this));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // not worth stopping the window from closing
    }
}
