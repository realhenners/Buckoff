using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace Buckoff;

/// `Page` is the browser's own page for removing it.
public sealed record Extension(string Name, string About, string Version, string Browser, string? Program, string[] Arguments, string Page)
{
    /// Chrome and its relatives ignore requests from other programs to open this page, so the user has to paste it.
    public bool MustPaste => Program is not null && Page.Contains("://");
}

/// Lists browser extensions. Browsers guard their own records of these, and sync them,
/// so removing one is left to the browser rather than pulling files out from under it.
public static class Extensions
{
    static readonly (string Name, Environment.SpecialFolder Root, string Data, string Program, string Scheme)[] Chromium =
    [
        ("Chrome", Environment.SpecialFolder.LocalApplicationData, @"Google\Chrome\User Data", @"Google\Chrome\Application\chrome.exe", "chrome"),
        ("Edge", Environment.SpecialFolder.LocalApplicationData, @"Microsoft\Edge\User Data", @"Microsoft\Edge\Application\msedge.exe", "edge"),
        ("Brave", Environment.SpecialFolder.LocalApplicationData, @"BraveSoftware\Brave-Browser\User Data", @"BraveSoftware\Brave-Browser\Application\brave.exe", "brave"),
        ("Vivaldi", Environment.SpecialFolder.LocalApplicationData, @"Vivaldi\User Data", @"Vivaldi\Application\vivaldi.exe", "vivaldi"),
        ("Chromium", Environment.SpecialFolder.LocalApplicationData, @"Chromium\User Data", @"Chromium\Application\chrome.exe", "chrome"),
        ("Opera", Environment.SpecialFolder.ApplicationData, @"Opera Software\Opera Stable", @"Programs\Opera\opera.exe", "opera"),
        ("Opera GX", Environment.SpecialFolder.ApplicationData, @"Opera Software\Opera GX Stable", @"Programs\Opera GX\opera.exe", "opera"),
    ];

    public static List<Extension> Read()
    {
        var found = new List<Extension>();
        foreach (var browser in Chromium)
        {
            var data = Path.Combine(Environment.GetFolderPath(browser.Root), browser.Data);
            if (!Directory.Exists(data)) continue;
            // Opera may keep its only profile in the folder itself.
            var profiles = Directory.EnumerateDirectories(data).Append(data).Where(p => Directory.Exists(Path.Combine(p, "Extensions"))).ToList();
            foreach (var profile in profiles)
                found.AddRange(InChromium(profile, browser.Name + (profiles.Count > 1 ? $", {ProfileName(data, Path.GetFileName(profile))}" : ""), Find(browser.Program), browser.Scheme,
                    profile == data ? [] : ["--profile-directory=" + Path.GetFileName(profile)]));
        }
        var firefox = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Mozilla\Firefox\Profiles");
        if (Directory.Exists(firefox))
        {
            var profiles = Directory.EnumerateDirectories(firefox).Where(p => File.Exists(Path.Combine(p, "extensions.json"))).ToList();
            foreach (var profile in profiles)
                if (Text(Path.Combine(profile, "extensions.json")) is { } json)
                    found.AddRange(InFirefox(json, "Firefox" + (profiles.Count > 1 ? $", {Path.GetFileName(profile).Split('.', 2)[^1]}" : ""), Find(@"Mozilla Firefox\firefox.exe"), profile));
        }
        return [.. found.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// Each extension is in Extensions\<id>\<version>, with a manifest that says what it is.
    public static IEnumerable<Extension> InChromium(string profile, string browser, string? program, string scheme, string[] arguments)
    {
        foreach (var folder in Directory.EnumerateDirectories(Path.Combine(profile, "Extensions")))
        {
            var id = Path.GetFileName(folder);
            if (id.Length != 32) continue; // "Temp"
            // An update leaves the old version behind for a while.
            var latest = Directory.EnumerateDirectories(folder).OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault(v => File.Exists(Path.Combine(v, "manifest.json")));
            if (latest is null || Json(Text(Path.Combine(latest, "manifest.json"))) is not { } manifest) continue;
            using (manifest)
            {
                var messages = Json(Text(Path.Combine(latest, "_locales", Get(manifest.RootElement, "default_locale"), "messages.json")));
                string Read(string name) => Translate(Get(manifest.RootElement, name), messages?.RootElement);
                yield return new(Read("name") is { Length: > 0 } name ? name : id, Read("description"), Get(manifest.RootElement, "version"), browser, program, arguments, $"{scheme}://extensions/?id={id}");
                messages?.Dispose();
            }
        }
    }

    /// Leaves out what comes with Firefox itself.
    public static IEnumerable<Extension> InFirefox(string json, string browser, string? program, string profile)
    {
        using var file = Json(json);
        if (file is null || !file.RootElement.TryGetProperty("addons", out var addons) || addons.ValueKind != JsonValueKind.Array) yield break;
        foreach (var addon in addons.EnumerateArray())
        {
            if (Get(addon, "location") != "app-profile" || addon.TryGetProperty("hidden", out var hidden) && hidden.ValueKind == JsonValueKind.True) continue;
            var words = addon.TryGetProperty("defaultLocale", out var locale) ? locale : default;
            yield return new(Get(words, "name") is { Length: > 0 } name ? name : Get(addon, "id"), Get(words, "description"), Get(addon, "version"), browser, program, ["-profile", profile, "about:addons"], "about:addons");
        }
    }

    /// Names can be written as "__MSG_key__", with the words in another file. Keys ignore case.
    public static string Translate(string text, JsonElement? messages)
    {
        if (!text.StartsWith("__MSG_") || !text.EndsWith("__") || text.Length < 9) return text;
        if (messages is { ValueKind: JsonValueKind.Object } all)
            foreach (var message in all.EnumerateObject())
                if (message.Name.Equals(text[6..^2], StringComparison.OrdinalIgnoreCase)) return Get(message.Value, "message");
        return "";
    }

    public static void Open(Extension extension) => Process.Start(new ProcessStartInfo(extension.Program!, extension.Arguments));

    static string ProfileName(string data, string folder)
    {
        using var state = Json(Text(Path.Combine(data, "Local State")));
        return state is not null && state.RootElement.TryGetProperty("profile", out var p) && p.TryGetProperty("info_cache", out var all) && all.TryGetProperty(folder, out var one)
            && Get(one, "name") is { Length: > 0 } name ? name : folder;
    }

    static string? Find(string program) => new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData }
        .Select(f => Path.Combine(Environment.GetFolderPath(f), program)).FirstOrDefault(File.Exists);

    static string Get(JsonElement from, string name) =>
        from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";

    static JsonDocument? Json(string? text)
    {
        try { return text is null ? null : JsonDocument.Parse(text, new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch (JsonException) { return null; }
    }

    // The browser may have the file open.
    static string? Text(string path)
    {
        try
        {
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return reader.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
