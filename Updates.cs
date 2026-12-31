using System.IO;
using System.Net.Http;

namespace Buckoff;

/// Asks GitHub for the newest version, and downloads its setup file when the user says so.
// shortcut: trusts whatever is on the GitHub release, so the GitHub account is the only lock. Sign the setup file if more people get to publish.
public static class Updates
{
    const string Releases = "https://github.com/realhenners/Buckoff/releases/";

    // GitHub answers with a redirect to the newest release, and its address is all that's needed.
    static readonly HttpClient web = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };

    public static string Page(Version version) => $"{Releases}tag/v{version}";

    /// Null when this is the newest version.
    public static async Task<Version?> Check(Version current)
    {
        // Something on the way may have kept an answer from before the newest release.
        using var question = new HttpRequestMessage(HttpMethod.Get, Releases + "latest") { Headers = { CacheControl = new() { NoCache = true } } };
        using var answer = await web.SendAsync(question, HttpCompletionOption.ResponseHeadersRead);
        return Newer(answer.Headers.Location?.OriginalString, current);
    }

    public static Version? Newer(string? address, Version current)
    {
        if (address?.StartsWith(Releases + "tag/v") != true || !Version.TryParse(address[(Releases + "tag/v").Length..], out var newest))
            throw new HttpRequestException("GitHub gave an answer Buckoff didn't understand.");
        return newest > new Version(current.ToString(3)) ? newest : null;
    }

    /// Only the copy that setup installed can be updated in place.
    public static bool CanInstall => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Buckoff", "Buckoff.exe").Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);

    const string Temporary = "buckoff-update-";
    const long Biggest = 300 * 1024 * 1024;

    /// Setup was still running from its folder when the last update closed Buckoff.
    public static void CleanUp()
    {
        foreach (var folder in Directory.GetDirectories(Path.GetTempPath(), Temporary + "*")) Delete(folder);
    }

    static void Delete(string folder)
    {
        try { Directory.Delete(folder, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// Downloads the setup file to a new folder and returns its path. Nothing is left behind if that fails.
    public static async Task<string> Download(Version version, Action<double> progress, CancellationToken stop, HttpClient? client = null)
    {
        // GitHub sends downloads on to another server. A download cut short throws by itself.
        using var own = client is null ? new HttpClient { Timeout = Timeout.InfiniteTimeSpan } : null;
        var name = $"Buckoff-Setup-{version}.exe";
        var folder = Directory.CreateTempSubdirectory(Temporary).FullName;
        try
        {
            await Fetch();
            return Path.Combine(folder, name);
        }
        catch
        {
            Delete(folder);
            throw;
        }

        async Task Fetch()
        {
            using var answer = await (client ?? own!).GetAsync($"{Releases}download/v{version}/{name}", HttpCompletionOption.ResponseHeadersRead, stop);
            answer.EnsureSuccessStatusCode();
            using var from = await answer.Content.ReadAsStreamAsync(stop);
            using var to = File.Create(Path.Combine(folder, name));
            var buffer = new byte[128 * 1024];
            long done = 0;
            for (int read; (read = await from.ReadAsync(buffer, stop)) > 0;)
            {
                if ((done += read) > Biggest) throw new IOException("The download is far bigger than it should be.");
                await to.WriteAsync(buffer.AsMemory(0, read), stop);
                if (answer.Content.Headers.ContentLength is > 0 and var size) progress(done / (double)size);
            }
        }
    }
}
