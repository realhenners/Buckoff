using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Buckoff;

/// Works out sizes that Windows doesn't record, by adding up the app's folder. Remembers them for a week.
public static class Sizes
{
    sealed record Measured(long Kb, DateTime When);

    static readonly Lock gate = new();
    static string File => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Buckoff", "Sizes.json");

    /// Slow. Asks Windows to put this thread's disk use behind everything else's.
    public static void Fill(IReadOnlyList<InstalledApp> apps)
    {
        lock (gate)
        {
            var background = SetThreadPriority(GetCurrentThread(), 0x10000 /* THREAD_MODE_BACKGROUND_BEGIN */);
            try
            {
                var known = Load();
                var fresh = new Dictionary<string, Measured>();
                foreach (var (app, folder) in Leftovers.SizeFolders(apps))
                {
                    var key = $"{app.Hive}|{app.View}|{app.Id}|{app.Version}";
                    if (!known.TryGetValue(key, out var size) || DateTime.Now - size.When > TimeSpan.FromDays(7))
                    {
                        try { size = new(Leftovers.SizeOf(folder), DateTime.Now); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                    }
                    fresh[key] = size;
                    if (size.Kb > 0) app.MeasuredKb = size.Kb;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(File)!);
                System.IO.File.WriteAllText(File, JsonSerializer.Serialize(fresh));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // only a cache
            finally { if (background) SetThreadPriority(GetCurrentThread(), 0x20000 /* THREAD_MODE_BACKGROUND_END */); }
        }
    }

    static Dictionary<string, Measured> Load()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, Measured>>(System.IO.File.ReadAllText(File)) ?? []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    [DllImport("kernel32.dll")] static extern nint GetCurrentThread();
    [DllImport("kernel32.dll")] static extern bool SetThreadPriority(nint thread, int priority);
}
